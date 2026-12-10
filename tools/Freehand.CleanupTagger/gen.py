"""Make keep/delete training examples for the cleanup tagger from public fluent text.

Each example is a list of whitespace tokens (punctuation attached, as speech output arrives) and a 0/1
label per token: 1 means cleanup deletes it. Disfluencies are injected so the fluent text is always the
kept tokens. Sources: Taskmaster-2 user turns (CC BY 4.0), Disfl-QA (CC BY 4.0) and local docs prose.

usage: gen.py OUT.jsonl N --data DIR [--seed 5] [--docs GLOB ...]
       gen.py OUT.jsonl N --data DIR --punct STATS.json [--untouched 0.4] [--extra-text TEXT.jsonl ...]

With --punct it writes punctuation examples instead: {"tokens", "punct"}, where punct is the mark that should follow
each word (0 none, 1 comma, 2 break, 3 question, -100 unscored). Errors are injected into correctly punctuated text:
false breaks (a period or question mark, next word capitalized) placed where STATS.json says the speech pipeline
puts them, commas at pauses, and comma splices.
"""
import argparse, glob, json, random, re, sys
from pathlib import Path

ap = argparse.ArgumentParser()
ap.add_argument("out")
ap.add_argument("count", type=int)
ap.add_argument("--data", required=True, type=Path, help="folder with tm2-*.json, disflqa-*.json, dictation-fluent.jsonl")
ap.add_argument("--seed", type=int, default=5)
ap.add_argument("--docs", nargs="*", default=["C:/dev/*/docs/**/*.md", "C:/dev/*/README.md"],
                help="globs of Markdown prose to use as clean text")
ap.add_argument("--punct", type=Path, help="false-break statistics (previous and next word counts); selects punctuation mode")
ap.add_argument("--untouched", type=float, default=0.4, help="share of punctuation examples left without injected errors")
ap.add_argument("--mix", default="60,25,15", help="weights of false breaks, pause commas and comma splices")
ap.add_argument("--extra-text", nargs="*", default=[], help="JSONL files with a text field of punctuated prose")
ARGS = ap.parse_args() if __name__ == "__main__" else None
DATA = ARGS.data if ARGS else Path(".")
rng = random.Random(ARGS.seed if ARGS else 5)

FILLERS = ["um", "uh", "um", "uh", "uhm", "er", "hmm", "like", "like", "like", "you know"]
CUES = ["no", "no wait", "wait", "sorry", "I mean", "actually", "or rather", "no sorry", "sorry, I mean",
        "wait, no", "no, actually", "oops", "or actually", "well, actually"]
SENTENCE_CUES = ["Scratch that.", "Scratch that,", "Actually, no.", "No, wait.", "Wait, no.", "Never mind that.",
                 "Sorry, let me start over.", "Let me rephrase."]
# Abandoned openers end mid-thought, so they never read as a finished start.
STARTS = ["So we", "I was going to", "When the", "It's not", "There's a", "Can you", "I think we", "What if the",
          "If we", "The thing is", "I want to", "We should", "Do you", "It was", "Maybe we", "I'm going to",
          "So the", "And then the", "We need to", "Could you", "Is there", "I would", "They", "Why does the",
          "So if", "But the", "I don't", "We could", "Should I", "That's not", "For the", "How do"]
SUBJECTS = {"i", "we", "he", "she", "they", "it", "it's", "i'm", "we're", "they're", "there's", "that's", "there",
            "i'll", "we'll", "i've", "we've", "i'd", "you"}
FUNCTION_START = {"i", "the", "a", "an", "we", "to", "it", "that", "and", "so", "is", "you", "in", "of", "for",
                  "my", "this", "be", "can", "it's", "i'm", "we're", "if", "but", "on", "at", "they", "he", "she",
                  "there", "there's", "what", "with", "do", "was", "will", "just", "are", "have", "our"}
DELIBERATE = ["Testing, testing.", "Testing, testing, testing.", "Blah, blah, blah.", "No, no, no.", "Bye bye.",
              "Very, very good.", "Thank you, thank you.", "Okay, okay.", "Yeah, yeah.", "Hey, hey.",
              "It's really, really slow.", "Ha ha.", "Knock knock.", "Sorry, sorry.", "Wait, wait, wait.",
              "Go, go, go.", "More and more.", "Over and over.", "I know, I know.", "Again and again."]
SWAP_POOL = []


