using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Freehand.Abstractions;
using Freehand.Core;
using Freehand.Dictionary;
using Freehand.Testing;
using Shouldly;
using Xunit;

namespace Freehand.CoreTests;

public sealed class ProgressiveTranscriptionTests
{
    [Fact]
    public async Task Completed_segments_are_decoded_before_release_and_delivery_waits_for_the_tail()
    {
        var capture = new QueuedCapture();
        var speech = new ObservedSpeech();
        var key = new FakeHotkeySource();
        var injector = new RecordingTextInjector();
        await using var engine = new DictationEngine(capture, key, speech, injector,
            () => [DictionaryEntry.Correction("cloud code", "Claude Code")]);
        key.Press();
        capture.Send(Tone(15 * AudioChunk.SampleRate + 320));
        await speech.FirstSegment.Task.WaitAsync(TimeSpan.FromSeconds(2));
        engine.State.ShouldBe(DictationState.Recording);
        injector.Injected.ShouldBeEmpty();
        key.Release();
        await LifecycleTests.WaitUntilAsync(() => engine.State == DictationState.Idle);
        // Every sample once, plus a bridge of two seconds either side of the cut.
        speech.Samples.Sum().ShouldBe(15 * AudioChunk.SampleRate + 640 + 2 * SpeechPauses.BridgeSideSamples);
        speech.Samples.ShouldAllBe(n => n <= 15 * AudioChunk.SampleRate);
        injector.Injected.ShouldHaveSingleItem().ShouldBe("Claude Code ");
        engine.LastResult!.AudioDuration.TotalSeconds.ShouldBe(15.04, 0.0001);
    }

