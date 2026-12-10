"""Train the keep/delete cleanup tagger. usage: train_tagger.py TRAIN.jsonl VAL.jsonl OUT_DIR [--base B] [--epochs E]"""
import argparse, json
import numpy as np, torch
from transformers import (AutoModelForTokenClassification, AutoTokenizer, DataCollatorForTokenClassification,
                          Trainer, TrainingArguments)

ap = argparse.ArgumentParser()
ap.add_argument("train_path")
ap.add_argument("val_path")
ap.add_argument("out")
ap.add_argument("--base", default="google/electra-small-discriminator")
ap.add_argument("--epochs", type=float, default=2)
ap.add_argument("--lr", type=float, default=1e-4)
ARGS = ap.parse_args()
train_path, val_path, out, base, epochs = ARGS.train_path, ARGS.val_path, ARGS.out, ARGS.base, ARGS.epochs
tok = AutoTokenizer.from_pretrained(base)


def load(path):
    rows = [json.loads(l) for l in open(path, encoding="utf-8")]
    enc = tok([r["tokens"] for r in rows], is_split_into_words=True, truncation=True, max_length=256)
    items = []
    for i, r in enumerate(rows):
        ids = enc.word_ids(i)
        labels, prev = [], None
        for w in ids:
            labels.append(-100 if w is None or w == prev else r["labels"][w])
            prev = w
        items.append({"input_ids": enc["input_ids"][i], "attention_mask": enc["attention_mask"][i], "labels": labels})
    return items


train, val = load(train_path), load(val_path)
model = AutoModelForTokenClassification.from_pretrained(base, num_labels=2)


def metrics(p):
    pred = p.predictions.argmax(-1)
    m = p.label_ids != -100
    y, h = p.label_ids[m], pred[m]
    tp = ((h == 1) & (y == 1)).sum()
    return {"acc": float((h == y).mean()), "precision": float(tp / max(1, (h == 1).sum())),
            "recall": float(tp / max(1, (y == 1).sum()))}


args = TrainingArguments(out, per_device_train_batch_size=32, per_device_eval_batch_size=64, learning_rate=ARGS.lr,
                         num_train_epochs=epochs, warmup_steps=400, weight_decay=0.01, eval_strategy="epoch",
                         save_strategy="no", logging_steps=200, bf16=torch.cuda.is_available(), report_to=[],
                         dataloader_num_workers=2)
Trainer(model=model, args=args, train_dataset=train, eval_dataset=val, compute_metrics=metrics,
        data_collator=DataCollatorForTokenClassification(tok)).train()
model.save_pretrained(out); tok.save_pretrained(out)
print("saved", out)
