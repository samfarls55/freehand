"""Run tagger + rules over cleanup case sets and write outputs for score_cleanup.py.

usage: tag_eval.py MODEL_DIR THRESHOLD CASES.json:OUT.json ...
"""
import argparse, json
import torch
from transformers import AutoModelForTokenClassification, AutoTokenizer

from cleanup_rules import clean

ap = argparse.ArgumentParser()
ap.add_argument("model_dir")
ap.add_argument("threshold", type=float)
ap.add_argument("pairs", nargs="+", metavar="CASES.json:OUT.json")
ap.add_argument("--no-guard", action="store_true", help="skip the guards that veto unsafe deletions")
ARGS = ap.parse_args()
model_dir, threshold = ARGS.model_dir, ARGS.threshold
tok = AutoTokenizer.from_pretrained(model_dir)
model = AutoModelForTokenClassification.from_pretrained(model_dir).eval()
with torch.no_grad():  # score with the fp16 weights the app ships
    for p in model.parameters():
        p.copy_(p.half().float())
END = (".", "?", "!")


def delete_probs(words):
    enc = tok(words, is_split_into_words=True, truncation=True, max_length=512, return_tensors="pt")
    with torch.no_grad():
        p = model(**enc).logits.softmax(-1)[0, :, 1]
    out, prev = [0.0] * len(words), None
    for i, w in enumerate(enc.word_ids()):
        if w is not None and w != prev:
            out[w] = float(p[i])
        prev = w
    return out


FILLER = {"um", "uh", "uhm", "umm", "er", "erm", "ah", "hmm", "mm", "like", "you", "know"}
CUE = {"no", "wait", "sorry", "actually", "i", "mean", "scratch", "that", "or", "rather", "oops", "make", "never",
       "mind", "let", "me", "rephrase", "start", "over", "well"}
FUNC = {"i", "we", "you", "he", "she", "they", "it", "the", "a", "an", "to", "and", "but", "so", "or", "of", "in",
        "on", "for", "with", "at", "is", "was", "are", "be", "that", "this", "it's", "i'm", "there's", "if", "when",
        "what", "can", "could", "would", "should", "will", "do", "did", "have", "has", "had", "my", "our", "your",
        "just", "then", "there", "not", "going", "want", "think", "need", "maybe", "like", "um", "uh"}
GUARD = not ARGS.no_guard
SUBJECT = {"i", "we", "he", "she", "they", "it", "it's", "i'm", "we're", "they're", "there's", "that's", "there",
           "i'll", "we'll", "i've", "we've", "i'd"}
# A dropped opener must stop mid-thought, so what remains was never part of it.
MIDWAY = {"to", "the", "a", "an", "we", "i", "it", "is", "was", "that", "of", "for", "and", "so", "if", "when", "but",
          "my", "our", "this", "there's", "it's", "i'm", "we're", "they", "he", "she", "be", "with", "at", "in", "on"}


BE = {"is", "was", "be", "are", "were", "it's", "that's", "he's", "she's", "being", "been"}
LIKE_VERB = {"don't", "didn't", "doesn't", "would", "i'd", "we'd", "you'd", "they'd", "really", "i", "we", "they"}
WORD_NUMBERS = set("one two three four five six seven eight nine ten eleven twelve fifteen twenty thirty forty fifty "
                   "hundred thousand million half a-few".split())


PRONOUN = {"i", "i've", "i'm", "i'd", "i'll", "we", "you", "he", "she", "they", "it", "we've", "we're", "you're"}
DELIBERATE = {"very", "really", "so", "no", "yes", "yeah", "ha", "hey", "bye", "please", "okay", "ok", "blah", "testing",
              "go", "wait", "sorry", "thank", "knock", "come", "more", "again", "over", "never", "la", "na", "boo"}


def kind(w):
    return ("num" if any(c.isdigit() for c in w) else "word" if w.lower() in PRONOUN
            else "name" if w[:1].isupper() else "word")


STRONG_CUE = {"no", "wait", "sorry", "actually", "oops", "rather"}
DETERMINER = {"a", "an", "the", "her", "his", "my", "your", "our", "their", "this", "that", "its"}


