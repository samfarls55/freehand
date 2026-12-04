using System.Text;
using System.Text.RegularExpressions;

namespace Freehand.Core;

/// <summary>Deterministic dictation cleanup, ported from <c>work/lean/cleanup_rules.py</c> with exact output parity.</summary>
public static partial class DictationCleanup
{
    private const RegexOptions Plain = RegexOptions.CultureInvariant;
    private const RegexOptions Caseless = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    // Not a unit after a number ("5 mm") or an all-caps acronym ("the ER").
    private const string Filler = @"(?<!\d\s*)(?-i:(?![A-Z]{2,}\b))(?:um+|uh+|uhm|erm|er|ah+|hmm+|mm+)";
    private const string Soft = "(?:" + Filler + "|you know|i mean|like|kind of|sort of)";
    // Python sorts the cues by length, longest first, keeping list order for ties.
    private const string Cue = "(?:scratch that|sorry i mean|no actually|or actually|correction|make that|or rather|no sorry"
        + "|actually|no wait|wait no|i mean|rather|my bad|sorry|wait|oops|no)";
    private const string SplitSuffix = "(?:com|org|net|io|dev|app|ai|co|us|edu|gov|md|py|js|ts|tsx|jsx|json|txt|cs|csv|html"
        + "|css|yml|yaml|toml|sh|ps1|exe|pdf|png|jpg)";

    private static readonly char[] Punctuation = ['.', ',', '!', '?', ';', ':'];
    private static readonly char[] ClosingPunctuation = [',', '.', '!', '?', ';'];

    // Repeats that are usually deliberate or grammatical.
    private static readonly HashSet<string> KeepRepeat = Set(
        "very really so no yes yeah ha hey bye please more again ok okay now go wait long far many much that had is do "
        + "knock tick blah la na bla ho boo chop run come on well too big little hot cold fast slow over round around out up "
        + "down never ever pretty super way bad good work baby oh thank hurry faster louder harder closer higher");
    private static readonly HashSet<string> KeepPhrase =
        new(["thank you", "bye bye", "come on", "hurry up", "go team", "well done", "no way", "oh my"], StringComparer.Ordinal);
    private static readonly HashSet<string> CueWords = Set(
        "scratch that no wait sorry i mean actually or make rather correction oops my bad");
    private static readonly HashSet<string> Days = Set("monday tuesday wednesday thursday friday saturday sunday today tomorrow tonight yesterday");
    private static readonly HashSet<string> Months = Set("january february march april may june july august september october november december");
    private const string NumberWords = "zero|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen"
        + "|sixteen|seventeen|eighteen|nineteen|twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety|hundred|thousand|million|half|quarter";
    private static readonly HashSet<string> WordNumbers = Set(NumberWords.Replace('|', ' '));
    private static readonly HashSet<string> Pronouns = Set("i we you he she they it");
    // Words after which a comma rarely ends a list item: dropping a filler there drops both commas.
    private static readonly HashSet<string> Function = Set(
        "i we you he she they it and but or so the a an to of was is are were be been there's it's that's i'm we're you're "
        + "they're he's she's if then because that this my your our their his her for with at in on by from about like just "
        + "really need want think know have has had do did does can could would should will might maybe also when where what how why who");
    // A false start ends on a word that cannot finish a thought.
    private static readonly HashSet<string> IncompleteEnd = Set(
        "to should would could can will was were is are am have has had did do does going gonna the a an my your our their "
        + "his her this that of for with at in on i we you he she they it i'm we're she's he's it's they're you're wanted want "
        + "think need and but so if when might must shall");
    private static readonly HashSet<string> Stop = [.. Function, .. IncompleteEnd, .. Set("just only its make more like about around")];
    private static readonly HashSet<string> AuxOrWh = Set("did do does can could would will is are was were have has what where when how why who should shall");
    private static readonly HashSet<string> Determiners = Set("the a an my your our their his her this that these those");
    private static readonly HashSet<string> Auxiliaries = Set(
        "can can't cannot will won't should shouldn't do don't does doesn't did didn't is isn't are aren't was wasn't were "
        + "weren't could couldn't would wouldn't have haven't has hasn't");
    private static readonly HashSet<string> Minor = Set("the a an to at on in just only");

