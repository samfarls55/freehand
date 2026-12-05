using System.Text.Json;
using Freehand.Abstractions;
using Freehand.Evaluation;
using Xunit;

namespace Freehand.Evaluation.Tests;

public sealed class ComparisonTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "freehand-comparison-" + Guid.NewGuid().ToString("N"));
    private string TestSet => Path.Combine(_root, "test-set");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task Given_an_earlier_report_the_report_shows_the_change_in_accuracy_overall_and_per_category()
    {
        new TestSetFolder(TestSet)
            .Add("names-01", "names", "one two three four")
            .Add("numbers-01", "numbers", "five six seven eight")
            .Write();
        var earlier = await RunAsync(new ScriptedSpeech("one two three four", "five six seven nine"));

        var console = new StringWriter();
        var now = await RunAsync(new ScriptedSpeech("one two three four", "five six seven eight"), baseline: earlier.ReportPath, console: console);

        var rows = Rows(now.Report);
        Assert.Equal((0.875, 1.0, 0.125, "better"), rows["accuracy"]);
        Assert.Equal((1.0, 1.0, 0.0, "same"), rows["accuracy names"]);
        Assert.Equal((0.75, 1.0, 0.25, "better"), rows["accuracy numbers"]);
        Assert.Equal(earlier.ReportPath, now.Report.GetProperty("Comparison").GetProperty("Earlier").GetString());
        Assert.Contains("accuracy numbers", console.ToString(), StringComparison.Ordinal);
        Assert.Contains("+25.00 pp", console.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Latency_per_class_and_memory_are_compared_when_both_reports_measured_them()
    {
        var earlier = Report("""
            [{"Name":"accuracy","Rule":">=","Limit":0.995,"Measured":0.98,"Passed":false},
             {"Name":"latency 10 s","Rule":"<=","Limit":500,"Measured":240,"Passed":true},
             {"Name":"latency 30 s","Rule":"<=","Limit":1000,"Measured":300,"Passed":true},
             {"Name":"memory","Rule":"<=","Limit":700000000,"Measured":616000000,"Passed":true}]
            """);
        var now = Report("""
            [{"Name":"accuracy","Rule":">=","Limit":0.995,"Measured":0.98,"Passed":false},
             {"Name":"latency 10 s","Rule":"<=","Limit":500,"Measured":200,"Passed":true},
             {"Name":"latency 30 s","Rule":"<=","Limit":1000,"Measured":350,"Passed":true},
             {"Name":"latency 60 s","Rule":"<=","Limit":1500,"Measured":400,"Passed":true},
             {"Name":"memory","Rule":"<=","Limit":700000000,"Measured":600000000,"Passed":true}]
            """);

        var comparison = Comparison.Of("earlier.json", earlier, now);

        Assert.Equal(
            [("accuracy", 0.0, "same"), ("latency 10 s", -40.0, "better"), ("latency 30 s", 50.0, "worse"), ("memory", -16_000_000.0, "better")],
            comparison.Targets.Select(row => (row.Target, Math.Round(row.Change, 6), row.Verdict)));
        Assert.Contains("-16,000,000", comparison.Table(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Comparing_with_a_report_from_a_different_split_is_refused_before_any_clip_is_replayed()
    {
        new TestSetFolder(TestSet)
            .Add("names-01", "names", "one two")
            .Add("names-02", "names", "one two", heldOut: true)
            .Write();
        var earlier = await RunAsync(new ScriptedSpeech("one two"));

        // The script has no response, so replaying any clip would print a table and a failed run instead.
        var refused = await RefuseAsync(earlier.ReportPath, Split.HeldOut);

        Assert.Equal((2, null, "Comparison refused: the earlier report used the tuning split and this run uses the held-out split." + Environment.NewLine), refused);
    }

    [Fact]
    public async Task Comparing_with_a_report_from_a_different_test_set_is_refused()
    {
        new TestSetFolder(TestSet).Add("names-01", "names", "one two").Write();
        var earlier = await RunAsync(new ScriptedSpeech("one two"));
        Directory.Delete(TestSet, recursive: true);
        new TestSetFolder(TestSet).Add("names-01", "names", "one two three").Write();

        var refused = await RefuseAsync(earlier.ReportPath);

        Assert.Equal((2, null, "Comparison refused: the earlier report used a different test set. Its manifests do not match this run's." + Environment.NewLine), refused);
    }

    [Fact]
    public async Task Comparing_with_a_file_that_is_not_a_benchmark_report_is_refused()
    {
        new TestSetFolder(TestSet).Add("names-01", "names", "one two").Write();
        var other = Path.Combine(_root, "evaluator-report.json");
        await File.WriteAllTextAsync(other, """{"Trials":[]}""");

        var refused = await RefuseAsync(other);

        Assert.Equal((2, null, "Comparison refused: " + other + " is not a benchmark report." + Environment.NewLine), refused);
    }

    private static JsonElement Report(string gates) => JsonDocument.Parse(
        """{"Split":"tuning","Accuracy":{"Categories":[]},"Gates":""" + gates + "}").RootElement.Clone();

    private static Dictionary<string, (double Earlier, double Now, double Change, string Verdict)> Rows(JsonElement report) =>
        report.GetProperty("Comparison").GetProperty("Targets").EnumerateArray().ToDictionary(
            row => row.GetProperty("Target").GetString()!,
            row => (row.GetProperty("Earlier").GetDouble(), row.GetProperty("Now").GetDouble(),
                Math.Round(row.GetProperty("Change").GetDouble(), 6), row.GetProperty("Verdict").GetString()!));

    private async Task<(int ExitCode, string ReportPath, JsonElement Report)> RunAsync(ISpeechSession speech, string? baseline = null,
        TextWriter? console = null, Split split = Split.Tuning)
    {
        var output = Path.Combine(_root, "out-" + Guid.NewGuid().ToString("N"));
        var outcome = await Benchmark.RunAsync(new BenchmarkOptions(TestSet, output) { Split = split, Baseline = baseline, AccuracyOnly = true },
            speech, new RecordingScorer(), console ?? TextWriter.Null);
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(outcome.ReportPath!));
        return (outcome.ExitCode, outcome.ReportPath!, document.RootElement.Clone());
    }

    private async Task<(int ExitCode, string? ReportPath, string Console)> RefuseAsync(string baseline, Split split = Split.Tuning)
    {
        var console = new StringWriter();
        var outcome = await Benchmark.RunAsync(new BenchmarkOptions(TestSet, Path.Combine(_root, "refused")) { Split = split, Baseline = baseline },
            new ScriptedSpeech(), new RecordingScorer(), console);
        return (outcome.ExitCode, outcome.ReportPath, console.ToString());
    }
}