def taskmaster():
    out = []
    for f in sorted(glob.glob(str(DATA / "tm2-*.json"))):
        for convo in json.load(open(f, encoding="utf-8")):
            turns = [u["text"].strip() for u in convo["utterances"] if u["speaker"] == "USER"]
            turns = [t for t in turns if len(t.split()) >= 3]
            i = 0
            while i < len(turns):
                k = rng.choice([1, 1, 2, 2, 3, 4])
                out.append(" ".join(turns[i:i + k])); i += k
    return out


def docs():
    """Instruction-style prose from local Markdown docs: technical words that cleanup must keep."""
    out = []
    for f in [f for g in ARGS.docs for f in glob.glob(g, recursive=True)]:
        for para in Path(f).read_text(encoding="utf-8", errors="ignore").split("\n\n"):
            para = " ".join(para.split())
            if para[:1].isalpha() and 5 <= len(para.split()) <= 70 and "|" not in para and "`" not in para \
                    and "](" not in para:
                out.append(para)
    return out


def disflqa():
    pairs = []
    for s in ("train", "dev"):
        for v in json.load(open(DATA / f"disflqa-{s}.json", encoding="utf-8")).values():
            pairs.append((v["disfluent"], v["original"]))
    return pairs


def norm(w):
    return re.sub(r"[^\w']", "", w.lower())


def align(disfluent, fluent):
    """Labels for a natural pair when the fluent words are a subsequence ending the same way."""
    d, f = disfluent.split(), fluent.split()
    labels, j = [], 0
    # Greedy from the right keeps the repair (which comes last) instead of the reparandum.
    labels = [1] * len(d)
    j = len(f) - 1
    for i in range(len(d) - 1, -1, -1):
        if j >= 0 and norm(d[i]) == norm(f[j]):
            labels[i] = 0; j -= 1
    return labels if j < 0 else None


