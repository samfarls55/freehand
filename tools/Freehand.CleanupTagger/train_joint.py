"""Train the cleanup tagger's encoder and punctuation head together, holding deletion where it was.

usage: train_joint.py MODEL_DIR HEAD.safetensors OUT_DIR --train A.jsonl [B.jsonl ...] --deletion TRAIN.jsonl
       [--val V.jsonl] [--epochs 1] [--lr 3e-5]

The punctuation loss is cross-entropy on {"tokens", "punct"} rows from gen.py --punct or real_pairs.py. Deletion is
held by distillation: on every row, punctuation rows and {"tokens", "labels"} rows from the keep/delete training set
alike, the trained model's deletion probabilities are pulled toward the frozen starting model's. The head starts from
HEAD.safetensors (train_punct_head.py). OUT_DIR gets the model (save_pretrained) and head.safetensors, for
export_weights.py OUT_DIR ... --punctuation OUT_DIR/head.safetensors. Both models run with fp16-rounded weights.
"""
import argparse, json, os, random
import torch
from safetensors.torch import load_file, save_file
from transformers import AutoModelForTokenClassification, AutoTokenizer

ap = argparse.ArgumentParser()
ap.add_argument("model_dir")
ap.add_argument("head")
ap.add_argument("out")
ap.add_argument("--train", nargs="+", required=True)
ap.add_argument("--deletion", required=True)
ap.add_argument("--deletion-rows", type=int, default=100000)
ap.add_argument("--val")
ap.add_argument("--epochs", type=float, default=1)
ap.add_argument("--lr", type=float, default=3e-5)
ap.add_argument("--head-lr", type=float, default=5e-4)
ap.add_argument("--distill", type=float, default=1.0, help="weight of the deletion distillation loss")
ap.add_argument("--batch", type=int, default=64)
ap.add_argument("--seed", type=int, default=7)
ARGS = ap.parse_args()
torch.manual_seed(ARGS.seed)
rng = random.Random(ARGS.seed)  # NOSONAR: a seeded shuffle for training, not security
device = "cuda" if torch.cuda.is_available() else "cpu"

tok = AutoTokenizer.from_pretrained(ARGS.model_dir)
teacher = AutoModelForTokenClassification.from_pretrained(ARGS.model_dir).eval().to(device)
student = AutoModelForTokenClassification.from_pretrained(ARGS.model_dir).to(device)
with torch.no_grad():
    for model in (teacher, student):
        for p in model.parameters():
            p.copy_(p.half().float())
for p in teacher.parameters():
    p.requires_grad_(False)
head = torch.nn.Linear(student.config.hidden_size, 4).to(device)
weights = load_file(ARGS.head)
with torch.no_grad():
    head.weight.copy_(weights["punctuation_classifier.weight"])
    head.bias.copy_(weights["punctuation_classifier.bias"])


def load(paths):
    rows = []
    for path in paths:
        rows += [json.loads(l) for l in open(path, encoding="utf-8")]
    return [r for r in rows if r["tokens"]]


punct = load(ARGS.train)
deletion = load([ARGS.deletion])
rng.shuffle(deletion)
deletion = [{"tokens": r["tokens"], "punct": [-100] * len(r["tokens"])} for r in deletion[:ARGS.deletion_rows]]
train = punct + deletion
print("rows", len(punct), "punctuation +", len(deletion), "deletion", flush=True)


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


optimizer = torch.optim.AdamW([{"params": student.parameters(), "lr": ARGS.lr},
                               {"params": head.parameters(), "lr": ARGS.head_lr}], weight_decay=0.01)
steps = int(ARGS.epochs * (len(train) + ARGS.batch - 1) // ARGS.batch)
schedule = torch.optim.lr_scheduler.OneCycleLR(optimizer, max_lr=[ARGS.lr, ARGS.head_lr], total_steps=steps,
                                               pct_start=0.05)
student.train()
step = 0
while step < steps:
    for enc, labels in batches(train, True):
        if step >= steps:
            break
        out = student(**enc, output_hidden_states=True)
        marks = head(out.hidden_states[-1])
        with torch.no_grad():
            target = teacher(**enc).logits.log_softmax(-1)
        mask = enc["attention_mask"].bool()
        distill = torch.nn.functional.kl_div(out.logits.log_softmax(-1)[mask], target[mask], log_target=True,
                                             reduction="batchmean")
        loss = ARGS.distill * distill
        if (labels >= 0).any():
            loss = loss + torch.nn.functional.cross_entropy(marks.flatten(0, 1), labels.flatten(), ignore_index=-100)
        optimizer.zero_grad()
        loss.backward()
        optimizer.step()
        schedule.step()
        step += 1
        if step % 500 == 0:
            print(f"step {step}/{steps} loss {loss.item():.4f} distill {distill.item():.5f}", flush=True)

student.eval()
if ARGS.val:
    confusion = torch.zeros(4, 4, dtype=torch.long)
    with torch.no_grad():
        for enc, labels in batches(load([ARGS.val]), False):
            pred = head(student(**enc, output_hidden_states=True).hidden_states[-1]).argmax(-1)
            m = labels >= 0
            for y, h in zip(labels[m].tolist(), pred[m].tolist()):
                confusion[y, h] += 1
    for c, name in enumerate(["none", "comma", "break", "question"]):
        tp = confusion[c, c].item()
        print(f"{name:9s} precision {tp / max(1, confusion[:, c].sum().item()):.3f} "
              f"recall {tp / max(1, confusion[c].sum().item()):.3f}")
os.makedirs(ARGS.out, exist_ok=True)
student.save_pretrained(ARGS.out)
tok.save_pretrained(ARGS.out)
save_file({"punctuation_classifier.weight": head.weight.detach().cpu().contiguous(),
           "punctuation_classifier.bias": head.bias.detach().cpu().contiguous()}, os.path.join(ARGS.out, "head.safetensors"))
print("saved", ARGS.out)
