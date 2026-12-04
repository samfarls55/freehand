using System.Globalization;
using Freehand.Platform.Windows;

namespace Freehand.Recorder;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Freehand", "test-set");
        if (args is ["--folder", var chosen]) folder = Path.GetFullPath(chosen);
        else if (args.Length != 0)
        {
            await Console.Error.WriteLineAsync("Usage: Freehand.Recorder [--folder PATH]");
            return 2;
        }

        var set = new TestSet(folder, TestSet.LoadPrompts(Path.Combine(AppContext.BaseDirectory, "prompts.json")));
        for (var index = set.NextUnrecorded(0); index >= 0;)
        {
            var prompt = set.Prompts[index];
            Console.Clear();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{index + 1} of {set.Prompts.Count}   {prompt.Category}"));
            Console.WriteLine();
            Console.WriteLine(prompt.Text.Length == 0 ? "(stay silent)" : prompt.Text);
            Console.WriteLine();
            Console.WriteLine("Space record   S skip   Q quit");
            var key = ReadKey(ConsoleKey.Spacebar, ConsoleKey.S, ConsoleKey.Q);
            if (key == ConsoleKey.Q) break;
            if (key == ConsoleKey.S) { index = set.NextUnrecorded(index + 1); continue; }

            while (true)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine("Recording   Space stop");
                Console.ResetColor();
                float[] samples;
                await using (var capture = new WasapiAudioCapture())
                {
                    using var stop = new CancellationTokenSource();
                    var recording = Take.RecordAsync(capture, stop.Token);
                    ReadKey(ConsoleKey.Spacebar);
                    await stop.CancelAsync().ConfigureAwait(false);
                    samples = await recording.ConfigureAwait(false);
                }

                if (samples.Length == 0)
                {
                    Console.WriteLine("Nothing was captured. Recording again.");
                    continue;
                }

                var warnings = Take.Inspect(samples, prompt);
                Console.Write(string.Create(CultureInfo.InvariantCulture, $"{samples.Length / 16000.0:0.0} s"));
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine(warnings.Count == 0 ? string.Empty : "   " + string.Join(", ", warnings));
                Console.ResetColor();
                Console.WriteLine("K keep   R redo   S skip   Q quit");
                key = ReadKey(ConsoleKey.K, ConsoleKey.R, ConsoleKey.S, ConsoleKey.Q);
                if (key == ConsoleKey.R) continue;
                if (key == ConsoleKey.K) set.Keep(prompt, samples);
                break;
            }
            if (key == ConsoleKey.Q) break;
            index = set.NextUnrecorded(key == ConsoleKey.K ? index : index + 1);
        }

        Console.WriteLine();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{set.RecordedCount} of {set.Prompts.Count} recorded in {folder}"));
        return 0;
    }

    private static ConsoleKey ReadKey(params ConsoleKey[] accepted)
    {
        while (true)
        {
            var key = Console.ReadKey(intercept: true).Key;
            if (accepted.Contains(key)) return key;
        }
    }
}
