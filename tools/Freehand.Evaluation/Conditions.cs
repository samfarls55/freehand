using System.Diagnostics;
using System.Runtime.InteropServices;
using Freehand.Speech;

namespace Freehand.Evaluation;

/// <summary>The speech model the worker serves, with the settings the engine uses for it.</summary>
internal sealed record SpeechModel(string Name, string Version, string Profile, int MaxSegmentSeconds, int DecoderContext);

/// <summary>What the run measured on, so an odd result can be explained later.</summary>
internal sealed record RunConditions(string? Build, SpeechModel Model, string Gpu, string Power, bool OtherFreehandRunning)
{
    private const string Battery = "battery";

    /// <summary>Reads this machine's conditions. Call it before the benchmark starts its own speech worker.</summary>
    internal static RunConditions Read(string app)
    {
        var model = new SpeechModel(ModelResolver.DisplayName, ModelResolver.Version, ModelResolver.UsesAcceleratedModel ? "accuracy-vulkan" : "cpu",
            ModelResolver.PreferredMaxSegmentSeconds, ModelResolver.DecoderContext);
        var others = Process.GetProcesses().Where(process => process.Id != Environment.ProcessId
            && process.ProcessName.StartsWith("Freehand", StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var process in others) process.Dispose();
        return new RunConditions(FileVersionInfo.GetVersionInfo(app).ProductVersion, model, ReadGpu(), ReadPower(), others.Length > 0);
    }

    /// <summary>A laptop GPU slows down on battery, so a run on battery keeps its latency results out of the targets.</summary>
    internal Gate[] Count(Gate[] gates) => Power != Battery ? gates
        : gates.Select(gate => gate.Name.StartsWith("latency", StringComparison.Ordinal) ? gate with { NotCounted = "battery power" } : gate).ToArray();

    /// <summary>Whether every gate that counts toward the targets passed.</summary>
    internal static bool Passed(IEnumerable<Gate> gates) => gates.All(gate => gate.Passed || gate.NotCounted is not null);

    internal string Line() =>
        $"Conditions: build {Build ?? "unknown"}, {Model.Name} ({Model.Profile}, {Model.MaxSegmentSeconds} s segments), GPU {Gpu}, {Power} power, "
        + (OtherFreehandRunning ? "another Freehand process was running" : "no other Freehand process") + Environment.NewLine;

    private static string ReadGpu()
    {
        var tool = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
        if (!File.Exists(tool)) return "no NVIDIA GPU found";
        var start = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var argument in new[] { "--query-gpu=name,driver_version", "--format=csv,noheader" }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("nvidia-smi did not start.");
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 ? string.Join("; ", output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            : "nvidia-smi failed";
    }

    private static string ReadPower()
    {
        if (!OperatingSystem.IsWindows() || !NativeMethods.GetSystemPowerStatus(out var status)) return "unknown";
        return status.ACLineStatus switch { 0 => Battery, 1 => "AC", _ => "unknown" };
    }

    private static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct SystemPowerStatus
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
    }
}
