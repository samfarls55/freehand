"""Deterministic dictation cleanup prototype. Precision first: when unsure, leave text alone.

Only deletions (plus wanna/gonna expansion, comma tidying and sentence capitals) are made, so
cleanup can never add a word the speaker did not say.
"""
import re

FILLER = r"(?:um+|uh+|uhm|erm|er|ah+|hmm+|mm+)"
# Repeats that are usually deliberate or grammatical.
KEEP_REPEAT = {"very", "really", "so", "no", "yes", "yeah", "ha", "hey", "bye", "please", "more", "again",
               "ok", "okay", "now", "go", "wait", "long", "far", "many", "much", "that", "had", "is", "do",
               "knock", "tick", "blah", "la", "na", "bla", "ho", "boo", "chop", "run", "come", "on", "well",
               "too", "big", "little", "hot", "cold", "fast", "slow", "over", "round", "around", "out", "up",
               "down", "never", "ever", "pretty", "super", "way", "bad", "good", "work", "baby", "oh", "thank",
               "hurry", "faster", "louder", "harder", "closer", "higher"}
KEEP_PHRASE = {"thank you", "bye bye", "come on", "hurry up", "go team", "well done", "no way", "oh my"}
CUES = ["scratch that", "no wait", "wait no", "no sorry", "sorry i mean", "no actually", "or actually", "i mean",
        "make that", "or rather", "no", "sorry", "actually", "wait", "rather", "correction", "oops", "my bad"]
DAYS = "monday tuesday wednesday thursday friday saturday sunday today tomorrow tonight yesterday".split()
MONTHS = "january february march april may june july august september october november december".split()
WORD_NUMS = ("zero one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen "
             "sixteen seventeen eighteen nineteen twenty thirty forty fifty sixty seventy eighty ninety hundred "
             "thousand million half quarter").split()
PRONOUNS = {"i", "we", "you", "he", "she", "they", "it"}
# Words after which a comma rarely ends a list item: dropping a filler there drops both commas.
FUNCTION = {"i", "we", "you", "he", "she", "they", "it", "and", "but", "or", "so", "the", "a", "an", "to", "of",
            "was", "is", "are", "were", "be", "been", "there's", "it's", "that's", "i'm", "we're", "you're",
            "they're", "he's", "she's", "if", "then", "because", "that", "this", "my", "your", "our", "their",
            "his", "her", "for", "with", "at", "in", "on", "by", "from", "about", "like", "just", "really",
            "need", "want", "think", "know", "have", "has", "had", "do", "did", "does", "can", "could", "would",
            "should", "will", "might", "maybe", "also", "when", "where", "what", "how", "why", "who"}
# A false start ends on a word that cannot finish a thought.
INCOMPLETE_END = {"to", "should", "would", "could", "can", "will", "was", "were", "is", "are", "am", "have", "has",
                  "had", "did", "do", "does", "going", "gonna", "the", "a", "an", "my", "your", "our", "their",
                  "his", "her", "this", "that", "of", "for", "with", "at", "in", "on", "i", "we", "you", "he", "she",
                  "they", "it", "i'm", "we're", "she's", "he's", "it's", "they're", "you're", "wanted", "want",
                  "think", "need", "and", "but", "so", "if", "when", "might", "must", "shall"}
STOP = FUNCTION | INCOMPLETE_END | {"just", "only", "it", "its", "make", "more", "like", "about", "around"}
AUX_WH = {"did", "do", "does", "can", "could", "would", "will", "is", "are", "was", "were", "have", "has",
          "what", "where", "when", "how", "why", "who", "should", "shall"}
DETERMINERS = {"the", "a", "an", "my", "your", "our", "their", "his", "her", "this", "that", "these", "those"}
NEG = re.compile(r"(?i)^(?:not|no|never|nothing|nobody|none|cannot|\w+n't)$")


def _words(s):
    return [w.strip(".,!?;:").lower() for w in s.split()]


