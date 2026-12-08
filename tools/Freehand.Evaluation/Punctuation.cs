using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Freehand.Evaluation;

/// <summary>Scores sentence breaks, commas and capitals in text pairs. It reports; it never gates.</summary>
internal interface IPunctuationScorer
{
    Task<PunctuationScores> ScoreAsync(string label, IReadOnlyList<(string Reference, string Actual, double Seconds)> pairs, CancellationToken cancellationToken);
}

/// <summary>Totals over all pairs, then one result per pair in input order, as the scorer wrote them.</summary>
internal sealed record PunctuationScores(string Metric, JsonElement Provenance, JsonElement Total, JsonElement[] Trials);

/// <summary>The punctuation of raw and final text, overall and per clip.</summary>
internal sealed record PunctuationPhase(string Metric, JsonElement Provenance, JsonElement Raw, JsonElement Final, PunctuationClip[] Clips);

internal sealed record PunctuationClip(string Id, JsonElement Raw, JsonElement Final);

/// <summary>
/// Runs the repository's frozen punctuation scorer, <c>score_punctuation.py</c>. Its input holds transcript text,
/// so it is deleted after scoring unless text was requested.
/// </summary>
internal sealed class FrozenPunctuationScorer(string python, string script, string directory, bool keepText) : IPunctuationScorer
{
    public async Task<PunctuationScores> ScoreAsync(string label, IReadOnlyList<(string Reference, string Actual, double Seconds)> pairs,
        CancellationToken cancellationToken)
    {
        var input = Path.Combine(directory, "punctuation-" + label + "-input.json");
        var output = Path.Combine(directory, "punctuation-" + label + ".json");
        try
        {
            await using (var stream = File.Create(input))
            await using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteStartArray("Trials");
                for (var index = 0; index < pairs.Count; index++)
                {
                    writer.WriteStartObject();
                    writer.WriteString("Id", index.ToString(CultureInfo.InvariantCulture));
                    writer.WriteString("Reference", pairs[index].Reference);
                    writer.WriteString("Text", pairs[index].Actual);
                    writer.WriteNumber("Seconds", pairs[index].Seconds);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            var start = new ProcessStartInfo(python)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            foreach (var argument in new[] { script, input, "--output", output }) start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new IOException("The punctuation scorer did not start.");
            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            await stdout.ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException("The punctuation scorer failed: " + await stderr.ConfigureAwait(false));
        }
        finally
        {
            if (!keepText) File.Delete(input);
        }
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(output, cancellationToken).ConfigureAwait(false));
        var root = document.RootElement;
        var trials = root.GetProperty("trials").EnumerateArray().Select(trial => trial.Clone()).ToArray();
        if (trials.Length != pairs.Count) throw new InvalidDataException("The punctuation scorer returned a different number of scores.");
        var provenance = root.GetProperty("provenance").Clone();
        return new PunctuationScores(provenance.GetProperty("metric").GetString()!, provenance, root.GetProperty("total").Clone(), trials);
    }
}

internal static class Punctuation
{
    internal static async Task<PunctuationPhase> ScoreAsync(IPunctuationScorer scorer, (string Id, string Reference, string Wanted, string Raw, string Final, double Seconds)[] clips,
        CancellationToken cancellationToken)
    {
        var raw = await scorer.ScoreAsync("raw", clips.Select(clip => (clip.Reference, clip.Raw, clip.Seconds)).ToArray(), cancellationToken).ConfigureAwait(false);
        var final = await scorer.ScoreAsync("final", clips.Select(clip => (clip.Wanted, clip.Final, clip.Seconds)).ToArray(), cancellationToken).ConfigureAwait(false);
        return new PunctuationPhase(final.Metric, final.Provenance, raw.Total, final.Total,
            clips.Select((clip, index) => new PunctuationClip(clip.Id, raw.Trials[index], final.Trials[index])).ToArray());
    }

    internal static StringBuilder Table(PunctuationPhase phase)
    {
        var table = new StringBuilder();
        table.AppendLine(CultureInfo.InvariantCulture, $"Punctuation, {phase.Clips.Length} clips, {phase.Metric} (reported, not gated)");
        table.AppendLine(CultureInfo.InvariantCulture,
            $"{"text",-6} {"PES",7} {"false/100",10} {"missed/100",11} {"break F1",9} {"comma F1",9} {"long clips w/ false break",26}");
        foreach (var (name, total) in new[] { ("raw", phase.Raw), ("final", phase.Final) })
            table.AppendLine(CultureInfo.InvariantCulture,
                $"{name,-6} {Number(total, "PES"),7} {Number(total, "falseBreaksPer100"),10} {Number(total, "missedBreaksPer100"),11} {Number(total, "breakF1", 3),9} {Number(total, "commaF1", 3),9} {Share(total),26}");
        return table;
    }

    private static string Number(JsonElement total, string name, int digits = 2) =>
        total.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble().ToString("F" + digits, CultureInfo.InvariantCulture) : "n/a";

    private static string Share(JsonElement total) =>
        total.GetProperty("clipsWithFalseBreak").ValueKind == JsonValueKind.Number
            ? $"{total.GetProperty("clipsWithFalseBreak").GetDouble().ToString("P1", CultureInfo.InvariantCulture)} of {total.GetProperty("longClips").GetInt32()}"
            : "n/a";
}