    /// <summary>
    /// Removes fillers, stutters, false starts and spoken self-corrections from a transcript, rejoins file names and
    /// domains the recognizer split ("agents. md"), and capitalizes sentence starts. Apart from expanding wanna/gonna,
    /// tidying commas and capitals it only deletes, so it never adds a word the speaker did not say.
    /// </summary>
    public static string Clean(string text)
    {
        var t = RemoveFillers(text);
        t = RemoveRepeats(t);
        t = ApplyBacktracks(t);
        t = RemoveFalseStarts(t);
        t = RemoveRepeats(t);
        t = Wanna().Replace(t, "${1}ant to");
        t = Gonna().Replace(t, "${1}oing to");
        t = Whitespace().Replace(t, " ").Trim();
        // The recognizer sometimes hears "agents.md" / "example.com" as two sentences.
        t = SplitName().Replace(t, m => m.Groups[1].Value + "." + m.Groups[2].Value.ToLowerInvariant());
        t = SpaceBeforePunctuation().Replace(t, "$1");
        t = RepeatedCommas().Replace(t, ",");
        t = CommaBeforeStop().Replace(t, "$1");
        t = CommaAfterStop().Replace(t, "$1");
        t = LeadingPunctuation().Replace(t, "");
        t = LowercaseI().Replace(t, "I");
        t = FirstLetter().Replace(t, m => m.Groups[1].Value + m.Groups[2].Value.ToUpperInvariant());
        t = SentenceStart().Replace(t, m => m.Groups[1].Value + m.Groups[2].Value.ToUpperInvariant());
        var spoken = text.TrimEnd();
        return spoken.Length > 0 && spoken[^1] is '.' or '!' or '?' && t.Length > 0 && t[^1] is not ('.' or '!' or '?') ? t + spoken[^1] : t;
    }

    private static string RemoveFillers(string text)
    {
        text = LeadingFiller().Replace(text, "$1");
        text = LeadingLike().Replace(text, "$1");
        // ", um," and ", you know," mid sentence: drop both commas unless inside a comma list.
        var source = text;
        text = FencedFiller().Replace(text, m =>
        {
            var before = source[..m.Index];
            var words = Split(before);
            var prev = words.Length > 0 ? words[^1].Trim(',').ToLowerInvariant() : "";
            if (prev is "and" or "but" or "so" or "or" or "because" or "then") return " ";
            var sentence = Split(SentenceBreak().Split(before)[^1]);
            var recentComma = sentence[Math.Max(sentence.Length - 5, 0)..Math.Max(sentence.Length - 1, 0)].Any(w => w.Contains(',', StringComparison.Ordinal));
            return Function.Contains(prev) && !recentComma ? " " : ", ";
        });
        text = LikeAfterPreposition().Replace(text, "$1 ");
        text = LikeBeforeArticle().Replace(text, "$1 ");
        text = TrailingFiller().Replace(text, "");
        return StandaloneFiller().Replace(text, "");
    }

    private static string RemoveRepeats(string text)
    {
        string previous;
        do
        {
            previous = text;
            text = RepeatedWord().Replace(text, m =>
            {
                // "sorry, sorry, sorry" is said on purpose; "I, I think" is a stutter.
                var word = m.Groups[1].Value.ToLowerInvariant();
                return KeepRepeat.Contains(word) || !(Function.Contains(word) || IncompleteEnd.Contains(word)) ? m.Value : m.Groups[1].Value;
            });
        }
        while (previous != text);

        // Only the first repeated phrase is ever considered: keeping it leaves the text unchanged and ends the loop.
        do
        {
            previous = text;
            text = RepeatedPhrase().Replace(text, m =>
            {
                // "laughed and laughed and laughed", "over and over" are said on purpose.
                var phrase = m.Groups[1].Value.ToLowerInvariant();
                var words = Split(phrase);
                return KeepPhrase.Contains(phrase) || words.Contains("and") || words.Contains("or") ? m.Value : m.Groups[2].Value;
            }, 1);
        }
        while (previous != text);
        return text;
    }

