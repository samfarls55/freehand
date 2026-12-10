using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Freehand.Abstractions;
using Freehand.Core;
using Freehand.Dictionary;
using Freehand.Speech;

namespace Freehand.Evaluation;

/// <summary>Which recorder manifest the benchmark replays.</summary>
internal enum Split { Tuning, HeldOut, All }

internal sealed record BenchmarkOptions(string TestSet, string Output)
{
    public Split Split { get; init; } = Split.Tuning;
    public bool IncludeText { get; init; }
    public TimeSpan CompletionTimeout { get; init; } = TimeSpan.FromSeconds(180);
    public SpeechBuild? Speech { get; init; }
    public Reserves Reserves { get; init; } = new(0, 0, "none", "none", "No reserves given.");
    /// <summary>Replays every clip at recording speed instead of the default subset.</summary>
    public bool FullLatency { get; init; }
    /// <summary>Skips the replay at recording speed, for quick setting sweeps. No latency class is gated.</summary>
    public bool AccuracyOnly { get; init; }
    public bool RecordingSpeed { get; init; } = true;
    public bool GpuModel { get; init; }
    /// <summary>The longest segment the engine sends to the speech model while recording continues.</summary>
    public int MaxSegmentSeconds { get; init; } = AudioSegmenter.MaxSegmentSeconds;
    /// <summary>A dictionary file whose terms bias recognition and whose corrections apply, as in the app. None by default.</summary>
    public string? Dictionary { get; init; }
    public IMemoryProbe Memory { get; init; } = new ProcessMemoryProbe(() => null, gpu: null);
    public RunConditions? Conditions { get; init; }
    /// <summary>An earlier benchmark report to compare this run with.</summary>
    public string? Baseline { get; init; }
    /// <summary>Scores punctuation of raw and final text when given. It reports and never gates.</summary>
    public IPunctuationScorer? Punctuation { get; init; }
}

/// <summary>The exit code, and the report path unless the run was refused before it started.</summary>
internal sealed record BenchmarkOutcome(int ExitCode, string? ReportPath);

/// <summary>Scores reference and actual text pairs with a content-preserving metric.</summary>
internal interface IContentScorer
{
    Task<ContentScores> ScoreAsync(string label, IReadOnlyList<(string Reference, string Actual)> pairs, CancellationToken cancellationToken);
}

internal sealed record ContentScores(string Metric, JsonElement? Provenance, WordScore[] Scores);

/// <summary>
/// The headless benchmark. It replays the own-voice test set through the real dictation engine with
/// replayed capture, a scripted key and counted delivery, so nothing reaches the desktop. Each phase
/// adds its section and gates to the report.
/// </summary>
internal static class Benchmark
{
    internal const double AccuracyTarget = 0.995;
    internal static string DefaultTestSet => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Freehand", "test-set");

