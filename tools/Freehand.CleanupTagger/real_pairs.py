"""Punctuation examples from real speech: the pipeline's joined transcript, labeled with the reference mark after
each word it shares with the reference.

usage: real_pairs.py PIECES.jsonl MANIFEST.json OUT.jsonl

PIECES.jsonl is a piece cache from `benchmark --include-text`; its Raw field is the text cleanup would see. Words
that don't match a reference word, and the last word, are unscored (-100).
"""
import argparse, json, sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Freehand.Evaluation"))
import score_punctuation as sp  # noqa: E402

ap = argparse.ArgumentParser()
ap.add_argument("pieces")
ap.add_argument("manifest")
ap.add_argument("out")
ARGS = ap.parse_args()

CLASS = {sp.NONE: 0, sp.COMMA: 1, sp.BREAK: 2, sp.QUESTION: 3}
references = {c["id"]: c["reference"] for c in json.load(open(ARGS.manifest, encoding="utf-8"))["clips"]}
written = scored = 0
with open(ARGS.out, "w", encoding="utf-8") as out:
    for line in open(ARGS.pieces, encoding="utf-8"):
        row = json.loads(line)
        words = row["Raw"].split()
        if row["Id"] not in references or len(words) < 3:
            continue
        reference = sp.tokens(references[row["Id"]])
        # Keyed output words, with their index among the whitespace words.
        keyed = [(i, t) for i, w in enumerate(words) for t in sp.tokens(w)[:1]]
        labels = [-100] * len(words)
        for r, k in sp.matches([t[0] for t in reference], [t[0] for _, t in keyed]):
            labels[keyed[k][0]] = CLASS[reference[r][1]]
        labels[-1] = -100
        out.write(json.dumps({"tokens": words, "punct": labels}, ensure_ascii=False) + "\n")
        written += 1
        scored += sum(label >= 0 for label in labels)
print(f"examples {written}, scored words {scored}", file=sys.stderr)
