using Freehand.App;
using Freehand.Speech;
using Xunit;

namespace Freehand.AppTests;

public sealed class SelfTestTests
{
    // The installer runs the plain self-test after an update. The GPU model is the user's download and
    // falls back to the CPU model when it can't load, so a GPU that is unavailable that day must not
    // roll the update back.
    [Fact]
    public void The_installer_self_test_checks_only_the_CPU_model()
    {
        Assert.Equal([ModelResolver.CpuModel], SelfTest.SpeechModels(["--selftest"]));
    }

    [Fact]
    public void The_GPU_model_is_self_tested_only_when_asked_for()
    {
        Assert.Equal([ModelResolver.CpuModel, ModelResolver.GpuModel], SelfTest.SpeechModels(["--selftest", "--gpu-model"]));
    }
}
