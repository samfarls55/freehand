using System.Text;
using System.Text.RegularExpressions;

namespace Freehand.Dictionary;

/// <summary>One correction that actually fired.</summary>
public sealed record AppliedCorrection(string From, string To, int Count);

/// <summary>A final text range whose characters came from literal replacements.</summary>
public readonly record struct CorrectionRange(int Start, int Length);

/// <summary>
/// Rewrites transcribed text using the dictionary's corrections and terms.
/// </summary>
/// <remarks>
/// <para>
/// This is the guaranteed half of the dictionary. Engine biasing is a nudge — it raises the
/// odds of the right word and promises nothing — so anything that must be correct is fixed
/// here, after the fact, deterministically.
/// </para>
/// <para>
/// A direct counterpart to <c>DictionaryCorrector.swift</c>. The two are independent
/// implementations of one contract, and <c>shared/dictionary-test-vectors.json</c> is what
/// stops them drifting. <b>Change the semantics there first.</b>
/// </para>
/// <para>Five rules, all load-bearing:</para>
/// <list type="number">
/// <item><b>Longest match first.</b> "Claude Code" is applied before "Claude", so the longer
/// rule isn't pre-empted by a shorter one that overlaps it.</item>
/// <item><b>Whole matches only.</b> Every pattern is fenced by word boundaries, so a rule for
/// "cloud code" can never touch "Cloudflare" or the ordinary word "cloud".</item>
/// <item><b>Glued words still match.</b> Engines run words together — "CloudCode",
/// "cloud-code" — so the gap between parts is matched as optional whitespace or hyphens.</item>
/// <item><b>Plurals carry over.</b> A trailing "s" or "es" matches and follows the
/// replacement, so "work trees" becomes "worktrees".</item>
/// <item><b>Terms spell.</b> A term is its own trigger, with a gap allowed between any two
/// letters, so "work tree" and "Work-Tree" both become "worktree". Text already written
/// exactly as the replacement is protected but not reported.</item>
/// </list>
/// </remarks>
public sealed class DictionaryCorrector
{
    /// <summary>
    /// Guards against a pathological dictionary hanging a dictation. Matching is linear here,
    /// so this should never trigger; it exists so that a bug can't wedge the app.
    /// </summary>
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    private static readonly char[] PhraseSeparators = [' ', '-', '\t'];

    private readonly List<Rule> _rules;

    private sealed record Rule(Regex Regex, string Replacement);

    /// <summary>Compiles the enabled entries into an ordered rule set.</summary>
    /// <param name="entries">The dictionary. Disabled entries are ignored here.</param>
    public DictionaryCorrector(IEnumerable<DictionaryEntry> entries)
    {
        // Longest trigger first. Sorting by the trigger's length is what makes "Claude Code"
        // win over "Claude" — once the longer rule has rewritten the span, the shorter one no
        // longer sees the text it would have matched.
        //
        // OrderByDescending is a *stable* sort in LINQ, so equal-length triggers keep their
        // file order on both platforms. Swift's sort is not stable, but ties can only occur
        // between triggers of identical length, which cannot overlap the same span twice —
        // so the observable result is the same either way.
        _rules = entries
            .Where(e => e.IsEnabled)
            .Select(e => e.Kind == EntryKind.Correction ? (Trigger: e.Hear, e.Write, SplitLetters: false) : (Trigger: e.Write, e.Write, SplitLetters: true))
            .Where(e => !string.IsNullOrWhiteSpace(e.Trigger))
            .OrderByDescending(e => e.Trigger.Length)
            .Select(e => MakeRule(e.Trigger, e.Write, e.SplitLetters))
            .OfType<Rule>()
            .ToList();
    }

    /// <summary>True when no enabled correction entry produced a usable rule.</summary>
    public bool IsEmpty => _rules.Count == 0;

    /// <summary>Applies every rule in order.</summary>
    /// <param name="text">Raw transcribed text.</param>
    /// <returns>The rewritten text, plus one entry per rule that fired.</returns>
    public (string Text, IReadOnlyList<AppliedCorrection> Applied) Apply(string text)
    {
        var (corrected, applied, _) = ApplyWithProtectedRanges(text);
        return (corrected, applied);
    }

    /// <summary>Applies corrections and tracks surviving literal output through later rules.</summary>
    public (string Text, IReadOnlyList<AppliedCorrection> Applied, IReadOnlyList<CorrectionRange> ProtectedRanges) ApplyWithProtectedRanges(string text)
    {
        if (_rules.Count == 0 || string.IsNullOrEmpty(text)) return (text, [], []);

        // Normalize to NFC before matching, exactly as the Swift side does. Decomposed and
        // composed forms of the same accented word are different sequences of code points —
        // "café" is 4 or 5 depending on form — so an accented trigger silently never fires
        // unless both sides agree. This is part of the shared contract, not an optimisation.
        var result = text.Normalize(NormalizationForm.FormC);
        var applied = new List<AppliedCorrection>();
        var ranges = new List<CorrectionRange>();

        foreach (var rule in _rules)
        {
            // A plural's "s" or "es" follows the replacement.
            var matches = rule.Regex.Matches(result)
                .Select(m => (m.Index, m.Length, m.Value, Text: rule.Replacement + m.Groups["plural"].Value.ToLowerInvariant()))
                .ToList();
            if (matches.Count == 0) continue;

            // Append the replacement literally. Track its characters, including any
            // surviving parts of earlier replacements that a later rule modifies. A match
            // already written as its replacement is rewritten too, so cleanup can't recase it.
            (result, ranges) = Rewrite(result, matches, ranges);

            // Report only real changes: a term spoken correctly is not a correction. Record
            // what the engine actually produced, not the rule's trigger — seeing the real
            // mishearing is the point, and it can differ in case or spacing ("CloudCode"
            // matched by "cloud code").
            var changed = matches.Where(m => !string.Equals(m.Value, m.Text, StringComparison.Ordinal)).ToList();
            if (changed.Count > 0) applied.Add(new AppliedCorrection(changed[0].Value, rule.Replacement, changed.Count));
        }

        return (result, applied, ranges);
    }

