using System.Globalization;
using System.Text.Json;

namespace Freehand.Evaluation;

/// <param name="ErrorRateReduction">Baseline errors minus candidate errors, per reference word, on all paired clips.</param>
/// <param name="Lower">The 2.5th percentile of the error rate reduction over the resamples, by nearest rank.</param>
/// <param name="Upper">The 97.5th percentile, by nearest rank.</param>
internal sealed record BootstrapResult(int Clips, int ReferenceWords, int BaselineErrors, int CandidateErrors,
    double RelativeErrorReduction, double ErrorRateReduction, double Lower, double Upper, bool ExcludesZero, int Seed, int Resamples);

/// <summary>
/// Paired clip bootstrap of final-text errors between two benchmark reports on the same clips. Each
/// resample draws clips with replacement and keeps both models' errors on a drawn clip together.
/// </summary>
internal static class PairedBootstrap
{
    internal static int Run(string[] args)
    {
        var seed = 20261030;
        var resamples = 10_000;
        var reports = new List<string>();
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--seed": seed = int.Parse(args[++index], CultureInfo.InvariantCulture); break;
                case "--resamples": resamples = int.Parse(args[++index], CultureInfo.InvariantCulture); break;
                default: reports.Add(args[index]); break;
            }
        }
        if (reports.Count != 2)
        {
            Console.Error.WriteLine("Usage: Freehand.Evaluation bootstrap BASELINE-REPORT CANDIDATE-REPORT [--seed N] [--resamples N]");
            return 2;
        }
        using var baseline = JsonDocument.Parse(File.ReadAllText(reports[0]));
        using var candidate = JsonDocument.Parse(File.ReadAllText(reports[1]));
        var result = Compare(baseline.RootElement, candidate.RootElement, seed, resamples);
        Console.WriteLine(JsonSerializer.Serialize(result, EvaluationJsonContext.Default.BootstrapResult));
        return 0;
    }

    internal static BootstrapResult Compare(JsonElement baseline, JsonElement candidate, int seed, int resamples)
    {
        var before = Errors(baseline);
        var after = Errors(candidate);
        if (!before.Keys.Order(StringComparer.Ordinal).SequenceEqual(after.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            throw new InvalidDataException("The reports score different clips.");
        var pairs = before.Select(item => (Words: item.Value.Words, Baseline: item.Value.Errors, Candidate: after[item.Key].Errors)).ToArray();
        var random = new Random(seed); // NOSONAR: a fixed seed makes the bootstrap reproducible; this is statistics, not security.
        var reductions = new double[resamples];
        for (var resample = 0; resample < resamples; resample++)
        {
            long words = 0, difference = 0;
            for (var draw = 0; draw < pairs.Length; draw++)
            {
                var pair = pairs[random.Next(pairs.Length)];
                words += pair.Words;
                difference += pair.Baseline - pair.Candidate;
            }
            reductions[resample] = (double)difference / words;
        }
        Array.Sort(reductions);
        var lower = reductions[(int)Math.Ceiling(0.025 * resamples) - 1];
        var upper = reductions[(int)Math.Ceiling(0.975 * resamples) - 1];
        int totalWords = pairs.Sum(pair => pair.Words), baselineErrors = pairs.Sum(pair => pair.Baseline), candidateErrors = pairs.Sum(pair => pair.Candidate);
        return new BootstrapResult(pairs.Length, totalWords, baselineErrors, candidateErrors,
            (double)(baselineErrors - candidateErrors) / baselineErrors, (double)(baselineErrors - candidateErrors) / totalWords,
            lower, upper, lower > 0 || upper < 0, seed, resamples);
    }

    /// <summary>Final-text errors per spoken clip. Silence clips carry no word score and are left out.</summary>
    private static Dictionary<string, (int Words, int Errors)> Errors(JsonElement report) =>
        report.GetProperty("Accuracy").GetProperty("Clips").EnumerateArray()
            .Where(clip => clip.TryGetProperty("Final", out _))
            .ToDictionary(clip => clip.GetProperty("Id").GetString()!, clip =>
            {
                var final = clip.GetProperty("Final");
                return (final.GetProperty("ReferenceWords").GetInt32(),
                    final.GetProperty("Substitutions").GetInt32() + final.GetProperty("Deletions").GetInt32() + final.GetProperty("Insertions").GetInt32());
            }, StringComparer.Ordinal);
}
