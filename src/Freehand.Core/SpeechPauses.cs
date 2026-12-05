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
/// Two measures. Long pauses are shortened before the model hears them, so punctuation follows the
/// words. Each segment cut also gets a bridge: the audio on both sides of the cut, decoded as one
/// piece. Where the bridge reads straight through the cut, with no punctuation, the period the model
/// wrote at the end of the earlier segment is dropped.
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
        var levels = new float[span.Length / Frame];
        if (levels.Length <= KeptPauseFrames) return samples;
        for (var f = 0; f < levels.Length; f++)
        {
            double energy = 0;
            foreach (var sample in span.Slice(f * Frame, Frame)) energy += (double)sample * sample;
            levels[f] = (float)Math.Sqrt(energy / Frame);
        }
        var sorted = levels.ToArray();
        Array.Sort(sorted);
        var quiet = Math.Clamp(3 * sorted[sorted.Length / 10], MinimumQuiet, MaximumQuiet);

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

    /// <summary>The end of the audio before a cut followed by the start of the audio after it.</summary>
    internal static float[] Bridge(ReadOnlySpan<float> before, ReadOnlySpan<float> after)
    {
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
        return text.ToString();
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
