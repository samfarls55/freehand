"""Write the tagger as one little-endian binary for the C# runtime, plus parity vectors.

Format: magic "FHTG", int32 version=1, int32 tensor count, then per tensor:
int32 name length, UTF-8 name, int32 rank, int32 dims..., float16 data (row-major, PyTorch layout).
The vocab follows as int32 byte length + UTF-8 text (one token per line).

usage: export_weights.py MODEL_DIR OUT.bin VECTORS.json --texts dictation-fluent.jsonl
"""
import argparse, json, struct
from pathlib import Path
import numpy as np, torch
from transformers import AutoModelForTokenClassification, AutoTokenizer

ap = argparse.ArgumentParser()
ap.add_argument("model_dir")
ap.add_argument("out")
ap.add_argument("vectors_out")
ap.add_argument("--texts", required=True, help="JSONL with a text field; its first 20 rows become parity vectors")
ARGS = ap.parse_args()
model_dir, out, vectors_out = ARGS.model_dir, ARGS.out, ARGS.vectors_out
tok = AutoTokenizer.from_pretrained(model_dir)
model = AutoModelForTokenClassification.from_pretrained(model_dir).eval()
state = model.state_dict()
names = [n for n in state if not n.endswith("position_ids") and not n.endswith("token_type_ids")]
with open(out, "wb") as f:
    f.write(b"FHTG"); f.write(struct.pack("<ii", 1, len(names)))
    for n in names:
        t = state[n].float().numpy().astype("<f2")
        b = n.encode(); f.write(struct.pack("<i", len(b))); f.write(b)
        f.write(struct.pack("<i", t.ndim)); f.write(struct.pack(f"<{t.ndim}i", *t.shape)); f.write(t.tobytes())
    ordered = sorted(tok.get_vocab().items(), key=lambda kv: kv[1])
    assert [i for _, i in ordered] == list(range(len(ordered)))
    vocab = "\n".join(t for t, _ in ordered).encode()
    f.write(struct.pack("<i", len(vocab))); f.write(vocab)
print("tensors", len(names), "MB", Path(out).stat().st_size / 1e6)

# Parity vectors: per-word delete probability from the fp16-rounded weights the runtime will use.
with torch.no_grad():
    for n, p in model.named_parameters():
        p.copy_(p.half().float())
texts = [json.loads(l)["text"] for l in open(ARGS.texts, encoding="utf-8")][:20]
texts += ["Um, so I think we, I think that we need to, uh, ship it Friday, no wait, Monday.",
          "Testing, testing. The the report is due, like, tomorrow.",
          "Café naïve résumé — it’s “quoted” text with émojis 🙂 and CamelCaseIdentifiers_v2.3 at https://example.com/a?b=c.",
          "FREEHANDLITERAL0Q is protected, um, FREEHANDLITERAL1Q too."]
vectors = []
for t in texts:
    words = t.split()
    enc = tok(words, is_split_into_words=True, truncation=True, max_length=512, return_tensors="pt")
    with torch.no_grad():
        p = model(**enc).logits.softmax(-1)[0, :, 1]
    probs, prev = [0.0] * len(words), None
    for i, w in enumerate(enc.word_ids()):
        if w is not None and w != prev:
            probs[w] = round(float(p[i]), 5)
        prev = w
    vectors.append({"text": t, "ids": enc["input_ids"][0].tolist(), "probs": probs})
json.dump(vectors, open(vectors_out, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
print("vectors", len(vectors))
