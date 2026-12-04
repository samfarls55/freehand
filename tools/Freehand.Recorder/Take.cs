using System.Text.RegularExpressions;
using Freehand.Abstractions;

namespace Freehand.Recorder;

internal static partial class Take
{
    /// <summary>Collects every chunk until capture ends, including audio still buffered when the stop was requested.</summary>
    public static async Task<float[]> RecordAsync(IAudioCapture capture, CancellationToken stop)
    {
        var samples = new List<float>();
        await foreach (var chunk in capture.CaptureAsync(stop).ConfigureAwait(false))
            samples.AddRange(chunk.Samples.Span);
        return [.. samples];
    }

    /// <summary>Reasons to offer a redo. Silence controls are expected to be silent and short.</summary>
    public static List<string> Inspect(float[] samples, Prompt prompt)
    {
        var warnings = new List<string>();
        if (samples.Count(sample => Math.Abs(sample) >= 0.999f) >= 3) warnings.Add("clipped");
        if (prompt.Text.Length == 0) return warnings;
        var sumOfSquares = samples.Sum(sample => (double)sample * sample);
        var rms = samples.Length == 0 ? 0 : Math.Sqrt(sumOfSquares / samples.Length);
        if (rms < 0.00316) warnings.Add("near silent");
        // Six words a second is faster than anyone dictates, so a shorter take was cut off.
        var seconds = (double)samples.Length / AudioChunk.SampleRate;
        if (seconds < Words().Count(prompt.Text) / 6.0) warnings.Add("too short for the prompt");
        return warnings;
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Words();
}
