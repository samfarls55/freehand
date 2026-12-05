using Freehand.Speech;

namespace Freehand.App;

/// <summary>What Settings shows for the GPU model download.</summary>
internal enum GpuDownloadPhase
{
    /// <summary>No discrete GPU, or the GPU model is installed.</summary>
    Hidden,
    /// <summary>A discrete GPU is present and the GPU model is not installed.</summary>
    Offered,
    /// <summary>Downloading; cancel keeps the partial files for the next attempt.</summary>
    Downloading,
    /// <summary>The download failed or did not verify; retry starts it again.</summary>
    Failed,
}

/// <summary>
/// The one-action GPU model download behind Settings. Dictation keeps using the CPU model until
/// the download verifies; then <c>installed</c> hands the model to the speech session.
/// </summary>
internal sealed class GpuModelDownloads
{
    private readonly Task<bool> _discreteGpu;
    private readonly Func<Task> _installed;
    private readonly Action<string> _log;
    private readonly Lock _sync = new();
    private Action? _cancel;
    private bool _failed;

    /// <param name="download">The pinned GPU model's download into the data profile.</param>
    /// <param name="discreteGpu">Whether a discrete GPU is present, probed off the UI thread.</param>
    /// <param name="installed">Serves the model once it is installed.</param>
    /// <param name="log">Writes fixed reason codes to the diagnostic log.</param>
    internal GpuModelDownloads(ModelDownload download, Task<bool> discreteGpu, Func<Task> installed, Action<string> log)
    {
        Download = download; _discreteGpu = discreteGpu; _installed = installed; _log = log;
        if (!discreteGpu.IsCompleted) _ = discreteGpu.ContinueWith(_ => Changed?.Invoke(this, EventArgs.Empty), TaskScheduler.Default);
    }

    internal ModelDownload Download { get; }
    /// <summary>Download progress from 0 to 1.</summary>
    internal double Progress { get; private set; }
    /// <summary>Raised from any thread when the phase or whole-percent progress changes.</summary>
    internal event EventHandler? Changed;

    internal GpuDownloadPhase Phase =>
        _cancel is not null ? GpuDownloadPhase.Downloading
        : Download.IsInstalled || _discreteGpu is not { IsCompletedSuccessfully: true, Result: true } ? GpuDownloadPhase.Hidden
        : _failed ? GpuDownloadPhase.Failed : GpuDownloadPhase.Offered;

    /// <summary>Starts or retries the download. Does nothing unless it is offered or failed.</summary>
    internal async Task StartAsync()
    {
        if (Phase is not (GpuDownloadPhase.Offered or GpuDownloadPhase.Failed)) return;
        using var cancellation = new CancellationTokenSource();
        lock (_sync) _cancel = cancellation.Cancel;
        _failed = false; Progress = 0;
        Changed?.Invoke(this, EventArgs.Empty);
        var installed = false;
        try
        {
            installed = await Download.RunAsync(new ProgressReport(this), cancellation.Token).ConfigureAwait(false);
            _failed = !installed;
            if (!installed) _log("gpu-download-unverified");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            _failed = true;
            _log("gpu-download-" + e.GetType().Name);
        }
        finally { lock (_sync) _cancel = null; }
        if (installed)
        {
            _log("gpu-download-installed");
            await _installed().ConfigureAwait(false);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Cancels a running download. Its partial files stay for the next attempt.</summary>
    internal void Cancel() { lock (_sync) _cancel?.Invoke(); }

    private sealed class ProgressReport(GpuModelDownloads owner) : IProgress<double>
    {
        public void Report(double value)
        {
            var changed = Math.Floor(value * 100) != Math.Floor(owner.Progress * 100);
            owner.Progress = value;
            if (changed) owner.Changed?.Invoke(owner, EventArgs.Empty);
        }
    }
}
