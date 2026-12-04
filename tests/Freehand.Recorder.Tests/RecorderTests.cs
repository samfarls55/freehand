using System.Runtime.CompilerServices;
using System.Text.Json;
using Freehand.Abstractions;
using Freehand.Recorder;
using Xunit;
using Evaluator = Freehand.Evaluation.Program;

namespace Freehand.Recorder.Tests;

public sealed class RecorderTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "freehand-recorder-" + Guid.NewGuid().ToString("N"));

    private static readonly Prompt[] Prompts =
    [
        new("a", "names", "Open Freehand.", null, false),
        new("b", "disfluency", "Um, send it, I mean, keep it.", "Keep it.", true),
        new("c", "silence", "", null, false),
        new("d", "short", "Yes.", null, false),
    ];

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Evaluator_accepts_recorder_manifests_and_reads_back_the_exact_samples()
    {
        var speech = Tone(seconds: 1.5, amplitude: 0.25f);
        var set = new TestSet(_folder, Prompts);
        set.Keep(Prompts[0], speech);
        set.Keep(Prompts[1], speech);
        set.Keep(Prompts[2], new float[16000]);

        var tuning = ReadWithEvaluator(TestSet.TuningManifest);
        Assert.Equal(["a", "c"], tuning.Select(clip => clip.Id));
        Assert.Equal(["Open Freehand.", ""], tuning.Select(clip => clip.Reference));
        Assert.Equal(speech, Evaluator.ReadWave(tuning[0].AudioPath));
        Assert.Equal(new float[16000], Evaluator.ReadWave(tuning[1].AudioPath));

        var heldOut = ReadWithEvaluator(TestSet.HeldOutManifest);
        Assert.Equal("b", Assert.Single(heldOut).Id);
        Assert.Equal("Um, send it, I mean, keep it.", heldOut[0].Reference);
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(_folder, TestSet.HeldOutManifest)));
        Assert.Equal("Keep it.", document.RootElement.GetProperty("clips")[0].GetProperty("cleanedReference").GetString());
    }

    [Fact]
    public void Evaluator_rejects_a_clip_changed_after_recording()
    {
        new TestSet(_folder, Prompts).Keep(Prompts[0], Tone(1, 0.2f));
        File.WriteAllBytes(Path.Combine(_folder, "clips", "a.wav"), Wave.Encode(Tone(1, 0.3f)));
        Assert.Throws<InvalidDataException>(() => ReadWithEvaluator(TestSet.TuningManifest));
    }

    [Fact]
    public void Reopening_resumes_at_the_first_unrecorded_prompt_and_keeps_earlier_takes()
    {
        var first = new TestSet(_folder, Prompts);
        Assert.Equal(0, first.NextUnrecorded(0));
        first.Keep(Prompts[0], Tone(1, 0.2f));
        first.Keep(Prompts[2], new float[8000]);

        var reopened = new TestSet(_folder, Prompts);
        Assert.Equal(2, reopened.RecordedCount);
        Assert.Equal(1, reopened.NextUnrecorded(0));
        Assert.Equal(3, reopened.NextUnrecorded(2));
        reopened.Keep(Prompts[3], Tone(1, 0.2f));
        Assert.Equal(["a", "c", "d"], ReadWithEvaluator(TestSet.TuningManifest).Select(clip => clip.Id));
        Assert.Equal(-1, reopened.NextUnrecorded(2));
    }

    [Fact]
    public void An_empty_take_is_refused_so_the_prompt_stays_unrecorded()
    {
        var set = new TestSet(_folder, Prompts);
        Assert.Throws<ArgumentOutOfRangeException>(() => set.Keep(Prompts[2], []));
        Assert.Equal(0, new TestSet(_folder, Prompts).RecordedCount);
    }

    [Fact]
    public void Wave_is_16_kHz_mono_float32()
    {
        var bytes = Wave.Encode([0.5f, -0.5f]);
        Assert.Equal(66, bytes.Length);
        Assert.Equal(3, BitConverter.ToUInt16(bytes, 20));
        Assert.Equal(1, BitConverter.ToUInt16(bytes, 22));
        Assert.Equal(16000, BitConverter.ToInt32(bytes, 24));
        Assert.Equal(32, BitConverter.ToUInt16(bytes, 34));
        Assert.Equal(0.5f, BitConverter.ToSingle(bytes, 58));
    }

    [Fact]
    public void Inspect_warns_about_clipping_silence_and_cut_off_takes()
    {
        var sentence = new Prompt("x", "ten-seconds", string.Join(' ', Enumerable.Repeat("word", 30)), null, false);
        Assert.Empty(Take.Inspect(Tone(8, 0.2f), sentence));
        Assert.Equal(["too short for the prompt"], Take.Inspect(Tone(2, 0.2f), sentence));
        Assert.Equal(["near silent"], Take.Inspect(Tone(8, 0.001f), sentence));
        var clipped = Tone(8, 0.2f);
        clipped[100] = clipped[200] = 1f;
        clipped[300] = -1f;
        Assert.Equal(["clipped"], Take.Inspect(clipped, sentence));
    }

    [Fact]
    public void Silence_controls_skip_the_silence_and_length_warnings()
    {
        Assert.Empty(Take.Inspect(new float[100], Prompts[2]));
    }

    [Fact]
    public async Task Recording_keeps_audio_that_arrives_after_the_stop_request()
    {
        using var stop = new CancellationTokenSource();
        var recording = Take.RecordAsync(new FakeCapture(), stop.Token);
        await stop.CancelAsync();
        var samples = await recording;
        Assert.Equal([1f, 2f, 3f], samples);
    }

    [Fact]
    public void Tracked_prompt_list_meets_the_test_set_brief()
    {
        var prompts = TestSet.LoadPrompts(Path.Combine(AppContext.BaseDirectory, "prompts.json"));
        Assert.InRange(prompts.Length, 150, 200);
        Assert.InRange(prompts.Count(prompt => prompt.HeldOut) / (double)prompts.Length, 0.2, 0.3);
        foreach (var category in prompts.GroupBy(prompt => prompt.Category))
            Assert.True(category.Count() < 4 || category.Any(prompt => prompt.HeldOut), category.Key + " has no held-out prompt");
        Assert.All(prompts.Where(prompt => prompt.Category == "disfluency"), prompt => Assert.False(string.IsNullOrEmpty(prompt.Cleaned)));
        Assert.Contains(prompts, prompt => prompt.Text.Length == 0);
        Assert.Contains(prompts, prompt => prompt.Text.Split(' ').Length >= 150);
    }

    private Freehand.Evaluation.Clip[] ReadWithEvaluator(string manifest)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(_folder, manifest)));
        return Evaluator.ReadManifest(document.RootElement, _folder);
    }

    private static float[] Tone(double seconds, float amplitude) =>
        [.. Enumerable.Range(0, (int)(seconds * 16000)).Select(index => amplitude * MathF.Sin(index * 0.1f))];

    private sealed class FakeCapture : IAudioCapture
    {
        private static readonly float[] BeforeStop = [1f, 2f];
        private static readonly float[] AfterStop = [3f];

        public bool IsCapturing => false;

        public async IAsyncEnumerable<AudioChunk> CaptureAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            yield return new AudioChunk(BeforeStop);
            await Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith(_ => { }, TaskScheduler.Default);
            yield return new AudioChunk(AfterStop);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
