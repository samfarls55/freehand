using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Freehand.Abstractions;
using Freehand.Dictionary;

namespace Freehand.Evaluation;

/// <summary>
/// What a headless run can't measure: the paste into the target app and the desktop interface's
/// memory. Both come from the most recent desktop delivery benchmark and live in <c>reserves.json</c>.
/// </summary>
/// <param name="DeliveryReserveMilliseconds">Added to every latency before gating.</param>
/// <param name="InterfaceAllowanceBytes">Stands in for the desktop process. Added to measured memory before gating.</param>
/// <param name="Measured">When the desktop benchmark runs that produced the values were taken.</param>
/// <param name="Build">The build those runs measured.</param>
/// <param name="Source">Which runs and measurements the values were chosen from, and why.</param>
internal sealed record Reserves(double DeliveryReserveMilliseconds, long InterfaceAllowanceBytes, string Measured, string Build, string Source)
{
    internal static Reserves Load(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        return new Reserves(root.GetProperty(nameof(DeliveryReserveMilliseconds)).GetDouble(), root.GetProperty(nameof(InterfaceAllowanceBytes)).GetInt64(),
            root.GetProperty(nameof(Measured)).GetString()!, root.GetProperty(nameof(Build)).GetString()!, root.GetProperty(nameof(Source)).GetString()!);
    }
}

/// <param name="Role">"speech" for a speech worker, "benchmark" for the benchmark's own process.</param>
internal sealed record ProcessReading(string Role, int ProcessId, long WorkingSetBytes, long PrivateBytes, long DedicatedGpuBytes, long SharedGpuBytes);

/// <summary>One simultaneous reading of every process in the run.</summary>
/// <param name="GpuTelemetryError">Why GPU gauges are missing from this reading; their zeros then mean nothing.</param>
internal sealed record MemoryReading(ProcessReading[] Processes, string? GpuTelemetryError);

/// <summary>Reads the memory of every process in the run at one moment.</summary>
internal interface IMemoryProbe
{
    MemoryReading Read();
}

/// <summary>
/// The latency and memory phase. It replays a fixed subset of clips at recording speed, so segments
/// decode during recording as in real use, and gates each length class and the run's peak memory.
/// </summary>
internal static class Performance
{
    internal const long MemoryLimitBytes = 700_000_000;

    /// <summary>The default run replays every clip over 10 seconds plus this many of the longest shorter clips.</summary>
    internal const int DefaultShortClips = 30;

    private static readonly (string Name, double Seconds, double LimitMilliseconds)[] Classes =
        [("10 s", 10, 500), ("30 s", 30, 1000), ("60 s", 60, 1500)];
    private const string OverSixty = "over 60 s";

    internal static async Task<(LatencyClass[] Classes, LatencyTrial[] Trials)> LatencyAsync(
        (Clip Clip, double Seconds)[] clips, ISpeechSession speech, BenchmarkOptions options,
        IReadOnlyList<DictionaryEntry> dictionary, List<string> failures)
    {
        var spoken = clips.Where(item => !string.IsNullOrWhiteSpace(item.Clip.Reference)).ToArray();
        var shortest = spoken.Where(item => item.Seconds <= Classes[0].Seconds).OrderByDescending(item => item.Seconds)
            .Take(DefaultShortClips).Select(item => item.Clip.Id).ToHashSet(StringComparer.Ordinal);
        var selected = options.AccuracyOnly ? []
            : options.FullLatency ? spoken : spoken.Where(item => item.Seconds > Classes[0].Seconds || shortest.Contains(item.Clip.Id));
        var trials = new List<LatencyTrial>();
        foreach (var (clip, seconds) in selected)
        {
            var replay = await Benchmark.ReplayAsync(Program.ReadWave(clip.AudioPath), speech, options.RecordingSpeed, options, dictionary).ConfigureAwait(false);
            if (replay.Failure is not null) failures.Add("latency " + clip.Id + ": " + replay.Failure);
            trials.Add(new LatencyTrial(clip.Id, ClassOf(seconds), seconds, replay.CompleteMilliseconds, replay.Failure));
        }
        var reserve = options.Reserves.DeliveryReserveMilliseconds;
        var rows = Classes.Select(item => (item.Name, Limit: (double?)item.LimitMilliseconds)).Append((OverSixty, null))
            .Select(item =>
            {
                var measured = trials.Where(trial => trial.Class == item.Name && trial.ReleaseToDeliveryMilliseconds is not null)
                    .Select(trial => trial.ReleaseToDeliveryMilliseconds!.Value).Order().ToArray();
                var p95 = NearestRank(measured, 0.95);
                return new LatencyClass(item.Name, item.Limit, measured.Length, NearestRank(measured, 0.5), p95,
                    measured.Length == 0 ? null : measured[^1], reserve, p95 + reserve,
                    item.Limit is null || p95 is null ? null : p95 + reserve <= item.Limit);
            })
            .Where(row => row.Class != OverSixty || row.Trials > 0).ToArray();
        return (rows, trials.ToArray());
    }

