using System.Globalization;
using System.Text.Json;

namespace Freehand.Evaluation;

/// <param name="Metric">"words" for final-text word errors, "punctuation" for the punctuation error score's numerator.</param>
/// <param name="ErrorRateReduction">Baseline errors minus candidate errors, per reference word, on all paired clips.</param>
/// <param name="Lower">The 2.5th percentile of the error rate reduction over the resamples, by nearest rank.</param>
/// <param name="Upper">The 97.5th percentile, by nearest rank.</param>
internal sealed record BootstrapResult(string Metric, int Clips, int ReferenceWords, double BaselineErrors, double CandidateErrors,
    double RelativeErrorReduction, double ErrorRateReduction, double Lower, double Upper, bool ExcludesZero, int Seed, int Resamples);

/// <summary>
/// Paired clip bootstrap of final-text errors between two benchmark reports on the same clips. Each
/// resample draws clips with replacement and keeps both models' errors on a drawn clip together. With
/// <c>--metric punctuation</c> the errors are each clip's punctuation error score numerator.
/// </summary>
internal static class PairedBootstrap
{
    internal static int Run(string[] args)
    {
        var seed = 20261030;
        var resamples = 10_000;
        var metric = "words";
        var reports = new List<string>();
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--seed": seed = int.Parse(args[++index], CultureInfo.InvariantCulture); break;
                case "--resamples": resamples = int.Parse(args[++index], CultureInfo.InvariantCulture); break;
                case "--metric": metric = args[++index]; break;
                default: reports.Add(args[index]); break;
            }
        }
        if (reports.Count != 2 || metric is not ("words" or "punctuation"))
        {
            Console.Error.WriteLine("Usage: Freehand.Evaluation bootstrap BASELINE-REPORT CANDIDATE-REPORT [--metric words|punctuation] [--seed N] [--resamples N]");
            return 2;
        }
        using var baseline = JsonDocument.Parse(File.ReadAllText(reports[0]));
        using var candidate = JsonDocument.Parse(File.ReadAllText(reports[1]));
        var result = Compare(baseline.RootElement, candidate.RootElement, seed, resamples, metric);
        Console.WriteLine(JsonSerializer.Serialize(result, EvaluationJsonContext.Default.BootstrapResult));
        return 0;
    }

    internal static BootstrapResult Compare(JsonElement baseline, JsonElement candidate, int seed, int resamples, string metric = "words")
    {
        var errors = metric == "punctuation" ? (Func<JsonElement, Dictionary<string, (int Words, double Errors)>>)PunctuationErrors : Errors;
        var before = errors(baseline);
        var after = errors(candidate);
        if (!before.Keys.Order(StringComparer.Ordinal).SequenceEqual(after.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            throw new InvalidDataException("The reports score different clips.");
        var pairs = before.Select(item => (Words: item.Value.Words, Baseline: item.Value.Errors, Candidate: after[item.Key].Errors)).ToArray();
        var random = new Random(seed); // NOSONAR: a fixed seed makes the bootstrap reproducible; this is statistics, not security.
        var reductions = new double[resamples];
        for (var resample = 0; resample < resamples; resample++)
        {
            long words = 0;
            double difference = 0;
            for (var draw = 0; draw < pairs.Length; draw++)
            {
                var pair = pairs[random.Next(pairs.Length)];
                words += pair.Words;
                difference += pair.Baseline - pair.Candidate;
            }
            reductions[resample] = difference / words;
        }
        Array.Sort(reductions);
        var lower = reductions[(int)Math.Ceiling(0.025 * resamples) - 1];
        var upper = reductions[(int)Math.Ceiling(0.975 * resamples) - 1];
        var totalWords = pairs.Sum(pair => pair.Words);
        double baselineErrors = pairs.Sum(pair => pair.Baseline), candidateErrors = pairs.Sum(pair => pair.Candidate);
        return new BootstrapResult(metric, pairs.Length, totalWords, baselineErrors, candidateErrors,
            (baselineErrors - candidateErrors) / baselineErrors, (baselineErrors - candidateErrors) / totalWords,
            lower, upper, lower > 0 || upper < 0, seed, resamples);
    }

    /// <summary>Final-text errors per spoken clip. Silence clips carry no word score and are left out.</summary>
    private static Dictionary<string, (int Words, double Errors)> Errors(JsonElement report) =>
        report.GetProperty("Accuracy").GetProperty("Clips").EnumerateArray()
            .Where(clip => clip.TryGetProperty("Final", out _))
            .ToDictionary(clip => clip.GetProperty("Id").GetString()!, clip =>
            {
                var final = clip.GetProperty("Final");
                return (final.GetProperty("ReferenceWords").GetInt32(),
                    (double)(final.GetProperty("Substitutions").GetInt32() + final.GetProperty("Deletions").GetInt32() + final.GetProperty("Insertions").GetInt32()));
            }, StringComparer.Ordinal);

    /// <summary>The final text's punctuation error score numerator and reference words per spoken clip.</summary>
    private static Dictionary<string, (int Words, double Errors)> PunctuationErrors(JsonElement report) =>
        report.GetProperty("Punctuation").GetProperty("Clips").EnumerateArray()
            .ToDictionary(clip => clip.GetProperty("Id").GetString()!, clip =>
            {
                var final = clip.GetProperty("Final");
                return (final.GetProperty("referenceWords").GetInt32(), final.GetProperty("numerator").GetDouble());
            }, StringComparer.Ordinal);
}