    // "Did you, have you heard" -> "have you heard". The fragment must be short, start a clause, end on a word that
    // cannot finish a thought, and share a word with what follows.
    private static string RemoveFalseStarts(string text)
    {
        var output = new StringBuilder();
        var position = 0;
        foreach (Match m in FalseStart().Matches(text))
        {
            if (m.Groups[2].Index < position) continue;
            var fragment = Words(m.Groups[2].Value);
            var next = Words(m.Groups[3].Value);
            var fragmentStart = m.Groups[2].Index;
            var restart = Array.LastIndexOf(fragment, next[0]);
            if (fragment.Length > 1 && restart >= 0)
            {
                fragmentStart += string.Join(' ', Split(m.Groups[2].Value)[..restart]).Length + (restart > 0 ? 1 : 0);
                fragment = fragment[restart..];
            }
            var lost = fragment.Count(w => !next.Contains(w) && !Stop.Contains(w));
            var afterDeterminer = Enumerable.Range(1, fragment.Length - 1).Any(i => Determiners.Contains(fragment[i - 1]) && !next.Contains(fragment[i]));
            if (lost > 1 || afterDeterminer) continue;
            var shared = fragment.Intersect(next.Take(4)).Any();
            var sameOpener = fragment[0] == next[0]
                || (AuxOrWh.Contains(fragment[0]) && fragment.Length > 1 && fragment.Skip(1).Intersect(next.Skip(1).Take(2)).Any());
            var risky = fragment.Any(w => !next.Contains(w) && (Negation().IsMatch(w) || w.Any(char.IsDigit)));
            if (shared && sameOpener && IncompleteEnd.Contains(fragment[^1]) && !risky && !fragment.SequenceEqual(next.Take(fragment.Length))
                && next[0] is not ("and" or "but" or "or" or "so" or "then"))
            {
                output.Append(text, position, fragmentStart - position);
                position = m.Groups[3].Index;
            }
        }
        return output.Append(text, position, text.Length - position).ToString();
    }

