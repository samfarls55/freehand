using Freehand.Abstractions;
using Freehand.Core;
using Freehand.Speech;
using Freehand.Core.Updates;
using System.Text.Json;

namespace Freehand.App;

/// <summary>Application-owned services; windows do not own the hotkey.</summary>
public sealed class Composition : IAsyncDisposable, IHotkeyRecorder
{
    private readonly SemaphoreSlim _preferencesGate = new(1);
    private readonly object _preferencesSync = new();
    private SettingsData _applied;
    private bool _pendingPreferences;
    private bool _refreshPending;
    private bool _disposed;
    private Task _preferencesTask = Task.CompletedTask;
    private readonly Task _verification;
    private readonly CancellationTokenSource _lifetime = new();
    private Task _readinessTask = Task.CompletedTask;
    private bool _preparingSpeech;
    private bool _residentPrepared;
    private string? _preparationError;
    private readonly HttpClient _updateHttp = new() { Timeout = TimeSpan.FromMinutes(15) };
    // The GPU model is over a gigabyte; the download is bounded by cancellation, not a timeout.
    private readonly HttpClient _modelHttp = new() { Timeout = Timeout.InfiniteTimeSpan };
    private bool _gpuInstallPending;
    private bool _installingUpdate;
    /// <summary>Update checks are available only in the normal installed copy.</summary>
    public UpdateService? Updates { get; }
    private IHotkeySource? _hotkey;
    internal ITextDeliveryHotkeySource? DeliveryHotkey => _hotkey as ITextDeliveryHotkeySource;
    internal Task ReadinessTask => _readinessTask;
    internal Task PreferencesTask => _preferencesTask;
    internal TimeSpan ReadinessTime { get; private set; }
    internal BenchmarkWorkerLauncher? BenchmarkWorkers { get; }
    internal bool IsPreparingSpeech => _preparingSpeech;
    internal bool IsDictationReady => !UsesGpuModel || _residentPrepared && Speech?.IsReady == true;
    /// <summary>Whether the GPU model is served. The CPU model is served otherwise, and after a failed GPU load.</summary>
    internal bool UsesGpuModel => _served?.UsesGpu == true;
    /// <summary>The served speech model.</summary>
    internal ModelManifest SpeechModel => _served?.Model ?? ModelResolver.CpuModel;
    internal string? PreparationError => _preparationError;
    /// <summary>Saved preferences.</summary>
    public AppSettings Settings { get; }
    /// <summary>Literal correction dictionary.</summary>
    public DictionaryFile Dictionary { get; }
    /// <summary>Bounded transcript pages.</summary>
    public TranscriptStore Transcripts { get; }
    /// <summary>Opt-in recordings for tuning the speech model.</summary>
    public TuningArchive Tuning { get; } = new(TuningArchive.DefaultDirectory);
    /// <summary>Dictation orchestration.</summary>
    public DictationEngine? Engine { get; }
    private readonly ServedSpeech? _served;
    private ModelResolver? _gpuModels;
    private readonly IWorkerLauncher? _launcher;
    /// <summary>The GPU model download Settings offers on a discrete GPU while the model is absent.</summary>
    internal GpuModelDownloads? GpuDownloads { get; }
    /// <summary>The served model's app-owned speech worker.</summary>
    public SpeechWorkerClient? Speech => _served?.Active as SpeechWorkerClient;
    /// <summary>The CPU model's resolution and verification, including a custom model folder.</summary>
    public ModelResolver Models { get; }
    /// <summary>Bounded local diagnostics.</summary>
    public DiagnosticLog Logs { get; }
    /// <summary>Windows integration, owned by Program.</summary>
    public IDesktopIntegration? Desktop { get; }
    /// <summary>Platform readiness.</summary>
    public bool IsPlatformAvailable => Engine is not null;
    /// <summary>Legacy discovery used only by construction tests.</summary>
    public static bool IsModelInstalled => ParakeetTranscriber.Locate() is not null;
    /// <summary>Status changed, to be dispatched onto the UI thread.</summary>
    public event EventHandler? Changed;