def remove_fillers(text):
    # Sentence-initial "Um," / "Uh" and a sentence-initial "Like," filler.
    text = re.sub(rf"(?i)(^|[.!?]\s+){FILLER}\b[,.]?\s*", r"\1", text)
    text = re.sub(r"(^|[.!?]\s+)Like,\s+", r"\1", text)

    # ", um," and ", you know," mid sentence: drop both commas unless inside a comma list.
    def fenced(m):
        before = source[: m.start()]
        words = before.split()
        prev = words[-1].strip(",").lower() if words else ""
        sentence = re.split(r"[.!?]\s+", before)[-1]
        recent_comma = "," in " ".join(sentence.split()[-5:-1])
        if prev in ("and", "but", "so", "or", "because", "then"):
            return " "
        return " " if prev in FUNCTION and not recent_comma else ", "
    source = text
    soft = rf"(?:{FILLER}|you know|i mean|like|kind of|sort of)"
    text = re.sub(rf"(?i),\s*{soft}(?:\s*,\s*{soft})*\s*,\s*", fenced, text)
    # Filler "like" right after a preposition: "a person on like a white background".
    text = re.sub(r"(?i)(?<!\bkind )(?<!\bsort )\b(for|on|in|with|into|from|at|by|of) like (?=[\w$])", r"\1 ", text)
    # Filler "like" before an article after a verb that does not take a comparison:
    # "it should have like a badge". Before a number it means "about", so it stays.
    text = re.sub(r"(?i)\b(have|has|had|create|make|remove|keep|hold|get|need|add|use|show|build|give me|"
                  r"(?<!\bwant )(?<!\bgoing )(?<!\bneed )(?<!\bhave )(?<!\btry )(?<!\bused )(?<!\bwould )to) like "
                  r"(?=(?:a|an)\b)",
                  r"\1 ", text)
    # Remaining standalone fillers.
    text = re.sub(rf"(?i)\s*,?\s*\b{FILLER}\b\s*,?\s*(?=[.!?]|$)", "", text)
    text = re.sub(rf"(?i)\b{FILLER}\b,?\s*", "", text)
    return text


def remove_repeats(text):
    def word_repl(m):
        w = m.group(1).lower()
        if w in KEEP_REPEAT or w not in FUNCTION | INCOMPLETE_END:
            return m.group(0)  # "sorry, sorry, sorry" is said on purpose; "I, I think" is a stutter
        return m.group(1)
    prev = None
    while prev != text:
        prev = text
        text = re.sub(r"(?i)\b([A-Za-z']+)(?:,?\s+\1\b)+", word_repl, text)

    def phrase_repl(m):
        words = m.group(1).lower().split()
        if m.group(1).lower() in KEEP_PHRASE or "and" in words or "or" in words:
            return m.group(0)  # "laughed and laughed and laughed", "over and over" are said on purpose
        return m.group(2)
    phrase = re.compile(r"(?i)\b((?:[\w']+\s+){1,3}[\w']+),?\s+(\1\b)(?=\s+[\w$])")
    prev = None
    while prev != text:
        prev = text
        text = phrase.sub(phrase_repl, text, count=1)
    return text


def remove_false_starts(text):
    """'Did you, have you heard' -> 'have you heard'. The fragment must be short, start a clause,
    end on a word that cannot finish a thought (or restart a noun), and share a word with what follows."""
    pattern = re.compile(r"(^|[.!?]\s+|,\s+|\b(?:and|but|so)\s+)((?:[\w']+\s+){0,3}[\w']+),\s+((?:[\w']+[\s,]*){1,4})")
    out, pos = [], 0
    for m in pattern.finditer(text):
        if m.start(2) < pos:
            continue
        frag, nxt = _words(m.group(2)), _words(m.group(3))
        frag_start = m.start(2)
        if nxt and nxt[0] in frag[:-1] or (nxt and frag and nxt[0] == frag[-1] and len(frag) > 1):
            k = len(frag) - 1 - frag[::-1].index(nxt[0])
            frag_start += len(" ".join(m.group(2).split()[:k])) + (1 if k else 0)
            frag = frag[k:]
        lost = [w for w in frag if w not in nxt and w not in STOP]
        after_det = any(frag[i - 1] in DETERMINERS and frag[i] not in nxt for i in range(1, len(frag)))
        if len(lost) > 1 or after_det:
            continue
        shared = set(frag) & set(nxt[:4])
        ends_open = frag[-1] in INCOMPLETE_END
        same_opener = frag[0] == nxt[0] or (frag[0] in AUX_WH and len(frag) > 1 and set(frag[1:]) & set(nxt[1:3]))
        noun_restart = False
        risky = any(NEG.match(w) or re.search(r"\d", w) for w in frag if w not in nxt)
        if shared and same_opener and (ends_open or noun_restart) and not risky and frag != nxt[:len(frag)] \
                and nxt[0] not in ("and", "but", "or", "so", "then"):
            out.append(text[pos:frag_start])
            pos = m.start(3)
    out.append(text[pos:])
    return "".join(out)


