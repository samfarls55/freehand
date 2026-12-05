using Freehand.Abstractions;
using Freehand.App;
using Freehand.Core;
using Freehand.Speech;
using Freehand.Testing;
using Xunit;

namespace Freehand.AppTests;

// Model choice through the dictation engine's ports: the speech session behind the engine is
// swapped, the key is a fake, and delivery is recorded.
public sealed class ServedSpeechTests
{
    [Fact]
    public async Task GPU_model_is_served_and_the_key_is_armed_only_after_it_loads()
    {
        var gpu = new ScriptedSession("gpu words");
        var cpu = new ScriptedSession("cpu words");
        await using var served = new ServedSpeech(cpu, gpu, _ => { });
        var hotkey = new FakeHotkeySource();
        var injector = new RecordingTextInjector();
        await using var engine = Engine(served, hotkey, injector);

        var serving = served.ServeAsync(engine.Start, CancellationToken.None);
        Assert.False(serving.IsCompleted);
        Assert.False(hotkey.IsRunning);
        Assert.Equal(1, gpu.ActiveReservations);
        gpu.Loaded.SetResult(true);

        Assert.True(await serving);
        Assert.True(hotkey.IsRunning);
        Assert.Equal(0, gpu.ActiveReservations);
        Assert.Equal(ModelResolver.GpuModel, served.Model);
        Assert.False(served.GpuModelFailed);
        await DictateAsync(engine, hotkey);
        Assert.Equal(["gpu words "], injector.Injected);
        Assert.Equal(0, cpu.Transcriptions);
    }

    [Fact]
    public async Task CPU_model_is_served_when_no_GPU_model_is_installed()
    {
        var cpu = new ScriptedSession("cpu words");
        await using var served = new ServedSpeech(cpu, gpu: null, _ => { });
        var hotkey = new FakeHotkeySource();
        var injector = new RecordingTextInjector();
        await using var engine = Engine(served, hotkey, injector);

        // The CPU model loads when dictation starts, as it always has, so the key arms at once.
        Assert.True(await served.ServeAsync(engine.Start, CancellationToken.None));
        Assert.True(hotkey.IsRunning);
        Assert.Equal(ModelResolver.CpuModel, served.Model);
        cpu.Loaded.SetResult(true);
        await DictateAsync(engine, hotkey);
        Assert.Equal(["cpu words "], injector.Injected);
    }

    [Fact]
    public async Task A_downloaded_GPU_model_serves_the_next_dictation_and_releases_the_CPU_model()
    {
        var cpu = new ScriptedSession("cpu words");
        await using var served = new ServedSpeech(cpu, gpu: null, _ => { });
        var hotkey = new FakeHotkeySource();
        var injector = new RecordingTextInjector();
        await using var engine = Engine(served, hotkey, injector);
        Assert.True(await served.ServeAsync(engine.Start, CancellationToken.None));
        cpu.Loaded.SetResult(true);
        await DictateAsync(engine, hotkey);

        var gpu = new ScriptedSession("gpu words");
        await served.InstallAsync(gpu, CancellationToken.None);
        gpu.Loaded.SetResult(true);
        Assert.True(await served.ServeAsync(engine.Start, CancellationToken.None));
        await DictateAsync(engine, hotkey);

        Assert.Equal(["cpu words ", "gpu words "], injector.Injected);
        Assert.Equal(1, cpu.Resets);
        Assert.Equal(ModelResolver.GpuModel, served.Model);
    }

    public static TheoryData<string, Exception?> GpuFailures => new()
    {
        { "speech-gpu-fallback-ModelUnverified", null },
        { "speech-gpu-fallback-InvalidDataException", new InvalidDataException("Worker reported NoDiscreteGpu") },
        { "speech-gpu-fallback-TimeoutException", new TimeoutException("Worker startup timed out") },
        { "speech-gpu-fallback-IOException", new IOException("Worker disconnected") },
        { "speech-gpu-fallback-Win32Exception", new System.ComponentModel.Win32Exception(5) },
    };