    private Composition(IDesktopIntegration? desktop)
    {
        Desktop = desktop;
        Settings = new AppSettings(AppSettings.DefaultPath); _applied = Settings.Data;
        Dictionary = new DictionaryFile(DictionaryFile.DefaultPath);
        Transcripts = new TranscriptStore(TranscriptStore.DefaultPath);
        Models = new ModelResolver(_applied.ModelDirectory, cacheDirectory: Path.Combine(AppDataPaths.DirectoryPath, "verification"));
        Logs = new DiagnosticLog(Path.Combine(Path.GetDirectoryName(AppSettings.DefaultPath)!, "logs"));
        var version = typeof(Composition).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion;
        Logs.Write(Guid.Empty, "app-" + version);
        Updates = CreateUpdates();
        if (Updates is not null) Updates.Changed += OnUpdatesChanged;
        var capture = PlatformFactory.CreateAudioCapture();
        var hotkey = PlatformFactory.CreateHotkeySource(_applied.DictationKeys);
        _hotkey = hotkey;
        var injector = PlatformFactory.CreateTextInjector();
        var launcher = PlatformFactory.CreateWorkerLauncher();
        if (capture is not null && hotkey is not null && injector is not null && launcher is not null)
        {
            if (Environment.GetCommandLineArgs().Contains("--desktop-delivery-benchmark", StringComparer.Ordinal))
                launcher = BenchmarkWorkers = new BenchmarkWorkerLauncher(launcher);
            _launcher = launcher;
            // The GPU model is downloaded into the data profile, never shipped in the installer. When it
            // is there, the worker tries it first: the load verifies its files and checks for a discrete
            // Vulkan GPU.
            var download = new ModelDownload(ModelResolver.GpuModel, Path.Combine(AppDataPaths.DirectoryPath, "models"),
                Path.Combine(AppDataPaths.DirectoryPath, "verification"), _modelHttp);
            _served = new ServedSpeech(new SpeechWorkerClient(launcher, Models, reportFailure: ReportWorkerFailure),
                download.IsInstalled ? CreateGpuSpeech() : null, reason => Logs.Write(Guid.Empty, reason));
            GpuDownloads = new GpuModelDownloads(download,
                download.IsInstalled ? Task.FromResult(false) : Task.Run(PlatformFactory.HasDiscreteGpu),
                () => { _gpuInstallPending = true; QueuePreferences(); return Task.CompletedTask; },
                reason => Logs.Write(Guid.Empty, reason));
            _served.SetIdleTimeout(TimeSpan.FromMinutes(_applied.IdleModelMinutes));
            _preparingSpeech = _served.UsesGpu;
            Engine = new DictationEngine(capture, hotkey, _served, injector, () => Dictionary.Entries,
                injectEnabled: () => _applied.InjectText, foreground: desktop, log: Logs,
                options: new DictationOptions { MaxSegmentSeconds = _served.Model.PreferredMaxSegmentSeconds },
                cleanupEnabled: () => _applied.CleanupEnabled,
                recorded: (id, at, audio, speechText, text) =>
                {
                    if (_applied.SaveRecordings) _ = Task.Run(() => SaveRecording(id, at, audio, speechText, text), CancellationToken.None);
                });
            Engine.Completed += OnCompleted;
            Engine.Changed += OnEngineChanged;
            // Load the cleanup model off the UI thread now, so the first dictation does not wait for it.
            if (_applied.CleanupEnabled) _ = Task.Run(() => CleanupTagger.Bundled, CancellationToken.None);
            _served.Changed += (_, _) => { Logs.Write(Guid.Empty, "model-" + _served.State); Changed?.Invoke(this, EventArgs.Empty); };
        }
        else
        {
            hotkey?.Dispose();
            if (capture is not null) _ = DisposeUnavailableCaptureAsync(capture);
        }
        Settings.Changed += OnSettingsChanged;
        Transcripts.StorageFailed += (_, _) => Engine?.ReportStorageProblem(Transcripts.LastError!);
        Dictionary.StorageFailed += (_, _) => Engine?.ReportStorageProblem(Dictionary.LastError!);
        if (desktop is not null) desktop.ReadinessInvalidated += OnReadinessInvalidated;
        _verification = VerifyModelAsync();
    }
    private void ReportWorkerFailure(Guid request, string reason) => Logs.Write(request, "worker-" + reason);
    private SpeechWorkerClient CreateGpuSpeech()
    {
        _gpuModels = new ModelResolver(ServedSpeech.InstalledGpuDirectory, cacheDirectory: Path.Combine(AppDataPaths.DirectoryPath, "verification"),
            manifest: ModelResolver.GpuModel);
        var gpu = new SpeechWorkerClient(_launcher!, _gpuModels, new WorkerOptions { Model = ModelResolver.GpuModel, PrepareWhileActive = true },
            reportFailure: ReportWorkerFailure);
        gpu.SetIdleTimeout(Timeout.InfiniteTimeSpan);
        return gpu;
    }
    /// <summary>Builds composition; Start loads the GPU model, when it is served, before arming dictation.</summary>
    public static Composition Create(IDesktopIntegration? desktop = null) => new(desktop);

