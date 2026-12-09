using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Freehand.Abstractions;

namespace Freehand.Speech;

/// <summary>Verified speech model assets shared by desktop, worker and installer checks.</summary>
public sealed class ModelResolver : IModelAssets, IDisposable
{
    /// <summary>The bundled CPU model: Parakeet TDT 110M on sherpa-onnx. Every PC can run it.</summary>
    public static ModelManifest CpuModel { get; } = LoadManifest("Freehand.ModelManifest.json");
    /// <summary>The GPU model, served on a discrete Vulkan GPU when it is installed in the data profile.</summary>
    public static ModelManifest GpuModel { get; } = LoadManifest("Freehand.AccuracyModelManifest.json");
    /// <summary>Pinned upstream revision of the CPU model.</summary>
    public static string Version => CpuModel.Version;
    /// <summary>Folder for the bundled CPU model.</summary>
    public static string DirectoryName => CpuModel.DirectoryName;
    /// <summary>Mel feature count required by the CPU model's encoder.</summary>
    public static int FeatureDimension => CpuModel.FeatureDimension;
    /// <summary>Assets required by the CPU model.</summary>
    public static IReadOnlyList<string> RequiredFiles { get; } = CpuModel.Files.Select(asset => asset.Name).ToArray();
    private static ModelManifest LoadManifest(string resource)
    {
        using var stream = typeof(ModelResolver).Assembly.GetManifestResourceStream(resource) ?? throw new InvalidDataException("Missing manifest");
        return JsonSerializer.Deserialize(stream, ModelJsonContext.Default.ModelManifest) ?? throw new InvalidDataException("Invalid manifest");
    }
    /// <summary>The pinned model this resolver verifies.</summary>
    public ModelManifest Manifest { get; }
    private readonly string _cacheDirectory;
    private readonly SemaphoreSlim _gate = new(1);
    /// <summary>Installed files are kept beside the app, without per-launch extraction.</summary>
    public string BundledDirectory { get; }
    /// <summary>Actual selected path, including a configured custom path.</summary>
    public string ResolvedDirectory { get; private set; }
    /// <summary>Latest verification result.</summary>
    public bool IsVerified { get; private set; }
    /// <summary>Actionable installation failure.</summary>
    public string? Error { get; private set; }
    /// <summary>Creates the shared resolver.</summary>
    public ModelResolver(string? customPath = null, string? baseDirectory = null, string? cacheDirectory = null, ModelManifest? manifest = null)
    {
        Manifest = manifest ?? CpuModel;
        BundledDirectory = Path.Combine(baseDirectory ?? AppContext.BaseDirectory, "models", Manifest.DirectoryName);
        ResolvedDirectory = ResolvePath(customPath);
        var developmentData = Environment.GetEnvironmentVariable("FREEHAND_DATA_DIRECTORY");
        _cacheDirectory = cacheDirectory ?? Path.Combine(string.IsNullOrWhiteSpace(developmentData)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Freehand")
            : Path.GetFullPath(developmentData), "verification");
    }
    /// <summary>Changes selection without loading the model.</summary>
    public void Select(string? customPath)
    {
        ResolvedDirectory = ResolvePath(customPath);
        IsVerified = false; Error = null;
    }
    private string ResolvePath(string? customPath)
    {
        if (string.IsNullOrWhiteSpace(customPath)) return BundledDirectory;
        try { return Path.GetFullPath(customPath); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException) { return customPath; }
    }
    /// <summary>Hashes only after detected changes, or for explicit installation/repair validation.</summary>
    public async Task<bool> VerifyAsync(CancellationToken cancellationToken, bool force = false)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var directory = ResolvedDirectory;
            var key = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(directory)));
            var cachePath = Path.Combine(_cacheDirectory, key + ".json");
            var stamps = Manifest.Files.Select(a =>
            {
                var info = new FileInfo(Path.Combine(directory, a.Name));
                if (!info.Exists || info.Length != a.Size) throw new InvalidDataException("Missing or damaged " + a.Name);
                return new AssetStamp(a.Name, info.Length, info.LastWriteTimeUtc.Ticks);
            }).ToArray();
            if (!force && File.Exists(cachePath))
            {
                try
                {
                    var cached = JsonSerializer.Deserialize(await File.ReadAllTextAsync(cachePath, cancellationToken).ConfigureAwait(false), ModelJsonContext.Default.VerificationCache);
                    if (cached is { Stamps: { } cachedStamps } && cached.Version == Manifest.Version && cachedStamps.SequenceEqual(stamps)) { IsVerified = true; Error = null; return true; }
                }
                catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
            }
            foreach (var asset in Manifest.Files)
            {
                await using var file = File.OpenRead(Path.Combine(directory, asset.Name));
                var hash = await SHA256.HashDataAsync(file, cancellationToken).ConfigureAwait(false);
                if (!Convert.ToHexString(hash).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Damaged " + asset.Name);
            }
            IsVerified = true; Error = null;
            try
            {
                Directory.CreateDirectory(_cacheDirectory);
                var temporary = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(new VerificationCache(Manifest.Version, stamps), ModelJsonContext.Default.VerificationCache), cancellationToken).ConfigureAwait(false);
                File.Move(temporary, cachePath, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Verification still succeeded. */ }
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            IsVerified = false;
            Error = "The selected model is missing or damaged. Use the bundled model, or run the Freehand installer again to repair it.";
            return false;
        }
        finally { _gate.Release(); }
    }
    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();
}
/// <summary>One pinned model file: exact size and SHA-256.</summary>
public sealed record ModelAsset(string Name, long Size, string Sha256, string? Source = null);
/// <summary>A pinned speech model: its files and the settings the engine and worker use for it.</summary>
/// <param name="Version">Pinned upstream revision.</param>
/// <param name="DirectoryName">Folder name for the model's files.</param>
/// <param name="FeatureDimension">Mel feature count for the CPU runtime.</param>
/// <param name="Files">Every file with its exact size and hash. A GPU model's first file is its weights.</param>
/// <param name="DecoderContext">Decoder context cap; zero uses the model's own maximum.</param>
/// <param name="DisplayName">Name for settings and measurements.</param>
/// <param name="VoiceActivityModel">Speech presence detector file for a GPU model.</param>
/// <param name="PreferredMaxSegmentSeconds">Longest segment sent while recording continues.</param>
/// <param name="Runtime"><c>cpu</c> for sherpa-onnx Parakeet, <c>vulkan</c> for transcribe.cpp on a discrete GPU.</param>
/// <param name="LicenseFiles">License and notice files under <c>packaging/</c> that travel with the model.</param>
/// <param name="BreakPenalty">Logit subtracted from a GPU model's sentence-end tokens, so it writes a break only when sure.</param>
public sealed record ModelManifest(string Version, string DirectoryName, int FeatureDimension, ModelAsset[] Files,
    int DecoderContext = 0, string? DisplayName = null, string? VoiceActivityModel = null, int PreferredMaxSegmentSeconds = 15,
    string Runtime = "cpu", string[]? LicenseFiles = null, float BreakPenalty = 0)
{
    /// <summary>Whether the model runs on a discrete Vulkan GPU. Its worker never runs it on the CPU.</summary>
    public bool UsesGpu => Runtime == "vulkan";
    /// <summary>The model's name for settings and measurements.</summary>
    public string Name => DisplayName ?? DirectoryName;
    /// <summary>Reads a manifest file such as <c>packaging/model-manifest.json</c>.</summary>
    public static ModelManifest Read(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize(stream, ModelJsonContext.Default.ModelManifest) ?? throw new InvalidDataException("Invalid manifest");
    }
}
internal sealed record AssetStamp(string Name, long Size, long Modified);
internal sealed record VerificationCache(string Version, AssetStamp[] Stamps);
[JsonSerializable(typeof(VerificationCache))]
[JsonSerializable(typeof(ModelManifest))]
internal sealed partial class ModelJsonContext : JsonSerializerContext;
