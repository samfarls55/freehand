using System.ComponentModel;
using Freehand.Abstractions;
using Freehand.Core;
using Freehand.Speech;

namespace Freehand.App;

/// <summary>
/// The speech session dictation uses. It serves the GPU model when that model is installed and loads
/// on a discrete Vulkan GPU, and the CPU model otherwise. A failed GPU load switches to the CPU model
/// for the rest of the app session. There is no setting for the choice.
/// </summary>
internal sealed class ServedSpeech : ISpeechSession
{
    private readonly ISpeechSession _cpu;
    private readonly Action<string> _log;
    private ISpeechSession? _gpu;

    /// <summary>The GPU model's install in the data profile, never the installer.</summary>
    internal static ModelDownload GpuInstall => new(ModelResolver.GpuModel, Path.Combine(AppDataPaths.DirectoryPath, "models"),
        Path.Combine(AppDataPaths.DirectoryPath, "verification"));

    /// <param name="cpu">The CPU model's session.</param>
    /// <param name="gpu">The GPU model's session, or null when the GPU model is not installed.</param>
    /// <param name="log">Writes fixed reason codes to the diagnostic log.</param>
    internal ServedSpeech(ISpeechSession cpu, ISpeechSession? gpu, Action<string> log)
    {
        _cpu = cpu; _gpu = gpu; _log = log;
        _cpu.Changed += OnChanged;
        if (_gpu is not null) _gpu.Changed += OnChanged;
    }

    /// <summary>Whether the GPU model is served. False after a fallback.</summary>
    internal bool UsesGpu => _gpu is not null;
    /// <summary>Whether the GPU model failed to load this session, so the CPU model is served instead.</summary>
    internal bool GpuModelFailed { get; private set; }
    /// <summary>The served model.</summary>
    internal ModelManifest Model => UsesGpu ? ModelResolver.GpuModel : ModelResolver.CpuModel;
    /// <summary>The served model's session.</summary>
    internal ISpeechSession Active => _gpu ?? _cpu;
    /// <summary>The CPU model's session, which owns the configurable model folder.</summary>
    internal ISpeechSession Cpu => _cpu;

    /// <summary>
    /// Loads the GPU model and holds it while arming the key, so dictation is never offered before
    /// the model is ready. When it fails to load, the CPU model is served instead and the key arms
    /// at once; the CPU model loads when dictation starts.
    /// </summary>
    internal async Task<bool> ServeAsync(Func<bool> arm, CancellationToken cancellationToken)
    {
        if (_gpu is not { } gpu) return arm();
        await gpu.BeginWorkAsync(cancellationToken).ConfigureAwait(false);
        string reason;
        try
        {
            if (await gpu.LoadAsync(cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                return arm();
            }
            reason = "ModelUnverified";
        }
        // The worker fails to launch, disconnects, reports a load failure such as no discrete GPU, or times out.
        catch (Exception e) when (e is IOException or InvalidDataException or TimeoutException or Win32Exception)
        {
            reason = e.GetType().Name;
        }
        finally { gpu.FinishWork(); }
        _log("speech-gpu-fallback-" + reason);
        _gpu = null; GpuModelFailed = true;
        gpu.Changed -= OnChanged;
        await gpu.DisposeAsync().ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
        return arm();
    }

    /// <summary>
    /// Takes a GPU model installed while the app runs. Call while dictation is idle, then
    /// <see cref="ServeAsync"/> to load it. The CPU model's worker stops to release its memory.
    /// </summary>
    internal async Task InstallAsync(ISpeechSession gpu, CancellationToken cancellationToken)
    {
        _gpu = gpu; GpuModelFailed = false;
        gpu.Changed += OnChanged;
        await _cpu.ResetAsync(cancellationToken).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    /// <inheritdoc />
    public ModelState State => Active.State;
    /// <inheritdoc />
    public bool IsReady => Active.IsReady;
    /// <inheritdoc />
    public event EventHandler? Changed;
    /// <inheritdoc />
    public bool SupportsBiasPhrase(string phrase) => Active.SupportsBiasPhrase(phrase);
    /// <inheritdoc />
    public ValueTask BeginWorkAsync(CancellationToken cancellationToken) => Active.BeginWorkAsync(cancellationToken);
    /// <inheritdoc />
    public void FinishWork() => Active.FinishWork();
    /// <inheritdoc />
    public ValueTask<bool> LoadAsync(CancellationToken cancellationToken) => Active.LoadAsync(cancellationToken);
    /// <inheritdoc />
    public ValueTask<string> TranscribeAsync(ReadOnlyMemory<float> samples, IReadOnlyList<string> biasPhrases, CancellationToken cancellationToken) =>
        Active.TranscribeAsync(samples, biasPhrases, cancellationToken);
    /// <inheritdoc />
    public bool SupportsPrefix => Active.SupportsPrefix;
    public ValueTask AbortPassAsync() => Active.AbortPassAsync();
    /// <inheritdoc />
    public ValueTask<string> TranscribeAsync(ReadOnlyMemory<float> samples, IReadOnlyList<string> biasPhrases, string prefix,
        CancellationToken cancellationToken) => Active.TranscribeAsync(samples, biasPhrases, prefix, cancellationToken);
    /// <inheritdoc />
    public ValueTask ResetAsync(CancellationToken cancellationToken) => Active.ResetAsync(cancellationToken);
    /// <summary>The idle timeout applies to the CPU model only. The GPU model stays loaded.</summary>
    public void SetIdleTimeout(TimeSpan timeout) => _cpu.SetIdleTimeout(timeout);
    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_gpu is not null) await _gpu.DisposeAsync().ConfigureAwait(false);
        await _cpu.DisposeAsync().ConfigureAwait(false);
    }
}
