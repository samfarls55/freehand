using System.Text;
using Freehand.Abstractions;

namespace Freehand.Core;

/// <summary>One piece of a recording for the speech model: a segment, or a bridge across the cut between two.</summary>
internal readonly record struct SpeechPiece(ReadOnlyMemory<float> Audio, bool IsBridge);

/// <summary>
/// Keeps a pause in speech from ending a sentence. Speech models read a long silence, or the end of
/// a segment, as the end of a sentence and write a period there: "we had decided to. Keep the doors".
/// </summary>
/// <remarks>
/// Four measures. Long pauses are shortened before the model hears them, so punctuation follows the
/// words. Each segment cut also gets a bridge: the speech on both sides of the cut, decoded as one
/// piece. Where the bridge reads straight through the cut, with no punctuation, the period the model
/// wrote at the end of the earlier segment is dropped. Last, a period the words around it rule out,
/// such as one after "to" or before "when", is dropped wherever it falls, and a comma joining two sentences becomes a
/// period.
/// </remarks>
internal static class SpeechPauses
{
    /// <summary>Audio taken from each side of a cut for its bridge.</summary>
    internal const int BridgeSideSamples = 2 * AudioChunk.SampleRate;

    private const int Frame = AudioChunk.SampleRate / 50;
    // A pause longer than this is shortened to it. Ordinary gaps between sentences are shorter.
    private const int KeptPauseFrames = 25;
    // A quiet frame is below three times the segment's noise floor, kept between digital silence and quiet speech.
    // Room noise on Sam's microphone measures 0.0002 to 0.001 RMS. Without speech pauses, the quietest frames are
    // speech, so the cap keeps a sustained quiet phrase at 0.005 from being cut as a pause.
    private const float MinimumQuiet = 0.0001f, MaximumQuiet = 0.003f;

    /// <summary>Shortens every pause between words longer than half a second to half a second.</summary>
    internal static ReadOnlyMemory<float> ShortenPauses(ReadOnlyMemory<float> samples)
    {
        var span = samples.Span;
        var (levels, quiet) = Levels(span);
        if (levels.Length <= KeptPauseFrames) return samples;

        List<(int Start, int End)> removed = [];
        for (var f = 0; f < levels.Length;)
        {
            if (levels[f] >= quiet) { f++; continue; }
            var end = f;
            while (end < levels.Length && levels[end] < quiet) end++;
            // Only pauses between words: trimming the silence before or after speech changes words, not punctuation.
            if (end - f > KeptPauseFrames && f > 0 && end < levels.Length)
                removed.Add(((f + KeptPauseFrames / 2) * Frame, (end - (KeptPauseFrames - KeptPauseFrames / 2)) * Frame));
            f = end;
        }
        if (removed.Count == 0) return samples;

        var shortened = new float[span.Length - removed.Sum(r => r.End - r.Start)];
        var from = 0; var to = 0;
        foreach (var (start, end) in removed)
        {
            span[from..start].CopyTo(shortened.AsSpan(to));
            to += start - from;
            from = end;
        }
        span[from..].CopyTo(shortened.AsSpan(to));
        return shortened;
    }

    // The RMS level of each 20 ms frame, and the level below which a frame is quiet.
    private static (float[] Levels, float Quiet) Levels(ReadOnlySpan<float> span)
    {
        var levels = new float[span.Length / Frame];
        for (var f = 0; f < levels.Length; f++)
        {
            double energy = 0;
            foreach (var sample in span.Slice(f * Frame, Frame)) energy += (double)sample * sample;
            levels[f] = (float)Math.Sqrt(energy / Frame);
        }
        var sorted = levels.ToArray();
        Array.Sort(sorted);
        // Audio after a cut can be shorter than a frame when the key is released just after it.
        return (levels, Math.Clamp(3 * sorted.ElementAtOrDefault(sorted.Length / 10), MinimumQuiet, MaximumQuiet));
    }