    internal static async Task<int> MainAsync(string[] args)
    {
        string? app = null, model = null, python = null, output = null, baseline = null, manifestPath = null, dictionary = null;
        int? maxSegmentSeconds = null;
        var testSet = DefaultTestSet;
        var split = Split.Tuning;
        var includeText = false;
        var full = false;
        var accuracyOnly = false;
        var timeoutSeconds = 180;
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--app": app = Path.GetFullPath(args[++index]); break;
                case "--model": model = Path.GetFullPath(args[++index]); break;
                case "--model-manifest": manifestPath = Path.GetFullPath(args[++index]); break;
                case "--max-segment-seconds": maxSegmentSeconds = int.Parse(args[++index], CultureInfo.InvariantCulture); break;
                case "--dictionary": dictionary = Path.GetFullPath(args[++index]); break;
                case "--python": python = args[++index]; break;
                case "--output": output = Path.GetFullPath(args[++index]); break;
                case "--test-set": testSet = Path.GetFullPath(args[++index]); break;
                case "--split": split = ParseSplit(args[++index]); break;
                case "--include-text": includeText = true; break;
                case "--full": full = true; break;
                case "--accuracy-only": accuracyOnly = true; break;
                case "--compare": baseline = Path.GetFullPath(args[++index]); break;
                case "--completion-timeout-seconds": timeoutSeconds = int.Parse(args[++index], CultureInfo.InvariantCulture); break;
                default: throw new ArgumentException("Unknown benchmark option: " + args[index]);
            }
        }
        if (app is null || model is null || python is null || output is null)
        {
            await Console.Error.WriteLineAsync("Usage: Freehand.Evaluation benchmark --app APP --model MODEL --python PYTHON --output DIR [--model-manifest FILE] [--max-segment-seconds N] [--dictionary FILE] [--test-set DIR] [--split tuning|held-out|all] [--include-text] [--full] [--accuracy-only] [--completion-timeout-seconds N] [--compare EARLIER-REPORT]");
            return 2;
        }
        if (timeoutSeconds is < 1 or > 300) throw new ArgumentException("Completion timeout must be 1-300 seconds.");
        if (!File.Exists(app)) throw new FileNotFoundException("Worker executable missing", app);
        var manifest = manifestPath is null ? ModelResolver.CpuModel : ModelManifest.Read(manifestPath);
        var segmentSeconds = maxSegmentSeconds ?? manifest.PreferredMaxSegmentSeconds;
        if (segmentSeconds is < 1 or > AudioSegmenter.SegmentCeilingSeconds) throw new ArgumentException("Maximum segment length must be 1-60 seconds.");
        var conditions = RunConditions.Read(app, manifest, segmentSeconds);
        var run = Path.Combine(output, DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + SplitName(split));
        Directory.CreateDirectory(run);
        using var models = new ModelResolver(model, cacheDirectory: Path.Combine(run, "verification"), manifest: manifest);
        var launcher = new ExecutableLauncher(app, Path.Combine(run, "worker-profile"), portableWorker: false);
        await using var speech = new SpeechWorkerClient(launcher, models, new WorkerOptions { PrepareWhileActive = manifest.UsesGpu });
        speech.SetIdleTimeout(Timeout.InfiniteTimeSpan);
        using var gpu = Performance.CreateGpuMemoryReader(Path.GetDirectoryName(app)!);
        var scorer = new FrozenScorer(python, Path.Combine(AppContext.BaseDirectory, "score_reports.py"), run, includeText);
        var punctuation = new FrozenPunctuationScorer(python, Path.Combine(AppContext.BaseDirectory, "score_punctuation.py"), run, includeText);
        var options = new BenchmarkOptions(testSet, run)
        {
            Split = split, IncludeText = includeText, CompletionTimeout = TimeSpan.FromSeconds(timeoutSeconds),
            Speech = new SpeechBuild(app, Sha256(app), model), Conditions = conditions, Baseline = baseline,
            Reserves = Reserves.Load(Path.Combine(AppContext.BaseDirectory, "reserves.json")),
            FullLatency = full,
            AccuracyOnly = accuracyOnly,
            GpuModel = manifest.UsesGpu,
            MaxSegmentSeconds = segmentSeconds,
            Dictionary = dictionary,
            Punctuation = punctuation,
            Memory = new ProcessMemoryProbe(() => speech.WorkerId, gpu),
        };
        return (await RunAsync(options, speech, scorer, Console.Out).ConfigureAwait(false)).ExitCode;
    }

    internal static async Task<BenchmarkOutcome> RunAsync(BenchmarkOptions options, ISpeechSession speech, IContentScorer scorer,
        TextWriter console, CancellationToken cancellationToken = default)
    {
        string[] names = options.Split switch
        {
            Split.Tuning => ["manifest.json"],
            Split.HeldOut => ["manifest-heldout.json"],
            _ => ["manifest.json", "manifest-heldout.json"],
        };
        var manifests = names.Select(name => Path.Combine(options.TestSet, name)).ToArray();
        var clips = manifests.SelectMany(path =>
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return Program.ReadManifest(document.RootElement, options.TestSet);
        }).ToArray();
        var manifestFiles = manifests.Select(path => new ManifestFile(path, Sha256(path))).ToArray();
        using var earlier = options.Baseline is null ? null : JsonDocument.Parse(await File.ReadAllTextAsync(options.Baseline, cancellationToken).ConfigureAwait(false));
        var refusal = earlier is null ? null : Comparison.Refusal(options.Baseline!, earlier.RootElement, SplitName(options.Split), manifestFiles);
        if (refusal is not null)
        {
            await console.WriteLineAsync(refusal).ConfigureAwait(false);
            return new BenchmarkOutcome(2, null);
        }
        Directory.CreateDirectory(options.Output);
        List<DictionaryEntry> dictionary = options.Dictionary is null ? [] : DictionaryFile.Parse(await File.ReadAllTextAsync(options.Dictionary, cancellationToken).ConfigureAwait(false));

        await using var memory = new MemorySampler(options.Memory);
        var loadStarted = Stopwatch.GetTimestamp();
        string? loadFailure;
        try { loadFailure = await speech.LoadAsync(cancellationToken).ConfigureAwait(false) ? null : "the model files are missing or damaged."; }
        catch (Exception e) when (e is IOException or InvalidDataException or TimeoutException) { loadFailure = e.Message; }
        if (loadFailure is not null)
        {
            await console.WriteLineAsync("The speech model did not load: " + loadFailure).ConfigureAwait(false);
            return new BenchmarkOutcome(1, null);
        }
        var initialLoadMilliseconds = Stopwatch.GetElapsedTime(loadStarted).TotalMilliseconds;

        var failures = new List<string>();
        var (accuracy, punctuation) = await AccuracyAsync(clips, speech, scorer, options, dictionary, failures, cancellationToken).ConfigureAwait(false);
        var (latency, latencyTrials) = await Performance.LatencyAsync(
            clips.Zip(accuracy.Clips, (clip, result) => (clip, result.AudioSeconds)).ToArray(), speech, options, dictionary, failures).ConfigureAwait(false);
        var performance = new PerformancePhase(options.RecordingSpeed ? "recording-speed replay" : "accelerated replay", options.FullLatency,
            options.AccuracyOnly, options.Reserves, latency, await memory.StopAsync(options.GpuModel, options.Reserves.InterfaceAllowanceBytes).ConfigureAwait(false), latencyTrials);
        Gate[] gates = [new("accuracy", ">=", AccuracyTarget, accuracy.Overall.Final.Accuracy, accuracy.Overall.Passed), .. Performance.Gates(performance)];
        gates = options.Conditions?.MarkNotCounted(gates) ?? gates;
        var passed = failures.Count == 0 && RunConditions.Passed(gates);
        var report = new BenchmarkReport(DateTimeOffset.UtcNow, SplitName(options.Split), options.TestSet,
            manifestFiles, options.Speech, options.MaxSegmentSeconds, initialLoadMilliseconds,
            accuracy, gates, failures.ToArray(), passed)
        {
            Conditions = options.Conditions, Performance = performance, Warnings = Performance.Warnings(performance), Punctuation = punctuation,
            Dictionary = options.Dictionary is null ? null : new DictionaryUsed(options.Dictionary, Sha256(options.Dictionary), dictionary.Count),
        };
        if (earlier is not null)
            report = report with { Comparison = Comparison.Of(options.Baseline!, earlier.RootElement,
                JsonSerializer.SerializeToElement(report, EvaluationJsonContext.Default.BenchmarkReport)) };
        var reportPath = Path.Combine(options.Output, "report.json");
        await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report, EvaluationJsonContext.Default.BenchmarkReport), cancellationToken).ConfigureAwait(false);
        await console.WriteAsync(report.Conditions?.Line() + Table(report).Append(report.Comparison?.Table()).AppendLine("Report: " + reportPath)).ConfigureAwait(false);
        return new BenchmarkOutcome(passed ? 0 : 1, reportPath);
    }

    private static async Task<(AccuracyPhase, PunctuationPhase?)> AccuracyAsync(Clip[] clips, ISpeechSession speech, IContentScorer scorer,
        BenchmarkOptions options, IReadOnlyList<DictionaryEntry> dictionary, List<string> failures, CancellationToken cancellationToken)
    {
        var replays = new List<(Clip Clip, double AudioSeconds, Replay Replay)>();
        foreach (var clip in clips)
        {
            var samples = Program.ReadWave(clip.AudioPath);
            var replay = await ReplayAsync(samples, speech, realtime: false, options, dictionary).ConfigureAwait(false);
            if (replay.Failure is not null) failures.Add(clip.Id + ": " + replay.Failure);
            if (IsSilence(clip) && replay.Final.Length > 0) failures.Add(clip.Id + ": silence produced text");
            replays.Add((clip, samples.Length / 16000d, replay));
        }
        if (options.IncludeText)
            await File.WriteAllLinesAsync(Path.Combine(options.Output, "pieces.jsonl"), replays.Select(item => JsonSerializer.Serialize(
                new PieceCacheLine(item.Clip.Id, item.AudioSeconds, item.Replay.Pieces.Select(piece => new PieceText(piece.Text, piece.IsBridge)).ToArray(),
                    item.Replay.Raw, item.Replay.Final), PieceCacheJsonContext.Default.PieceCacheLine)), cancellationToken).ConfigureAwait(false);
        return await ScoreAsync(replays, scorer, options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Scores replayed clips for words and punctuation. Silence clips are left out of both.</summary>
    internal static async Task<(AccuracyPhase, PunctuationPhase?)> ScoreAsync(IReadOnlyList<(Clip Clip, double AudioSeconds, Replay Replay)> replays,
        IContentScorer scorer, BenchmarkOptions options, CancellationToken cancellationToken)
    {
        var spoken = replays.Where(item => !IsSilence(item.Clip)).ToArray();
        var raw = await scorer.ScoreAsync("raw", spoken.Select(item => (item.Clip.Reference, item.Replay.Raw)).ToArray(), cancellationToken).ConfigureAwait(false);
        var final = await scorer.ScoreAsync("final", spoken.Select(item => (Wanted(item.Clip), item.Replay.Final)).ToArray(), cancellationToken).ConfigureAwait(false);
        var scored = spoken.Select((item, index) => (item.Clip, Final: final.Scores[index], Raw: raw.Scores[index])).ToArray();
        var categories = scored.GroupBy(item => Category(item.Clip), StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => Summarize(group.Key, group.Select(item => (item.Final, item.Raw)).ToArray())).ToArray();
        var scoresById = scored.ToDictionary(item => item.Clip.Id, item => item);
        var results = replays.Select(item =>
        {
            scoresById.TryGetValue(item.Clip.Id, out var score);
            var silence = IsSilence(item.Clip);
            return new ClipAccuracy(item.Clip.Id, Category(item.Clip), item.AudioSeconds, silence ? null : score.Final, silence ? null : score.Raw,
                item.Replay.Deliveries, item.Replay.CompleteMilliseconds, item.Replay.Failure)
            {
                Reference = options.IncludeText ? item.Clip.Reference : null,
                WantedText = options.IncludeText ? Wanted(item.Clip) : null,
                RawText = options.IncludeText ? item.Replay.Raw : null,
                FinalText = options.IncludeText ? item.Replay.Final : null,
            };
        }).ToArray();
        var punctuation = options.Punctuation is null ? null : await Punctuation.ScoreAsync(options.Punctuation,
            spoken.Select(item => (item.Clip.Id, item.Clip.Reference, Wanted(item.Clip), item.Replay.Raw, item.Replay.Final, item.AudioSeconds)).ToArray(),
            cancellationToken).ConfigureAwait(false);
        return (new AccuracyPhase(final.Metric, final.Provenance, "accelerated accuracy replay",
            Summarize("overall", scored.Select(item => (item.Final, item.Raw)).ToArray()), categories, results), punctuation);
    }

    internal sealed record Replay(string Raw, string Final, int Deliveries, double? CompleteMilliseconds, string? Failure)
    {
        /// <summary>What the speech model returned for each piece, before the pieces were joined.</summary>
        public IReadOnlyList<(string Text, bool IsBridge)> Pieces { get; init; } = [];
    }

    /// <summary>Replays one recording through a fresh engine: scripted key press, replayed capture, key release, counted delivery.</summary>
    internal static async Task<Replay> ReplayAsync(float[] samples, ISpeechSession speech, bool realtime, BenchmarkOptions options,
        IReadOnlyList<DictionaryEntry> dictionary)
    {
        var observed = new ObservedTranscriber(speech);
        // The engine's own transcript before correction: it calls the model for bridges between segments too.
        var raw = string.Empty;
        IReadOnlyList<(string Text, bool IsBridge)> pieces = [];
        var key = new ScriptedKey();
        var capture = new ReplayCapture(samples, realtime);
        var injector = new CountingInjector();
        var completed = new TaskCompletionSource<DictationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var engine = new DictationEngine(capture, key, observed, injector, () => dictionary,
            options: new DictationOptions { MaxSegmentSeconds = options.MaxSegmentSeconds },
            recorded: (_, _, _, speechText, _) => raw = speechText) { PiecesDecoded = decoded => pieces = decoded };
        engine.Completed += (_, result) => completed.TrySetResult(result);
        key.Press();
        await capture.Ready.Task.WaitAsync(TimeSpan.FromMinutes(11)).ConfigureAwait(false);
        key.Release();
        var (result, failure) = await Program.WaitForCompletionAsync(engine, completed.Task, options.CompletionTimeout).ConfigureAwait(false);
        if (failure is null && result is not null && injector.Count != 1) failure = "wrong delivery count";
        return new Replay(raw, result?.Text ?? string.Empty, injector.Count,
            result?.ProcessingTime.TotalMilliseconds, failure) { Pieces = pieces };
    }

    private static CategoryAccuracy Summarize(string category, (WordScore Final, WordScore Raw)[] scores)
    {
        var final = Program.Aggregate(scores.Select(score => score.Final));
        return new CategoryAccuracy(category, scores.Length, final, Program.Aggregate(scores.Select(score => score.Raw)),
            final.Accuracy >= AccuracyTarget);
    }

    internal static bool IsSilence(Clip clip) => string.IsNullOrWhiteSpace(clip.Reference);
    internal static string Wanted(Clip clip) => clip.CleanedReference ?? clip.Reference;
    private static string Category(Clip clip) => clip.Category ?? "uncategorized";

    private static Split ParseSplit(string value) => value switch
    {
        "tuning" => Split.Tuning,
        "held-out" => Split.HeldOut,
        "all" => Split.All,
        _ => throw new ArgumentException("Split must be tuning, held-out or all."),
    };

    private static string SplitName(Split split) => split switch { Split.Tuning => "tuning", Split.HeldOut => "held-out", _ => "all" };

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static StringBuilder Table(BenchmarkReport report)
    {
        var table = new StringBuilder();
        var accuracy = report.Accuracy;
        table.AppendLine(CultureInfo.InvariantCulture, $"Accuracy, {report.Split} split, {accuracy.Clips.Length} clips, {accuracy.Metric}");
        table.AppendLine(CultureInfo.InvariantCulture, $"{"category",-16} {"clips",5} {"words",6} {"final",8} {"raw",8}  target {AccuracyTarget:P1}");
        foreach (var row in accuracy.Categories.Append(accuracy.Overall))
            table.AppendLine(CultureInfo.InvariantCulture,
                $"{row.Category,-16} {row.Clips,5} {row.Final.ReferenceWords,6} {Percent(row.Final.Accuracy),8} {Percent(row.Raw.Accuracy),8}  {(row.Passed ? "pass" : "FAIL")}");
        var silence = accuracy.Clips.Where(clip => clip.Final is null).ToArray();
        table.AppendLine(CultureInfo.InvariantCulture,
            $"silence          {silence.Length,5} clips, {silence.Count(clip => clip.Deliveries > 0)} produced text");
        if (report.Punctuation is not null) table.Append(Punctuation.Table(report.Punctuation));
        table.Append(Performance.Table(report.Performance));
        foreach (var warning in report.Warnings) table.AppendLine("Warning: " + warning);
        foreach (var gate in report.Gates)
            table.AppendLine(CultureInfo.InvariantCulture,
                $"Gate {gate.Name} {gate.Rule} {gate.Limit}: {(gate.Passed ? "pass" : "FAIL")}{(gate.NotCounted is null ? "" : ", not counted: " + gate.NotCounted)}");
        foreach (var failure in report.Failures) table.AppendLine("Failure: " + failure);
        table.AppendLine(report.Passed ? "Benchmark passed." : "Benchmark failed.");
        return table;
    }

    private static string Percent(double? value) => value is null ? "n/a" : value.Value.ToString("P2", CultureInfo.InvariantCulture);
}

/// <summary>
/// Runs the repository's frozen Python scorer, <c>score_reports.py</c>, on text pairs. Its input holds
/// transcript text, so it is deleted after scoring unless text was requested.
/// </summary>
internal sealed class FrozenScorer(string python, string script, string directory, bool keepText) : IContentScorer
{
    public async Task<ContentScores> ScoreAsync(string label, IReadOnlyList<(string Reference, string Actual)> pairs, CancellationToken cancellationToken)
    {
        var input = Path.Combine(directory, "scorer-" + label + "-input.json");
        var output = Path.Combine(directory, "scorer-" + label + ".json");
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
            using var process = Process.Start(start) ?? throw new IOException("The scorer did not start.");
            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            await stdout.ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException("The frozen scorer failed: " + await stderr.ConfigureAwait(false));
        }
        finally
        {
            if (!keepText) File.Delete(input);
        }
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(output, cancellationToken).ConfigureAwait(false));
        var provenance = document.RootElement.GetProperty("provenance");
        var scores = document.RootElement.GetProperty("reports")[0].GetProperty("trials").EnumerateArray().Select(trial =>
        {
            var normalized = trial.GetProperty("normalized");
            return new WordScore(normalized.GetProperty("referenceWords").GetInt32(), normalized.GetProperty("substitutions").GetInt32(),
                normalized.GetProperty("deletions").GetInt32(), normalized.GetProperty("insertions").GetInt32());
        }).ToArray();
        if (scores.Length != pairs.Count) throw new InvalidDataException("The frozen scorer returned a different number of scores.");
        return new ContentScores(provenance.GetProperty("metric").GetString()!, provenance.Clone(), scores);
    }
}

