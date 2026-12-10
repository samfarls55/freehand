using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Freehand.Core;

namespace Freehand.Evaluation;

/// <summary>A text replay's report: the benchmark's accuracy and punctuation sections, without performance.</summary>
internal sealed record ReplayTextReport(DateTimeOffset At, string Split, string TestSet, ManifestFile[] Manifests, string Pieces, string PiecesSha256,
    int Reproduced, AccuracyPhase Accuracy, PunctuationPhase? Punctuation);

/// <summary>
/// Replays the text stages on a piece cache from <c>benchmark --include-text</c>: the pieces are joined, finished with an
/// empty dictionary and cleanup on, then scored for words and punctuation. The speech model never runs, so a text
/// change is measured in seconds.
/// </summary>
internal static class ReplayText
{
    internal static async Task<int> RunAsync(string[] args)
    {
        string? pieces = null, testSet = null, output = null, python = null;
        var split = "tuning";
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--test-set": testSet = Path.GetFullPath(args[++index]); break;
                case "--split": split = args[++index]; break;
                case "--output": output = Path.GetFullPath(args[++index]); break;
                case "--python": python = args[++index]; break;
                case "--punctuation-threshold": CleanupTagger.PunctuationThreshold = float.Parse(args[++index], CultureInfo.InvariantCulture); break;
                default: pieces = Path.GetFullPath(args[index]); break;
            }
        }
        if (pieces is null || testSet is null || output is null || python is null || split is not ("tuning" or "held-out")) // NOSONAR: each is set by its own argument
        {
            await Console.Error.WriteLineAsync("Usage: Freehand.Evaluation replay-text PIECES.jsonl --test-set DIR --split tuning|held-out --output DIR --python PYTHON [--punctuation-threshold T]").ConfigureAwait(false);
            return 2;
        }
        Directory.CreateDirectory(output);
        var manifest = Path.Combine(testSet, split == "tuning" ? "manifest.json" : "manifest-heldout.json");
        Clip[] clips;
        using (var document = JsonDocument.Parse(await File.ReadAllTextAsync(manifest).ConfigureAwait(false)))
            clips = Program.ReadManifest(document.RootElement, testSet);
        var lines = (await File.ReadAllLinesAsync(pieces).ConfigureAwait(false))
            .Where(line => line.Length > 0)
            .Select(line => JsonSerializer.Deserialize(line, PieceCacheJsonContext.Default.PieceCacheLine)!)
            .ToDictionary(line => line.Id, StringComparer.Ordinal);
        var missing = clips.Where(clip => !lines.ContainsKey(clip.Id)).Select(clip => clip.Id).ToArray();
        if (missing.Length > 0) throw new InvalidDataException("The piece cache has no line for " + string.Join(", ", missing.Take(5)));

        var reproduced = 0;
        var replays = clips.Select(clip =>
        {
            var line = lines[clip.Id];
            var raw = SpeechPauses.Join(line.Pieces.Select(piece => (piece.Text, piece.IsBridge)));
            // The engine delivers nothing when the model heard nothing.
            var final = string.IsNullOrWhiteSpace(raw) ? string.Empty : TranscriptFinishing.Finish(raw, [], cleanupEnabled: true).Text;
            if (raw == line.Raw && final == line.Final) reproduced++;
            return (clip, line.AudioSeconds, new Benchmark.Replay(raw, final, 1, null, null));
        }).ToArray();

        var options = new BenchmarkOptions(testSet, output)
        {
            IncludeText = true,
            Punctuation = new FrozenPunctuationScorer(python, Path.Combine(AppContext.BaseDirectory, "score_punctuation.py"), output, keepText: true),
        };
        var scorer = new FrozenScorer(python, Path.Combine(AppContext.BaseDirectory, "score_reports.py"), output, keepText: true);
        var (accuracy, punctuation) = await Benchmark.ScoreAsync(replays, scorer, options, CancellationToken.None).ConfigureAwait(false);
        var report = new ReplayTextReport(DateTimeOffset.UtcNow, split, testSet, [new ManifestFile(manifest, Sha256(manifest))], pieces, Sha256(pieces),
            reproduced, accuracy, punctuation);
        var reportPath = Path.Combine(output, "report.json");
        await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report, EvaluationJsonContext.Default.ReplayTextReport)).ConfigureAwait(false);

        var table = new StringBuilder();
        table.AppendLine(CultureInfo.InvariantCulture, $"Replayed {clips.Length} clips; raw and final text match the piece cache on {reproduced}.");
        table.AppendLine(CultureInfo.InvariantCulture,
            $"Word accuracy: final {accuracy.Overall.Final.Accuracy?.ToString("P2", CultureInfo.InvariantCulture)}, raw {accuracy.Overall.Raw.Accuracy?.ToString("P2", CultureInfo.InvariantCulture)}");
        if (punctuation is not null) table.Append(Punctuation.Table(punctuation));
        table.AppendLine("Report: " + reportPath);
        await Console.Out.WriteAsync(table).ConfigureAwait(false);
        return 0;
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
