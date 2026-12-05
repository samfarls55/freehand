using System.Net;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Freehand.App;
using Freehand.App.Design;
using Freehand.App.Views;
using Freehand.Speech;
using Shouldly;
using Xunit;

namespace Freehand.AppTests;

// The GPU model download in Settings, from a local fake source. Each state is captured headlessly.
public sealed class GpuModelDownloadUiTests : IDisposable
{
    private static readonly byte[] Weights = Enumerable.Range(0, 60_000).Select(i => (byte)i).ToArray();
    private static readonly byte[] Detector = Enumerable.Range(0, 40_000).Select(i => (byte)(i * 3)).ToArray();
    private static ModelManifest Model { get; } = ModelResolver.GpuModel with
    {
        Files =
        [
            new ModelAsset("weights.gguf", Weights.Length, Convert.ToHexString(SHA256.HashData(Weights)), "https://models.test/weights.gguf"),
            new ModelAsset("detector.gguf", Detector.Length, Convert.ToHexString(SHA256.HashData(Detector)), "https://models.test/detector.gguf"),
        ],
    };
    private readonly UiData _data = new();
    private readonly string _root = Directory.CreateTempSubdirectory("freehand-gpu-ui-").FullName;
    private readonly Source _source = new();
    private int _installs;

    public void Dispose() { _data.Dispose(); Directory.Delete(_root, recursive: true); }

    private GpuModelDownload Download(bool discreteGpu, ModelManifest? model = null) =>
        new(new ModelDownload(model ?? Model, Path.Combine(_root, "models"), Path.Combine(_root, "verification")), new HttpClient(_source),
            Task.FromResult(discreteGpu), () => { _installs++; return Task.CompletedTask; }, _ => { });

    private Window Show(GpuModelDownload download, bool servesGpuModel = false, bool gpuModelFailed = false)
    {
        var window = new Window { Content = new SettingsView(_data.Settings, null, null, servesGpuModel, download, gpuModelFailed), Width = 540, Height = 1100 };
        window.Show(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        return window;
    }

    private static Button? Action(Window window) => window.GetVisualDescendants().OfType<Button>()
        .SingleOrDefault(b => b.IsEffectivelyVisible && b.Content is string text && (text.StartsWith("Download", StringComparison.Ordinal) || text is "Cancel" or "Retry"));
    private static TextBlock Label(Window window, string text) =>
        window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.IsEffectivelyVisible && t.Text == text);
    private static bool Shows(Window window, string text) =>
        window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == text);
    private static async Task Until(Window window, Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        }
    }

    [AvaloniaFact]
    public void Without_a_discrete_GPU_Settings_offers_no_download()
    {
        var window = Show(Download(discreteGpu: false));
        try
        {
            Action(window).ShouldBeNull();
            Shows(window, "Parakeet TDT 110M").ShouldBeTrue();
            UiCapture.Save(window, "gpu-model-no-gpu-540.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void With_a_discrete_GPU_and_no_GPU_model_Settings_offers_one_download_with_its_size()
    {
        var window = Show(Download(discreteGpu: true, ModelResolver.GpuModel));
        try
        {
            Action(window)!.Content.ShouldBe("Download 1.3 GB");
            Shows(window, "Qwen3-ASR 1.7B").ShouldBeTrue();
            UiCapture.Save(window, "gpu-model-absent-540.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Downloading_shows_progress_and_cancel_returns_to_the_offer()
    {
        _source.Stall = "https://models.test/detector.gguf";
        var window = Show(Download(discreteGpu: true));
        try
        {
            Action(window)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(window, () => window.GetVisualDescendants().OfType<ProgressBar>().SingleOrDefault(p => p.IsEffectivelyVisible)?.Value >= 59.5);
            Shows(window, "Downloading Qwen3-ASR 1.7B").ShouldBeTrue();
            Action(window)!.Content.ShouldBe("Cancel");
            window.GetVisualDescendants().OfType<ProgressBar>().Single(p => p.IsEffectivelyVisible).Value.ShouldBe(60, 0.5);
            UiCapture.Save(window, "gpu-model-downloading-540.png");

            Action(window)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(window, () => Action(window)?.Content is string offer && offer.StartsWith("Download ", StringComparison.Ordinal));
            window.GetVisualDescendants().OfType<ProgressBar>().Any(p => p.IsEffectivelyVisible).ShouldBeFalse();
            _installs.ShouldBe(0);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task A_damaged_download_fails_and_retry_installs_the_model()
    {
        _source.Damaged = true;
        var window = Show(Download(discreteGpu: true));
        try
        {
            Action(window)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(window, () => Action(window)?.Content is "Retry");
            Label(window, "Qwen3-ASR 1.7B · download failed").Foreground.ShouldBe(Tokens.Brushes.Attention);
            Action(window)!.Classes.ShouldContain("accent");
            _installs.ShouldBe(0);
            UiCapture.Save(window, "gpu-model-failed-540.png");

            _source.Damaged = false;
            Action(window)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(window, () => _installs == 1);
            await Until(window, () => Action(window) is null);
            File.Exists(Path.Combine(_root, "models", Model.DirectoryName, "weights.gguf")).ShouldBeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task The_active_GPU_model_is_named_and_offers_no_download()
    {
        var download = Download(discreteGpu: true);
        (await download.Download.RunAsync(new HttpClient(_source), new Progress<double>(), CancellationToken.None)).ShouldBeTrue();
        var window = Show(download, servesGpuModel: true);
        try
        {
            Action(window).ShouldBeNull();
            Shows(window, "Qwen3-ASR 1.7B").ShouldBeTrue();
            UiCapture.Save(window, "gpu-model-active-540.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task An_installed_GPU_model_that_did_not_load_is_named_in_amber_without_an_action()
    {
        var download = Download(discreteGpu: true);
        (await download.Download.RunAsync(new HttpClient(_source), new Progress<double>(), CancellationToken.None)).ShouldBeTrue();
        var window = Show(download, servesGpuModel: false, gpuModelFailed: true);
        try
        {
            Shows(window, "Parakeet TDT 110M").ShouldBeTrue();
            Label(window, "Qwen3-ASR 1.7B didn't load").Foreground.ShouldBe(Tokens.Brushes.Attention);
            Action(window).ShouldBeNull();
            UiCapture.Save(window, "gpu-model-installed-cpu-fallback-540.png");
        }
        finally { window.Close(); }
    }

    private sealed class Source : HttpMessageHandler
    {
        internal string? Stall { get; set; }
        internal bool Damaged { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            if (url == Stall) await Task.Delay(Timeout.Infinite, cancellationToken);
            var bytes = url.EndsWith("weights.gguf", StringComparison.Ordinal) ? Weights : Detector;
            if (Damaged) bytes = bytes.Select(b => (byte)~b).ToArray();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        }
    }
}