    private static string ApplyBacktracks(string text)
    {
        for (var pass = 0; pass < 6; pass++)
        {
            var changed = false;
            foreach (Match m in Backtrack().Matches(text))
            {
                var before = Split(text[..m.Index]);
                var after = text[(m.Index + m.Length)..];
                var afterWords = Split(after);
                if (before.Length == 0 || afterWords.Length == 0) continue;
                var clauseEnd = Array.FindIndex(afterWords, w => w[^1] is ',' or '.' or '!' or '?' or ';');
                var clause = clauseEnd < 0 ? afterWords : afterWords[..(clauseEnd + 1)];
                var corrected = clause.Select(Bare).ToArray();
                var head = corrected[0];
                var window = new List<int>();
                for (var i = before.Length - 1; i > Math.Max(-1, before.Length - 9); i--)
                {
                    if (i < before.Length - 1 && before[i][^1] is '.' or '!' or '?') break;
                    window.Add(i);
                }

                // Same leading word: "at 3, no, at 4".
                var start = window.FirstOrDefault(i => Bare(before[i]) == head, -1);
                // Same kind of value: number, day, month.
                var headType = TokenType(clause[0]);
                if (start < 0 && headType is not null) start = window.FirstOrDefault(i => TokenType(before[i]) == headType, -1);
                // A word repeated in the correction: "Priya and Tom, actually, just Priya".
                if (start < 0)
                {
                    var content = corrected.Where(w => !Minor.Contains(w)).ToArray();
                    for (var j = window.Count - 1; j >= 0; j--)
                    {
                        var word = Bare(before[window[j]]);
                        if (!content.Contains(word)) continue;
                        var lead = corrected[..Array.IndexOf(corrected, word)].Count(w => !Minor.Contains(w));
                        if (window[j] - lead >= window[^1]) start = window[j] - lead;
                        break;
                    }
                }
                // "Mark, sorry, Mike".
                if (start < 0 && char.IsUpper(clause[0][0]) && !Pronouns.Contains(head.Split('\'')[0]) && !Days.Contains(head) && !Months.Contains(head)
                    && char.IsUpper(before[window[0]][0]) && window[0] > 0)
                {
                    start = window[0];
                }
                if (start < 0 && head is "it's" or "that's" or "they're" or "we're" or "he's" or "she's")
                {
                    var copula = window.FirstOrDefault(i => before[i].ToLowerInvariant().Trim(',') is "is" or "are" or "was" or "were", -1);
                    if (copula >= 0 && before.Length - copula - 1 <= 4)
                    {
                        text = string.Join(' ', before[..(copula + 1)]) + " " + string.Join(' ', afterWords[1..]);
                        changed = true;
                        break;
                    }
                }
                if (start < 0) continue;

                var deleted = before[start..];
                var core = deleted.Select(Bare).ToArray();
                if (deleted.Length > 6 || core.All(w => w is "no" or "yes" or "yeah" or "sorry" or "wait" or "")) continue;
                if (clause.Length == 1 && headType is not null && TokenType(before[start]) == headType && deleted.Length > 1)
                {
                    // "12 chairs, make that 15." -> swap the value, keep the noun.
                    var token = clause[0].TrimEnd(ClosingPunctuation);
                    var tail = string.Join(' ', before[(start + 1)..]).TrimEnd(',', '.');
                    var rest = string.Join(' ', afterWords[1..]);
                    text = string.Join(' ', new[] { string.Join(' ', before[..start]), token, tail }.Where(x => x.Length > 0))
                        + clause[0][token.Length..] + (rest.Length > 0 ? " " + rest : "");
                    changed = true;
                    break;
                }
                if (clause.Length == 2 && Pronouns.Contains(corrected[0]) && Auxiliaries.Contains(corrected[1]) && core[0] == corrected[0]
                    && core.Length > 2 && Auxiliaries.Contains(core[1]) && core[1] != corrected[1])
                {
                    // "We can ship it Friday, actually we can't, QA..." -> "We can't ship it Friday, QA..."
                    var verb = clause[1].TrimEnd(ClosingPunctuation);
                    string[] merged = [before[start], verb, .. before[(start + 2)..]];
                    merged[^1] = merged[^1].TrimEnd(ClosingPunctuation) + clause[1][verb.Length..];
                    text = string.Join(' ', [.. before[..start], .. merged, .. afterWords[2..]]);
                    changed = true;
                    break;
                }
                // Skip when the correction is shorter than what it would delete, or more than the corrected value would disappear.
                if (clause.Length < deleted.Length - 1) continue;
                if (core.Count(w => !corrected.Contains(w) && !Stop.Contains(w) && !CueWords.Contains(w)) > 1) continue;
                text = (string.Join(' ', before[..start]) + " " + after).Trim();
                changed = true;
                break;
            }
            if (!changed) break;
        }
        // A sentence followed by "Scratch that." is dropped with it.
        return ScratchedSentence().Replace(text, "$1");
    }

    private static string? TokenType(string token)
    {
        var word = Bare(token);
        if (NumberToken().IsMatch(word) || WordNumbers.Contains(word)) return "num";
        if (Days.Contains(word)) return "day";
        return Months.Contains(word) ? "month" : null;
    }

    private static HashSet<string> Set(string words) => new(words.Split(' '), StringComparer.Ordinal);