    /// <summary>The last speech before a cut followed by the first speech after it.</summary>
    /// <remarks>
    /// The cut falls in the quietest part of a segment, often a thinking pause. Two seconds of audio taken there can
    /// hold only a fragment of the last word, which the model drops, so the bridge cannot read through the cut. Each
    /// side skips the pause at the cut instead, keeping a quarter second of it, then takes up to two seconds.
    /// </remarks>
    internal static float[] Bridge(ReadOnlySpan<float> before, ReadOnlySpan<float> after)
    {
        var (beforeLevels, beforeQuiet) = Levels(before);
        var trailing = beforeLevels.Length - 1 - Array.FindLastIndex(beforeLevels, level => level >= beforeQuiet);
        before = before[..(before.Length - Math.Max(0, trailing - KeptPauseFrames / 2) * Frame)];
        var (afterLevels, afterQuiet) = Levels(after);
        var leading = Array.FindIndex(afterLevels, level => level >= afterQuiet);
        after = after[(Math.Max(0, (leading < 0 ? afterLevels.Length : leading) - KeptPauseFrames / 2) * Frame)..];
        before = before[Math.Max(0, before.Length - BridgeSideSamples)..];
        after = after[..Math.Min(after.Length, BridgeSideSamples)];
        var bridge = new float[before.Length + after.Length];
        before.CopyTo(bridge);
        after.CopyTo(bridge.AsSpan(before.Length));
        return bridge;
    }

    /// <summary>Retained segments with a bridge between each pair, in the order a live recording produces them.</summary>
    internal static IEnumerable<SpeechPiece> Pieces(IReadOnlyList<ReadOnlyMemory<float>> segments)
    {
        for (var i = 0; i < segments.Count; i++)
        {
            yield return new SpeechPiece(segments[i], false);
            if (i + 1 < segments.Count) yield return new SpeechPiece(Bridge(segments[i].Span, segments[i + 1].Span), true);
        }
    }

    /// <summary>
    /// Joins segment transcripts. A bridge transcript applies to the cut after the segment before it.
    /// </summary>
    internal static string Join(IEnumerable<(string Text, bool IsBridge)> pieces)
    {
        var text = new StringBuilder();
        string? bridge = null;
        foreach (var (piece, isBridge) in pieces)
        {
            var next = piece.Trim();
            if (isBridge) { bridge = next; continue; }
            if (next.Length == 0) { bridge = null; continue; }
            if (text.Length > 0) next = Stitch(text, next, bridge);
            text.Append(next);
            bridge = null;
        }
        var words = text.ToString().Split(' ');
        for (var i = 0; i + 1 < words.Length; i++)
        {
            var (last, next) = (words[i], words[i + 1]);
            if (last.Length < 2 || last[^1] != '.' || next.Length == 0 || !char.IsUpper(next[0])) continue;
            var first = next.TrimEnd(',', '.', '!', '?', ';', ':').Replace('’', '\'');
            if (!CannotEnd.Contains(last[..^1].Replace('’', '\''))
                && !(Continues.Contains(first) && IsFragment(words.AsSpan(i + 1)))) continue;
            words[i] = last[..^1];
            // "I", and names with a capital past their first letter: "NASA", "OpenAI".
            var keepCapital = first == "I" || first.StartsWith("I'", StringComparison.Ordinal) || first.Skip(1).Any(char.IsUpper);
            if (!keepCapital) words[i + 1] = char.ToLowerInvariant(next[0]) + next[1..];
        }
        var clause = 0;
        for (var i = 0; i + 3 < words.Length; i++)
        {
            if (i > 0 && words[i - 1].Length > 0 && ".,!?;:".Contains(words[i - 1][^1])) clause = i;
            if (!words[i].EndsWith(',') || !Splices(words.AsSpan(clause, i + 1 - clause), words.AsSpan(i + 1, 3))) continue;
            words[i] = words[i][..^1] + ".";
            words[i + 1] = char.ToUpperInvariant(words[i + 1][0]) + words[i + 1][1..];
        }
        return string.Join(' ', words);
    }

    // The GPU model writes a comma where the speaker pauses between two sentences: "it doesn't do a good job of filling
    // it in, I just said". Only a comma between two clauses that each open with a subject pronoun becomes a period. One
    // after an opening clause ("If you want, I can"), before a tag ("It works, I think.", "It broke, I was told, before")
    // or a cue ("Mark, I mean Mike"), in a restart ("I think we should, I think we should go") or after a list number
    // ("and three, it") stays. A tag is punctuated within the three words after the comma.
    private static bool Splices(ReadOnlySpan<string> before, ReadOnlySpan<string> following)
    {
        var lead = 0;
        while (lead < before.Length && Leads.Contains(Bare(before[lead]))) lead++;
        if (before.Length - lead < 3 || !Subjects.Contains(Bare(before[lead])) || !Subjects.Contains(Bare(following[0]))) return false;
        foreach (var word in before) if (Subordinators.Contains(Bare(word))) return false;
        foreach (var word in following) if (word.Length == 0 || char.IsPunctuation(word[^1])) return false;
        var end = Bare(before[^1]);
        if (end.All(char.IsDigit) || ListNumbers.Contains(end)) return false;
        var (first, second) = (Bare(following[0]), Bare(following[1]));
        return !(first == Bare(before[lead]) && lead + 1 < before.Length && second == Bare(before[lead + 1]))
            && (first, second) is not ("i", "mean") and not ("you", "know");
    }