def inject(text):
    toks, labs = text.split(), [0] * len(text.split())
    if not toks:
        return toks, labs
    kinds = rng.choices(["none", "filler", "repeat", "false_start", "correction", "sentence", "multi"],
                        [30, 22, 10, 12, 13, 4, 9])[0]
    ops = {"none": 0, "multi": rng.randint(2, 4)}.get(kinds, 1)
    pool = ["filler", "repeat", "false_start", "correction", "sentence"] if kinds == "multi" else [kinds]
    for _ in range(ops):
        kind = rng.choice(pool)
        n = len(toks)
        if kind == "filler":
            at = rng.randint(0, n - 1)
            f = rng.choice(FILLERS)
            if rng.random() < 0.35:
                f = f + ","
                if at > 0 and not toks[at - 1].endswith((",", ".", "?", "!")) and rng.random() < 0.6:
                    toks[at - 1] += ","  # ", um," fenced filler: the comma before stays, like speech output
            if at == 0 or toks[at - 1].endswith((".", "?", "!")):
                f = f[0].upper() + f[1:]
            new = f.split()
            toks[at:at] = new; labs[at:at] = [1] * len(new)
        elif kind == "repeat":
            at = rng.randint(0, n - 1)
            if rng.random() < 0.2 and 0 < at < n - 1 and not toks[at].endswith((",", ".", "?", "!")):
                # A stuttered content word mid sentence: "into multiple multiple pages".
                toks.insert(at, toks[at]); labs.insert(at, 1)
                continue
            span = rng.choice([1, 1, 1, 2, 2, 3])
            seg = [t.rstrip(".,?!") for t in toks[at:at + span]]
            if not seg or labs[at] or any(not s for s in seg) or seg[0].lower() not in FUNCTION_START:
                continue
            if rng.random() < 0.3:
                seg[-1] += ","
            toks[at:at] = seg; labs[at:at] = [1] * len(seg)
        elif kind == "false_start":
            # An abandoned start before a clause: a cut-off copy of it or an unrelated opener.
            heads = [i for i in range(n) if (i == 0 or toks[i - 1].endswith((".", "?", "!", ",")))
                     and toks[i].strip(".,?!").lower() in SUBJECTS]
            if rng.random() < 0.45:
                # A restart inside a sentence: "so that you have or so that we can", "a work new worktrees".
                at = rng.randint(0, n - 2)
                k = rng.randint(1, min(3, n - at - 1))
                seg = [t.rstrip(".,?!") for t in toks[at:at + k]]
                if any(labs[at:at + k]) or not seg:
                    continue
                if rng.random() < 0.6:
                    seg = seg + [rng.choice(SWAP_POOL + ["it", "we", "you", "the", "a", "not", "is", "have", "do"])]
                else:
                    seg[-1] = rng.choice(SWAP_POOL)
                if rng.random() < 0.25:
                    seg.append(rng.choice(["or", "and", "I mean"]))
                seg = " ".join(seg).split()
                toks[at:at] = seg; labs[at:at] = [1] * len(seg)
                continue
            if not heads:
                continue
            at = rng.choice(heads)
            if rng.random() < 0.4:
                # A cut-off copy whose last word changed: "I think we, I think that we need".
                k = rng.randint(2, max(2, min(4, n - at - 1)))
                seg = [t.rstrip(".,?!") for t in toks[at:at + k]]
                if len(seg) < 2 or k >= n - at:
                    continue
                seg[-1] = rng.choice(["the", "a", "to", "we", "it", "I", "is", "was", "that"])
            else:
                seg = rng.choice(STARTS).split() + ([rng.choice(["the", "a", "we", "it", "to"])] if rng.random() < .4 else [])
            if at > 0 and seg:
                seg[0] = seg[0] if seg[0] == "I" else seg[0][0].lower() + seg[0][1:] if not toks[at - 1].endswith((".", "?", "!")) else seg[0]
            if rng.random() < 0.25:
                seg[-1] += ","
            toks[at:at] = seg; labs[at:at] = [1] * len(seg)
        elif kind == "correction":
            # "at Jen's place, no wait, at Tony's": a changed copy of a span, a cue, then the span.
            at = rng.randint(0, n - 1)
            k = rng.choice([1, 2, 2, 3, 3, 4])
            seg = toks[at:at + k]
            if len(seg) < k or any(labs[at:at + k]) or not seg:
                continue
            seg = [t.rstrip(".,?!") for t in seg]
            content = [i for i, t in enumerate(seg) if len(t) > 3 or t.isdigit()]
            if not content or not SWAP_POOL:
                continue
            i = rng.choice(content)
            if seg[i].isdigit():
                seg[i] = str(max(0, int(seg[i]) + rng.choice([-2, -1, 1, 2, 5])))
            else:
                seg[i] = rng.choice(SWAP_POOL)
            cue = rng.choice(CUES)
            sep = rng.choice([", ", ", ", " ", "... "])
            new = (" ".join(seg) + sep + cue + rng.choice([", ", ", ", " "])).split()
            toks[at:at] = new; labs[at:at] = [1] * len(new)
        elif kind == "sentence":
            # A whole sentence said, then withdrawn: "Ship it Friday. Scratch that, ship it Monday."
            sents = [i for i in range(n) if i == 0 or toks[i - 1].endswith((".", "?", "!"))]
            at = rng.choice(sents)
            end = next((j for j in range(at, n) if toks[j].endswith((".", "?", "!"))), n - 1)
            seg = [t for t in toks[at:end + 1]]
            if any(labs[at:end + 1]) or len(seg) < 3:
                continue
            content = [i for i, t in enumerate(seg) if len(t.strip(".,?!")) > 3]
            if content and SWAP_POOL:
                i = rng.choice(content)
                tail = seg[i][len(seg[i].rstrip(".,?!")):]
                seg[i] = rng.choice(SWAP_POOL) + tail
            if not seg[-1].endswith((".", "?", "!")):
                seg[-1] += "."
            cue = rng.choice(SENTENCE_CUES).split()
            new = seg + cue
            toks[at:at] = new; labs[at:at] = [1] * len(new)
    return toks, labs


CLOSERS = "\"'”’»)]}"
MARK_OF = {0: "", 1: ",", 2: ".", 3: "?"}


def mark_class(token):
    bare = token.rstrip(CLOSERS)
    run = bare[len(bare.rstrip(".,?!;:")):]
    return 3 if "?" in run else 2 if ("." in run or "!" in run) else 1 if run else 0


def set_mark(token, cls):
    """Replaces a token's trailing mark, keeping closing quotes after it."""
    stripped = token.rstrip(CLOSERS)
    closers = token[len(stripped):]
    return stripped.rstrip(".,?!;:") + MARK_OF[cls] + closers


def key(token):
    return re.sub(r"[^\w]", "", token.lower())


def cap(token, upper):
    if not token[:1].isalpha():
        return token
    if not upper and (token == "I" or token.startswith("I'") or any(c.isupper() for c in token[1:])):
        return token
    return (token[0].upper() if upper else token[0].lower()) + token[1:]


def punctuated(text):
    """Prose whose sentences end in punctuation, so every gap's label is known."""
    text = " ".join(text.split())
    return len(text.split()) >= 4 and text[:1].isupper() and text.rstrip(CLOSERS)[-1:] in ".?!"