    internal static Gate[] Gates(PerformancePhase phase) =>
    [
        .. phase.Latency.Where(row => row.Passed is not null)
            .Select(row => new Gate("latency " + row.Class, "<=", row.LimitMilliseconds!.Value, row.GatedP95Milliseconds, row.Passed!.Value)),
        new Gate("memory", "<=", MemoryLimitBytes, phase.Memory.GatedPeakBytes, phase.Memory.GatedPeakBytes <= MemoryLimitBytes),
    ];

    /// <summary>
    /// Warns, without gating, when the benchmark's own process outgrows the interface allowance. The
    /// allowance stands in for the desktop process, which holds the engine, so this catches engine
    /// memory growth the allowance would hide.
    /// </summary>
    internal static string[] Warnings(PerformancePhase phase) =>
        phase.Memory.PeakBenchmarkWorkingSetBytes <= phase.Memory.InterfaceAllowanceBytes ? []
        : [$"The benchmark process peaked at {Megabytes(phase.Memory.PeakBenchmarkWorkingSetBytes)}, above the {Megabytes(phase.Memory.InterfaceAllowanceBytes)} interface allowance. The engine's memory may have grown."];

    internal static StringBuilder Table(PerformancePhase phase)
    {
        var table = new StringBuilder();
        table.AppendLine(CultureInfo.InvariantCulture,
            $"Latency, {phase.ReplayMode}, release to delivery, delivery reserve {phase.Reserves.DeliveryReserveMilliseconds:0} ms");
        table.AppendLine(CultureInfo.InvariantCulture, $"{"class",-10} {"trials",6} {"p50",7} {"p95",7} {"max",7} {"p95+res",8} {"limit",6}");
        foreach (var row in phase.Latency)
            table.AppendLine(CultureInfo.InvariantCulture,
                $"{row.Class,-10} {row.Trials,6} {Milliseconds(row.P50Milliseconds),7} {Milliseconds(row.P95Milliseconds),7} {Milliseconds(row.MaxMilliseconds),7} {Milliseconds(row.GatedP95Milliseconds),8} {Milliseconds(row.LimitMilliseconds),6}  {row.Passed switch { true => "pass", false => "FAIL", null => "not gated" }}");
        var memory = phase.Memory;
        table.AppendLine(CultureInfo.InvariantCulture,
            $"Memory peak {Megabytes(memory.MeasuredPeakBytes)} (speech working set {Megabytes(memory.SpeechWorkingSetBytesAtPeak)} + shared GPU {Megabytes(memory.SharedGpuBytesAtPeak)}) + interface allowance {Megabytes(memory.InterfaceAllowanceBytes)} = {Megabytes(memory.GatedPeakBytes)}, limit {Megabytes(MemoryLimitBytes)}");
        table.AppendLine(CultureInfo.InvariantCulture,
            $"Not gated: dedicated GPU {Megabytes(memory.PeakDedicatedGpuBytes)}, private commit {Megabytes(memory.PeakPrivateCommitBytes)}, benchmark process {Megabytes(memory.PeakBenchmarkWorkingSetBytes)}, GPU telemetry missing in {memory.GpuTelemetryMissingSamples} of {memory.Samples} samples");
        return table;
    }

    /// <summary>
    /// Loads the app's PDH GPU gauge reader from beside the app. The benchmark references no Windows
    /// assembly, so it can't reach windows, the clipboard or input; this reader only reads counters.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026:RequiresUnreferencedCode", Justification = "The evaluator is never trimmed.")]
    [UnconditionalSuppressMessage("Trimming", "IL2072:DynamicallyAccessedMembers", Justification = "The evaluator is never trimmed.")]
    [UnconditionalSuppressMessage("SingleFile", "IL3000:AssemblyLocation", Justification = "The evaluator is never published as one file.")]
    internal static IGpuMemoryReader? CreateGpuMemoryReader(string appDirectory)
    {
        var path = Path.Combine(appDirectory, "Freehand.Platform.Windows.dll");
        if (!OperatingSystem.IsWindows() || !File.Exists(path)) return null;
        var type = Assembly.LoadFrom(path).GetType("Freehand.Platform.Windows.WindowsGpuMemoryReader", throwOnError: true)!;
        return (IGpuMemoryReader)Activator.CreateInstance(type)!;
    }

    private static string Megabytes(long? bytes) => bytes is null ? "n/a" : (bytes.Value / 1e6).ToString("0.0", CultureInfo.InvariantCulture) + " MB";

    private static string ClassOf(double seconds) => Classes.FirstOrDefault(item => seconds <= item.Seconds).Name ?? OverSixty;

    private static double? NearestRank(double[] sorted, double fraction) =>
        sorted.Length == 0 ? null : sorted[Math.Max(0, (int)Math.Ceiling(sorted.Length * fraction) - 1)];

