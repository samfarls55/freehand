using System.Net;
using System.Net.Http.Headers;

namespace Freehand.Speech;

/// <summary>
/// Downloads a pinned model into the data profile. Files land in a staging folder, are verified
/// by <see cref="ModelResolver"/> for their exact sizes and SHA-256 hashes, and only then move to
/// the installed folder with the model's license and notice files, replacing a partial or damaged
/// install. A cancelled download keeps its partial files so a retry resumes; a damaged download is
/// discarded.
/// </summary>
public sealed class ModelDownload(ModelManifest model, string modelsDirectory, string verificationDirectory)
{
    /// <summary>The folder the model is served from once installed.</summary>
    public string InstalledDirectory { get; } = Path.Combine(modelsDirectory, model.DirectoryName);
    private string StagingDirectory => InstalledDirectory + ".download";
    /// <summary>
    /// Whether every pinned file is installed at its exact size. It hashes nothing, so it is cheap to
    /// ask often; the model's load verifies the hashes.
    /// </summary>
    public bool IsInstalled => model.Files.All(asset =>
        new FileInfo(Path.Combine(InstalledDirectory, asset.Name)) is { Exists: true } file && file.Length == asset.Size);
    /// <summary>Resolves and verifies the installed model. The caller disposes it.</summary>
    public ModelResolver CreateResolver() => new(InstalledDirectory, cacheDirectory: verificationDirectory, manifest: model);
    /// <summary>Bytes the download transfers in total.</summary>
    public long TotalBytes { get; } = model.Files.Sum(asset => asset.Size);

    /// <summary>
    /// Downloads, verifies and installs the model, reporting progress from 0 to 1. Returns false and
    /// discards the files when they fail verification. Network failures and cancellation throw and
    /// keep the partial files for a retry.
    /// </summary>
    public async Task<bool> RunAsync(HttpClient http, IProgress<double> progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(StagingDirectory);
        long completed = 0;
        foreach (var asset in model.Files)
        {
            var path = Path.Combine(StagingDirectory, asset.Name);
            var existing = File.Exists(path) ? new FileInfo(path).Length : 0;
            if (existing < asset.Size)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, asset.Source);
                if (existing > 0) request.Headers.Range = new RangeHeaderValue(existing, null);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                // A host that ignores the range sends the whole file again.
                if (response.StatusCode != HttpStatusCode.PartialContent) existing = 0;
                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var file = new FileStream(path, existing > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
                var buffer = new byte[1 << 16];
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    existing += read;
                    progress.Report(Math.Min(1, (double)(completed + existing) / TotalBytes));
                }
            }
            completed += asset.Size;
            progress.Report((double)completed / TotalBytes);
        }
        using (var resolver = new ModelResolver(StagingDirectory, cacheDirectory: verificationDirectory, manifest: model))
        {
            if (!await resolver.VerifyAsync(cancellationToken, force: true).ConfigureAwait(false))
            {
                Directory.Delete(StagingDirectory, recursive: true);
                return false;
            }
        }
        var licenses = Path.Combine(StagingDirectory, "licenses");
        Directory.CreateDirectory(licenses);
        foreach (var license in model.LicenseFiles ?? [])
        {
            var name = Path.GetFileName(license);
            await using var text = typeof(ModelDownload).Assembly.GetManifestResourceStream("Freehand.Licenses." + name)
                ?? throw new InvalidDataException("Missing license " + name);
            await using var target = File.Create(Path.Combine(licenses, name));
            await text.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
        }
        // A partial or damaged install is replaced.
        if (Directory.Exists(InstalledDirectory)) Directory.Delete(InstalledDirectory, recursive: true);
        Directory.Move(StagingDirectory, InstalledDirectory);
        return true;
    }
}