    [Fact]
    public async Task Eight_second_policy_decodes_before_ten_second_release_and_preserves_every_sample()
    {
        var capture = new QueuedCapture();
        var speech = new ObservedSpeech();
        var key = new FakeHotkeySource();
        var injector = new RecordingTextInjector();
        var completed = 0;
        var audio = Enumerable.Range(0, 10 * AudioChunk.SampleRate)
            .Select(sample => 0.25f + (float)sample / (20 * AudioChunk.SampleRate)).ToArray();
        Array.Fill(audio, 0f, 6 * AudioChunk.SampleRate + AudioChunk.SampleRate / 5, 2 * AudioChunk.SampleRate / 5);
        await using var engine = new DictationEngine(capture, key, speech, injector, () => [],
            options: new DictationOptions { MaxSegmentSeconds = 8 });
        engine.Completed += (_, _) => completed++;
        key.Press();
        var firstChunkSamples = 8 * AudioChunk.SampleRate + 320;
        await capture.SendAndWaitAsync(audio[..firstChunkSamples]).WaitAsync(TimeSpan.FromSeconds(2));
        await speech.FirstSegment.Task.WaitAsync(TimeSpan.FromSeconds(2));
        engine.State.ShouldBe(DictationState.Recording);
        completed.ShouldBe(0);
        injector.Injected.ShouldBeEmpty();
        speech.Samples.ShouldHaveSingleItem().ShouldBeLessThanOrEqualTo(8 * AudioChunk.SampleRate);
        await capture.SendAndWaitAsync(audio[firstChunkSamples..]).WaitAsync(TimeSpan.FromSeconds(2));
        injector.Injected.ShouldBeEmpty();
        key.Release();
        await LifecycleTests.WaitUntilAsync(() => engine.State == DictationState.Idle);
        // Segment, the bridge across its cut once two seconds follow it, then the tail. The bridge keeps a quarter second
        // of the pause at the cut on each side.
        speech.Samples.Count.ShouldBe(3);
        speech.Samples[1].ShouldBeInRange(2 * SpeechPauses.BridgeSideSamples - 2 * AudioChunk.SampleRate / 5,
            2 * SpeechPauses.BridgeSideSamples);
        speech.Audio[0].ToArray().Concat(speech.Audio[2].ToArray()).ShouldBe(audio.Concat(Tone(320)));
        speech.Samples.ShouldAllBe(count => count <= 8 * AudioChunk.SampleRate);
        engine.LastResult!.AudioDuration.TotalSeconds.ShouldBe(10.02, 0.0001);
        completed.ShouldBe(1);
        injector.Injected.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_cut_inside_a_sentence_loses_the_period_the_model_wrote_at_it()
    {
        var capture = new QueuedCapture();
        // The model ends the first segment with a period; the bridge across the cut reads straight through.
        var speech = new ObservedSpeech { Responses = new(["We had decided to.", "had decided to keep the", "Keep the doors."]) };
        var key = new FakeHotkeySource();
        var injector = new RecordingTextInjector();
        await using var engine = new DictationEngine(capture, key, speech, injector, () => [],
            options: new DictationOptions { MaxSegmentSeconds = 8 }, cleanupEnabled: () => false);
        key.Press();
        await capture.SendAndWaitAsync(Tone(10 * AudioChunk.SampleRate)).WaitAsync(TimeSpan.FromSeconds(2));
        key.Release();
        await LifecycleTests.WaitUntilAsync(() => engine.State == DictationState.Idle);
        speech.Samples[1].ShouldBe(2 * SpeechPauses.BridgeSideSamples);
        injector.Injected.ShouldHaveSingleItem().ShouldBe("We had decided to keep the doors. ");
    }

    [Fact]
    public async Task Release_soon_after_a_cut_bridges_it_with_the_audio_that_followed()
    {
        var capture = new QueuedCapture();
        var speech = new ObservedSpeech();
        var key = new FakeHotkeySource();
        var injector = new RecordingTextInjector();
        // A pause just before eight seconds places the cut there, under two seconds before release.
        var audio = Tone(17 * AudioChunk.SampleRate / 2);
        Array.Fill(audio, 0f, 38 * AudioChunk.SampleRate / 5, 2 * AudioChunk.SampleRate / 5);
        await using var engine = new DictationEngine(capture, key, speech, injector, () => [],
            options: new DictationOptions { MaxSegmentSeconds = 8 });
        key.Press();
        await capture.SendAndWaitAsync(audio).WaitAsync(TimeSpan.FromSeconds(2));
        key.Release();
        await LifecycleTests.WaitUntilAsync(() => engine.State == DictationState.Idle);
        // The bridge waited for release and took all of the tail, which is shorter than two seconds, less any of the
        // pause more than a quarter second from speech.
        speech.Samples.Count.ShouldBe(3);
        speech.Samples[2].ShouldBeLessThan(SpeechPauses.BridgeSideSamples);
        speech.Samples[1].ShouldBeInRange(SpeechPauses.BridgeSideSamples + speech.Samples[2] - 2 * AudioChunk.SampleRate / 5,
            SpeechPauses.BridgeSideSamples + speech.Samples[2]);
    }

    [Fact]
    public async Task Failed_progressive_inference_replays_the_recording_once_and_discards_partial_text()
    {
        var capture = new QueuedCapture();
        var speech = new ObservedSpeech { FailSecondSegment = true };
        var key = new FakeHotkeySource();
        var injector = new RecordingTextInjector();
        await using var engine = new DictationEngine(capture, key, speech, injector, () => [], cleanupEnabled: () => false);
        key.Press();
        capture.Send(Tone(31 * AudioChunk.SampleRate));
        await speech.Failed.Task.WaitAsync(TimeSpan.FromSeconds(2));
        injector.Injected.ShouldBeEmpty();
        key.Release();
        await LifecycleTests.WaitUntilAsync(() => engine.State == DictationState.Idle);
        speech.Resets.ShouldBe(1);
        // The replay decodes three segments and the two bridges between them.
        speech.Samples.Skip(2).Sum().ShouldBe(31 * AudioChunk.SampleRate + 320 + 4 * SpeechPauses.BridgeSideSamples);
        injector.Injected.ShouldHaveSingleItem().ShouldBe("recovered recovered recovered ");
    }

    [Fact]
    public async Task Quit_cancels_an_inference_started_during_recording()
    {
        var capture = new QueuedCapture();
        var speech = new ObservedSpeech { HoldInference = true };
        var key = new FakeHotkeySource();
        var injector = new RecordingTextInjector();
        var engine = new DictationEngine(capture, key, speech, injector, () => []);
        key.Press();
        capture.Send(Tone(16 * AudioChunk.SampleRate));
        await speech.FirstSegment.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await engine.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        injector.Injected.ShouldBeEmpty();
        speech.Disposed.ShouldBeTrue();
    }

    [Fact]
    public async Task Microphone_failure_cancels_background_inference_and_returns_to_idle()
    {
        var capture = new QueuedCapture();
        var speech = new ObservedSpeech { HoldInference = true };
        var key = new FakeHotkeySource();
        var injector = new RecordingTextInjector();
        await using var engine = new DictationEngine(capture, key, speech, injector, () => []);
        key.Press();
        capture.Send(Tone(16 * AudioChunk.SampleRate));
        await speech.FirstSegment.Task.WaitAsync(TimeSpan.FromSeconds(2));
        capture.Fail();
        await LifecycleTests.WaitUntilAsync(() => engine.State == DictationState.Idle);
        injector.Injected.ShouldBeEmpty();
        engine.Feedback!.Outcome.ShouldBe(DictationOutcome.CaptureFailure);
    }

    [Fact]
    public async Task Progressive_capture_obeys_the_recording_limit_including_the_final_callback()
    {
        var capture = new QueuedCapture();
        var speech = new ObservedSpeech();
        var key = new FakeHotkeySource();
        var injector = new RecordingTextInjector();
        await using var engine = new DictationEngine(capture, key, speech, injector, () => [],
            options: new DictationOptions { RecordingLimit = TimeSpan.FromSeconds(16) });
        key.Press();
        capture.Send(Tone(17 * AudioChunk.SampleRate));
        await LifecycleTests.WaitUntilAsync(() => engine.State == DictationState.Idle);
        speech.Samples.Sum().ShouldBe(16 * AudioChunk.SampleRate + 2 * SpeechPauses.BridgeSideSamples);
        injector.Injected.ShouldHaveSingleItem();
        engine.LastResult!.AudioDuration.ShouldBe(TimeSpan.FromSeconds(16));
    }

    [Fact]
    public async Task A_model_that_continues_a_prefix_redecodes_all_the_audio_and_keeps_the_settled_words()
    {
        var capture = new QueuedCapture();
        var speech = new ContinuingSpeech("We had decided to keep the doors open until the new hinges arrive.");
        var key = new FakeHotkeySource();
        var injector = new RecordingTextInjector();
        await using var engine = new DictationEngine(capture, key, speech, injector, () => [],
            options: new DictationOptions { MaxSegmentSeconds = 8 });
        key.Press();
        await capture.SendAndWaitAsync(Tone(15 * AudioChunk.SampleRate + 320)).WaitAsync(TimeSpan.FromSeconds(2));
        key.Release();
        await LifecycleTests.WaitUntilAsync(() => engine.State == DictationState.Idle);
        // No bridges: every sample so far each time, and at the end behind the words that can no longer change.
        speech.Samples.ShouldBeInOrder();
        speech.Samples[^1].ShouldBe(15 * AudioChunk.SampleRate + 640);
        speech.Prefixes[0].ShouldBeNull();
        speech.Prefixes[^1].ShouldBe("We had decided to keep");
        injector.Injected.ShouldHaveSingleItem().ShouldBe("We had decided to keep the doors open until the new hinges arrive. ");
    }

    [Fact]
    public async Task A_model_that_continues_a_prefix_decodes_while_recording_without_changing_the_transcript()
    {
        var capture = new QueuedCapture();
        var speech = new ContinuingSpeech("We had decided to keep the doors open until the new hinges arrive.");
        var key = new FakeHotkeySource();
        var injector = new RecordingTextInjector();
        await using var engine = new DictationEngine(capture, key, speech, injector, () => [],
            options: new DictationOptions { MaxSegmentSeconds = 2 });
        key.Press();
        await capture.SendAndWaitAsync(Tone(3 * AudioChunk.SampleRate)).WaitAsync(TimeSpan.FromSeconds(2));
        // The first segment is decoded before release, though too short to settle anything.
        await speech.FirstSegment.Task.WaitAsync(TimeSpan.FromSeconds(2));
        key.Release();
        await LifecycleTests.WaitUntilAsync(() => engine.State == DictationState.Idle);
        speech.Samples.Count.ShouldBeGreaterThan(1);
        speech.Prefixes.ShouldAllBe(prefix => prefix == null);
        injector.Injected.ShouldHaveSingleItem().ShouldBe("We had decided to keep the doors open until the new hinges arrive. ");
    }

    [Fact]
    public async Task A_model_that_continues_a_prefix_stops_a_drafting_pass_when_the_recording_ends()
    {
        var capture = new QueuedCapture();
        var speech = new ContinuingSpeech("We had decided to keep the doors open until the new hinges arrive.") { HoldFirst = true };
        var key = new FakeHotkeySource();
        var injector = new RecordingTextInjector();
        await using var engine = new DictationEngine(capture, key, speech, injector, () => [],
            options: new DictationOptions { MaxSegmentSeconds = 2 });
        key.Press();
        await capture.SendAndWaitAsync(Tone(3 * AudioChunk.SampleRate)).WaitAsync(TimeSpan.FromSeconds(2));
        await speech.FirstSegment.Task.WaitAsync(TimeSpan.FromSeconds(2));
        key.Release();
        await LifecycleTests.WaitUntilAsync(() => engine.State == DictationState.Idle);
        speech.Aborts.ShouldBe(1);
        injector.Injected.ShouldHaveSingleItem().ShouldBe("We had decided to keep the doors open until the new hinges arrive. ");
    }

    [Fact]
    public async Task A_model_that_continues_a_prefix_never_hears_more_than_a_worker_accepts()
    {
        var capture = new QueuedCapture();
        var speech = new ContinuingSpeech("We had decided to keep the doors open until the new hinges arrive.");
        var key = new FakeHotkeySource();
        await using var engine = new DictationEngine(capture, key, speech, new RecordingTextInjector(), () => [],
            options: new DictationOptions { MaxSegmentSeconds = 8 });
        key.Press();
        await capture.SendAndWaitAsync(Tone(75 * AudioChunk.SampleRate)).WaitAsync(TimeSpan.FromSeconds(2));
        key.Release();
        await LifecycleTests.WaitUntilAsync(() => engine.State == DictationState.Idle);
        speech.Samples.Max().ShouldBeLessThanOrEqualTo(AudioSegmenter.SegmentCeilingSeconds * AudioChunk.SampleRate);
        speech.Samples[^1].ShouldBeLessThan(30 * AudioChunk.SampleRate);
    }

    private static float[] Tone(int samples) => Enumerable.Repeat(0.5f, samples).ToArray();

    private sealed class QueuedCapture : IAudioCapture
    {
        private readonly Channel<(float[] Samples, TaskCompletionSource? Consumed)> _chunks =
            Channel.CreateUnbounded<(float[], TaskCompletionSource?)>();
        public bool IsCapturing { get; private set; }
        internal void Send(float[] samples) => _chunks.Writer.TryWrite((samples, null));
        internal Task SendAndWaitAsync(float[] samples)
        {
            var consumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _chunks.Writer.TryWrite((samples, consumed));
            return consumed.Task;
        }
        internal void Fail() => _chunks.Writer.TryComplete(new IOException("Microphone disconnected"));
        public async IAsyncEnumerable<AudioChunk> CaptureAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            IsCapturing = true;
            while (true)
            {
                (float[] Samples, TaskCompletionSource? Consumed) chunk;
                try { chunk = await _chunks.Reader.ReadAsync(cancellationToken); }
                catch (OperationCanceledException) { break; }
                yield return new AudioChunk(chunk.Samples);
                chunk.Consumed?.TrySetResult();
            }
            // Preserve the capture callback that arrives while the device stops.
            yield return new AudioChunk(Tone(320));
            IsCapturing = false;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Hears the whole sentence in any audio and writes whatever follows the prefix.</summary>
    private sealed class ContinuingSpeech(string sentence) : ISpeechSession
    {
        internal List<int> Samples { get; } = [];
        internal List<string?> Prefixes { get; } = [];
        internal TaskCompletionSource FirstSegment { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // Holds the first pass until it is aborted.
        internal bool HoldFirst { get; init; }
        internal int Aborts { get; private set; }
        private readonly TaskCompletionSource _aborted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsReady => true;
        public bool SupportsPrefix => true;
        public ValueTask AbortPassAsync()
        {
            Aborts++;
            _aborted.TrySetResult();
            return ValueTask.CompletedTask;
        }
        public ModelState State => ModelState.Ready;
        public event EventHandler? Changed { add { } remove { } }
        public ValueTask BeginWorkAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public void FinishWork() { }
        public void SetIdleTimeout(TimeSpan timeout) { }
        public ValueTask<bool> LoadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(true);
        public ValueTask ResetAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask<string> TranscribeAsync(ReadOnlyMemory<float> samples, IReadOnlyList<string> biasPhrases, CancellationToken cancellationToken) =>
            Decode(samples, null);
        public ValueTask<string> TranscribeAsync(ReadOnlyMemory<float> samples, IReadOnlyList<string> biasPhrases, string prefix,
            CancellationToken cancellationToken) => Decode(samples, prefix);
        private async ValueTask<string> Decode(ReadOnlyMemory<float> samples, string? prefix)
        {
            Samples.Add(samples.Length);
            Prefixes.Add(prefix);
            var first = FirstSegment.TrySetResult();
            if (HoldFirst && first) await _aborted.Task;
            return sentence[(prefix?.Length ?? 0)..].TrimStart();
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ObservedSpeech : ISpeechSession
    {
        internal bool FailSecondSegment { get; init; }
        internal bool HoldInference { get; init; }
        internal Queue<string>? Responses { get; init; }
        internal List<int> Samples { get; } = [];
        internal List<ReadOnlyMemory<float>> Audio { get; } = [];
        internal TaskCompletionSource FirstSegment { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Failed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Resets { get; private set; }
        internal bool Disposed { get; private set; }
        public bool IsReady => true;
        public ModelState State => ModelState.Ready;
        public event EventHandler? Changed { add { } remove { } }
        public ValueTask BeginWorkAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public void FinishWork() { }
        public void SetIdleTimeout(TimeSpan timeout) { }
        public ValueTask<bool> LoadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(true);
        public ValueTask ResetAsync(CancellationToken cancellationToken) { Resets++; return ValueTask.CompletedTask; }
        public async ValueTask<string> TranscribeAsync(ReadOnlyMemory<float> samples, IReadOnlyList<string> biasPhrases, CancellationToken cancellationToken)
        {
            Samples.Add(samples.Length);
            Audio.Add(samples);
            FirstSegment.TrySetResult();
            if (HoldInference) await Task.Delay(Timeout.Infinite, cancellationToken);
            if (FailSecondSegment && Samples.Count == 2) { Failed.TrySetResult(); throw new IOException("Worker failed"); }
            if (Responses is not null) return Responses.Dequeue();
            return FailSecondSegment ? Resets == 0 ? "stale" : "recovered" : Samples.Count == 1 ? "cloud" : "code";
        }
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
}