    private static string Milliseconds(double? value) => value is null ? "n/a" : value.Value.ToString("0", CultureInfo.InvariantCulture);
}

/// <summary>Reads the benchmark's own process and the live speech worker, with GPU gauges when a reader is available.</summary>
internal sealed class ProcessMemoryProbe(Func<int?> worker, IGpuMemoryReader? gpu) : IMemoryProbe
{
    public MemoryReading Read()
    {
        List<(string Role, int Id)> processes = [("benchmark", Environment.ProcessId)];
        if (worker() is int id) processes.Add(("speech", id));
        var snapshot = gpu?.Read(processes.Select(process => process.Id).ToArray());
        var readings = processes.Select(process =>
        {
            var (working, commit) = ProcessMetrics.ReadMemory(process.Id);
            var gauges = snapshot?.Processes.FirstOrDefault(item => item.ProcessId == process.Id);
            return new ProcessReading(process.Role, process.Id, working, commit, gauges?.DedicatedBytes ?? 0, gauges?.SharedBytes ?? 0);
        }).ToArray();
        return new MemoryReading(readings, snapshot is null ? "No GPU memory reader is available." : snapshot.Error);
    }
}

internal sealed record LatencyTrial(string Id, string Class, double AudioSeconds, double? ReleaseToDeliveryMilliseconds, string? Failure);
internal sealed record LatencyClass(string Class, double? LimitMilliseconds, int Trials, double? P50Milliseconds, double? P95Milliseconds,
    double? MaxMilliseconds, double DeliveryReserveMilliseconds, double? GatedP95Milliseconds, bool? Passed);
internal sealed record PerformancePhase(string ReplayMode, bool Full, bool AccuracyOnly, Reserves Reserves, LatencyClass[] Latency, MemoryPhase Memory, LatencyTrial[] Trials);

/// <param name="MeasuredPeakBytes">The highest simultaneous sum of speech worker working sets and shared GPU memory.</param>
/// <param name="GatedPeakBytes">Measured peak plus the interface allowance. Absent when a GPU model ran without complete GPU telemetry.</param>
/// <param name="PeakBenchmarkWorkingSetBytes">The benchmark's own process. The interface allowance stands in for the desktop process it replaces.</param>
internal sealed record MemoryPhase(bool GpuModelActive, long MeasuredPeakBytes, long SpeechWorkingSetBytesAtPeak, long SharedGpuBytesAtPeak,
    long InterfaceAllowanceBytes, long? GatedPeakBytes, long PeakBenchmarkWorkingSetBytes, long PeakDedicatedGpuBytes, long PeakPrivateCommitBytes,
    int Samples, int GpuTelemetryMissingSamples, string? GpuTelemetryError);

/// <summary>Reads every process in the run every 10 ms, from before the model loads until both phases end.</summary>
internal sealed class MemorySampler : IAsyncDisposable
{
    private readonly IMemoryProbe _probe;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private long _measured, _speechAtPeak, _sharedAtPeak, _benchmark, _dedicated, _commit;
    private int _samples, _missing;
    private bool _stopped;
    private string? _error;

    internal MemorySampler(IMemoryProbe probe)
    {
        _probe = probe;
        Observe();
        _loop = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                await Task.Delay(10, CancellationToken.None).ConfigureAwait(false);
                Observe();
            }
        }, CancellationToken.None);
    }

    internal async Task<MemoryPhase> StopAsync(bool gpuModel, long interfaceAllowance)
    {
        await DisposeAsync().ConfigureAwait(false);
        Observe();
        var complete = !gpuModel || _missing == 0;
        return new MemoryPhase(gpuModel, _measured, _speechAtPeak, _sharedAtPeak, interfaceAllowance,
            complete ? _measured + interfaceAllowance : null, _benchmark, _dedicated, _commit, _samples, _missing, _error);
    }

    public async ValueTask DisposeAsync()
    {
        if (_stopped) return;
        _stopped = true;
        await _stop.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);
        _stop.Dispose();
    }

    private void Observe()
    {
        var reading = _probe.Read();
        _samples++;
        if (reading.GpuTelemetryError is not null) { _missing++; _error ??= reading.GpuTelemetryError; }
        var speech = reading.Processes.Where(process => process.Role == "speech").Sum(process => process.WorkingSetBytes);
        var shared = reading.Processes.Sum(process => process.SharedGpuBytes);
        if (speech + shared > _measured) (_measured, _speechAtPeak, _sharedAtPeak) = (speech + shared, speech, shared);
        _benchmark = Math.Max(_benchmark, reading.Processes.Where(process => process.Role == "benchmark").Sum(process => process.WorkingSetBytes));
        _dedicated = Math.Max(_dedicated, reading.Processes.Sum(process => process.DedicatedGpuBytes));
        _commit = Math.Max(_commit, reading.Processes.Sum(process => process.PrivateBytes));
    }
}
