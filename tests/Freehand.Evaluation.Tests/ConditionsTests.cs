using System.Text.Json;
using Freehand.Evaluation;
using Xunit;

namespace Freehand.Evaluation.Tests;

public sealed class ConditionsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "freehand-conditions-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static RunConditions OnPower(string power) => new("1.0.0+abc123", new SpeechModel("Parakeet TDT 110M", "parakeet/v1", "cpu", 15, 0, 0),
        "NVIDIA GeForce RTX 4060 Laptop GPU", power, OtherFreehandRunning: true);

    [Fact]
    public async Task The_report_records_the_build_the_speech_model_and_its_settings_the_gpu_the_power_source_and_other_freehand_processes()
    {
        var testSet = Path.Combine(_root, "test-set");
        new TestSetFolder(testSet).Add("names-01", "names", "one two").Write();

        var outcome = await Benchmark.RunAsync(new BenchmarkOptions(testSet, Path.Combine(_root, "out")) { Conditions = OnPower("AC") },
            new ScriptedSpeech("one two"), new RecordingScorer(), TextWriter.Null);

        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(outcome.ReportPath!));
        var conditions = report.RootElement.GetProperty("Conditions");
        Assert.Equal("1.0.0+abc123", conditions.GetProperty("Build").GetString());
        Assert.Equal("Parakeet TDT 110M", conditions.GetProperty("Model").GetProperty("Name").GetString());
        Assert.Equal(15, conditions.GetProperty("Model").GetProperty("MaxSegmentSeconds").GetInt32());
        Assert.Equal("NVIDIA GeForce RTX 4060 Laptop GPU", conditions.GetProperty("Gpu").GetString());
        Assert.Equal("AC", conditions.GetProperty("Power").GetString());
        Assert.True(conditions.GetProperty("OtherFreehandRunning").GetBoolean());
    }

    [Fact]
    public void A_run_on_battery_marks_its_latency_results_as_not_counting_toward_the_targets()
    {
        Gate[] gates =
        [
            new("accuracy", ">=", 0.995, 0.999, true),
            new("latency 10 s", "<=", 500, 650, false),
            new("memory", "<=", 700_000_000, 600_000_000, true),
        ];

        var counted = OnPower("battery").MarkNotCounted(gates);

        Assert.Equal([null, "battery power", null], counted.Select(gate => gate.NotCounted));
        Assert.True(RunConditions.Passed(counted));
        Assert.False(RunConditions.Passed(OnPower("AC").MarkNotCounted(gates)));
    }

    [Fact]
    public void Reading_the_conditions_of_this_machine_names_the_selected_speech_model_and_a_power_source()
    {
        var conditions = RunConditions.Read(typeof(ConditionsTests).Assembly.Location, Freehand.Speech.ModelResolver.CpuModel, maxSegmentSeconds: 30);

        Assert.Equal(Freehand.Speech.ModelResolver.CpuModel.Name, conditions.Model.Name);
        Assert.Equal("cpu", conditions.Model.Profile);
        Assert.Equal(30, conditions.Model.MaxSegmentSeconds);
        Assert.True(conditions.Power is "AC" or "battery" or "unknown");
        Assert.False(string.IsNullOrEmpty(conditions.Build));
    }
}
