using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using Freehand.Abstractions;

namespace Freehand.Speech;

/// <summary>Serializes IPC and worker transitions, and stops idle model residency.</summary>
public sealed class SpeechWorkerClient : ISpeechSession
{
    private readonly Lazy<ParakeetHotwords> _hotwords = new(() => new ParakeetHotwords(
        Path.Combine(AppContext.BaseDirectory, ParakeetHotwords.VocabularyFile)));

    /// <inheritdoc />
    public bool SupportsBiasPhrase(string phrase) => _hotwords.Value.Supports(phrase);

    private readonly IWorkerLauncher _launcher;
    private readonly IModelAssets _models;
    private readonly WorkerOptions _options;
    private readonly Action<Guid, string>? _reportFailure;
    private readonly SemaphoreSlim _gate = new(1);
    // Requests hold the gate; an abort can arrive while one runs, so writes to the pipe take this too.
    private readonly SemaphoreSlim _writing = new(1);
    private Guid? _transcribing;
    private readonly object _idleSync = new();
    private readonly TimeProvider _time;
    private NamedPipeServerStream? _pipe;
    private IWorkerProcess? _process;
    private CancellationTokenSource? _idle;
    private Task _idleTask = Task.CompletedTask;
    private CancellationTokenSource? _preparation;
    private Task _preparationTask = Task.CompletedTask;
    private long _preparationCount;
    private TimeSpan _idleTimeout;
    private long _generation;
    private int _active;
    private bool _disposed;
    private ModelState _state;
    /// <summary>Current state, accounting for an exited worker.</summary>
    public ModelState State => _state == ModelState.Ready && _process?.HasExited != false ? ModelState.Unloaded : _state;
    /// <inheritdoc />
    public bool IsReady => State == ModelState.Ready;
    /// <summary>Worker PID for local engineering measurements.</summary>
    public int? WorkerId { get { var process = _process; return process?.HasExited == false ? process.Id : null; } }
    /// <summary>Most recent connection and loading duration.</summary>
    public TimeSpan LastLoadTime { get; private set; }
    /// <summary>Most recent successful transcription request duration, including IPC.</summary>
    public TimeSpan LastInferenceTime { get; private set; }
    private long _lastTranscribed;
    /// <summary>Successful background preparations for local engineering measurements.</summary>
    public long PreparationCount => Interlocked.Read(ref _preparationCount);
    /// <inheritdoc />
    public event EventHandler? Changed;
    /// <summary>Creates an unloaded session. No child starts here.</summary>
    public SpeechWorkerClient(IWorkerLauncher launcher, IModelAssets models, WorkerOptions? options = null, TimeProvider? time = null,
        Action<Guid, string>? reportFailure = null)
    {
        _launcher = launcher; _models = models; _options = options ?? new WorkerOptions();
        _idleTimeout = _options.IdleTimeout; _time = time ?? TimeProvider.System;
        _reportFailure = reportFailure;
    }
    /// <inheritdoc />
    public ValueTask BeginWorkAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_idleSync) { ObjectDisposedException.ThrowIf(_disposed, this); CancelIdle(); _active++; StartPreparation(); }
        return ValueTask.CompletedTask;
    }
    /// <inheritdoc />
    public void FinishWork()
    {
        lock (_idleSync)
        {
            if (_active > 0) _active--;
            if (!_disposed && _active == 0) { _preparation?.Cancel(); ScheduleIdle(); }
        }
    }
    /// <inheritdoc />
    public void SetIdleTimeout(TimeSpan timeout)
    {
        if (timeout != Timeout.InfiniteTimeSpan) ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        lock (_idleSync) { _idleTimeout = timeout; if (!_disposed && _active == 0) ScheduleIdle(); }
    }
    private void CancelIdle() { _generation++; _idle?.Cancel(); }
    private void ScheduleIdle()
    {
        CancelIdle();
        if (_idleTimeout == Timeout.InfiniteTimeSpan) return;
        var source = new CancellationTokenSource(); _idle = source;
        var generation = _generation;
        _idleTask = IdleAsync(source, generation);
    }
    private async Task IdleAsync(CancellationTokenSource source, long generation)
    {
        try
        {
            await Task.Delay(_idleTimeout, _time, source.Token).ConfigureAwait(false);
            await _gate.WaitAsync(source.Token).ConfigureAwait(false);
            try
            {
                lock (_idleSync) { if (_disposed || _active > 0 || generation != _generation) return; }
                await StopWorkerAsync().ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception) { SetState(ModelState.Failed); }
        finally { lock (_idleSync) { if (ReferenceEquals(_idle, source)) _idle = null; } source.Dispose(); }
    }
    private void StartPreparation()
    {
        if (!_options.PrepareWhileActive || _preparation is not null || !IsReady) return;
        var source = new CancellationTokenSource();
        _preparation = source;
        _preparationTask = Task.Run(() => PrepareWhileActiveAsync(source), CancellationToken.None);
    }
    private async Task PrepareWhileActiveAsync(CancellationTokenSource source)
    {
        try
        {
            while (true)
            {
                await _gate.WaitAsync(source.Token).ConfigureAwait(false);
                try
                {
                    // A recent decode has kept the GPU ready, and a preparation running at release would delay the last one.
                    if (_time.GetElapsedTime(_lastTranscribed) >= TimeSpan.FromSeconds(1))
                    {
                        // FinishWork cancels waits between requests, never an in-flight pipe
                        // read. Bound that read separately so Quit cannot wait a full segment.
                        using var deadline = new CancellationTokenSource(_options.ShutdownTimeout);
                        try
                        {
                            Task<WorkerMessage> request;
                            lock (_idleSync)
                            {
                                if (_disposed || _active == 0 || source.IsCancellationRequested || !IsReady) return;
                                request = RequestAsync("prepare", null, 0, default, deadline.Token);
                            }
                            var response = await request.ConfigureAwait(false);
                            if (response.Kind != "prepared") throw new InvalidDataException("Unexpected preparation reply");
                            Interlocked.Increment(ref _preparationCount);
                        }
                        catch (Exception)
                        {
                            await StopWorkerAsync().ConfigureAwait(false);
                            SetState(ModelState.Failed);
                            return;
                        }
                    }
                }
                finally { _gate.Release(); }
                await Task.Delay(TimeSpan.FromMilliseconds(500), _time, source.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        finally
        {
            lock (_idleSync)
            {
                _preparation = null;
                // A new recording may arrive while the previous request drains.
                if (!_disposed && _active > 0 && source.IsCancellationRequested) StartPreparation();
            }
            source.Dispose();
        }
    }
    /// <inheritdoc />
    public async ValueTask<bool> LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (IsReady) return true;
            await StopWorkerAsync().ConfigureAwait(false);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(_options.StartupTimeout);
            var started = Stopwatch.GetTimestamp();
            try
            {
                if (!await _models.VerifyAsync(deadline.Token).ConfigureAwait(false)) { SetState(ModelState.Failed); return false; }
                SetState(ModelState.Starting);
                var name = "Freehand.speech." + Guid.NewGuid().ToString("N");
                var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                _pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                _process = _launcher.Launch(name, secret);
                await _pipe.WaitForConnectionAsync(deadline.Token).ConfigureAwait(false);
                var hello = await WorkerProtocol.ReadAsync(_pipe, deadline.Token).ConfigureAwait(false);
                if (hello.Kind != "hello" || hello.RequestId != Guid.Empty || hello.Value != secret || hello.ProcessId != _process.Id)
                    throw new InvalidDataException("Worker authentication failed");
                await WorkerProtocol.WriteAsync(_pipe, new WorkerMessage(WorkerProtocol.Version, Guid.Empty, "ack"), deadline.Token).ConfigureAwait(false);
                SetState(ModelState.Loading);
                var response = await RequestAsync("load", _models.ResolvedDirectory, 0, default, deadline.Token, model: _models.Manifest).ConfigureAwait(false);
                if (response.Kind != "ready") throw new InvalidDataException("Worker did not become ready");
                LastLoadTime = Stopwatch.GetElapsedTime(started);
                SetState(ModelState.Ready); return true;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                await StopWorkerAsync().ConfigureAwait(false); SetState(ModelState.Failed); throw new TimeoutException("Worker startup timed out");
            }
            catch
            {
                await StopWorkerAsync().ConfigureAwait(false); SetState(ModelState.Failed); throw;
            }
        }
        finally { _gate.Release(); }
    }
    /// <inheritdoc />
    public ValueTask<string> TranscribeAsync(ReadOnlyMemory<float> samples, IReadOnlyList<string> biasPhrases, CancellationToken cancellationToken)
        => Transcribe(samples, biasPhrases, null, cancellationToken);
    /// <inheritdoc />
    public bool SupportsPrefix => _models.Manifest.UsesGpu;
    /// <inheritdoc />
    public async ValueTask AbortPassAsync()
    {
        await _writing.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            // The worker ignores an abort that arrives after its transcription replied.
            if (_transcribing is { } request && _pipe is { } pipe)
                await WorkerProtocol.WriteAsync(pipe, new WorkerMessage(WorkerProtocol.Version, request, "abort"), CancellationToken.None).ConfigureAwait(false);
        }
        finally { _writing.Release(); }
    }
    /// <inheritdoc />
    public ValueTask<string> TranscribeAsync(ReadOnlyMemory<float> samples, IReadOnlyList<string> biasPhrases, string prefix,
        CancellationToken cancellationToken) => Transcribe(samples, biasPhrases, prefix, cancellationToken);
    private async ValueTask<string> Transcribe(ReadOnlyMemory<float> samples, IReadOnlyList<string> biasPhrases, string? prefix,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!IsReady) throw new IOException("Worker exited");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(_options.InferenceTimeout);
            try
            {
                var phrases = biasPhrases.Where(SupportsBiasPhrase)
                    .Take(WorkerProtocol.MaxBiasPhrases).ToArray();
                var started = Stopwatch.GetTimestamp();
                var response = await RequestAsync("transcribe", null, samples.Length, samples, deadline.Token, phrases,
                    prefix: prefix).ConfigureAwait(false);
                if (response.Kind != "text") throw new InvalidDataException("Unexpected transcription reply");
                LastInferenceTime = Stopwatch.GetElapsedTime(started);
                _lastTranscribed = _time.GetTimestamp();
                return response.Value ?? string.Empty;
            }
            catch (OperationCanceledException)
            {
                // A cancelled pipe read can leave an obsolete reply behind. A replacement
                // worker keeps the next accepted recording from consuming that reply.
                await StopWorkerAsync().ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested) throw;
                throw new TimeoutException("Inference segment timed out");
            }
        }
        finally { _gate.Release(); }
    }
    private async Task<WorkerMessage> RequestAsync(string kind, string? value, int count, ReadOnlyMemory<float> samples, CancellationToken token,
        string[]? biasPhrases = null, ModelManifest? model = null, string? prefix = null)
    {
        var request = new WorkerMessage(WorkerProtocol.Version, Guid.NewGuid(), kind, value, count, BiasPhrases: biasPhrases, Model: model, Prefix: prefix);
        var pipe = _pipe ?? throw new IOException("Worker disconnected");
        await _writing.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await WorkerProtocol.WriteAsync(pipe, request, token).ConfigureAwait(false);
            if (count > 0) await WorkerProtocol.WriteAudioAsync(pipe, samples, token).ConfigureAwait(false);
            if (kind == "transcribe") _transcribing = request.RequestId;
        }
        finally { _writing.Release(); }
        var response = await WorkerProtocol.ReadAsync(pipe, token).ConfigureAwait(false);
        await _writing.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        _transcribing = null;
        _writing.Release();
        // A reply from any obsolete request cannot reach delivery.
        if (response.RequestId != request.RequestId) throw new InvalidDataException("Obsolete worker reply");
        if (response.Kind == "error")
        {
            // Only fixed reason codes cross into diagnostics. Native exception
            // messages and unrecognized pipe values can contain private data.
            var reason = Enum.TryParse<WorkerFailure>(response.Value, out var parsed) && Enum.IsDefined(parsed)
                ? parsed : WorkerFailure.Protocol;
            _reportFailure?.Invoke(request.RequestId, reason.ToString());
            throw new InvalidDataException(reason == WorkerFailure.NoDiscreteGpu
                ? "This speech model needs a discrete Vulkan GPU, and none was found. It never runs on the CPU."
                : "Worker reported " + reason);
        }
        return response;
    }
    /// <inheritdoc />
    public async ValueTask ResetAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await StopWorkerAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }
    private async Task StopWorkerAsync()
    {
        var process = _process;
        if (process is null) { _pipe?.Dispose(); _pipe = null; SetState(ModelState.Unloaded); return; }
        SetState(ModelState.Stopping);
        using var deadline = new CancellationTokenSource(_options.ShutdownTimeout);
        try
        {
            if (!process.HasExited && _pipe?.IsConnected == true)
            {
                var reply = await RequestAsync("shutdown", null, 0, default, deadline.Token).ConfigureAwait(false);
                if (reply.Kind != "stopped") throw new InvalidDataException("Worker shutdown not acknowledged");
                await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or OperationCanceledException or InvalidOperationException) { }
        finally
        {
            if (!process.HasExited) process.Terminate();
            _pipe?.Dispose(); _pipe = null;
            _process = null;
            await process.DisposeAsync().ConfigureAwait(false);
            SetState(ModelState.Unloaded);
        }
    }
    private void SetState(ModelState state) { _state = state; Changed?.Invoke(this, EventArgs.Empty); }
    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        Task idle, preparation;
        lock (_idleSync)
        {
            if (_disposed) return;
            _disposed = true; CancelIdle(); _preparation?.Cancel(); idle = _idleTask; preparation = _preparationTask;
        }
        await preparation.ConfigureAwait(false);
        await idle.ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        try { await StopWorkerAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }
}
