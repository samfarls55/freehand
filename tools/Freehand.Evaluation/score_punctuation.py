"""Score sentence breaks, commas and capitals in dictation output against a punctuated reference.

Input: a JSON file with a Trials array of {Id, Reference, Text, Seconds}. Output: per-trial counts and totals.
Only the gap after each pair of matched words is scored, and the last word of the clip is skipped, so word
errors don't count twice. False breaks weigh double in the punctuation error score (PES): they are the
complaint this metric exists for. Comma style varies by transcriber, so commas weigh half.
"""
import argparse
import hashlib
import json
from pathlib import Path
import sys
import unicodedata


METRIC = "freehand-punctuation-en-v1"
CLOSERS = "\"'”’»)]}"
MARKS = ".,?!;:"
NONE, COMMA, BREAK, QUESTION = "none", "comma", "break", "question"
COUNTS = ("falseBreaks", "missedBreaks", "questionErrors", "commaErrors", "capitalErrors")
LONG_CLIP_SECONDS = 10


def tokens(text):
    """(key, mark class, first character) per word. A token with no letters or digits gives its mark to the word before."""
    out = []
    for raw in text.split():
        token = raw.rstrip(CLOSERS)
        bare = token.rstrip(MARKS)
        run = token[len(bare):]
        mark = QUESTION if "?" in run else BREAK if ("." in run or "!" in run) else COMMA if run else NONE
        key = "".join(c for c in unicodedata.normalize("NFC", bare).lower() if unicodedata.category(c)[0] in "LN")
        if not key:
            if out and out[-1][1] == NONE and mark != NONE:
                out[-1] = (out[-1][0], mark, out[-1][2])
            continue
        first = next(c for c in bare if unicodedata.category(c)[0] in "LN")
        out.append((key, mark, first))
    return out


def matches(reference, actual):
    """Index pairs of matched words, from the word scorer's edit distance and its replacement, deletion, insertion tie order."""
    n, m = len(reference), len(actual)
    cost = [[0] * (m + 1) for _ in range(n + 1)]
    move = [[None] * (m + 1) for _ in range(n + 1)]
    for j in range(1, m + 1):
        cost[0][j], move[0][j] = j, "ins"
    for i in range(1, n + 1):
        cost[i][0], move[i][0] = i, "del"
        for j in range(1, m + 1):
            same = reference[i - 1] == actual[j - 1]
            options = [(cost[i - 1][j - 1] + (0 if same else 1), "match" if same else "sub"),
                       (cost[i - 1][j] + 1, "del"), (cost[i][j - 1] + 1, "ins")]
            cost[i][j], move[i][j] = min(options, key=lambda option: option[0])
    pairs, i, j = [], n, m
    while i > 0 or j > 0:
        step = move[i][j]
        if step in ("match", "sub"):
            if step == "match":
                pairs.append((i - 1, j - 1))
            i, j = i - 1, j - 1
        elif step == "del":
            i -= 1
        else:
            j -= 1
    return pairs[::-1]


def score(reference_text, actual_text):
    reference, actual = tokens(reference_text), tokens(actual_text)
    counts = dict.fromkeys(COUNTS, 0)
    gaps = {"breakTp": 0, "breakFp": 0, "breakFn": 0, "commaTp": 0, "commaFp": 0, "commaFn": 0}
    for i, j in matches([t[0] for t in reference], [t[0] for t in actual]):
        a, b = reference[i][2], actual[j][2]
        if a.isalpha() and b.isalpha() and a.isupper() != b.isupper():
            counts["capitalErrors"] += 1
        if i == len(reference) - 1 or j == len(actual) - 1:
            continue
        want, got = reference[i][1], actual[j][1]
        want_break, got_break = want in (BREAK, QUESTION), got in (BREAK, QUESTION)
        if got_break and not want_break:
            counts["falseBreaks"] += 1
        elif want_break and not got_break:
            counts["missedBreaks"] += 1
        elif want_break and got_break and (want == QUESTION) != (got == QUESTION):
            counts["questionErrors"] += 1
        elif {want, got} == {COMMA, NONE}:
            counts["commaErrors"] += 1
        gaps["breakTp"] += want_break and got_break
        gaps["breakFp"] += got_break and not want_break
        gaps["breakFn"] += want_break and not got_break
        gaps["commaTp"] += want == COMMA and got == COMMA
        gaps["commaFp"] += got == COMMA and want != COMMA
        gaps["commaFn"] += want == COMMA and got != COMMA
    return {"referenceWords": len(reference), **counts, **gaps}


def numerator(counts):
    return (2 * counts["falseBreaks"] + counts["missedBreaks"] + counts["questionErrors"]
            + 0.5 * counts["commaErrors"] + counts["capitalErrors"])


def f1(tp, fp, fn):
    precision = tp / (tp + fp) if tp + fp else None
    recall = tp / (tp + fn) if tp + fn else None
    f = 2 * precision * recall / (precision + recall) if precision and recall else (0.0 if precision is not None and recall is not None else None)
    return precision, recall, f


