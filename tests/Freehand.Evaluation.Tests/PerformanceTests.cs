using System.Text.Json;
using Freehand.Abstractions;
using Freehand.Evaluation;
using Xunit;

namespace Freehand.Evaluation.Tests;

public sealed class PerformanceTests : IDisposable
{
    private static readonly Reserves NoReserves = new(0, 0, "test", "test", "test");
    // Latency is wall-clock time. The first run through the engine pays JIT, which under CI coverage
    // instrumentation can exceed the 500 ms gate on its own, so one throwaway run warms the path first.
    // Even warm, a loaded CI runner can push one trial past 500 ms, so tests that aren't about latency
    // assert their own gate rather than an exit code of 0, which a latency gate could also fail.
    private static readonly Lazy<Task> WarmUp = new(async () =>
    {
        var root = Path.Combine(Path.GetTempPath(), "freehand-performance-warmup-" + Guid.NewGuid().ToString("N"));
        try
        {
            new TestSetFolder(Path.Combine(root, "test-set")).Add("warm-up", "short", "one two").Write();
            var options = new BenchmarkOptions(Path.Combine(root, "test-set"), Path.Combine(root, "out"))
            {
                Reserves = NoReserves, RecordingSpeed = false, Memory = new ScriptedMemory(new MemoryReading([], null)),
            };
            await Benchmark.RunAsync(options, new TimedSpeech("one two", _ => 0), new RecordingScorer(), TextWriter.Null);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    });
    private readonly string _root = Path.Combine(Path.GetTempPath(), "freehand-performance-" + Guid.NewGuid().ToString("N"));
    private string TestSet => Path.Combine(_root, "test-set");
    private string Output => Path.Combine(_root, "out");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task The_latency_gate_is_the_nearest_rank_95th_percentile_plus_the_delivery_reserve()
    {
        // Twenty short clips: eighteen decode at once, one after 150 ms and one after 1200 ms.
        // By nearest rank the 95th percentile is the 19th of 20, the 150 ms clip, not the slowest.
        // Wall-clock overhead only adds time (it reached 160 ms under CI coverage), so the bounds are one-sided
        // and the gates leave 350 ms of room either way.
        var set = new TestSetFolder(TestSet);
        for (var index = 0; index < 18; index++) set.Add("short-" + index, "short", "one two", audio: TestSetFolder.Tone(1));
        set.Add("slow", "short", "one two", audio: TestSetFolder.Tone(1.5)).Add("slowest", "short", "one two", audio: TestSetFolder.Tone(2)).Write();
        var speech = new TimedSpeech("one two", seconds => seconds switch { < 1.25 => 0, < 1.75 => 150, _ => 1200 });

        var passing = await RunAsync(speech, NoReserves);
        var failing = await RunAsync(speech, NoReserves with { DeliveryReserveMilliseconds = 400 });

        var row = Class(passing.Report, "10 s");
        var p50 = row.GetProperty("P50Milliseconds").GetDouble();
        var p95 = row.GetProperty("P95Milliseconds").GetDouble();
        var max = row.GetProperty("MaxMilliseconds").GetDouble();
        Assert.Equal(20, row.GetProperty("Trials").GetInt32());
        Assert.True(p95 >= 150 && p95 < 1200, $"p95 {p95} should be the 150 ms clip");
        Assert.True(max >= 1200, $"max {max} should be the 1200 ms clip");
        Assert.True(p50 < p95, $"p50 {p50} should be a fast clip");
        Assert.Equal(400, Class(failing.Report, "10 s").GetProperty("DeliveryReserveMilliseconds").GetDouble());
        var failingRow = Class(failing.Report, "10 s");
        Assert.Equal(failingRow.GetProperty("P95Milliseconds").GetDouble() + 400, failingRow.GetProperty("GatedP95Milliseconds").GetDouble());
        Assert.True(Gate(passing.Report, "latency 10 s").GetProperty("Passed").GetBoolean());
        Assert.Equal(0, passing.ExitCode);
        Assert.Equal(500, Gate(failing.Report, "latency 10 s").GetProperty("Limit").GetDouble());
        Assert.False(Gate(failing.Report, "latency 10 s").GetProperty("Passed").GetBoolean());
        Assert.Equal(1, failing.ExitCode);
    }

    [Fact]
    public async Task A_clip_belongs_to_the_smallest_class_that_holds_it_and_longer_clips_are_reported_but_not_gated()
    {
        new TestSetFolder(TestSet)
            .Add("ten", "ten-seconds", "one two", audio: TestSetFolder.Tone(10))
            .Add("just-over-ten", "thirty-seconds", "one two", audio: TestSetFolder.Tone(10.5))
            .Add("thirty", "thirty-seconds", "one two", audio: TestSetFolder.Tone(30))
            .Add("sixty", "sixty-seconds", "one two", audio: TestSetFolder.Tone(60))
            .Add("over", "sixty-seconds", "one two", audio: TestSetFolder.Tone(61))
            .Write();

        var run = await RunAsync(new TimedSpeech("one two", _ => 0), NoReserves);

        var classes = run.Report.GetProperty("Performance").GetProperty("Trials").EnumerateArray()
            .ToDictionary(trial => trial.GetProperty("Id").GetString()!, trial => trial.GetProperty("Class").GetString());
        Assert.Equal(new Dictionary<string, string?>
        {
            ["ten"] = "10 s", ["just-over-ten"] = "30 s", ["thirty"] = "30 s", ["sixty"] = "60 s", ["over"] = "over 60 s",
        }, classes);
        Assert.Equal(1, Class(run.Report, "over 60 s").GetProperty("Trials").GetInt32());
        Assert.False(Class(run.Report, "over 60 s").TryGetProperty("Passed", out _));
        var gates = run.Report.GetProperty("Gates").EnumerateArray().Select(gate => (gate.GetProperty("Name").GetString(), gate.GetProperty("Limit").GetDouble()));
        Assert.Equal([("latency 10 s", 500d), ("latency 30 s", 1000d), ("latency 60 s", 1500d)], gates.Where(gate => gate.Item1!.StartsWith("latency", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task The_default_run_replays_every_longer_clip_and_the_longest_short_clips_and_the_full_option_replays_every_spoken_clip()
    {
        var set = new TestSetFolder(TestSet);
        for (var index = 0; index < Performance.DefaultShortClips + 2; index++)
            set.Add("short-" + index, "short", "one two", audio: TestSetFolder.Tone(0.5 + index * 0.05));
        set.Add("long", "thirty-seconds", "one two", audio: TestSetFolder.Tone(12)).Add("silence", "silence", "", audio: new float[16000]).Write();
        var speech = new TimedSpeech("one two", _ => 0);

        var standard = await RunAsync(speech, NoReserves);
        var full = await RunAsync(speech, NoReserves, full: true);

        var expected = Enumerable.Range(2, Performance.DefaultShortClips).Select(index => "short-" + index).Append("long");
        Assert.Equal(expected, Replayed(standard.Report));
        Assert.Equal(Enumerable.Range(0, Performance.DefaultShortClips + 2).Select(index => "short-" + index).Append("long"), Replayed(full.Report));
        Assert.True(full.Report.GetProperty("Performance").GetProperty("Full").GetBoolean());
    }

    [Fact]
    public async Task An_accuracy_only_run_replays_no_clip_at_recording_speed_and_gates_no_latency_class()
    {
        new TestSetFolder(TestSet)
            .Add("short", "short", "one two")
            .Add("thirty", "thirty-seconds", "one two", audio: TestSetFolder.Tone(12))
            .Write();

        var run = await RunAsync(new TimedSpeech("one two", _ => 0), NoReserves, accuracyOnly: true);

        Assert.Empty(Replayed(run.Report));
        Assert.True(run.Report.GetProperty("Performance").GetProperty("AccuracyOnly").GetBoolean());
        Assert.Equal(["accuracy", "memory"], run.Report.GetProperty("Gates").EnumerateArray().Select(gate => gate.GetProperty("Name").GetString()));
        Assert.Equal(0, run.ExitCode);
    }

    [Fact]
    public async Task Memory_is_the_highest_simultaneous_speech_working_set_and_shared_gpu_sum_plus_the_interface_allowance()
    {
        new TestSetFolder(TestSet).Add("names-01", "names", "one two").Write();
        // Taken alone, the speech worker peaks in the first reading and shared GPU memory in the second.
        // Only the second reading's sum counts: 250 MB + 100 MB.
        var memory = new[]
        {
            new MemoryReading([new("benchmark", 1, 100_000_000, 60_000_000, 0, 0), new("speech", 2, 300_000_000, 250_000_000, 0, 0)], null),
            new MemoryReading([new("benchmark", 1, 150_000_000, 70_000_000, 0, 0), new("speech", 2, 250_000_000, 260_000_000, 1_500_000_000, 100_000_000)], null),
        };
        var speech = new TimedSpeech("one two", _ => 0);

        var passing = await RunAsync(speech, NoReserves with { InterfaceAllowanceBytes = 345_000_000 }, memory: new ScriptedMemory(memory));
        var failing = await RunAsync(speech, NoReserves with { InterfaceAllowanceBytes = 351_000_000 }, memory: new ScriptedMemory(memory));

        var measured = passing.Report.GetProperty("Performance").GetProperty("Memory");
        Assert.Equal(350_000_000, measured.GetProperty("MeasuredPeakBytes").GetInt64());
        Assert.Equal(250_000_000, measured.GetProperty("SpeechWorkingSetBytesAtPeak").GetInt64());
        Assert.Equal(100_000_000, measured.GetProperty("SharedGpuBytesAtPeak").GetInt64());
        Assert.Equal(345_000_000, measured.GetProperty("InterfaceAllowanceBytes").GetInt64());
        Assert.Equal(695_000_000, measured.GetProperty("GatedPeakBytes").GetInt64());
        Assert.Equal(150_000_000, measured.GetProperty("PeakBenchmarkWorkingSetBytes").GetInt64());
        Assert.Equal(1_500_000_000, measured.GetProperty("PeakDedicatedGpuBytes").GetInt64());
        Assert.Equal(330_000_000, measured.GetProperty("PeakPrivateCommitBytes").GetInt64());
        Assert.Equal(700_000_000, Gate(passing.Report, "memory").GetProperty("Limit").GetDouble());
        Assert.True(Gate(passing.Report, "memory").GetProperty("Passed").GetBoolean());
        Assert.Equal(701_000_000, Gate(failing.Report, "memory").GetProperty("Measured").GetDouble());
        Assert.False(Gate(failing.Report, "memory").GetProperty("Passed").GetBoolean());
        Assert.Equal(1, failing.ExitCode);
    }

    [Fact]
    public async Task A_benchmark_process_above_the_interface_allowance_warns_without_failing_the_run()
    {
        new TestSetFolder(TestSet).Add("names-01", "names", "one two").Write();
        // The allowance stands in for the desktop process, which holds the engine. A benchmark host
        // above it means the engine's own memory has grown past what the allowance covers.
        var memory = new ScriptedMemory(new MemoryReading([new("benchmark", 1, 400_000_000, 0, 0, 0), new("speech", 2, 200_000_000, 0, 0, 0)], null));
        var speech = new TimedSpeech("one two", _ => 0);
        using var console = new StringWriter();

        var above = await RunAsync(speech, NoReserves with { InterfaceAllowanceBytes = 345_000_000 }, memory: memory, console: console);
        var within = await RunAsync(speech, NoReserves with { InterfaceAllowanceBytes = 400_000_000 }, memory: memory);

        var warning = Assert.Single(above.Report.GetProperty("Warnings").EnumerateArray()).GetString();
        Assert.Equal("The benchmark process peaked at 400.0 MB, above the 345.0 MB interface allowance. The engine's memory may have grown.", warning);
        Assert.Contains("Warning: " + warning, console.ToString(), StringComparison.Ordinal);
        Assert.True(Gate(above.Report, "memory").GetProperty("Passed").GetBoolean());
        Assert.Empty(within.Report.GetProperty("Warnings").EnumerateArray());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Missing_gpu_telemetry_fails_the_memory_measurement_only_while_a_gpu_model_is_active(bool gpuModel, bool passes)
    {
        new TestSetFolder(TestSet).Add("names-01", "names", "one two").Write();
        var memory = new ScriptedMemory(
            new MemoryReading([new("speech", 2, 300_000_000, 250_000_000, 0, 0)], null),
            new MemoryReading([new("speech", 2, 300_000_000, 250_000_000, 0, 0)], "The GPU counters are unavailable."));

        var run = await RunAsync(new TimedSpeech("one two", _ => 0), NoReserves, memory: memory, gpuModel: gpuModel);

        var measured = run.Report.GetProperty("Performance").GetProperty("Memory");
        Assert.True(measured.GetProperty("GpuTelemetryMissingSamples").GetInt32() > 0);
        Assert.Equal("The GPU counters are unavailable.", measured.GetProperty("GpuTelemetryError").GetString());
        Assert.Equal(passes, Gate(run.Report, "memory").GetProperty("Passed").GetBoolean());
        Assert.Equal(passes, measured.TryGetProperty("GatedPeakBytes", out _));
        if (!passes) Assert.Equal(1, run.ExitCode);
    }

    [Fact]
    public async Task The_reserves_come_from_the_recorded_lean_dictation_desktop_runs_and_the_report_names_their_date_and_build()
    {
        new TestSetFolder(TestSet).Add("names-01", "names", "one two").Write();
        var reserves = Reserves.Load(Path.Combine(AppContext.BaseDirectory, "reserves.json"));

        var run = await RunAsync(new TimedSpeech("one two", _ => 0), reserves);

        // The slowest paste in the recorded runs took 64.3 ms; the largest desktop process working set was 344,666,112 bytes.
        Assert.Equal(65, reserves.DeliveryReserveMilliseconds);
        Assert.Equal(345_000_000, reserves.InterfaceAllowanceBytes);
        var recorded = run.Report.GetProperty("Performance").GetProperty("Reserves");
        Assert.Equal("2026-12-04", recorded.GetProperty("Measured").GetString());
        Assert.Contains("e085b3b", recorded.GetProperty("Build").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_full_run_on_battery_marks_every_latency_gate_as_not_counted()
    {
        new TestSetFolder(TestSet)
            .Add("short", "short", "one two")
            .Add("thirty", "thirty-seconds", "one two", audio: TestSetFolder.Tone(12))
            .Write();
        // A reserve this large fails every latency class.
        var slow = NoReserves with { DeliveryReserveMilliseconds = 2000 };
        var speech = new TimedSpeech("one two", _ => 0);

        var battery = await RunAsync(speech, slow, full: true, conditions: OnPower("battery"));
        var mains = await RunAsync(speech, slow, full: true, conditions: OnPower("AC"));

        var gates = battery.Report.GetProperty("Gates").EnumerateArray().ToDictionary(
            gate => gate.GetProperty("Name").GetString()!, gate => gate.TryGetProperty("NotCounted", out var why) ? why.GetString() : null);
        Assert.Equal(new Dictionary<string, string?>
        {
            ["accuracy"] = null, ["latency 10 s"] = "battery power", ["latency 30 s"] = "battery power", ["memory"] = null,
        }, gates);
        Assert.All(battery.Report.GetProperty("Gates").EnumerateArray().Where(gate => gate.GetProperty("Name").GetString()!.StartsWith("latency", StringComparison.Ordinal)),
            gate => Assert.False(gate.GetProperty("Passed").GetBoolean()));
        Assert.Equal(0, battery.ExitCode);
        Assert.Equal(1, mains.ExitCode);
    }

    private static RunConditions OnPower(string power) =>
        new("1.0.0+abc123", new SpeechModel("Parakeet TDT 110M", "parakeet/v1", "cpu", 15, 0, 0), "none", power, OtherFreehandRunning: false);

    private static IEnumerable<string> Replayed(JsonElement report) =>
        report.GetProperty("Performance").GetProperty("Trials").EnumerateArray().Select(trial => trial.GetProperty("Id").GetString()!);

    private static JsonElement Class(JsonElement report, string name) =>
        report.GetProperty("Performance").GetProperty("Latency").EnumerateArray().Single(row => row.GetProperty("Class").GetString() == name);

    private static JsonElement Gate(JsonElement report, string name) =>
        report.GetProperty("Gates").EnumerateArray().Single(gate => gate.GetProperty("Name").GetString() == name);

    private async Task<(int ExitCode, JsonElement Report)> RunAsync(ISpeechSession speech, Reserves reserves, bool full = false,
        IMemoryProbe? memory = null, bool gpuModel = false, RunConditions? conditions = null, bool accuracyOnly = false, TextWriter? console = null)
    {
        await WarmUp.Value;
        var options = new BenchmarkOptions(TestSet, Output)
        {
            Reserves = reserves, FullLatency = full, AccuracyOnly = accuracyOnly, RecordingSpeed = false, GpuModel = gpuModel,
            Memory = memory ?? new ScriptedMemory(new MemoryReading([], null)), Conditions = conditions,
        };
        var outcome = await Benchmark.RunAsync(options, speech, new RecordingScorer(), console ?? TextWriter.Null);
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(outcome.ReportPath!));
        return (outcome.ExitCode, document.RootElement.Clone());
    }
}

/// <summary>A speech session that returns the same text for every segment after a delay set by the segment's length.</summary>
internal sealed class TimedSpeech(string text, Func<double, int> delayMilliseconds) : ISpeechSession
{
    public bool IsReady => true;
    public ModelState State => ModelState.Ready;
    public event EventHandler? Changed { add { } remove { } }
    public ValueTask BeginWorkAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
    public void FinishWork() { }
    public void SetIdleTimeout(TimeSpan timeout) { }
    public ValueTask<bool> LoadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(true);
    public ValueTask ResetAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
    public async ValueTask<string> TranscribeAsync(ReadOnlyMemory<float> samples, IReadOnlyList<string> biasPhrases, CancellationToken cancellationToken)
    {
        var delay = delayMilliseconds(samples.Length / 16000d);
        if (delay > 0) await Task.Delay(delay, cancellationToken);
        return text;
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Returns each scripted memory reading once, in order, then repeats the last.</summary>
internal sealed class ScriptedMemory(params MemoryReading[] readings) : IMemoryProbe
{
    private int _next;
    public MemoryReading Read() => readings[Math.Min(_next++, readings.Length - 1)];
}
