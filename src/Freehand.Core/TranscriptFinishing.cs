using System.Diagnostics;
using System.Globalization;
using System.Text;
using Freehand.Dictionary;

namespace Freehand.Core;

/// <summary>What the speech model heard, made ready to deliver.</summary>
/// <param name="Text">The text to deliver.</param>
/// <param name="OriginalText">Corrected and formatted text before cleanup; null when cleanup is off.</param>
/// <param name="Corrections">Dictionary corrections that changed what was heard.</param>
/// <param name="CleanupOutcome">What cleanup did.</param>
/// <param name="CleanupTime">Time spent in the cleanup tagger and rules alone.</param>
internal sealed record FinishedTranscript(string Text, string? OriginalText, IReadOnlyList<AppliedCorrection> Corrections,
    TranscriptCleanupOutcome CleanupOutcome, TimeSpan CleanupTime);

/// <summary>Dictionary correction, number formatting and optional cleanup, in that order.</summary>
/// <remarks>
/// Dictionary replacements are protected ranges: number formatting skips them, and cleanup sees
/// each one as a single placeholder word. Cleanup is rejected unless every placeholder survives
/// exactly once, in order, and the corrected text is delivered instead.
/// </remarks>
internal static class TranscriptFinishing
{
    /// <summary>Starts every placeholder word. The cleanup tagger never deletes one.</summary>
    internal const string PlaceholderPrefix = "FREEHANDLITERAL";

    public static FinishedTranscript Finish(string raw, IReadOnlyList<DictionaryEntry> entries, bool cleanupEnabled)
    {
        var (corrected, applied, protectedRanges) = new DictionaryCorrector(entries).ApplyWithProtectedRanges(raw);
        (corrected, protectedRanges) = EnglishTextNormalizer.NormalizeWithProtectedRanges(corrected, protectedRanges);
        if (!cleanupEnabled) return new(corrected, null, applied, TranscriptCleanupOutcome.Disabled, TimeSpan.Zero);
        var cleanupAt = Stopwatch.GetTimestamp();
        var (text, outcome) = CleanUp(corrected, protectedRanges);
        return new(text, corrected, applied, outcome, Stopwatch.GetElapsedTime(cleanupAt));
    }

    private static (string Text, TranscriptCleanupOutcome Outcome) CleanUp(string original, IReadOnlyList<CorrectionRange> protectedRanges)
    {
        if (string.IsNullOrWhiteSpace(original)) return (original, TranscriptCleanupOutcome.Unchanged);
        var masked = new StringBuilder(original.Length);
        var at = 0;
        for (var i = 0; i < protectedRanges.Count; i++)
        {
            masked.Append(original, at, protectedRanges[i].Start - at).Append(Placeholder(i));
            at = protectedRanges[i].Start + protectedRanges[i].Length;
        }
        var cleaned = DictationCleanup.Clean(CleanupTagger.Bundled.RepairAndApply(masked.Append(original, at, original.Length - at).ToString()));
        var restored = new StringBuilder(cleaned.Length);
        at = 0;
        for (var i = 0; i < protectedRanges.Count; i++)
        {
            var placeholder = Placeholder(i);
            var found = cleaned.IndexOf(placeholder, at, StringComparison.Ordinal);
            if (found < 0 || cleaned.IndexOf(placeholder, found + placeholder.Length, StringComparison.Ordinal) >= 0)
                return (original, TranscriptCleanupOutcome.Rejected);
            restored.Append(cleaned, at, found - at).Append(original, protectedRanges[i].Start, protectedRanges[i].Length);
            at = found + placeholder.Length;
        }
        var text = restored.Append(cleaned, at, cleaned.Length - at).ToString();
        return (text, text == original ? TranscriptCleanupOutcome.Unchanged : TranscriptCleanupOutcome.Applied);
    }

    private static string Placeholder(int index) => PlaceholderPrefix + index.ToString(CultureInfo.InvariantCulture) + "Q";
}
