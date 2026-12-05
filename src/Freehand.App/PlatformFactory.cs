using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.Loader;
using Freehand.Abstractions;

namespace Freehand.App;

/// <summary>
/// Loads the Windows platform layer, if it is present.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why reflection rather than a project reference:</b> <c>Freehand.Platform.Windows</c>
/// targets <c>net10.0-windows</c>. Referencing it directly would force this project onto that
/// TFM too, and the app could then no longer be built or headless-tested on macOS — losing
/// the fast local loop that is the whole reason for choosing Avalonia.
/// </para>
/// <para>
/// The assembly is shipped alongside the app on Windows and simply absent elsewhere, so the
/// lookup failing is the normal, expected case on a developer's Mac.
/// </para>
/// </remarks>
internal static class PlatformFactory
{
    private const string AssemblyName = "Freehand.Platform.Windows";
    private const string Namespace = "Freehand.Platform.Windows";

    private static Assembly? _assembly;
    private static bool _attempted;

    /// <summary>Whether the Windows platform assembly could be loaded.</summary>
    public static bool IsAvailable => Load() is not null;

    /// <summary>
    /// Teaches the default load context to find the platform assembly beside the executable.
    /// </summary>
    /// <remarks>
    /// <c>PublishSingleFile</c> only bundles assemblies the compiler knows about, and this
    /// one is deliberately invisible to it — that is what keeps <c>Freehand.App</c> on plain
    /// <c>net10.0</c>. It therefore ships as a loose file next to the exe. Default probing
    /// normally finds it, but a single-file host resolves differently enough that relying on
    /// that alone is a bet — and losing it means the app starts fine and then does nothing
    /// when the user presses the key. Explicit is cheaper than that failure.
    /// </remarks>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:RequiresUnreferencedCode",
        Justification = "Freehand.Platform.Windows ships whole beside the executable and is "
                      + "never trimmed; nothing it depends on can have been removed.")]
    public static void InstallResolver()
    {
        if (_resolverInstalled) return;
        _resolverInstalled = true;

        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            if (!string.Equals(name.Name, AssemblyName, StringComparison.Ordinal)) return null;

            var candidate = System.IO.Path.Combine(AppContext.BaseDirectory, AssemblyName + ".dll");
            return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
        };
    }

    private static bool _resolverInstalled;

    /// <summary>Creates the WASAPI capture, or null off Windows.</summary>
    public static IAudioCapture? CreateAudioCapture() =>
        Create<IAudioCapture>("WasapiAudioCapture", [null]);

    /// <summary>Creates the low-level keyboard hook, or null off Windows.</summary>
    public static IHotkeySource? CreateHotkeySource(int virtualKey) => CreateHotkeySource([virtualKey]);

    /// <summary>Creates a global keyboard combination without referencing Windows types.</summary>
    public static IHotkeySource? CreateHotkeySource(IReadOnlyList<int> virtualKeys) =>
        Create<IHotkeySource>("PushToTalkHook", [virtualKeys.ToArray()]);

    /// <summary>Names keys using the active Windows keyboard layout.</summary>
    public static IKeyNameProvider? CreateKeyNameProvider() => Create<IKeyNameProvider>("WindowsKeyNames", []);

    /// <summary>Creates the SendInput injector, or null off Windows.</summary>
    public static ITextInjector? CreateTextInjector() =>
        Create<ITextInjector>("ClipboardPasteTextInjector", []);

    public static IWorkerLauncher? CreateWorkerLauncher() => Create<IWorkerLauncher>("WindowsWorkerLauncher", []);
    public static IDesktopIntegration? CreateDesktopIntegration() => Create<IDesktopIntegration>("WindowsDesktopIntegration", []);
    public static IUpdateInstaller? CreateUpdateInstaller() => Create<IUpdateInstaller>("WindowsUpdateInstaller", []);
    public static ITextDeliveryProbe? CreateDeliveryProbe() => Create<ITextDeliveryProbe>("WindowsDeliveryProbe", []);
    public static IProcessMemoryReader? CreateProcessMemoryReader() => Create<IProcessMemoryReader>("WindowsProcessMemoryReader", []);
    public static IGpuMemoryReader? CreateGpuMemoryReader() => Create<IGpuMemoryReader>("WindowsGpuMemoryReader", []);
    /// <summary>Whether a discrete GPU is present. Always false off Windows.</summary>
    public static bool HasDiscreteGpu() => Create<IDiscreteGpuProbe>("VulkanDiscreteGpuProbe", [])?.IsPresent() == true;

    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:RequiresUnreferencedCode",
        Justification = "The platform assembly is published whole alongside the app and is "
                      + "never trimmed; its types are resolved by name at startup.")]
    [UnconditionalSuppressMessage(
        "SingleFile",
        "IL3000:AssemblyLocation",
        Justification = "Assembly.Load resolves from the bundle, not from a file path.")]
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2072:DynamicallyAccessedMembers",
        Justification = "Freehand.Platform.Windows is published whole and never trimmed.")]
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2075:DynamicallyAccessedMembers",
        Justification = "Freehand.Platform.Windows is published whole and never trimmed.")]
    private static T? Create<T>(string typeName, object?[] arguments) where T : class
    {
        var assembly = Load();
        var type = assembly?.GetType($"{Namespace}.{typeName}");
        if (type is null) return null;

        try
        {
            return Activator.CreateInstance(type, arguments) as T;
        }
        catch (Exception e) when (e is MissingMethodException or TargetInvocationException)
        {
            return null;
        }
    }

    private static Assembly? Load()
    {
        if (_attempted) return _assembly;
        _attempted = true;

        // Absent on macOS and Linux, which is expected and must stay silent — this runs on
        // every launch of the headless test host.
        try
        {
            _assembly = Assembly.Load(AssemblyName);
        }
        catch (Exception e) when (e is FileNotFoundException or BadImageFormatException)
        {
            _assembly = null;
        }

        return _assembly;
    }
}