    // Python's str.split(): any whitespace run, no empty entries.
    private static string[] Split(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static string Bare(string word) => word.Trim(Punctuation).ToLowerInvariant();

    private static string[] Words(string text) => Array.ConvertAll(Split(text), Bare);

    [GeneratedRegex(@"(^|[.!?]\s+)" + Filler + @"\b[,.]?\s*", Caseless)]
    private static partial Regex LeadingFiller();

    [GeneratedRegex(@"(^|[.!?]\s+)Like,\s+", Plain)]
    private static partial Regex LeadingLike();

    [GeneratedRegex(@",\s*" + Soft + @"(?:\s*,\s*" + Soft + @")*\s*,\s*", Caseless)]
    private static partial Regex FencedFiller();

    [GeneratedRegex(@"[.!?]\s+", Plain)]
    private static partial Regex SentenceBreak();

    // Filler "like" right after a preposition: "a person on like a white background".
    // Before a quantity it means "about": "for like 30 minutes".
    [GeneratedRegex(@"(?<!\bkind )(?<!\bsort )\b(for|on|in|with|into|from|at|by|of) like (?=[\w$])(?![$€£]?\d)(?!(?:" + NumberWords + @")\b)", Caseless)]
    private static partial Regex LikeAfterPreposition();
    // Filler "like" before an article after a verb that does not take a comparison:
    // "it should have like a badge". Before a number it means "about", so it stays.
    [GeneratedRegex(@"\b(have|has|had|create|make|remove|keep|hold|get|need|add|use|show|build|give me|"
        + @"(?<!\bwant )(?<!\bgoing )(?<!\bneed )(?<!\bhave )(?<!\btry )(?<!\bused )(?<!\bwould )to) like (?=(?:a|an)\b)", Caseless)]
    private static partial Regex LikeBeforeArticle();

    [GeneratedRegex(@"\s*,?\s*\b" + Filler + @"\b\s*,?\s*(?=[.!?]|$)", Caseless)]
    private static partial Regex TrailingFiller();

    [GeneratedRegex(@"\b" + Filler + @"\b,?\s*", Caseless)]
    private static partial Regex StandaloneFiller();

    [GeneratedRegex(@"\b([A-Za-z']+)(?:,?\s+\1\b)+", Caseless)]
    private static partial Regex RepeatedWord();

    [GeneratedRegex(@"\b((?:[\w']+\s+){1,3}[\w']+),?\s+(\1\b)(?=\s+[\w$])", Caseless)]
    private static partial Regex RepeatedPhrase();

    [GeneratedRegex(@"(^|[.!?]\s+|,\s+|\b(?:and|but|so)\s+)((?:[\w']+\s+){0,3}[\w']+),\s+((?:[\w']+[\s,]*){1,4})", Plain)]
    private static partial Regex FalseStart();

    [GeneratedRegex(@"^(?:not|no|never|nothing|nobody|none|cannot|\w+n't)$", Caseless)]
    private static partial Regex Negation();

    // A cue fenced by a comma, or opening a sentence ("... after 3. Scratch that, it's 5").
    [GeneratedRegex(@"(?:,|(?<=[.!?]))\s*" + Cue + @"(?:\s*,?\s*" + Cue + @")*\s*[,.]?\s+(?:(?:more like|closer to|like)\s+(?=[$€£]?\d))?", Caseless)]
    private static partial Regex Backtrack();

    [GeneratedRegex(@"(^|[.!?]\s+)[^.!?]*[.!?]\s*(?:scratch that|delete that|strike that)[.!?]\s*", Caseless)]
    private static partial Regex ScratchedSentence();

    [GeneratedRegex(@"^[$€£]?\d[\d,.:]*(?:am|pm|%|k|st|nd|rd|th)?\z", Plain)]
    private static partial Regex NumberToken();

    [GeneratedRegex(@"\b([Ww])anna\b", Plain)]
    private static partial Regex Wanna();

    [GeneratedRegex(@"\b([Gg])onna\b", Plain)]
    private static partial Regex Gonna();

    [GeneratedRegex(@"\s+", Plain)]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"\b([\w-]+)\. (" + SplitSuffix + @")\b", Caseless)]
    private static partial Regex SplitName();

    [GeneratedRegex(@"\s+([,.!?;:])", Plain)]
    private static partial Regex SpaceBeforePunctuation();

    [GeneratedRegex(@",\s*,+", Plain)]
    private static partial Regex RepeatedCommas();

    [GeneratedRegex(@",([.!?])", Plain)]
    private static partial Regex CommaBeforeStop();

    [GeneratedRegex(@"([.!?])\s*,", Plain)]
    private static partial Regex CommaAfterStop();

    [GeneratedRegex(@"^[,;:]\s*", Plain)]
    private static partial Regex LeadingPunctuation();

    [GeneratedRegex(@"\bi\b", Plain)]
    private static partial Regex LowercaseI();

    [GeneratedRegex(@"^(\s*)([a-z])", Plain)]
    private static partial Regex FirstLetter();

    [GeneratedRegex(@"([.!?]\s+)([a-z])", Plain)]
    private static partial Regex SentenceStart();
}
