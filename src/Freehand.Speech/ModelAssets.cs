namespace Freehand.Speech;

/// <summary>A pinned model's installed files, verified without native model loading.</summary>
public interface IModelAssets
{
    /// <summary>The pinned model these files hold. The worker loads this model.</summary>
    ModelManifest Manifest { get; }
    /// <summary>The actual selected model path.</summary>
    string ResolvedDirectory { get; }
    /// <summary>Verifies files only after detected changes unless forced.</summary>
    Task<bool> VerifyAsync(CancellationToken cancellationToken, bool force = false);
}
