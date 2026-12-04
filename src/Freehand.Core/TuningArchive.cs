using System.Text.Json;
using System.Text.Json.Serialization;
using Freehand.Abstractions;

namespace Freehand.Core;

/// <summary>One saved recording and what the speech model heard.</summary>
public sealed record TuningRecord(Guid Id, DateTimeOffset At, string Audio, double AudioSeconds, string SpeechText, string Text);

/// <summary>
/// Opt-in local archive of recordings for tuning the speech model on the user's voice.
/// Each recording is a 16 kHz mono WAV beside one JSON line in <c>recordings.jsonl</c>.
/// </summary>
public sealed class TuningArchive(string directory)
{
    private readonly object _sync = new();
    /// <summary>Inside the preserved data folder.</summary>
    public static string DefaultDirectory => Path.Combine(AppDataPaths.DirectoryPath, "tuning");
    /// <summary>Where recordings are written.</summary>
    public string Directory => directory;
    /// <summary>Writes the recording, then its record.</summary>
    public void Save(Guid id, DateTimeOffset at, IReadOnlyList<ReadOnlyMemory<float>> audio, string speechText, string text)
    {
        var samples = audio.Sum(piece => piece.Length);
        var name = id.ToString("N") + ".wav";
        lock (_sync)
        {
            System.IO.Directory.CreateDirectory(directory);
            using (var writer = new BinaryWriter(File.Create(Path.Combine(directory, name))))
            {
                writer.Write("RIFF"u8); writer.Write(36 + samples * 2); writer.Write("WAVE"u8);
                writer.Write("fmt "u8); writer.Write(16); writer.Write((short)1); writer.Write((short)1);
                writer.Write(AudioChunk.SampleRate); writer.Write(AudioChunk.SampleRate * 2); writer.Write((short)2); writer.Write((short)16);
                writer.Write("data"u8); writer.Write(samples * 2);
                foreach (var piece in audio)
                    foreach (var sample in piece.Span) writer.Write((short)Math.Round(Math.Clamp(sample, -1f, 1f) * short.MaxValue));
            }
            var record = new TuningRecord(id, at, name, (double)samples / AudioChunk.SampleRate, speechText, text);
            File.AppendAllText(Path.Combine(directory, "recordings.jsonl"),
                JsonSerializer.Serialize(record, TuningJsonContext.Default.TuningRecord) + Environment.NewLine);
        }
    }
}
/// <summary>Generated serializers survive packaging.</summary>
[JsonSerializable(typeof(TuningRecord))]
public sealed partial class TuningJsonContext : JsonSerializerContext;