    /// <inheritdoc />
    public async Task<IReadOnlyList<int>?> RecordAsync(IProgress<IReadOnlyList<int>> progress, CancellationToken cancellationToken)
    {
        if (Engine is null) return null;
        await _readinessTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (UsesGpuModel && !IsDictationReady) return null;
        IReadOnlyList<int>? keys = null;
        try
        {
            await Engine.ApplyConfigurationAsync(async () =>
            {
                if (_hotkey is IHotkeyRecorder recorder)
                    keys = await recorder.RecordAsync(progress, cancellationToken).ConfigureAwait(false);
            }).ConfigureAwait(false);
            return keys;
        }
        finally
        {
            if (PreferencesPending) QueuePreferences();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
    private static async Task DisposeUnavailableCaptureAsync(IAudioCapture capture)
    {
        try { await capture.DisposeAsync().ConfigureAwait(false); } catch (Exception) { }
    }
    /// <summary>Arms application services, independently of any window.</summary>
    public void Start()
    {
        if (UsesGpuModel) _readinessTask = PrepareResidentReadinessAsync();
        else ArmDictation();
        try { Desktop?.SetLoginStartup(_applied.StartAtLogin); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { Engine?.ReportStorageProblem("Windows login startup could not be updated. Check your Windows startup settings."); }
        if (Settings.LastError is not null) Engine?.ReportStorageProblem(Settings.LastError);
        if (Dictionary.LastError is not null) Engine?.ReportStorageProblem(Dictionary.LastError);
        if (Transcripts.LastError is not null) Engine?.ReportStorageProblem(Transcripts.LastError);
        Updates?.Start();
    }
    private bool ArmDictation()
    {
        lock (_preferencesSync)
        {
            if (_disposed) return false;
            // The served model is settled here, so its segment length applies from the first dictation.
            Engine?.SetMaxSegmentSeconds(SpeechModel.PreferredMaxSegmentSeconds);
            Logs.Write(Guid.Empty, "speech-model-" + SpeechModel.Version);
            var ready = Engine?.Start() ?? false;
            ReadinessTime = System.Diagnostics.Stopwatch.GetElapsedTime(Program.LaunchedAt);
            Logs.Write(Guid.Empty, ready ? "hotkey-ready" : "hotkey-failed", ReadinessTime);
            return ready;
        }
    }
    internal async Task RefreshReadinessAsync()
    {
        if (!UsesGpuModel) { Engine?.RefreshReadiness(); return; }
        if (!_readinessTask.IsCompleted || _disposed || _preparingSpeech) return;
        _readinessTask = PrepareResidentReadinessAsync();
        await _readinessTask.ConfigureAwait(false);
    }
    private async Task PrepareResidentReadinessAsync()
    {
        _preparingSpeech = true; _residentPrepared = false; _preparationError = null;
        _hotkey?.StopListening();
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            if (_served is null)
            {
                _preparationError = "Speech is unavailable. Open Settings to repair it.";
                return;
            }
            _residentPrepared = await _served.ServeAsync(ArmDictation, _lifetime.Token).ConfigureAwait(false);
            if (!_residentPrepared && !_disposed) _preparationError = "Speech could not start. Choose Retry.";
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            Logs.Write(Guid.Empty, "resident-start-" + error.GetType().Name);
            _preparationError = "Speech could not start. Choose Retry.";
        }
        finally
        {
            _preparingSpeech = false;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
    private UpdateService? CreateUpdates()
    {
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Freehand");
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FREEHAND_DATA_DIRECTORY"))
            || !Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory).Equals(installed, StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(installed, "package-manifest.json")));
            if (!UpdatePackage.TryParseVersion(manifest.RootElement.GetProperty("Version").GetString() ?? "", out var current)) return null;
            var installer = PlatformFactory.CreateUpdateInstaller();
            return installer is null ? null : new UpdateService(new GitHubUpdateSource(_updateHttp), installer, current, installed,
                Path.Combine(AppDataPaths.DirectoryPath, "updates"), () => Settings.Data.CheckForUpdates,
                message => Logs.Write(Guid.Empty, message));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException)
        { Logs.Write(Guid.Empty, "update-start-" + e.GetType().Name); return null; }
    }
    private void OnUpdatesChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);
    /// <summary>Hands an accepted, verified update to setup only after atomically reserving idle dictation.</summary>
    public async Task TryInstallUpdateAsync()
    {
        if (_disposed || _installingUpdate || Updates?.Snapshot.Phase != UpdatePhase.Ready
            || Engine is not null && !Engine.TryPrepareForUpdate()) return;
        _installingUpdate = true;
        try { await Updates.InstallAsync().ConfigureAwait(true); }
        finally { _installingUpdate = false; if (!_disposed) Engine?.ResumeAfterUpdateFailure(); }
    }
    /// <summary>Installer shutdown refuses unresolved audio and prevents new capture.</summary>
    public bool TryPrepareForUpdate() => !_disposed && _readinessTask.IsCompleted && (Engine?.TryPrepareForUpdate() ?? true);
    private async Task VerifyModelAsync()
    {
        try { await Models.VerifyAsync(_lifetime.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        Changed?.Invoke(this, EventArgs.Empty);
    }
    private void SaveRecording(Guid id, DateTimeOffset at, IReadOnlyList<ReadOnlyMemory<float>> audio, string speechText, string text)
    {
        try { Tuning.Save(id, at, audio, speechText, text); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Logs.Write(id, "tuning-" + e.GetType().Name); }
    }
    private void OnCompleted(object? sender, DictationResult result)
    {
        if (_applied.KeepHistory) Transcripts.Add(new TranscriptRecord
        {
            Id = result.JobId, At = result.At, AudioSeconds = result.AudioDuration.TotalSeconds,
            ProcessingSeconds = result.ProcessingTime.TotalSeconds, Text = result.Text,
            Corrections = result.Corrections.Count > 0 ? result.Corrections : null,
            OriginalText = result.OriginalText,
            CleanupOutcome = result.CleanupOutcome == TranscriptCleanupOutcome.Disabled ? null : result.CleanupOutcome,
            CleanupSeconds = result.CleanupOutcome == TranscriptCleanupOutcome.Disabled ? null : result.CleanupTime.TotalSeconds,
        });
    }
    private void OnEngineChanged(object? sender, EventArgs e)
    {
        Changed?.Invoke(this, EventArgs.Empty);
        if (CanApplyPreferences && PreferencesPending) QueuePreferences();
    }
    private bool PreferencesPending => _pendingPreferences || _refreshPending || _gpuInstallPending;
    private bool CanApplyPreferences => Engine is null || Engine.State is DictationState.Idle or DictationState.AwaitingRetry;
    private void OnSettingsChanged(object? sender, EventArgs e) { _pendingPreferences = true; if (CanApplyPreferences) QueuePreferences(); }
    private void OnReadinessInvalidated(object? sender, EventArgs e) { _refreshPending = true; Logs.Write(Guid.Empty, "readiness-invalidated"); if (CanApplyPreferences) QueuePreferences(); }
    private void QueuePreferences()
    {
        lock (_preferencesSync)
            if (!_disposed) _preferencesTask = _preferencesTask.ContinueWith(_ => ApplyPreferencesAsync(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
    }
    private async Task ApplyPreferencesAsync()
    {
        await _readinessTask.ConfigureAwait(false);
        await _preferencesGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_disposed || !CanApplyPreferences) return;
            if (Engine is null)
            {
                _pendingPreferences = false; _applied = Settings.Data;
                return;
            }
            await Engine!.ApplyConfigurationAsync(async () =>
            {
            var requested = Settings.Data;
            var modelChanged = requested.ModelDirectory != _applied.ModelDirectory;
            var refreshReadiness = _refreshPending;
            if (Engine.State == DictationState.AwaitingRetry)
            {
                // Repair the CPU model folder without discarding audio or changing the job's other preferences.
                if (modelChanged)
                {
                    await _served!.Cpu.ResetAsync(CancellationToken.None).ConfigureAwait(false);
                    Models.Select(requested.ModelDirectory);
                    await Models.VerifyAsync(_lifetime.Token).ConfigureAwait(false);
                    _applied = _applied with { ModelDirectory = requested.ModelDirectory };
                    Changed?.Invoke(this, EventArgs.Empty);
                }
                return;
            }
            if (!requested.DictationKeys.SequenceEqual(_applied.DictationKeys))
            {
                var replacement = PlatformFactory.CreateHotkeySource(requested.DictationKeys);
                if (replacement is null || !Engine.ReplaceHotkey(replacement))
                {
                    if (UsesGpuModel && !IsDictationReady) _hotkey?.StopListening();
                    Settings.TryUpdate(requested with { PushToTalkKey = _applied.PushToTalkKey, PushToTalkKeys = _applied.PushToTalkKeys });
                    return;
                }
                _hotkey = replacement;
            }
            if (modelChanged)
            {
                await _served!.Cpu.ResetAsync(CancellationToken.None).ConfigureAwait(false);
                Models.Select(requested.ModelDirectory);
                await Models.VerifyAsync(_lifetime.Token).ConfigureAwait(false);
            }
            if (_gpuInstallPending)
            {
                // A verified download is served from the next dictation; the readiness step below loads it.
                _gpuInstallPending = false;
                await _served!.InstallAsync(CreateGpuSpeech(), CancellationToken.None).ConfigureAwait(false);
            }
            _served!.SetIdleTimeout(TimeSpan.FromMinutes(requested.IdleModelMinutes));
            Desktop?.SetLoginStartup(requested.StartAtLogin);
            _applied = requested; _pendingPreferences = false;
            if (_refreshPending)
            {
                _refreshPending = false;
                if (!UsesGpuModel)
                {
                    Engine.RefreshReadiness();
                    if (_served.State is ModelState.Failed or ModelState.Unloaded) await _served.ResetAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
            if (UsesGpuModel && (refreshReadiness || !IsDictationReady))
                await PrepareResidentReadinessAsync().ConfigureAwait(false);
            Changed?.Invoke(this, EventArgs.Empty);
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception e) { Logs.Write(Guid.Empty, "preferences-" + e.GetType().Name); Engine?.ReportStorageProblem("A preference could not be applied. Open Settings and try again."); }
        finally { _preferencesGate.Release(); Changed?.Invoke(this, EventArgs.Empty); }
    }
    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        Task preferences;
        lock (_preferencesSync) { if (_disposed) return; _disposed = true; preferences = _preferencesTask; }
        _lifetime.Cancel();
        Settings.Changed -= OnSettingsChanged;
        if (Updates is not null) { Updates.Changed -= OnUpdatesChanged; await Updates.DisposeAsync().ConfigureAwait(false); }
        _updateHttp.Dispose();
        GpuDownloads?.Cancel();
        if (Desktop is not null) Desktop.ReadinessInvalidated -= OnReadinessInvalidated;
        await preferences.ConfigureAwait(false);
        await _readinessTask.ConfigureAwait(false);
        await _verification.ConfigureAwait(false);
        if (Engine is not null) { Engine.Changed -= OnEngineChanged; await Task.Run(async () => await Engine.DisposeAsync().ConfigureAwait(false), CancellationToken.None).ConfigureAwait(false); }
        BenchmarkWorkers?.Dispose();
        Models.Dispose(); _gpuModels?.Dispose(); _preferencesGate.Dispose(); _modelHttp.Dispose();
        await Logs.DisposeAsync().ConfigureAwait(false);
        _lifetime.Dispose();
    }
}
