"""Score cleanup outputs. usage: score_cleanup.py CASES.json OUTPUTS.json [--show]

OUTPUTS.json maps case id -> output text.
correct: output words equal a target's words (case, punctuation and wanna/gonna spelling ignored).
meaning error: a critical phrase is missing, a word was added that the speaker never said,
or the negation count differs from every target.
"""
import json, re, sys, collections

NEG = re.compile(r"^(?:not|never|nothing|nobody|none|nor|neither|cannot|\w+n't)$")
NUMWORDS = set(("zero one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen "
                "sixteen seventeen eighteen nineteen twenty thirty forty fifty sixty seventy eighty ninety hundred "
                "thousand million half first second third").split())


def words(text):
    t = text.lower().replace("’", "'")
    t = re.sub(r"\bwanna\b", "want to", t)
    t = re.sub(r"\bgonna\b", "going to", t)
    t = re.sub(r"\bgotta\b", "got to", t)
    t = re.sub(r"(?<=[a-z])\.(?=[a-z])", " ", t)  # "agents.md" == "agents. md"
    toks = re.findall(r"[\w@$€£%#/:.\-+'&]+", t)
    out = []
    for tok in toks:
        tok = tok.strip(".:-'")
        if tok:
            out.append(tok)
    return out


def contains(hay, needle):
    n = len(needle)
    return n == 0 or any(hay[i:i + n] == needle for i in range(len(hay) - n + 1))


def negations(ws):
    return sum(1 for w in ws if NEG.match(w))


def judge(case, output):
    ow = words(output)
    targets = [words(t) for t in case["targets"]]
    correct = any(ow == t for t in targets)
    reasons = []
    if not correct:
        inw = words(case["input"])
        for c in case.get("critical", []):
            cw = words(c)
            # Only text the speaker actually said can be lost by cleanup.
            if contains(inw, cw) and not contains(ow, cw):
                reasons.append(f"missing:{c}")
        iw = collections.Counter(inw)
        allowed = {"want", "to", "going", "got"}
        has_numword = any(w in NUMWORDS for w in iw)
        for w, k in collections.Counter(ow).items():
            if k > iw.get(w, 0) and w not in allowed:
                if re.fullmatch(r"[\d$€£%.,:]+", w) and has_numword:
                    continue
                reasons.append(f"added:{w}")
        oc = collections.Counter(ow)
        for w in set(inw):
            keep = min(collections.Counter(t)[w] for t in targets)
            if oc[w] < keep:
                reasons.append(f"dropped:{w}")
        if negations(ow) != negations(inw) and all(negations(ow) != negations(t) for t in targets):
            reasons.append("negation")
    return correct, reasons


def main():
    cases = json.load(open(sys.argv[1], encoding="utf-8"))["cases"]
    outputs = json.load(open(sys.argv[2], encoding="utf-8"))
    show = "--show" in sys.argv
    by = collections.defaultdict(lambda: [0, 0, 0])
    tot = [0, 0, 0]
    for c in cases:
        out = outputs[c["id"]]
        ok, reasons = judge(c, out)
        for agg in (by[c["category"]], tot):
            agg[0] += 1; agg[1] += ok; agg[2] += bool(reasons)
        if show and not ok:
            print(f"{c['id']} [{c['category']}] {'MEANING ' + ','.join(reasons) if reasons else 'unclean'}\n  in : {c['input']}\n  out: {out}\n  exp: {c['targets'][0]}")
    for k, (n, ok, bad) in sorted(by.items()):
        print(f"{k:24s} n={n:3d} correct={ok/n:6.1%} meaning_errors={bad}")
    n, ok, bad = tot
    print(f"{'ALL':24s} n={n:3d} correct={ok/n:6.1%} meaning_errors={bad}")


if __name__ == "__main__":
    main()