/// <summary>One clip of the piece cache: what the speech model returned for every piece, and the texts made from them.</summary>
internal sealed record PieceCacheLine(string Id, double AudioSeconds, PieceText[] Pieces, string Raw, string Final);
internal sealed record PieceText(string Text, bool IsBridge);

internal sealed record SpeechBuild(string Executable, string ExecutableSha256, string ModelDirectory);
internal sealed record ManifestFile(string Path, string Sha256);
internal sealed record DictionaryUsed(string Path, string Sha256, int Entries);
internal sealed record Gate(string Name, string Rule, double Limit, double? Measured, bool Passed)
{
    /// <summary>Why this result does not count toward the targets, when it does not.</summary>
    public string? NotCounted { get; init; }
}
internal sealed record CategoryAccuracy(string Category, int Clips, WordScore Final, WordScore Raw, bool Passed);
internal sealed record ClipAccuracy(string Id, string Category, double AudioSeconds, WordScore? Final, WordScore? Raw,
    int Deliveries, double? CompleteMilliseconds, string? Failure)
{
    public string? Reference { get; init; }
    public string? WantedText { get; init; }
    public string? RawText { get; init; }
    public string? FinalText { get; init; }
}
internal sealed record AccuracyPhase(string Metric, JsonElement? ScorerProvenance, string ReplayMode, CategoryAccuracy Overall,
    CategoryAccuracy[] Categories, ClipAccuracy[] Clips);
internal sealed record BenchmarkReport(DateTimeOffset At, string Split, string TestSet, ManifestFile[] Manifests, SpeechBuild? Speech,
    int MaxSegmentSeconds, double InitialLoadMilliseconds, AccuracyPhase Accuracy, Gate[] Gates, string[] Failures, bool Passed)
{
    public RunConditions? Conditions { get; init; }
    public Comparison? Comparison { get; init; }
    /// <summary>The dictionary file used, or null when the run had none.</summary>
    public DictionaryUsed? Dictionary { get; init; }
    public required PerformancePhase Performance { get; init; }
    /// <summary>What deserves a look but does not gate the run.</summary>
    public string[] Warnings { get; init; } = [];
    /// <summary>Punctuation of raw and final text. Reported only.</summary>
    public PunctuationPhase? Punctuation { get; init; }
}