def summarize(trials):
    keys = ("referenceWords",) + COUNTS + ("breakTp", "breakFp", "breakFn", "commaTp", "commaFp", "commaFn")
    total = {key: sum(t[key] for t in trials) for key in keys}
    words = total["referenceWords"]
    per100 = lambda value: 100 * value / words if words else None
    precision, recall, f = f1(total["breakTp"], total["breakFp"], total["breakFn"])
    long_clips = [t for t in trials if t.get("seconds") is not None and t["seconds"] >= LONG_CLIP_SECONDS]
    total.update(
        clips=len(trials), PES=per100(numerator(total)),
        falseBreaksPer100=per100(total["falseBreaks"]), missedBreaksPer100=per100(total["missedBreaks"]),
        breakPrecision=precision, breakRecall=recall, breakF1=f,
        commaF1=f1(total["commaTp"], total["commaFp"], total["commaFn"])[2],
        longClips=len(long_clips),
        clipsWithFalseBreak=(sum(t["falseBreaks"] > 0 for t in long_clips) / len(long_clips)) if long_clips else None)
    return total


def evaluate(path):
    report = json.loads(path.read_bytes().decode("utf-8-sig"))
    trials = []
    for index, trial in enumerate(report["Trials"]):
        result = score(trial["Reference"], trial["Text"])
        result["id"] = trial.get("Id", index)
        result["seconds"] = trial.get("Seconds")
        result["numerator"] = numerator(result)
        result["PES"] = 100 * result["numerator"] / result["referenceWords"] if result["referenceWords"] else None
        trials.append(result)
    return trials


def provenance():
    return {"metric": METRIC, "scorerSha256": hashlib.sha256(Path(__file__).read_bytes()).hexdigest()}


def selftest():
    cases = [
        ("Look at the top card and it should open.", "Look at the top card. And it should open.", {"falseBreaks": 1, "capitalErrors": 1}),
        ("Can you look through what we could fix?", "Can you look through? What we could fix?", {"falseBreaks": 1, "capitalErrors": 1}),
        ("It works. Ship it.", "It works, ship it.", {"missedBreaks": 1, "capitalErrors": 1}),
        ("It works. Ship it.", "It works. Ship it.", {}),
        ("Is it done? Yes.", "Is it done. Yes.", {"questionErrors": 1}),
        ("We tried, and it worked.", "We tried and it worked.", {"commaErrors": 1}),
        # A comma where the reference has a break is a missed break, not a comma error.
        ("I left. Then it rained.", "I left, then it rained.", {"missedBreaks": 1, "capitalErrors": 1}),
        # Closing quotes and brackets don't hide a mark; a lone dash gives nothing.
        ('He said "go." Then he left.', 'He said "go". Then he left.', {}),
        ("It works — ship it.", "It works ship it.", {}),
        # Only matched words are scored: a dropped word takes its gap with it.
        ("We shipped the thing today, then rested.", "We shipped thing today, then rested.", {}),
        ("We shipped it, today. Then rested.", "We shipped it. Then rested.", {"falseBreaks": 1}),
        # The last word of the clip is never scored for its mark.
        ("We are done", "We are done.", {}),
        # The first word's capital is scored.
        ("Okay then.", "okay then.", {"capitalErrors": 1}),
        # Unicode keys are NFC-normalized and lowercased.
        ("Café is open. Come in.", "Café is open, come in.", {"missedBreaks": 1, "capitalErrors": 1}),
    ]
    for reference, actual, expected in cases:
        result = score(reference, actual)
        got = {key: result[key] for key in COUNTS if result[key]}
        assert got == expected, (reference, actual, got, expected)
    trials = [dict(score(r, a), seconds=s) for (r, a, _), s in zip(cases[:4], (12, 3, 10, 20))]
    total = summarize(trials)
    words = sum(len(r.split()) for r, _, _ in cases[:4])
    assert total["referenceWords"] == words
    assert abs(total["PES"] - 100 * (2 * 2 + 1 + 3) / words) < 1e-9, total["PES"]
    assert total["longClips"] == 3 and abs(total["clipsWithFalseBreak"] - 1 / 3) < 1e-9
    assert total["breakFp"] == 2 and total["breakFn"] == 1
    print(json.dumps({"selftest": "passed", "checks": len(cases) + 5, "metric": METRIC}))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("input", nargs="?", type=Path)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--selftest", action="store_true")
    args = parser.parse_args()
    if args.selftest:
        selftest()
        return 0
    if not args.input:
        parser.error("supply an input file or --selftest")
    trials = evaluate(args.input)
    result = {"provenance": provenance(), "total": summarize(trials), "trials": trials}
    output = json.dumps(result, indent=1, allow_nan=False) + "\n"
    if args.output:
        args.output.write_text(output, encoding="utf-8")
    else:
        sys.stdout.write(output)
    return 0


if __name__ == "__main__":
    sys.exit(main())
