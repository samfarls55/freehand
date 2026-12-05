using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Freehand.Speech;
using Shouldly;
using Xunit;

namespace Freehand.CoreTests;

// The GPU model download, served from a local fake source. It never reaches the network.
public sealed class ModelDownloadTests : IDisposable
{
    private static readonly byte[] Weights = Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7)).ToArray();
    private static readonly byte[] Detector = "speech presence detector"u8.ToArray();
    private readonly string _data = Directory.CreateTempSubdirectory("freehand-download-").FullName;
    private readonly FakeSource _source = new();

    public ModelDownloadTests()
    {
        _source.Files["https://models.test/weights.gguf"] = Weights;
        _source.Files["https://models.test/detector.gguf"] = Detector;
    }

    public void Dispose() => Directory.Delete(_data, recursive: true);

    private static ModelManifest Model { get; } = ModelResolver.GpuModel with
    {
        Version = "test/1", DirectoryName = "test-model",
        Files =
        [
            new ModelAsset("weights.gguf", Weights.Length, Hash(Weights), "https://models.test/weights.gguf"),
            new ModelAsset("detector.gguf", Detector.Length, Hash(Detector), "https://models.test/detector.gguf"),
        ],
    };

    private ModelDownload Download() => new(Model, Path.Combine(_data, "models"), Path.Combine(_data, "verification"));
    private HttpClient Http => new(_source);
    private string Installed => Path.Combine(_data, "models", "test-model");

    [Fact]
    public async Task A_verified_download_installs_the_model_with_its_license_and_notice_files()
    {
        var download = Download();
        download.IsInstalled.ShouldBeFalse();
        var progress = new List<double>();

        (await download.RunAsync(Http, new Progress(progress), CancellationToken.None)).ShouldBeTrue();

        download.IsInstalled.ShouldBeTrue();
        (await File.ReadAllBytesAsync(Path.Combine(Installed, "weights.gguf"))).ShouldBe(Weights);
        (await File.ReadAllBytesAsync(Path.Combine(Installed, "detector.gguf"))).ShouldBe(Detector);
        using (var models = new ModelResolver(Installed, cacheDirectory: Path.Combine(_data, "check"), manifest: Model))
            (await models.VerifyAsync(CancellationToken.None, force: true)).ShouldBeTrue();
        // The GPU model's Apache-2.0 license, its NOTICE and the speech detector's MIT license.
        var licenses = ModelResolver.GpuModel.LicenseFiles!;
        licenses.Length.ShouldBe(3);
        foreach (var license in licenses)
            (await File.ReadAllTextAsync(Path.Combine(Installed, "licenses", Path.GetFileName(license))))
                .ShouldBe(await File.ReadAllTextAsync(Path.Combine(RepositoryRoot, "packaging", license)));
        progress.ShouldNotBeEmpty();
        progress[^1].ShouldBe(1);
        progress.ShouldBe(progress.Order().ToList());
    }

    public static TheoryData<string, byte[]> DamagedWeights => new()
    {
        { "same size, different bytes", Weights.Select((b, i) => i == 1000 ? (byte)(b ^ 1) : b).ToArray() },
        { "one byte short", Weights[..^1] },
        { "one byte long", [.. Weights, 0] },
    };

    [Theory]
    [MemberData(nameof(DamagedWeights))]
    public async Task A_download_that_fails_its_size_or_hash_is_discarded_and_never_installed(string damage, byte[] served)
    {
        _source.Files["https://models.test/weights.gguf"] = served;
        var download = Download();

        (await download.RunAsync(Http, new Progress([]), CancellationToken.None)).ShouldBeFalse(damage);

        download.IsInstalled.ShouldBeFalse();
        Directory.EnumerateFiles(_data, "*.gguf", SearchOption.AllDirectories).ShouldBeEmpty();
        // Retry downloads every file again and installs once the source is sound.
        _source.Files["https://models.test/weights.gguf"] = Weights;
        _source.Requests.Clear();
        (await download.RunAsync(Http, new Progress([]), CancellationToken.None)).ShouldBeTrue();
        download.IsInstalled.ShouldBeTrue();
        _source.Requests.ShouldBe([("https://models.test/weights.gguf", null), ("https://models.test/detector.gguf", null)]);
    }

    [Fact]
    public async Task A_cancelled_download_installs_nothing_and_a_retry_resumes_where_it_stopped()
    {
        _source.StallAfter = 100_000;
        var download = Download();
        using var cancellation = new CancellationTokenSource();

        var running = download.RunAsync(Http, new Progress([]), cancellation.Token);
        await _source.Stalled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await cancellation.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(running);
        download.IsInstalled.ShouldBeFalse();
        _source.StallAfter = null;
        _source.Requests.Clear();
        (await download.RunAsync(Http, new Progress([]), CancellationToken.None)).ShouldBeTrue();
        download.IsInstalled.ShouldBeTrue();
        (await File.ReadAllBytesAsync(Path.Combine(Installed, "weights.gguf"))).ShouldBe(Weights);
        _source.Requests.ShouldBe([("https://models.test/weights.gguf", 100_000L), ("https://models.test/detector.gguf", null)]);
    }

    public static TheoryData<string, Action<string>> DamagedInstalls => new()
    {
        { "a file is missing", folder => File.Delete(Path.Combine(folder, "detector.gguf")) },
        { "a file is one byte short", folder => { using var file = File.OpenWrite(Path.Combine(folder, "weights.gguf")); file.SetLength(Weights.Length - 1); } },
        { "only the folder is left", folder => { foreach (var file in Directory.EnumerateFiles(folder)) File.Delete(file); } },
    };

    [Theory]
    [MemberData(nameof(DamagedInstalls))]
    public async Task A_partial_or_damaged_install_is_not_installed_and_the_next_download_replaces_it(string damage, Action<string> damageInstall)
    {
        var download = Download();
        (await download.RunAsync(Http, new Progress([]), CancellationToken.None)).ShouldBeTrue();
        damageInstall(Installed);

        download.IsInstalled.ShouldBeFalse(damage);
        (await download.RunAsync(Http, new Progress([]), CancellationToken.None)).ShouldBeTrue(damage);

        download.IsInstalled.ShouldBeTrue(damage);
        (await File.ReadAllBytesAsync(Path.Combine(Installed, "weights.gguf"))).ShouldBe(Weights);
        (await File.ReadAllBytesAsync(Path.Combine(Installed, "detector.gguf"))).ShouldBe(Detector);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static string RepositoryRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(directory.FullName, "Freehand.sln"))) directory = directory.Parent!;
            return directory.FullName;
        }
    }

    // Progress<T> posts to the thread pool; record synchronously so the order is exact.
    private sealed class Progress(List<double> values) : IProgress<double>
    {
        public void Report(double value) { lock (values) values.Add(value); }
    }

    /// <summary>Serves files from memory, honoring byte ranges like the model host.</summary>
    internal sealed class FakeSource : HttpMessageHandler
    {
        internal Dictionary<string, byte[]> Files { get; } = [];
        internal List<(string Url, long? From)> Requests { get; } = [];
        /// <summary>When set, a response stops after this many bytes and waits for cancellation.</summary>
        internal long? StallAfter { get; set; }
        internal TaskCompletionSource Stalled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            var from = request.Headers.Range?.Ranges.Single().From;
            lock (Requests) Requests.Add((url, from));
            var bytes = Files[url];
            var body = bytes.AsMemory((int)(from ?? 0));
            var response = new HttpResponseMessage(from is null ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
            {
                Content = new StreamContent(StallAfter is { } stall ? new StallingStream(body, stall, Stalled) : new MemoryStream(body.ToArray())),
            };
            response.Content.Headers.ContentLength = body.Length;
            if (from is not null) response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from.Value, bytes.Length - 1, bytes.Length);
            return Task.FromResult(response);
        }
    }

    private sealed class StallingStream(ReadOnlyMemory<byte> body, long stallAfter, TaskCompletionSource stalled) : Stream
    {
        private long _position;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position >= stallAfter)
            {
                stalled.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            var count = (int)Math.Min(buffer.Length, Math.Min(body.Length, stallAfter) - _position);
            body.Slice((int)_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
