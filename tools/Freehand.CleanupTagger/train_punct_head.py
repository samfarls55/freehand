"""Train the cleanup tagger's punctuation head: a linear layer from the encoder's 256 hidden units to four marks
(none, comma, break, question), on the frozen shipped encoder, so deletion behavior can't change.

usage: train_punct_head.py MODEL_DIR OUT.safetensors --train A.jsonl [B.jsonl ...] --val V.jsonl [--epochs 2]

Each input row is {"tokens", "punct"} from gen.py --punct or real_pairs.py. The encoder runs with its weights rounded
to fp16, as the app runs it.
"""
import argparse, json, random
import torch
from safetensors.torch import save_file
from transformers import AutoModelForTokenClassification, AutoTokenizer

ap = argparse.ArgumentParser()
ap.add_argument("model_dir")
ap.add_argument("out")
ap.add_argument("--train", nargs="+", required=True)
ap.add_argument("--val", required=True)
ap.add_argument("--epochs", type=float, default=2)
ap.add_argument("--lr", type=float, default=2e-3)
ap.add_argument("--batch", type=int, default=64)
ap.add_argument("--seed", type=int, default=7)
ARGS = ap.parse_args()
torch.manual_seed(ARGS.seed)
rng = random.Random(ARGS.seed)
device = "cuda" if torch.cuda.is_available() else "cpu"

tok = AutoTokenizer.from_pretrained(ARGS.model_dir)
model = AutoModelForTokenClassification.from_pretrained(ARGS.model_dir).eval().to(device)
with torch.no_grad():
    for p in model.parameters():
        p.copy_(p.half().float())
        p.requires_grad_(False)
head = torch.nn.Linear(model.config.hidden_size, 4).to(device)


def load(paths):
    rows = []
    for path in paths:
        rows += [json.loads(l) for l in open(path, encoding="utf-8")]
    return [r for r in rows if r["tokens"]]


def batches(rows, shuffle):
    order = list(range(len(rows)))
    if shuffle:
        rng.shuffle(order)
    for s in range(0, len(order), ARGS.batch):
        chunk = [rows[i] for i in order[s:s + ARGS.batch]]
        enc = tok([r["tokens"] for r in chunk], is_split_into_words=True, truncation=True, max_length=512,
                  padding=True, return_tensors="pt")
        labels = torch.full(enc["input_ids"].shape, -100, dtype=torch.long)
        for b, r in enumerate(chunk):
            prev = None
            for t, w in enumerate(enc.word_ids(b)):
                if w is not None and w != prev:
                    labels[b, t] = r["punct"][w]
                prev = w
        yield {k: v.to(device) for k, v in enc.items()}, labels.to(device)


def hidden(enc):
    with torch.no_grad():
        return model.electra(**enc).last_hidden_state


train, val = load(ARGS.train), load([ARGS.val])
counts = torch.zeros(4)
for r in train:
    for label in r["punct"]:
        if label >= 0:
            counts[label] += 1
print("train rows", len(train), "label counts", counts.tolist())
optimizer = torch.optim.AdamW(head.parameters(), lr=ARGS.lr, weight_decay=0.01)
steps = int(ARGS.epochs * (len(train) + ARGS.batch - 1) // ARGS.batch)
schedule = torch.optim.lr_scheduler.OneCycleLR(optimizer, max_lr=ARGS.lr, total_steps=steps, pct_start=0.05)
step = 0
while step < steps:
    for enc, labels in batches(train, True):
        if step >= steps:
            break
        loss = torch.nn.functional.cross_entropy(head(hidden(enc)).flatten(0, 1), labels.flatten(), ignore_index=-100)
        optimizer.zero_grad()
        loss.backward()
        optimizer.step()
        schedule.step()
        step += 1
        if step % 500 == 0:
            print(f"step {step}/{steps} loss {loss.item():.4f}", flush=True)

# Validation: per-class precision and recall at argmax.
confusion = torch.zeros(4, 4, dtype=torch.long)
with torch.no_grad():
    for enc, labels in batches(val, False):
        pred = head(hidden(enc)).argmax(-1)
        m = labels >= 0
        for y, h in zip(labels[m].tolist(), pred[m].tolist()):
            confusion[y, h] += 1
for c, name in enumerate(["none", "comma", "break", "question"]):
    tp = confusion[c, c].item()
    print(f"{name:9s} precision {tp / max(1, confusion[:, c].sum().item()):.3f} recall {tp / max(1, confusion[c].sum().item()):.3f}")
save_file({"punctuation_classifier.weight": head.weight.detach().cpu().contiguous(),
           "punctuation_classifier.bias": head.bias.detach().cpu().contiguous()}, ARGS.out)
print("saved", ARGS.out)