    [Theory]
    [MemberData(nameof(GpuFailures))]
    public async Task Failed_GPU_load_falls_back_to_the_CPU_model_and_logs_why(string reason, Exception? failure)
    {
        var gpu = new ScriptedSession("gpu words");
        var cpu = new ScriptedSession("cpu words");
        var log = new List<string>();
        await using var served = new ServedSpeech(cpu, gpu, log.Add);
        var hotkey = new FakeHotkeySource();
        var injector = new RecordingTextInjector();
        await using var engine = Engine(served, hotkey, injector);
        if (failure is null) gpu.Loaded.SetResult(false); else gpu.Loaded.SetException(failure);

        Assert.True(await served.ServeAsync(engine.Start, CancellationToken.None));

        Assert.Equal([reason], log);
        Assert.True(hotkey.IsRunning);
        Assert.True(gpu.Disposed);
        Assert.Equal(ModelResolver.CpuModel, served.Model);
        Assert.True(served.GpuModelFailed);
        cpu.Loaded.SetResult(true);
        await DictateAsync(engine, hotkey);
        Assert.Equal(["cpu words "], injector.Injected);
        Assert.Equal(0, gpu.Transcriptions);
    }

    [Fact]
    public async Task An_unexpected_GPU_load_error_is_not_mistaken_for_a_fallback()
    {
        var gpu = new ScriptedSession("gpu words");
        var log = new List<string>();
        await using var served = new ServedSpeech(new ScriptedSession("cpu words"), gpu, log.Add);
        var armed = false;
        gpu.Loaded.SetException(new InvalidOperationException("Unexpected"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => served.ServeAsync(() => armed = true, CancellationToken.None));

        Assert.False(armed);
        Assert.Empty(log);
        Assert.False(served.GpuModelFailed);
        Assert.Equal(0, gpu.ActiveReservations);
    }

    [Fact]
    public async Task Cancelling_GPU_preparation_does_not_arm_the_key()
    {
        var gpu = new ScriptedSession("gpu words");
        await using var served = new ServedSpeech(new ScriptedSession("cpu words"), gpu, _ => { });
        using var cancellation = new CancellationTokenSource();
        var armed = false;

        var serving = served.ServeAsync(() => armed = true, cancellation.Token);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => serving);
        Assert.False(armed);
        Assert.Equal(0, gpu.ActiveReservations);
    }

    [Fact]
    public async Task Idle_timeout_applies_to_the_CPU_model_only()
    {
        var gpu = new ScriptedSession("gpu words");
        var cpu = new ScriptedSession("cpu words");
        await using var served = new ServedSpeech(cpu, gpu, _ => { });

        served.SetIdleTimeout(TimeSpan.FromMinutes(5));

        Assert.Equal(TimeSpan.FromMinutes(5), cpu.IdleTimeout);
        Assert.Null(gpu.IdleTimeout);
    }

    // These tests check which model is served, not cleanup. With cleanup on, the first dictation also
    // loads the bundled cleanup tagger, which on a busy CI runner outlasted the 5 s completion wait.
    private static DictationEngine Engine(ISpeechSession speech, FakeHotkeySource hotkey, RecordingTextInjector injector) =>
        new(FakeAudioCapture.Tone(1), hotkey, speech, injector, () => [], cleanupEnabled: () => false);

    private static async Task DictateAsync(DictationEngine engine, FakeHotkeySource hotkey)
    {
        var captured = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Changed += (_, _) => { if (engine.Level > 0) captured.TrySetResult(); };
        engine.Completed += (_, _) => completed.TrySetResult();
        hotkey.Press();
        await captured.Task.WaitAsync(TimeSpan.FromSeconds(5));
        hotkey.Release();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>A speech session that returns fixed text once its load is completed by the test.</summary>
    private sealed class ScriptedSession(string text) : ISpeechSession
    {
        internal TaskCompletionSource<bool> Loaded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int ActiveReservations { get; private set; }
        internal int Transcriptions { get; private set; }
        internal TimeSpan? IdleTimeout { get; private set; }
        internal bool Disposed { get; private set; }
        internal int Resets { get; private set; }
        public ModelState State => IsReady ? ModelState.Ready : ModelState.Unloaded;
        public bool IsReady { get; private set; }
        public event EventHandler? Changed { add { } remove { } }
        public ValueTask BeginWorkAsync(CancellationToken cancellationToken) { ActiveReservations++; return ValueTask.CompletedTask; }
        public void FinishWork() => ActiveReservations--;
        public async ValueTask<bool> LoadAsync(CancellationToken cancellationToken) =>
            IsReady = await Loaded.Task.WaitAsync(cancellationToken);
        public ValueTask<string> TranscribeAsync(ReadOnlyMemory<float> samples, IReadOnlyList<string> biasPhrases, CancellationToken cancellationToken)
        {
            Transcriptions++;
            return ValueTask.FromResult(text);
        }
        public ValueTask ResetAsync(CancellationToken cancellationToken) { Resets++; IsReady = false; return ValueTask.CompletedTask; }
        public void SetIdleTimeout(TimeSpan timeout) => IdleTimeout = timeout;
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
}
