using System.Diagnostics;
using Freehand.Platform.Windows;
using Xunit;
using Xunit.Abstractions;

namespace Freehand.Windows.Tests;

public sealed class DiscreteGpuProbeTests(ITestOutputHelper output)
{
    [Fact]
    public void Probe_answers_from_the_Vulkan_loader_and_unloads_it()
    {
        var present = new VulkanDiscreteGpuProbe().IsPresent();

        output.WriteLine("Discrete GPU present: " + present);
        using var process = Process.GetCurrentProcess();
        Assert.DoesNotContain(process.Modules.Cast<ProcessModule>(), module => module.ModuleName.Equals("vulkan-1.dll", StringComparison.OrdinalIgnoreCase));
    }
}
