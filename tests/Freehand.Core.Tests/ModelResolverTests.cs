using Freehand.Speech;
using Shouldly;
using Xunit;

namespace Freehand.CoreTests;

public sealed class ModelResolverTests
{
    [Fact]
    public void The_bundled_model_contract_uses_the_small_transducer()
    {
        ModelResolver.FeatureDimension.ShouldBe(80);
        ModelResolver.CpuModel.PreferredMaxSegmentSeconds.ShouldBe(15);
        ModelResolver.DirectoryName.ShouldBe("parakeet-110m");
        ModelResolver.Version.ShouldStartWith("parakeet-tdt-110m-int8/");
        using var models = new ModelResolver();
        models.BundledDirectory.ShouldEndWith(Path.Combine("models", "parakeet-110m"));
        ParakeetTranscriber.DefaultSearchPaths().ShouldAllBe(path => path.EndsWith("parakeet-110m", StringComparison.Ordinal));
    }
    [Fact]
    public async Task A_resolver_verifies_the_exact_size_and_hash_of_the_model_it_is_given()
    {
        var directory = Directory.CreateTempSubdirectory("freehand-candidate-").FullName;
        try
        {
            var bytes = "candidate weights"u8.ToArray();
            await File.WriteAllBytesAsync(Path.Combine(directory, "candidate.gguf"), bytes);
            var candidate = new ModelManifest("candidate/1", "candidate", 128,
                [new ModelAsset("candidate.gguf", bytes.Length, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)))],
                Runtime: "vulkan");
            using var models = new ModelResolver(directory, cacheDirectory: Path.Combine(directory, "cache"), manifest: candidate);

            (await models.VerifyAsync(CancellationToken.None)).ShouldBeTrue();
            models.Manifest.UsesGpu.ShouldBeTrue();
            bytes[0] ^= 1;
            await File.WriteAllBytesAsync(Path.Combine(directory, "candidate.gguf"), bytes);
            (await models.VerifyAsync(CancellationToken.None, force: true)).ShouldBeFalse();
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void A_manifest_file_names_its_model_settings_and_pinned_files()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../packaging"));

        var cpu = ModelManifest.Read(Path.Combine(root, "model-manifest.json"));
        var gpu = ModelManifest.Read(Path.Combine(root, "accuracy-model-manifest.json"));

        cpu.Version.ShouldBe(ModelResolver.Version);
        cpu.UsesGpu.ShouldBeFalse();
        gpu.UsesGpu.ShouldBeTrue();
        gpu.Files.ShouldAllBe(file => file.Size > 0 && file.Sha256.Length == 64);
    }

    [Fact]
    public void Every_bake_off_candidate_is_a_gpu_model_with_pinned_files_and_a_speech_presence_detector()
    {
        var candidates = Directory.GetFiles(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../packaging/candidates")), "*.json")
            .Select(ModelManifest.Read).ToArray();

        candidates.Length.ShouldBe(2);
        candidates.ShouldAllBe(candidate => candidate.UsesGpu && candidate.Files.Any(file => file.Name == candidate.VoiceActivityModel)
            && candidate.Files.All(file => file.Size > 0 && file.Sha256.Length == 64));
    }

    [Fact]
    public async Task Missing_model_is_an_actionable_result_instead_of_an_exception()
    {
        using var models = new ModelResolver(baseDirectory: Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        (await models.VerifyAsync(CancellationToken.None)).ShouldBeFalse();
        models.IsVerified.ShouldBeFalse();
        (models.Error ?? "").ShouldContain("repair");
    }

    [Fact]
    public async Task Invalid_custom_path_can_return_to_the_bundled_selection()
    {
        using var models = new ModelResolver(customPath: "bad\0path");
        (await models.VerifyAsync(CancellationToken.None)).ShouldBeFalse();
        models.Select(null);
        models.ResolvedDirectory.ShouldBe(models.BundledDirectory);
    }
}