    private static string Bare(string word) => word.TrimEnd(',', '.', '!', '?', ';', ':').Replace('’', '\'').ToLowerInvariant();

    private static readonly HashSet<string> Subjects = new(
        ("i i'm i'll i've i'd we we're we'll we've we'd you you're you'll you've you'd he he's she she's they they're "
        + "they'll they've it it's that's there's").Split(' '), StringComparer.Ordinal);
    private static readonly HashSet<string> Leads = new("and but so then also".Split(' '), StringComparer.Ordinal);
    private static readonly HashSet<string> Subordinators = new(
        "that which who whom whose if when whenever because since although though while unless until once whether after before where"
            .Split(' '), StringComparer.Ordinal);
    private static readonly HashSet<string> ListNumbers = new(
        "one two three four five six seven eight nine ten first second third".Split(' '), StringComparer.Ordinal);

    // A period after a word that cannot end a sentence, or before one that continues it, is a pause the model read as
    // a sentence end: "time for me to. See how", "that sentence. When it's". Bridges miss these when the pause falls
    // inside a segment, or when the model punctuates the bridge too.
    // Case matters: "plan A." ends a sentence where "a." does not.
    private static readonly HashSet<string> CannotEnd = new(
        ("a an the my your our their its to and or nor but because if than whether although unless whereas very "
        + "I'm we're you're they're he's she's it's that's there's").Split(' '), StringComparer.Ordinal);
    private static readonly HashSet<string> Continues = new(
        "when where while because which whom whose than unless until whereas whether".Split(' '), StringComparer.OrdinalIgnoreCase);

    // "When it's really one sentence." has no main clause, so it belongs to the sentence before. A longer clause, or
    // one with a comma ("When I look at this box, I want..."), is usually a sentence of its own.
    private static bool IsFragment(ReadOnlySpan<string> words)
    {
        for (var i = 0; i < words.Length && i < 8; i++)
        {
            var word = words[i];
            if (word.EndsWith(',') || word.EndsWith(';') || word.EndsWith(':')) return false;
            // "When should we leave?" is a question of its own.
            if (word.EndsWith('?')) return false;
            if (word.EndsWith('.') || word.EndsWith('!')) return true;
        }
        return words.Length <= 8;
    }

    // Drops the period ending `text` when the bridge reads the last word before the cut straight into the first word
    // after it, and takes the bridge's capital for that word. Otherwise the period stays.
    private static string Stitch(StringBuilder text, string next, string? bridge)
    {
        var joined = " " + next;
        if (string.IsNullOrEmpty(bridge) || text[^1] != '.') return joined;
        var earlier = text.ToString();
        var last = Word(earlier[(earlier.LastIndexOf(' ') + 1)..]);
        var first = Word(next.Split(' ', 2)[0]);
        if (last.Length == 0 || first.Length == 0) return joined;
        var words = bridge.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i + 1 < words.Length; i++)
        {
            if (Word(words[i]) != last || Word(words[i + 1]) != first) continue;
            // A comma there is no better than the period: short bridges splice real sentences with commas.
            if (!char.IsLetterOrDigit(words[i][^1])) return joined;
            text.Length--;
            var letter = next.IndexOf(next.First(char.IsLetterOrDigit));
            var cased = char.IsUpper(words[i + 1].First(char.IsLetterOrDigit))
                ? char.ToUpperInvariant(next[letter]) : char.ToLowerInvariant(next[letter]);
            return " " + next[..letter] + cased + next[(letter + 1)..];
        }
        return joined;
    }

    // Letters and digits only, so "it's" and "its" or "Okay," and "okay" match.
    private static string Word(string token) => new([.. token.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);
}
