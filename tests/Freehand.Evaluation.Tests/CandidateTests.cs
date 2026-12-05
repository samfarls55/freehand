using System.Text.Json;
using Freehand.Abstractions;
using Freehand.Evaluation;
using Xunit;

namespace Freehand.Evaluation.Tests;

/// <summary>Settings the bake-off varies between candidate runs without code changes.</summary>
public sealed class CandidateTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "freehand-candidate-" + Guid.NewGuid().ToString("N"));
    private string TestSet => Path.Combine(_root, "test-set");
    private string Output => Path.Combine(_root, "out");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task The_maximum_segment_length_is_a_setting_beyond_the_cpu_models_fifteen_seconds_and_appears_in_the_report()
    {
        new TestSetFolder(TestSet).Add("thirty-seconds-01", "thirty-seconds", "one two", audio: TestSetFolder.Tone(40)).Write();
        var speech = new ScriptedSpeech("one", "two", "one", "two");

        var run = await RunAsync(speech, new BenchmarkOptions(TestSet, Output) { MaxSegmentSeconds = 30, RecordingSpeed = false });

        Assert.All(speech.SegmentSeconds, seconds => Assert.InRange(seconds, 0, 30));
        Assert.Contains(speech.SegmentSeconds, seconds => seconds > 15);
        Assert.Equal(30, run.Report.GetProperty("MaxSegmentSeconds").GetInt32());
    }

    [Fact]
    public async Task A_dictionary_file_offers_its_terms_as_bias_and_the_report_names_it()
    {
        new TestSetFolder(TestSet).Add("names-01", "names", "call Priya").Write();
        var dictionary = Path.Combine(_root, "dictionary.txt");
        await File.WriteAllTextAsync(dictionary, "Priya\nKubernetes\n");
        var speech = new ScriptedSpeech("call Priya", "call Priya");

        var run = await RunAsync(speech, new BenchmarkOptions(TestSet, Output) { Dictionary = dictionary, RecordingSpeed = false });

        Assert.All(speech.Bias, bias => Assert.Equal(["Priya", "Kubernetes"], bias));
        var used = run.Report.GetProperty("Dictionary");
        Assert.Equal(dictionary, used.GetProperty("Path").GetString());
        Assert.Equal(2, used.GetProperty("Entries").GetInt32());
        Assert.Equal(64, used.GetProperty("Sha256").GetString()!.Length);
    }

    [Fact]
    public async Task Without_a_dictionary_file_no_bias_is_offered_and_the_report_says_so()
    {
        new TestSetFolder(TestSet).Add("names-01", "names", "call Priya").Write();
        var speech = new ScriptedSpeech("call Priya", "call Priya");

        var run = await RunAsync(speech, new BenchmarkOptions(TestSet, Output) { RecordingSpeed = false });

        Assert.All(speech.Bias, Assert.Empty);
        Assert.False(run.Report.TryGetProperty("Dictionary", out _));
    }

    [Fact]
    public async Task A_model_that_cannot_load_stops_the_run_with_the_reason_before_any_clip_is_replayed()
    {
        new TestSetFolder(TestSet).Add("names-01", "names", "call Priya").Write();
        var console = new StringWriter();
        var speech = new UnloadableSpeech("This speech model needs a discrete Vulkan GPU, and none was found.");

        var outcome = await Benchmark.RunAsync(new BenchmarkOptions(TestSet, Output), speech, new RecordingScorer(), console);

        Assert.NotEqual(0, outcome.ExitCode);
        Assert.Null(outcome.ReportPath);
        Assert.Contains("needs a discrete Vulkan GPU", console.ToString(), StringComparison.Ordinal);
    }

    private sealed class UnloadableSpeech(string reason) : ISpeechSession
    {
        public bool IsReady => false;
        public ModelState State => ModelState.Failed;
        public event EventHandler? Changed { add { } remove { } }
        public ValueTask BeginWorkAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public void FinishWork() { }
        public void SetIdleTimeout(TimeSpan timeout) { }
        public ValueTask<bool> LoadAsync(CancellationToken cancellationToken) => throw new InvalidDataException(reason);
        public ValueTask ResetAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask<string> TranscribeAsync(ReadOnlyMemory<float> samples, IReadOnlyList<string> biasPhrases, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No clip should be replayed.");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static async Task<(int ExitCode, JsonElement Report)> RunAsync(ISpeechSession speech, BenchmarkOptions options)
    {
        var outcome = await Benchmark.RunAsync(options, speech, new RecordingScorer(), TextWriter.Null);
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(outcome.ReportPath!));
        return (outcome.ExitCode, document.RootElement.Clone());
    }
}