def punct_example(text, stats, untouched, mix):
    toks = text.split()
    labels = [mark_class(t) for t in toks]
    labels[-1] = -100  # the clip's last mark is never repaired
    if rng.random() < untouched:
        return toks, labels
    prev, nxt = stats["previous"], stats["next"]
    for _ in range(rng.choice([1, 1, 2, 2, 3])):
        kind = rng.choices(["false_break", "comma", "splice"], mix)[0]
        gaps = range(len(toks) - 1)
        if kind == "false_break":
            options = [i for i in gaps if mark_class(toks[i]) in (0, 1)]
            weights = [(nxt.get(key(toks[i + 1]), 0) + 1) * (prev.get(key(toks[i]), 0) + 1) ** 0.5 for i in options]
            if not options:
                continue
            i = rng.choices(options, weights)[0]
            toks[i] = set_mark(toks[i], 3 if rng.random() < 0.1 else 2)
            toks[i + 1] = cap(toks[i + 1], True)
        elif kind == "comma":
            options = [i for i in gaps if mark_class(toks[i]) == 0]
            if options:
                i = rng.choice(options)
                toks[i] = set_mark(toks[i], 1)
        else:
            options = [i for i in gaps if mark_class(toks[i]) == 2]
            if options:
                i = rng.choice(options)
                toks[i] = set_mark(toks[i], 1)
                toks[i + 1] = cap(toks[i + 1], False)
    return toks, labels


def punct_main():
    stats = json.load(open(ARGS.punct, encoding="utf-8"))
    mix = [float(x) for x in ARGS.mix.split(",")]
    dict_text = [json.loads(l)["text"] for l in open(DATA / "dictation-fluent.jsonl", encoding="utf-8")]
    turns = []
    for f in sorted(glob.glob(str(DATA / "tm2-*.json"))):
        for convo in json.load(open(f, encoding="utf-8")):
            user = [u["text"].strip() for u in convo["utterances"] if u["speaker"] == "USER" and punctuated(u["text"])]
            for i in range(0, len(user), 3):
                turns.append(" ".join(user[i:i + rng.choice([1, 2, 3])]))
    extra = [json.loads(l)["text"] for path in ARGS.extra_text for l in open(path, encoding="utf-8")]
    pools = [[t for t in pool if punctuated(t)] for pool in (dict_text, turns, docs(), extra)]
    print("punct pools", [len(p) for p in pools], file=sys.stderr)
    weights = [0.35, 0.25, 0.1, 0.3] if pools[3] else [0.5, 0.35, 0.15, 0]
    with open(ARGS.out, "w", encoding="utf-8") as f:
        for _ in range(ARGS.count):
            pool = rng.choices(pools, weights)[0]
            text = " ".join(rng.choice(pool) for _ in range(rng.choice([1, 1, 2, 3])))
            toks, labels = punct_example(text, stats, ARGS.untouched, mix)
            f.write(json.dumps({"tokens": toks, "punct": labels}, ensure_ascii=False) + "\n")


if __name__ == "__main__" and ARGS.punct:
    punct_main()
elif __name__ == "__main__":
    out_path, count = ARGS.out, ARGS.count
    tm, dq, dc = taskmaster(), disflqa(), docs()
    dict_text = [json.loads(l)["text"] for l in open(DATA / "dictation-fluent.jsonl", encoding="utf-8")]
    # Dictation runs on: join a few items so long inputs are common.
    dictation = [" ".join(rng.sample(dict_text, rng.choice([1, 1, 2, 3]))) for _ in range(5000)]
    SWAP_POOL.extend({w.strip(".,?!") for t in tm[:20000] + dc for w in t.split() if len(w.strip(".,?!")) > 3
                      and w.strip(".,?!").isalpha()})
    print(f"taskmaster {len(tm)} docs {len(dc)} disflqa {len(dq)} swap words {len(SWAP_POOL)}", file=sys.stderr)
    natural = [(d.split(), lab) for d, f in dq if (lab := align(d, f))]
    print(f"disflqa aligned {len(natural)}", file=sys.stderr)
    with open(out_path, "w", encoding="utf-8") as f:
        for i in range(count):
            r = rng.random()
            if r < 0.12 and natural:
                toks, labs = rng.choice(natural)
            else:
                base = rng.choice(dictation) if r < 0.45 else rng.choice(dc) if r < 0.57 else rng.choice(tm)
                if rng.random() < 0.04:
                    base = rng.choice(DELIBERATE) + " " + base if rng.random() < 0.5 else base + " " + rng.choice(DELIBERATE)
                toks, labs = inject(base)
            if toks:
                f.write(json.dumps({"tokens": toks, "labels": labs}, ensure_ascii=False) + "\n")