def safe(run, after, clause_start=True):
    """Deleting content needs evidence of a repair: a cue, a restart, or a repeat of what follows."""
    ws = [w.strip(".,?!;:").lower() for w in run]
    if all(w in CUE for w in ws) and not all(w in FILLER for w in ws):
        return False  # a cue with nothing removed before it is speech: "I mean it", "never mind"
    if all(w in FILLER for w in ws):
        # "you know" is a filler only when set off by commas; "You know the place?" is a question.
        return "know" not in ws or run[-1].endswith(",") or run[0].startswith(",")
    nxt = [w.strip(".,?!;:").lower() for w in after[:len(ws) + 3]]
    if ws[-1] in STRONG_CUE or (len(ws) > 1 and " ".join(ws[-2:]) in ("i mean", "scratch that", "or rather", "no wait",
                                                                 "wait no", "never mind", "start over")):
        # The repair must replace every content word the correction removes, or the sentence loses facts.
        removed = [w for w in ws if w not in FUNC and w not in CUE]
        repair = []
        for w in after:
            bare = w.strip(".,?!;:").lower()
            if bare in ("make", "it", "that") and not repair:
                continue
            repair.append(bare)
            if w.endswith((".", "?", "!", ",")):
                break
        supplied = [w for w in repair if w not in FUNC and w not in CUE]
        if not removed:
            return True
        # The repair must start like what it replaces: "at Jen's, no, at Tony's", "Friday, actually Monday".
        first = run[0].strip(".,?!;:")
        lead = next((w.strip(".,?!;:") for w in after if w.strip(".,?!;:").lower() not in ("make", "it", "that")), "")
        if ws[0] == "make" or lead.lower() in PRONOUN:
            return False
        if first.lower() == lead.lower():
            return bool(supplied)  # parallel repair: "in the shared drive, no, in my Dropbox"
        same_start = kind(first) == kind(lead) and first.lower() not in FUNC and lead.lower() not in FUNC
        return len(supplied) >= len(removed) and same_start
    content = [w for w in ws if w not in FUNC]
    if len(ws) == 2 and ws[1] in ("to", "by", "in", "for", "after", "and", "or") and nxt[:1] == ws[:1]:
        return False  # "head to head", "one by one", "back to back"
    if len(ws) == 1 and ws[0] in ("that", "had", "on", "in", "out", "up", "off", "is") and nxt[:1] == ws:
        return False  # can be grammatical: "going on on this", "I know that that works"
    if nxt[:len(ws)] == ws and content:
        # A stutter inside a sentence goes: "into multiple multiple pages". A repeat set off by commas or
        # ending the sentence is said on purpose: "Testing, testing.", "jigga jigga."
        if any(w in DELIBERATE for w in ws) or run[-1].endswith((".", "?", "!")):
            return False
        return len(after) > len(ws) and not after[len(ws) - 1].endswith((".", "?", "!"))
    shared = next((i for i, (a, b) in enumerate(zip(ws, nxt)) if a != b), min(len(ws), len(nxt)))
    if nxt and shared >= 1 and len(ws) - shared <= 1 and len(content) <= 1:
        return True  # restart: "I think we, I think that we"
    if clause_start and not content and len(ws) <= 4 and ws[-1] in MIDWAY and nxt and nxt[0] in SUBJECT:
        return True  # abandoned opener before a new clause: "So we, I want"
    return False


def tag(text):
    words = text.split()
    if not words:
        return text
    probs = delete_probs(words)
    drop = [p >= threshold and "FREEHANDLITERAL" not in w for p, w in zip(probs, words)]
    if GUARD:
        for i, w in enumerate(words):
            if drop[i] and w.strip(".,?!;:").lower() == "like" and w.endswith(","):
                if i and words[i - 1].strip(".,?!;:").lower() in PRONOUN:
                    drop[i] = False  # "If you like, I can"
            elif drop[i] and w.strip(".,?!;:").lower() == "like":
                prev = words[i - 1].strip(".,?!;:").lower() if i else ""
                raw_prev = words[i - 1].strip(".,?!;:") if i else ""
                nxt = words[i + 1].strip(".,?!;:").lower() if i + 1 < len(words) else ""
                # "like 30" means about; "is like a maze" compares; "ADEs like T3 Code" gives examples.
                if (any(c.isdigit() for c in nxt) or nxt in WORD_NUMBERS
                        or (prev in BE and nxt in DETERMINER) or prev in LIKE_VERB
                        or (raw_prev.endswith("s") and prev not in FUNC and len(prev) > 3 and not raw_prev.endswith("'s"))):
                    drop[i] = False
        i = 0
        while i < len(words):
            if drop[i]:
                j = i
                while j < len(words) and drop[j]:
                    j += 1
                start = i == 0 or words[i - 1].endswith((".", "?", "!", ","))
                if not safe(words[i:j], [w for w, d in zip(words[j:], drop[j:]) if not d], start):
                    drop[i:j] = [False] * (j - i)
                i = j
            else:
                i += 1
    probs = [1.0 if d else 0.0 for d in drop]
    kept = []
    for w, p in zip(words, probs):
        if p >= 0.5:
            # A deleted sentence end still ends the sentence before it.
            if w.endswith(END) and kept and not kept[-1].endswith(END + (",",)):
                kept[-1] += w[-1]
            continue
        if kept and kept[-1].endswith(END) and w[:1].islower():
            w = w[0].upper() + w[1:]
        kept.append(w)
    if not kept:
        return text
    kept[0] = kept[0][0].upper() + kept[0][1:] if text[:1].isupper() else kept[0]
    out = " ".join(kept)
    if text.rstrip()[-1:] in END and not out.endswith(END):
        out = out.rstrip(",;:") + text.rstrip()[-1]
    return out


for pair in ARGS.pairs:
    cases_path, out_path = pair.split(":")
    cases = json.load(open(cases_path, encoding="utf-8"))["cases"]
    json.dump({c["id"]: clean(tag(c["input"])) for c in cases}, open(out_path, "w", encoding="utf-8"), indent=1)
    print("wrote", out_path)