def _token_type(tok):
    t = tok.lower().strip(".,!?;:")
    if re.fullmatch(r"[$€£]?\d[\d,.:]*(?:am|pm|%|k|st|nd|rd|th)?", t) or t in WORD_NUMS:
        return "num"
    if t in DAYS:
        return "day"
    if t in MONTHS:
        return "month"
    return None


def apply_backtracks(text):
    cue_re = "|".join(re.escape(c) for c in sorted(CUES, key=len, reverse=True))
    # A cue fenced by a comma, or opening a sentence ("... after 3. Scratch that, it's 5").
    pattern = re.compile(rf"(?i)(?:,|(?<=[.!?]))\s*(?:{cue_re})(?:\s*,?\s*(?:{cue_re}))*\s*[,.]?\s+(?:(?:more like|closer to|like)\s+(?=[$€£]?\d))?")
    out = text
    for _ in range(6):
        changed = False
        for m in pattern.finditer(out):
            before, after = out[: m.start()], out[m.end():]
            bwords, after_words = before.split(), after.split()
            if not bwords or not after_words:
                continue
            clause = []
            for w in after_words:
                clause.append(w)
                if re.search(r"[,.!?;]$", w):
                    break
            cwords = _words(" ".join(clause))
            head = cwords[0]
            window = []
            for i in range(len(bwords) - 1, max(-1, len(bwords) - 9), -1):
                if i < len(bwords) - 1 and re.search(r"[.!?]$", bwords[i]):
                    break
                window.append(i)
            start = None
            for i in window:  # same leading word: "at 3, no, at 4"
                if bwords[i].strip(".,!?;:").lower() == head:
                    start = i
                    break
            htype = _token_type(clause[0])
            if start is None and htype:  # same kind of value: number, day, month
                for i in window:
                    if _token_type(bwords[i]) == htype:
                        start = i
                        break
            if start is None:  # a word repeated in the correction: "Priya and Tom, actually, just Priya"
                content = [w for w in cwords if w not in ("the", "a", "an", "to", "at", "on", "in", "just", "only")]
                for i in reversed(window):
                    w = bwords[i].strip(".,!?;:").lower()
                    if w in content:
                        k = cwords.index(w)
                        lead = [x for x in cwords[:k] if x not in ("the", "a", "an", "to", "at", "on", "in", "just", "only")]
                        if i - len(lead) >= window[-1]:
                            start = i - len(lead)
                        break
            if start is None and clause[0][:1].isupper() and head.split("'")[0] not in PRONOUNS and head not in DAYS + MONTHS:
                if window and bwords[window[0]][:1].isupper() and window[0] > 0:
                    start = window[0]  # "Mark, sorry, Mike"
            if start is None and cwords[:1] in (["it's"], ["that's"], ["they're"], ["we're"], ["he's"], ["she's"]):
                cop = [i for i in window if bwords[i].lower().strip(",") in ("is", "are", "was", "were")]
                if cop and len(bwords) - cop[0] - 1 <= 4:
                    out = " ".join(bwords[:cop[0] + 1]) + " " + " ".join(after_words[1:])
                    changed = True
                    break
            if start is None:
                continue
            deleted = bwords[start:]
            core = _words(" ".join(deleted))
            if len(deleted) > 6 or all(w in ("no", "yes", "yeah", "sorry", "wait", "") for w in core):
                continue
            if len(clause) == 1 and htype and _token_type(bwords[start]) == htype and len(deleted) > 1:
                # "12 chairs, make that 15." -> swap the value, keep the noun.
                token = clause[0].rstrip(",.!?;")
                tail = " ".join(bwords[start + 1:]).rstrip(",.")
                rest = " ".join(after_words[1:])
                out = " ".join(x for x in (" ".join(bwords[:start]), token, tail) if x) + clause[0][len(token):] \
                    + (" " + rest if rest else "")
                changed = True
                break
            aux = {"can", "can't", "cannot", "will", "won't", "should", "shouldn't", "do", "don't", "does",
                   "doesn't", "did", "didn't", "is", "isn't", "are", "aren't", "was", "wasn't", "were", "weren't",
                   "could", "couldn't", "would", "wouldn't", "have", "haven't", "has", "hasn't"}
            if len(clause) == 2 and cwords[0] in PRONOUNS and cwords[1] in aux and core[0] == cwords[0] \
                    and len(core) > 2 and core[1] in aux and core[1] != cwords[1]:
                # "We can ship it Friday, actually we can't, QA..." -> "We can't ship it Friday, QA..."
                merged = [bwords[start], clause[1].rstrip(",.!?;")] + bwords[start + 2:]
                merged[-1] = merged[-1].rstrip(",.!?;") + clause[1][len(clause[1].rstrip(",.!?;")):]
                out = " ".join(bwords[:start] + merged + after_words[2:])
                changed = True
                break
            if len(clause) < len(deleted) - 1:
                continue  # the correction is shorter than what it would delete: content could be lost
            cue_words = {w for c in CUES for w in c.split()}
            lost = [w for w in core if w not in cwords and w not in STOP and w not in cue_words]
            if len(lost) > 1:
                continue  # more than the corrected value would disappear
            out = (" ".join(bwords[:start]) + " " + after).strip()
            changed = True
            break
        if not changed:
            break
    # A sentence followed by "Scratch that." is dropped with it.
    return re.sub(r"(?i)(^|[.!?]\s+)[^.!?]*[.!?]\s*(?:scratch that|delete that|strike that)[.!?]\s*", r"\1", out)