    private static (string Text, List<CorrectionRange> Ranges) Rewrite(string text,
        List<(int Index, int Length, string Value, string Text)> matches, List<CorrectionRange> previousRanges)
    {
        var output = new StringBuilder(text.Length);
        var ranges = new List<CorrectionRange>();
        var sourceAt = 0;
        var rangeIndex = 0;
        foreach (var match in matches)
        {
            CopyUntil(match.Index);
            AddRange(output.Length, match.Text.Length);
            output.Append(match.Text);
            sourceAt = match.Index + match.Length;
        }
        CopyUntil(text.Length);
        return (output.ToString(), ranges);

        void CopyUntil(int end)
        {
            var targetAt = output.Length;
            output.Append(text, sourceAt, end - sourceAt);
            while (rangeIndex < previousRanges.Count)
            {
                var range = previousRanges[rangeIndex];
                var rangeEnd = range.Start + range.Length;
                if (rangeEnd <= sourceAt) { rangeIndex++; continue; }
                if (range.Start >= end) break;
                var start = Math.Max(sourceAt, range.Start);
                AddRange(targetAt + start - sourceAt, Math.Min(end, rangeEnd) - start);
                if (rangeEnd <= end) rangeIndex++; else break;
            }
            sourceAt = end;
        }

        void AddRange(int start, int length)
        {
            if (length <= 0) return;
            if (ranges.Count > 0 && ranges[^1].Start + ranges[^1].Length == start)
                ranges[^1] = ranges[^1] with { Length = ranges[^1].Length + length };
            else ranges.Add(new CorrectionRange(start, length));
        }
    }

    /// <summary>Builds the pattern for one trigger phrase.</summary>
    /// <remarks>
    /// <para>
    /// Parts are joined with <c>[\s\-]*</c> — zero or more spaces or hyphens — which catches
    /// "CloudCode" and "Cloud-Code" alongside the spaced form. A term splits into single
    /// letters instead, because the engine may break it anywhere: "worktree" as "work tree".
    /// An optional "s" or "es" before the end fence catches plurals.
    /// </para>
    /// <para>
    /// The fences are lookarounds on letters and digits rather than <c>\b</c>. <c>\b</c>
    /// treats a trailing hyphen or apostrophe as a boundary and would let a rule bite into a
    /// longer word; requiring that no letter or digit sits on either side is the stricter
    /// guarantee, and it's what keeps "cloud code" off "Cloudflare".
    /// </para>
    /// </remarks>
    private static Rule? MakeRule(string trigger, string replacement, bool splitLetters)
    {
        // NFC here too, matching Apply(): a trigger typed into the UI and one read back from
        // the dictionary file can arrive in different normal forms.
        var parts = trigger
            .Normalize(NormalizationForm.FormC)
            .Trim()
            .Split(PhraseSeparators, StringSplitOptions.RemoveEmptyEntries);
        if (splitLetters) parts = string.Concat(parts).Select(c => c.ToString()).ToArray();

        if (parts.Length == 0) return null;

        var body = string.Join(@"[\s\-]*", parts.Select(Regex.Escape));
        var pattern = $@"(?<![\p{{L}}\p{{N}}]){body}(?<plural>e?s)?(?![\p{{L}}\p{{N}}])";

        try
        {
            var regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout);
            return new Rule(regex, replacement);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    // ---- Engine biasing ----

    /// <summary>
    /// How many phrases to hand the speech engine as context.
    /// </summary>
    /// <remarks>
    /// Deliberately small. These models drift when given a long context list — on quiet or
    /// ambiguous audio they start inventing text from the vocabulary they were primed with,
    /// which is a far worse failure than the misspelling it was meant to fix.
    /// </remarks>
    public const int BiasLimit = 40;

    /// <summary>
    /// The correct spellings — Term words and the <i>write</i> side of corrections — capped
    /// at <see cref="BiasLimit"/>, de-duplicated case-insensitively, in file order.
    /// An optional engine predicate rejects unsupported phrases before applying the cap.
    /// </summary>
    public static IReadOnlyList<string> BiasPhrases(IEnumerable<DictionaryEntry> entries, Func<string, bool>? isSupported = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var phrases = new List<string>();

        foreach (var entry in entries.Where(e => e.IsEnabled))
        {
            var phrase = entry.Write.Trim();
            if (phrase.Length == 0 || (isSupported is not null && !isSupported(phrase)) || !seen.Add(phrase)) continue;
            phrases.Add(phrase);
            if (phrases.Count == BiasLimit) break;
        }

        return phrases;
    }
}
