using System.Text.Json;
using Freehand.Core;
using Freehand.Abstractions;
using Shouldly;
using Xunit;

namespace Freehand.CoreTests;

public sealed class TuningArchiveTests
{
    [Fact]
    public void Saves_a_playable_wav_and_one_record()
    {
        var directory = Path.Combine(Path.GetTempPath(), "freehand-tuning-" + Guid.NewGuid().ToString("N"));
        try
        {
            var archive = new TuningArchive(directory);
            var id = Guid.NewGuid();
            ReadOnlyMemory<float>[] audio = [new float[] { 0f, 0.5f, -1f }, new float[] { 2f }];
            archive.Save(id, DateTimeOffset.UnixEpoch, audio, "um hello there", "Hello there.");

            var wav = File.ReadAllBytes(Path.Combine(directory, id.ToString("N") + ".wav"));
            wav.Length.ShouldBe(44 + 4 * 2);
            BitConverter.ToInt32(wav, 24).ShouldBe(AudioChunk.SampleRate);
            BitConverter.ToInt32(wav, 40).ShouldBe(4 * 2);
            Enumerable.Range(0, 4).Select(i => BitConverter.ToInt16(wav, 44 + i * 2)).ShouldBe(new short[] { 0, 16384, -32767, 32767 });

            var record = JsonSerializer.Deserialize(File.ReadAllLines(Path.Combine(directory, "recordings.jsonl")).Single(),
                TuningJsonContext.Default.TuningRecord)!;
            record.ShouldBe(new TuningRecord(id, DateTimeOffset.UnixEpoch, id.ToString("N") + ".wav", 4.0 / AudioChunk.SampleRate,
                "um hello there", "Hello there."));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