def normalize_colloquial(text):
    text = re.sub(r"\b([Ww])anna\b", r"\1ant to", text)
    return re.sub(r"\b([Gg])onna\b", r"\1oing to", text)


SPLIT_SUFFIX = r"(?:com|org|net|io|dev|app|ai|co|us|edu|gov|md|py|js|ts|tsx|jsx|json|txt|cs|csv|html|css|yml|yaml|toml|sh|ps1|exe|pdf|png|jpg)"


def _tidy(text):
    text = re.sub(r"\s+", " ", text).strip()
    # The recognizer sometimes hears "agents.md" / "example.com" as two sentences.
    text = re.sub(rf"(?i)\b([\w-]+)\. ({SPLIT_SUFFIX})\b", lambda m: m.group(1) + "." + m.group(2).lower(), text)
    text = re.sub(r"\s+([,.!?;:])", r"\1", text)
    text = re.sub(r",\s*,+", ",", text)
    text = re.sub(r",([.!?])", r"\1", text)
    text = re.sub(r"([.!?])\s*,", r"\1", text)
    text = re.sub(r"^[,;:]\s*", "", text)
    text = re.sub(r"\bi\b", "I", text)
    text = re.sub(r"^(\s*)([a-z])", lambda m: m.group(1) + m.group(2).upper(), text)
    return re.sub(r"([.!?]\s+)([a-z])", lambda m: m.group(1) + m.group(2).upper(), text)


def clean(text):
    t = remove_fillers(text)
    t = remove_repeats(t)
    t = apply_backtracks(t)
    t = remove_false_starts(t)
    t = remove_repeats(t)
    t = normalize_colloquial(t)
    t = _tidy(t)
    if text.rstrip()[-1:] in ".!?" and t and t[-1] not in ".!?":
        t += text.rstrip()[-1]
    return t


if __name__ == "__main__":
    import sys
    for line in sys.stdin:
        print(clean(line.strip()))
