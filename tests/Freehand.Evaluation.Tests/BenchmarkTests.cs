using System.Text.Json;
using Freehand.Abstractions;
using Freehand.Evaluation;
using Xunit;

namespace Freehand.Evaluation.Tests;

public sealed class BenchmarkTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "freehand-benchmark-" + Guid.NewGuid().ToString("N"));
    private string TestSet => Path.Combine(_root, "test-set");
    private string Output => Path.Combine(_root, "out");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task Final_text_is_scored_against_the_cleaned_text_and_raw_text_against_the_verbatim_reference()
    {
        var set = new TestSetFolder(TestSet)
            .Add("disfluency-01", "disfluency", "uh deploy the build", cleaned: "deploy the build")
            .Add("names-01", "names", "call Priya");
        set.Write();
        var scorer = new RecordingScorer();

        var run = await RunAsync(new ScriptedSpeech("uh deploy the build", "call Priya"), scorer, includeText: true);

        var clips = run.Report.GetProperty("Accuracy").GetProperty("Clips").EnumerateArray().ToArray();
        var final = clips.Select(clip => clip.GetProperty("FinalText").GetString()!).ToArray();
        Assert.Equal(
            [("uh deploy the build", "uh deploy the build"), ("call Priya", "call Priya")],
            scorer.Raw);
        Assert.Equal([("deploy the build", final[0]), ("call Priya", final[1])], scorer.Final);
        Assert.Equal(1, clips[0].GetProperty("Deliveries").GetInt32());
    }

    [Fact]
    public async Task Accuracy_is_reported_overall_and_per_category_with_pass_or_fail_against_the_target()
    {
        new TestSetFolder(TestSet)
            .Add("names-01", "names", "one two three four")
            .Add("numbers-01", "numbers", "five six seven eight")
            .Write();

        var run = await RunAsync(new ScriptedSpeech("one two three four", "five six seven nine"), new RecordingScorer());

        var accuracy = run.Report.GetProperty("Accuracy");
        var categories = accuracy.GetProperty("Categories").EnumerateArray()
            .ToDictionary(row => row.GetProperty("Category").GetString()!, row => row);
        Assert.Equal(1.0, categories["names"].GetProperty("Final").GetProperty("Accuracy").GetDouble());
        Assert.True(categories["names"].GetProperty("Passed").GetBoolean());
        Assert.Equal(0.75, categories["numbers"].GetProperty("Final").GetProperty("Accuracy").GetDouble());
        Assert.False(categories["numbers"].GetProperty("Passed").GetBoolean());
        Assert.Equal(0.875, accuracy.GetProperty("Overall").GetProperty("Final").GetProperty("Accuracy").GetDouble());
        var gate = run.Report.GetProperty("Gates").EnumerateArray().Single(item => item.GetProperty("Name").GetString() == "accuracy");
        Assert.Equal(0.995, gate.GetProperty("Limit").GetDouble());
        Assert.False(gate.GetProperty("Passed").GetBoolean());
        Assert.Equal(1, run.ExitCode);
    }

    [Fact]
    public async Task A_run_that_meets_the_target_with_no_clip_errors_exits_zero()
    {
        new TestSetFolder(TestSet).Add("names-01", "names", "one two three four").Write();

        // The second response serves the latency phase's replay at recording speed.
        var run = await RunAsync(new ScriptedSpeech("one two three four", "one two three four"), new RecordingScorer());

        Assert.Equal(0, run.ExitCode);
        Assert.True(run.Report.GetProperty("Passed").GetBoolean());
    }

    [Fact]
    public async Task Text_for_a_silence_clip_is_a_failure_and_stays_out_of_the_word_error_rate()
    {
        new TestSetFolder(TestSet)
            .Add("names-01", "names", "one two three four")
            .Add("silence-01", "silence", "", audio: TestSetFolder.Tone(1))
            .Add("silence-02", "silence", "", audio: new float[16000])
            .Write();
        var scorer = new RecordingScorer();

        var run = await RunAsync(new ScriptedSpeech("one two three four", "hello", "one two three four"), scorer);

        Assert.Equal(["silence-01: silence produced text"], run.Report.GetProperty("Failures").EnumerateArray().Select(item => item.GetString()));
        var overall = run.Report.GetProperty("Accuracy").GetProperty("Overall").GetProperty("Final");
        Assert.Equal(4, overall.GetProperty("ReferenceWords").GetInt32());
        Assert.Equal(1.0, overall.GetProperty("Accuracy").GetDouble());
        Assert.Equal(["one two three four"], scorer.Final.Select(pair => pair.Reference));
        Assert.Equal(1, run.ExitCode);
    }

    [Theory]
    [InlineData("Tuning", new[] { "names-01" })]
    [InlineData("HeldOut", new[] { "names-02" })]
    [InlineData("All", new[] { "names-01", "names-02" })]
    public async Task The_split_selects_the_tuning_clips_the_held_out_clips_or_both(string split, string[] expected)
    {
        new TestSetFolder(TestSet)
            .Add("names-01", "names", "one two")
            .Add("names-02", "names", "one two", heldOut: true)
            .Write();

        var run = await RunAsync(new ScriptedSpeech("one two", "one two"), new RecordingScorer(), Enum.Parse<Split>(split));

        Assert.Equal(expected, run.Report.GetProperty("Accuracy").GetProperty("Clips").EnumerateArray().Select(clip => clip.GetProperty("Id").GetString()));
    }

    [Fact]
    public void The_split_defaults_to_tuning()
    {
        Assert.Equal(Split.Tuning, new BenchmarkOptions(TestSet, Output).Split);
    }

    [Fact]
    public async Task A_clip_error_fails_the_run_even_when_accuracy_meets_the_target()
    {
        new TestSetFolder(TestSet)
            .Add("names-01", "names", "one two three four")
            .Add("names-02", "names", "five six")
            .Write();

        // The second clip's recognition fails, then fails again on the engine's automatic retry.
        var run = await RunAsync(new ScriptedSpeech("one two three four"), new RecordingScorer());

        Assert.Equal("names-02: ModelFailure", run.Report.GetProperty("Failures")[0].GetString());
        Assert.Equal(1, run.ExitCode);
    }

    [Fact]
    public async Task Reports_omit_transcript_text_unless_it_is_requested()
    {
        new TestSetFolder(TestSet).Add("names-01", "names", "zebra quartz").Write();

        await RunAsync(new ScriptedSpeech("zebra quartz"), new RecordingScorer());
        var withoutText = await File.ReadAllTextAsync(Path.Combine(Output, "report.json"));
        await RunAsync(new ScriptedSpeech("zebra quartz"), new RecordingScorer(), includeText: true);
        var withText = await File.ReadAllTextAsync(Path.Combine(Output, "report.json"));

        Assert.DoesNotContain("zebra", withoutText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("zebra", withText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Each_spoken_clip_is_delivered_once_through_the_counting_delivery()
    {
        new TestSetFolder(TestSet)
            .Add("names-01", "names", "one two")
            .Add("silence-01", "silence", "", audio: new float[16000])
            .Write();

        var run = await RunAsync(new ScriptedSpeech("one two"), new RecordingScorer());

        Assert.Equal([1, 0], run.Report.GetProperty("Accuracy").GetProperty("Clips").EnumerateArray().Select(clip => clip.GetProperty("Deliveries").GetInt32()));
    }

    [Fact]
    public void The_benchmark_cannot_reach_windows_the_tray_the_clipboard_input_or_the_microphone()
    {
        // Those live only in the app and the Windows platform assembly. The evaluator references neither.
        var referenced = typeof(Benchmark).Assembly.GetReferencedAssemblies().Select(name => name.Name!).ToArray();
        Assert.DoesNotContain(referenced, name => name.StartsWith("Freehand.App", StringComparison.Ordinal)
            || name.StartsWith("Freehand.Platform", StringComparison.Ordinal) || name.StartsWith("Avalonia", StringComparison.Ordinal)
            || name.StartsWith("NAudio", StringComparison.Ordinal));
    }

    private async Task<(int ExitCode, JsonElement Report)> RunAsync(ISpeechSession speech, IContentScorer scorer,
        Split split = Split.Tuning, bool includeText = false)
    {
        var outcome = await Benchmark.RunAsync(new BenchmarkOptions(TestSet, Output) { Split = split, IncludeText = includeText },
            speech, scorer, TextWriter.Null);
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(outcome.ReportPath!));
        return (outcome.ExitCode, document.RootElement.Clone());
    }
}
