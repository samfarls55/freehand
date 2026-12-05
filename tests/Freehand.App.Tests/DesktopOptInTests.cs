using Freehand.App;
using Xunit;

namespace Freehand.AppTests;

[CollectionDefinition("Desktop opt-in", DisableParallelization = true)]
public sealed class DesktopOptInGroup;

// Clears the opt-in variable and redirects stderr for the whole process, so nothing runs beside it.
[Collection("Desktop opt-in")]
public sealed class DesktopOptInTests
{
    [Fact]
    public void Desktop_delivery_benchmark_refuses_without_the_opt_in()
    {
        var previous = Environment.GetEnvironmentVariable("FREEHAND_DESKTOP_TESTS");
        var previousError = Console.Error;
        var output = Path.Combine(Path.GetTempPath(), $"freehand-optin-{Guid.NewGuid():N}.json");
        using var error = new StringWriter();
        int exitCode;
        try
        {
            Environment.SetEnvironmentVariable("FREEHAND_DESKTOP_TESTS", null);
            Console.SetError(error);
            exitCode = Program.Main(["--desktop-delivery-benchmark", output]);
        }
        finally
        {
            Console.SetError(previousError);
            Environment.SetEnvironmentVariable("FREEHAND_DESKTOP_TESTS", previous);
        }

        Assert.NotEqual(0, exitCode);
        Assert.Equal("This mode opens windows on the desktop. Set FREEHAND_DESKTOP_TESTS=1 to run it.", error.ToString().Trim());
        Assert.False(File.Exists(output));
    }
}
