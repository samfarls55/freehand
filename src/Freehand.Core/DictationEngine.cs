using System.Diagnostics;
using System.Threading.Channels;
using Freehand.Abstractions;
using Freehand.Dictionary;

namespace Freehand.Core;

/// <summary>The lifecycle of one accepted recording.</summary>
public enum DictationState
{
    /// <summary>Waiting for a press.</summary>
    Idle,
    /// <summary>Capturing.</summary>
    Recording,
    /// <summary>Draining capture and waiting for loading.</summary>
    Preparing,
    /// <summary>Decoding segments.</summary>
    Transcribing,
    /// <summary>Restarting a failed worker.</summary>
    Recovering,
    /// <summary>Holding one failed recording.</summary>
    AwaitingRetry,
    /// <summary>Attempting delivery once.</summary>
    Delivering,
    /// <summary>Cancelling on Quit.</summary>
    Stopping,
}
/// <summary>Typed outcomes for user feedback and diagnostics.</summary>
public enum DictationOutcome
{
    /// <summary>Text produced.</summary>
    Success,
    /// <summary>Microphone or hook failed.</summary>
    CaptureFailure,
    /// <summary>Model or worker failed.</summary>
    ModelFailure,
    /// <summary>A worker deadline expired.</summary>
    Timeout,
    /// <summary>No usable audio or text.</summary>
    EmptySpeech,
    /// <summary>Shutdown cancelled work.</summary>
    Cancelled,
    /// <summary>Text remains available to copy.</summary>
    DeliveryFailure,
    /// <summary>A previous job must finish.</summary>
    Busy,
    /// <summary>Processing audio captured at the recording limit.</summary>
    RecordingLimit,
}
/// <summary>Feedback contains a user action, never native exception details.</summary>
public sealed record DictationFeedback(DictationOutcome Outcome, string Message, Guid JobId);
/// <summary>Whether optional cleanup supplied the delivered transcript.</summary>
public enum TranscriptCleanupOutcome
{
    /// <summary>No cleanup was requested for this recording.</summary>
    Disabled,
    /// <summary>Complete validated cleanup changed the transcript.</summary>
    Applied,
    /// <summary>Complete cleanup kept the transcript unchanged.</summary>
    Unchanged,
    /// <summary>The cleanup deadline expired; the original was retained.</summary>
    TimedOut,
    /// <summary>The processor failed or was still finishing an earlier job.</summary>
    Failed,
    /// <summary>The processor output failed structural or literal validation.</summary>
    Rejected,
}
/// <summary>One dictation, timed from release through delivery.</summary>
public sealed record DictationResult(DateTimeOffset At, TimeSpan AudioDuration, TimeSpan ProcessingTime,
    string Text, IReadOnlyList<AppliedCorrection> Corrections)
{
    /// <summary>Stable across transcription retries.</summary>
    public Guid JobId { get; init; }
    /// <summary>The single automatic delivery outcome.</summary>
    public DeliveryOutcome Delivery { get; init; }
    /// <summary>Release through first insertion attempt.</summary>
    public TimeSpan? FirstInsertionTime { get; init; }
    /// <summary>Release through corrected transcript readiness, before delivery.</summary>
    public TimeSpan TranscriptTime { get; init; }
    /// <summary>Dictionary-corrected, normalized text before optional cleanup.</summary>
    public string? OriginalText { get; init; }
    /// <summary>The optional cleanup outcome.</summary>
    public TranscriptCleanupOutcome CleanupOutcome { get; init; }
    /// <summary>Complete cleanup time, including failure and fallback.</summary>
    public TimeSpan CleanupTime { get; init; }
}
/// <summary>Named capture limits.</summary>
public sealed record DictationOptions
{
    /// <summary>Initial ten-minute limit.</summary>
    public TimeSpan RecordingLimit { get; init; } = TimeSpan.FromMinutes(10);
    /// <summary>Maximum progressive segment duration, from one to sixty seconds.</summary>
    public int MaxSegmentSeconds { get; init; } = AudioSegmenter.MaxSegmentSeconds;
}
/// <summary>Owns capture, one retained recording, correction and delivery.</summary>
public sealed class DictationEngine : IAsyncDisposable
{
    private readonly IAudioCapture _capture;
    private IHotkeySource _hotkey;
    private readonly ITranscriber _speech;
    private readonly ITextInjector _injector;
    private readonly IForegroundWindow? _foreground;
    private readonly IClock _clock;
    private readonly Func<IReadOnlyList<DictionaryEntry>> _dictionary;
    private readonly Func<bool> _injectEnabled;
    private readonly DiagnosticLog? _log;
    private DictationOptions _options;
    private readonly Func<bool> _cleanupEnabled;
    private readonly Action<Guid, DateTimeOffset, IReadOnlyList<ReadOnlyMemory<float>>, string, string>? _recorded;
    private readonly object _sync = new();
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _recording;
    private TaskCompletionSource? _released;
    private Task _operation = Task.CompletedTask;
    private FailedJob? _failed;
    private bool _disposed;
    private bool _configuring;
    private bool _updating;
    private long _releasedAt;
    private Guid _job;
    private DictationState _state;
    private sealed record FailedJob(Guid Id, IReadOnlyList<ReadOnlyMemory<float>> Audio, int SampleCount,
        ForegroundTarget Target, IReadOnlyList<DictionaryEntry> Entries, bool CleanupEnabled);
    /// <summary>Current dictation state.</summary>
    public DictationState State { get { lock (_sync) return _state; } }
    /// <summary>Identity of the accepted recording, preserved through retries.</summary>
    public Guid CurrentJobId { get { lock (_sync) return _job; } }
    /// <summary>Input level.</summary>
    public float Level { get; private set; }
    /// <summary>Text retained even when persistent history is disabled.</summary>
    public DictationResult? LastResult { get; private set; }
    /// <summary>Latest feedback.</summary>
    public DictationFeedback? Feedback { get; private set; }
    /// <summary>Whether Quit would discard audio.</summary>
    public bool HasPendingAudio => State is not DictationState.Idle and not DictationState.Stopping;
    /// <summary>Fires once after the single delivery attempt.</summary>
    public event EventHandler<DictationResult>? Completed;
    /// <summary>Receives what the speech model returned for each piece, in order, before the pieces are joined. Only the evaluator sets it.</summary>
    internal Action<IReadOnlyList<(string Text, bool IsBridge)>>? PiecesDecoded { get; init; }
    /// <summary>State or level changed on a background thread.</summary>
    public event EventHandler? Changed;
    /// <summary>Connects the dictation flow to its platform interfaces.</summary>
    public DictationEngine(IAudioCapture capture, IHotkeySource hotkey, ITranscriber transcriber,
        ITextInjector injector, Func<IReadOnlyList<DictionaryEntry>> dictionary, IClock? clock = null,
        Func<bool>? injectEnabled = null, IForegroundWindow? foreground = null,
        DiagnosticLog? log = null, DictationOptions? options = null, Func<bool>? cleanupEnabled = null,
        Action<Guid, DateTimeOffset, IReadOnlyList<ReadOnlyMemory<float>>, string, string>? recorded = null)
    {
        _capture = capture; _hotkey = hotkey; _speech = transcriber; _injector = injector;
        _dictionary = dictionary; _clock = clock ?? SystemClock.Instance;
        _injectEnabled = injectEnabled ?? (() => true); _foreground = foreground; _log = log;
        _options = options ?? new DictationOptions();
        _cleanupEnabled = cleanupEnabled ?? (() => true);
        _recorded = recorded;
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.MaxSegmentSeconds, 1, nameof(options));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(_options.MaxSegmentSeconds, AudioSegmenter.SegmentCeilingSeconds, nameof(options));
        Subscribe(_hotkey);
    }
    /// <summary>Sets the longest segment for later recordings, when the served speech model changes before the key is armed.</summary>
    public void SetMaxSegmentSeconds(int seconds)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(seconds, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(seconds, AudioSegmenter.SegmentCeilingSeconds);
        lock (_sync) _options = _options with { MaxSegmentSeconds = seconds };
    }
    /// <summary>Arms the hotkey and reports startup failure.</summary>
    public bool Start()
    {
        var ready = _hotkey.Start();
        if (!ready) Report(DictationOutcome.CaptureFailure, "The dictation key could not start. Choose Retry in Freehand.");
        return ready;
    }
    /// <summary>Reinstalls a stale hook after resume or Retry.</summary>
    public bool RefreshReadiness()
    {
        lock (_sync) { if (_state != DictationState.Idle || _disposed) return false; _hotkey.StopListening(); return Start(); }
    }
    /// <summary>Applies a new hook, rolling back if it fails. Call while idle.</summary>
    public bool ReplaceHotkey(IHotkeySource replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        lock (_sync)
        {
            if (_state != DictationState.Idle || _disposed) { replacement.Dispose(); return false; }
            _hotkey.StopListening();
            if (!replacement.Start())
            {
                replacement.Dispose(); Start();
                Report(DictationOutcome.CaptureFailure, "That dictation key failed. The previous key was restored.");
                return false;
            }
            Unsubscribe(_hotkey); _hotkey.Dispose(); _hotkey = replacement; Subscribe(_hotkey); return true;
        }
    }
    /// <summary>Routes the Record button through the hotkey lifecycle.</summary>
    public void TogglePushToTalk() { if (State == DictationState.Recording) EndRecording(); else BeginRecording(); }
    private void Subscribe(IHotkeySource key) { key.Pressed += OnPressed; key.Released += OnReleased; }
    private void Unsubscribe(IHotkeySource key) { key.Pressed -= OnPressed; key.Released -= OnReleased; }
    private void OnPressed(object? sender, EventArgs e) => BeginRecording();
    private void OnReleased(object? sender, EventArgs e) => EndRecording();
    private void BeginRecording()
    {
        lock (_sync)
        {
            if (_disposed) return;
            if (_state != DictationState.Idle || _configuring || _updating) { Report(DictationOutcome.Busy, _failed is null ? "Finishing the previous dictation or applying settings." : "Retry or discard the previous recording first."); return; }
            _job = Guid.NewGuid(); Feedback = null;
            var target = _foreground?.Capture() ?? default;
            var recording = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _recording = recording; _released = released; SetState(DictationState.Recording);
            var job = _job;
            var cleanupEnabled = _cleanupEnabled();
            // RecordAsync owns its recording and lifetime cancellation.
            _operation = Task.Run(() => RecordAsync(job, target, recording, released, cleanupEnabled), CancellationToken.None);
        }
    }
    private void EndRecording()
    {
        lock (_sync)
        {
            if (_state != DictationState.Recording) return;
            _releasedAt = Stopwatch.GetTimestamp(); SetState(DictationState.Preparing);
            _recording!.Cancel(); _released!.TrySetResult();
        }
    }
    private async Task RecordAsync(Guid job, ForegroundTarget target, CancellationTokenSource recording, TaskCompletionSource released, bool cleanupEnabled)
    {
        // The recording limit also bounds the queued and retained audio. The reader is
        // sequential because one native recognizer owns the speech worker.
        var segments = Channel.CreateUnbounded<SpeechPiece>(new UnboundedChannelOptions
        {
            SingleReader = true, SingleWriter = true,
        });
        // Continuation hears across every cut, so it takes no bridges.
        var continues = _speech.SupportsPrefix;
        var audio = new RecordingBuffer(_options.MaxSegmentSeconds, piece => { if (!(continues && piece.IsBridge)) segments.Writer.TryWrite(piece); });
        using var decodeStop = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var pressAt = Stopwatch.GetTimestamp();
        var load = Task.Run(async () =>
        {
            if (_speech is ISpeechSession session) await session.BeginWorkAsync(_lifetime.Token).ConfigureAwait(false);
            return await _speech.LoadAsync(_lifetime.Token).ConfigureAwait(false);
        });
        Task<string>? transcript = null;
        try
        {
            var entries = _dictionary().ToArray();
            transcript = DecodeRecordingAsync(segments.Reader, load, entries, decodeStop.Token);
            using var limit = new CancellationTokenSource();
            var stopAtLimit = StopAtLimitAsync(limit.Token);
            try
            {
                await foreach (var chunk in _capture.CaptureAsync(recording.Token).ConfigureAwait(false))
                {
                    if (audio.Count == 0) _log?.Write(job, "first-audio", Stopwatch.GetElapsedTime(pressAt));
                    var available = (int)(_options.RecordingLimit.TotalSeconds * AudioChunk.SampleRate) - audio.Count;
                    var take = Math.Min(chunk.Samples.Length, Math.Max(0, available));
                    if (take > 0) audio.Append(chunk.Samples[..take]);
                    Level = chunk.Rms(); Changed?.Invoke(this, EventArgs.Empty);
                    if (take < chunk.Samples.Length || available == take)
                    {
                        Report(DictationOutcome.RecordingLimit, "Recording reached its limit. Finishing the captured audio.");
                        EndRecording();
                    }
                }
            }
            catch (OperationCanceledException) when (recording.IsCancellationRequested) { }
            finally { await limit.CancelAsync().ConfigureAwait(false); await stopAtLimit.ConfigureAwait(false); }
            Level = 0;
            await released.Task.WaitAsync(_lifetime.Token).ConfigureAwait(false);
            if (audio.IsSilent) { Report(DictationOutcome.EmptySpeech, "No audio was heard. Check your microphone and Windows microphone access."); return; }
            audio.Complete();
            segments.Writer.TryComplete();
            await ProcessAsync(new FailedJob(job, audio.Segments, audio.Count, target, _dictionary().ToArray(), cleanupEnabled), transcript).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { Report(DictationOutcome.Cancelled, "Dictation cancelled."); }
        catch (Exception e) { _log?.Write(job, "capture-" + e.GetType().Name); Report(DictationOutcome.CaptureFailure, "The microphone stopped. Reconnect it or open Windows microphone settings, then try again."); }
        finally
        {
            segments.Writer.TryComplete();
            await decodeStop.CancelAsync().ConfigureAwait(false);
            // Observe inference on capture failure and Quit before releasing the session.
            if (transcript is not null) { try { await transcript.ConfigureAwait(false); } catch (Exception e) { _log?.Write(job, "decode-" + e.GetType().Name); } }
            try { await load.ConfigureAwait(false); } catch (Exception e) { _log?.Write(job, "load-" + e.GetType().Name); }
            if (_speech is ISpeechSession session) session.FinishWork();
            // Clear the shared owner under the same lock used by Quit before
            // disposing it, so shutdown cannot cancel an already-disposed source.
            lock (_sync)
            {
                _recording = null; _released = null; recording.Dispose(); Level = 0;
                if (!_disposed) SetState(_failed is null ? DictationState.Idle : DictationState.AwaitingRetry);
            }
        }
    }
    private async Task<string> DecodeRecordingAsync(ChannelReader<SpeechPiece> pieces,
        Task<bool> load, IReadOnlyList<DictionaryEntry> entries, CancellationToken cancellationToken)
    {
        if (!await load.ConfigureAwait(false)) throw new InvalidOperationException("Model unavailable");
        if (_speech.SupportsPrefix) return await ContinueAsync(pieces, entries, cancellationToken).ConfigureAwait(false);
        return await DecodeAsync(pieces.ReadAllAsync(cancellationToken), entries, cancellationToken).ConfigureAwait(false);
    }
    // Decodes a retained recording again after a failure, in one pass where the model continues a prefix.
    private Task<string> RedecodeAsync(IReadOnlyList<ReadOnlyMemory<float>> segments, IReadOnlyList<DictionaryEntry> entries,
        CancellationToken cancellationToken)
    {
        if (!_speech.SupportsPrefix) return DecodeAsync(SpeechPauses.Pieces(segments).ToAsyncEnumerable(), entries, cancellationToken);
        var pieces = Channel.CreateUnbounded<SpeechPiece>();
        foreach (var segment in segments) pieces.Writer.TryWrite(new SpeechPiece(segment, false));
        pieces.Writer.Complete();
        return ContinueAsync(pieces.Reader, entries, cancellationToken);
    }

    /// <summary>
    /// Decodes a recording by continuation: each time segments arrive, the model hears all the audio so far and
    /// continues the transcript of what came before. A segment's end is then never the end of the model's audio
    /// while more speech follows it, so a pause at a cut isn't read as a sentence end, and bridges aren't needed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A pass settles the transcript once six seconds of audio have come since the last one, and at the end. The
    /// transcript's last eight words and their marks stay open to the next settling pass, which can hear past them.
    /// </para>
    /// <para>
    /// Between those, while no more audio waits, a pass decodes the audio so far and drops the text. The model keeps
    /// it as a draft for the next pass, which checks the draft in one batch instead of writing it word by word, so
    /// release leaves only the last moments to write. The transcript is the same with or without these passes, and
    /// one still running when more audio arrives, or the recording ends, stops early.
    /// </para>
    /// <para>
    /// A recording longer than the decoder can hold at once starts a new window, joined to the one before like a
    /// segment without a bridge.
    /// </para>
    /// </remarks>
    private async Task<string> ContinueAsync(ChannelReader<SpeechPiece> pieces, IReadOnlyList<DictionaryEntry> entries,
        CancellationToken cancellationToken)
    {
        var bias = DictionaryCorrector.BiasPhrases(entries, _speech.SupportsBiasPhrase);
        var windows = new List<(string Text, bool IsBridge)>();
        // One buffer for the window, so a pass every two seconds doesn't copy the whole recording.
        var audio = new float[WindowSamples];
        var heard = 0;
        string text = "";
        var unsettled = 0;
        // The channel takes one waiting read at a time; a drafting pass watches this one for more audio.
        var more = pieces.WaitToReadAsync(cancellationToken).AsTask();
        while (await more.ConfigureAwait(false))
        {
            while (pieces.TryRead(out var piece))
            {
                if (heard > 0 && heard + piece.Audio.Length > WindowSamples)
                {
                    if (unsettled > 0) await SettleAsync().ConfigureAwait(false);
                    windows.Add((text, false));
                    heard = 0; text = "";
                }
                piece.Audio.Span.CopyTo(audio.AsSpan(heard));
                heard += piece.Audio.Length;
                unsettled += piece.Audio.Length;
                if (unsettled >= SettleSamples) await SettleAsync().ConfigureAwait(false);
            }
            more = pieces.WaitToReadAsync(cancellationToken).AsTask();
            if (unsettled == 0 || more.IsCompleted) continue;
            var draft = PassAsync(Settled(text));
            // Stopped only while it runs, so the stop can't reach the pass after it.
            if (await Task.WhenAny(draft, more).ConfigureAwait(false) == more) await _speech.AbortPassAsync().ConfigureAwait(false);
            await draft.ConfigureAwait(false);
        }
        if (unsettled > 0) await SettleAsync().ConfigureAwait(false);
        windows.Add((text, false));
        PiecesDecoded?.Invoke(windows);
        return SpeechPauses.Join(windows);

        async Task SettleAsync()
        {
            var prefix = Settled(text);
            var next = await PassAsync(prefix).ConfigureAwait(false);
            text = next.Length == 0 ? prefix
                : prefix.Length == 0 || ".,?!;:".Contains(next[0]) ? prefix + next : prefix + " " + next;
            unsettled = 0;
        }

        async Task<string> PassAsync(string prefix)
        {
            var shortened = SpeechPauses.ShortenPauses(audio.AsMemory(0, heard));
            return prefix.Length == 0
                ? await _speech.TranscribeAsync(shortened, bias, cancellationToken).ConfigureAwait(false)
                : await _speech.TranscribeAsync(shortened, bias, prefix, cancellationToken).ConfigureAwait(false);
        }

        // Everything but the last OpenWords words. The end of the audio so far sounds like the end of a sentence, so
        // marks near it are guesses; the next pass hears what follows and decides them again.
        static string Settled(string transcript)
        {
            var words = transcript.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return words.Length <= OpenWords ? "" : string.Join(' ', words[..^OpenWords]);
        }
    }
    // The longest audio a speech worker accepts. The decoder's 2,048 tokens would hold about 105 seconds with its
    // transcript, and a shorter window keeps each pass of a long recording quick.
    private const int WindowSamples = AudioSegmenter.SegmentCeilingSeconds * AudioChunk.SampleRate;
    private const int OpenWords = 8;
    private const int SettleSamples = 6 * AudioChunk.SampleRate;
    private async Task<string> DecodeAsync(IAsyncEnumerable<SpeechPiece> pieces, IReadOnlyList<DictionaryEntry> entries,
        CancellationToken cancellationToken)
    {
        var bias = DictionaryCorrector.BiasPhrases(entries, _speech.SupportsBiasPhrase);
        var texts = new List<(string Text, bool IsBridge)>();
        await foreach (var piece in pieces.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            var text = await _speech.TranscribeAsync(SpeechPauses.ShortenPauses(piece.Audio), bias, cancellationToken).ConfigureAwait(false);
            texts.Add((text, piece.IsBridge));
        }
        PiecesDecoded?.Invoke(texts);
        return SpeechPauses.Join(texts);
    }
    private async Task StopAtLimitAsync(CancellationToken token)
    {
        try { await Task.Delay(_options.RecordingLimit, token).ConfigureAwait(false); EndRecording(); Report(DictationOutcome.RecordingLimit, "Recording reached its limit. Finishing the captured audio."); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
    private async Task ProcessAsync(FailedJob job, Task<string>? initialTranscript = null)
    {
        string? raw = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (attempt > 0) { SetState(DictationState.Recovering); if (_speech is ISpeechSession session) await session.ResetAsync(_lifetime.Token).ConfigureAwait(false); }
                if (attempt == 0 && initialTranscript is not null)
                {
                    SetState(DictationState.Transcribing);
                    raw = await initialTranscript.ConfigureAwait(false);
                    break;
                }
                var loaded = await _speech.LoadAsync(_lifetime.Token).ConfigureAwait(false);
                if (!loaded) throw new InvalidOperationException("Model unavailable");
                SetState(DictationState.Transcribing);
                raw = await RedecodeAsync(job.Audio, job.Entries, _lifetime.Token).ConfigureAwait(false);
                break;
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { throw; }
            catch (Exception e)
            {
                _log?.Write(job.Id, "speech-" + e.GetType().Name);
                if (attempt == 0) continue;
                _failed = job; Report(e is TimeoutException ? DictationOutcome.Timeout : DictationOutcome.ModelFailure,
                    "Could not finish after one retry. Retry or Discard the recording. Open Settings if the model needs repair."); return;
            }
        }
        _lifetime.Token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(raw)) { _failed = null; Report(DictationOutcome.EmptySpeech, "No speech was recognized."); return; }
        var finished = TranscriptFinishing.Finish(raw, job.Entries, job.CleanupEnabled);
        if (finished.CleanupOutcome == TranscriptCleanupOutcome.Rejected) _log?.Write(job.Id, "cleanup-rejected");
        var text = finished.Text;
        _lifetime.Token.ThrowIfCancellationRequested();
        var transcriptTime = Stopwatch.GetElapsedTime(_releasedAt);
        _log?.Write(job.Id, "transcript-ready", transcriptTime);
        var delivery = DeliveryOutcome.Disabled;
        var hotkeyRestored = true;
        TimeSpan? firstInsertion = null;
        SetState(DictationState.Delivering);
        if (_injectEnabled())
        {
            if (_foreground is not null && !_foreground.IsCurrent(job.Target)) delivery = DeliveryOutcome.TargetChanged;
            else
            {
                firstInsertion = Stopwatch.GetElapsedTime(_releasedAt);
                try
                {
                    _lifetime.Token.ThrowIfCancellationRequested();
                    // Separate consecutive dictations at delivery. Keep the transcript
                    // and any literal whitespace supplied by dictionary corrections intact.
                    var insertionText = text.Length > 0 && !char.IsWhiteSpace(text[^1])
                        ? text + " " : text;
                    var paused = _hotkey is ITextDeliveryHotkeySource deliveryKey
                        && await deliveryKey.TryPauseForDeliveryAsync(_lifetime.Token).ConfigureAwait(false);
                    try
                    {
                        delivery = _injector is ITargetedTextInjector targeted
                            ? await targeted.InjectAsync(insertionText, job.Target, _lifetime.Token,
                                name => _log?.Write(job.Id, name)).ConfigureAwait(false)
                            : await _injector.InjectAsync(insertionText, _lifetime.Token).ConfigureAwait(false) ? DeliveryOutcome.Delivered : DeliveryOutcome.PartialOrUncertain;
                    }
                    finally
                    {
                        // Quit disposes the hook while cancelling an in-flight insertion.
                        // Never rearm it after that ownership has ended.
                        if (paused) lock (_sync) if (!_disposed) hotkeyRestored = _hotkey.Start();
                    }
                }
                catch (OperationCanceledException) { delivery = DeliveryOutcome.Cancelled; }
                catch (Exception e) { _log?.Write(job.Id, "delivery-" + e.GetType().Name); delivery = DeliveryOutcome.PartialOrUncertain; }
            }
        }
        _failed = null;
        var result = new DictationResult(_clock.Now, TimeSpan.FromSeconds((double)job.SampleCount / AudioChunk.SampleRate), Stopwatch.GetElapsedTime(_releasedAt), text, finished.Corrections)
            { JobId = job.Id, Delivery = delivery, FirstInsertionTime = firstInsertion, TranscriptTime = transcriptTime,
                OriginalText = finished.OriginalText, CleanupOutcome = finished.CleanupOutcome, CleanupTime = finished.CleanupTime };
        LastResult = result;
        if (!hotkeyRestored) Report(DictationOutcome.CaptureFailure, "The dictation key could not start. Choose Retry in Freehand.");
        else Report(delivery is DeliveryOutcome.Delivered or DeliveryOutcome.Disabled ? DictationOutcome.Success : DictationOutcome.DeliveryFailure,
            delivery switch { DeliveryOutcome.Delivered => "Transcript sent.", DeliveryOutcome.Disabled => "Transcript ready to copy.",
                DeliveryOutcome.TargetChanged => "Focus changed. Copy the transcript to your original application.",
                _ => "Delivery may be incomplete. Check the target and copy the text. It will not be sent again automatically." });
        _log?.Write(job.Id, "finished-" + delivery, result.ProcessingTime);
        _recorded?.Invoke(job.Id, result.At, job.Audio, raw, text);
        Completed?.Invoke(this, result);
    }
    /// <summary>Retries the retained recording with its original job ID.</summary>
    public void Retry()
    {
        lock (_sync)
        {
            if (_failed is null || _state != DictationState.AwaitingRetry || _disposed || _configuring) return;
            var job = _failed; _failed = null; _releasedAt = Stopwatch.GetTimestamp(); SetState(DictationState.Recovering);
            _operation = Task.Run(async () =>
            {
                try { if (_speech is ISpeechSession session) await session.BeginWorkAsync(_lifetime.Token).ConfigureAwait(false); await ProcessAsync(job).ConfigureAwait(false); }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
                catch (Exception e) { _failed = job; _log?.Write(job.Id, "retry-" + e.GetType().Name); }
                finally { if (_speech is ISpeechSession session) session.FinishWork(); lock (_sync) if (!_disposed) SetState(_failed is null ? DictationState.Idle : DictationState.AwaitingRetry); }
            });
        }
    }
    /// <summary>Releases unresolved audio.</summary>
    public void Discard() { lock (_sync) { if (_state != DictationState.AwaitingRetry) return; _failed = null; Feedback = null; SetState(DictationState.Idle); } }
    /// <summary>Reports storage trouble independently of dictation delivery.</summary>
    public void ReportStorageProblem(string message) => Report(DictationOutcome.DeliveryFailure, message);
    /// <summary>Atomically reserves an idle engine so setup cannot race a new recording.</summary>
    public bool TryPrepareForUpdate()
    {
        lock (_sync)
        {
            if (_disposed || _configuring || _state != DictationState.Idle) return false;
            _updating = true; return true;
        }
    }
    /// <summary>Restores dictation if setup could not proceed.</summary>
    public void ResumeAfterUpdateFailure() { lock (_sync) _updating = false; Changed?.Invoke(this, EventArgs.Empty); }
    /// <summary>Reserves an idle engine while live settings and readiness are updated.</summary>
    public async Task ApplyConfigurationAsync(Func<Task> apply)
    {
        ArgumentNullException.ThrowIfNull(apply);
        lock (_sync) { if (_disposed || _configuring || _updating || _state is not (DictationState.Idle or DictationState.AwaitingRetry)) return; _configuring = true; }
        try { await apply().ConfigureAwait(false); }
        finally { lock (_sync) _configuring = false; }
    }
    private void Report(DictationOutcome outcome, string message) { Feedback = new(outcome, message, _job); Changed?.Invoke(this, EventArgs.Empty); }
    private void SetState(DictationState state)
    {
        lock (_sync) { if (_disposed && state != DictationState.Stopping) return; _state = state; }
        _log?.Write(_job, "dictation-" + state); Changed?.Invoke(this, EventArgs.Empty);
    }
    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        Task pending;
        lock (_sync) { if (_disposed) return; _disposed = true; Unsubscribe(_hotkey); _hotkey.Dispose(); _lifetime.Cancel(); _recording?.Cancel(); _released?.TrySetResult(); SetState(DictationState.Stopping); pending = _operation; }
        await pending.ConfigureAwait(false); _failed = null;
        await _capture.DisposeAsync().ConfigureAwait(false); await _speech.DisposeAsync().ConfigureAwait(false); _lifetime.Dispose();
    }
}
