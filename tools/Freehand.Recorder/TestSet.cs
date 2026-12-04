using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Freehand.Abstractions;

namespace Freehand.Recorder;

/// <summary>Text shows what to say and is the scoring reference. Cleaned is the target after disfluency cleanup.</summary>
internal sealed record Prompt(string Id, string Category, string Text, string? Cleaned, bool HeldOut);
internal sealed record PromptFile(Prompt[] Prompts);

/// <summary>The evaluator reads id, audioPath, reference and sha256 and ignores the other fields.</summary>
internal sealed record ClipEntry(string Id, string AudioPath, string Reference, string Sha256, string Category, bool HeldOut, string? CleanedReference);
internal sealed record Manifest(ClipEntry[] Clips);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PromptFile))]
[JsonSerializable(typeof(Manifest))]
internal sealed partial class RecorderJson : JsonSerializerContext;

/// <summary>A folder of kept takes. The two manifests are the only state, so reopening resumes.</summary>
internal sealed class TestSet
{
    internal const string TuningManifest = "manifest.json";
    internal const string HeldOutManifest = "manifest-heldout.json";

    private readonly string _folder;
    private readonly Dictionary<string, ClipEntry> _clips = new(StringComparer.Ordinal);

    public TestSet(string folder, IReadOnlyList<Prompt> prompts)
    {
        _folder = folder;
        Prompts = prompts;
        Directory.CreateDirectory(Path.Combine(folder, "clips"));
        foreach (var name in new[] { TuningManifest, HeldOutManifest })
        {
            var path = Path.Combine(folder, name);
            if (!File.Exists(path)) continue;
            foreach (var clip in JsonSerializer.Deserialize(File.ReadAllText(path), RecorderJson.Default.Manifest)!.Clips)
                _clips.Add(clip.Id, clip);
        }
    }

    public IReadOnlyList<Prompt> Prompts { get; }

    public int RecordedCount => Prompts.Count(prompt => _clips.ContainsKey(prompt.Id));

    /// <summary>The first unrecorded prompt at or after <paramref name="start"/>, or -1.</summary>
    public int NextUnrecorded(int start)
    {
        for (var index = start; index < Prompts.Count; index++)
            if (!_clips.ContainsKey(Prompts[index].Id)) return index;
        return -1;
    }

    public void Keep(Prompt prompt, float[] samples)
    {
        // The evaluator rejects an empty WAV, which would abort scoring of the whole manifest.
        ArgumentOutOfRangeException.ThrowIfZero(samples.Length);
        var audioPath = "clips/" + prompt.Id + ".wav";
        var wave = Wave.Encode(samples);
        File.WriteAllBytes(Path.Combine(_folder, audioPath), wave);
        _clips[prompt.Id] = new ClipEntry(prompt.Id, audioPath, prompt.Text, Convert.ToHexString(SHA256.HashData(wave)),
            prompt.Category, prompt.HeldOut, prompt.Cleaned);
        var order = Prompts.Select((each, index) => (each.Id, index)).ToDictionary(pair => pair.Id, pair => pair.index, StringComparer.Ordinal);
        foreach (var heldOut in new[] { false, true })
        {
            var clips = _clips.Values.Where(clip => clip.HeldOut == heldOut)
                .OrderBy(clip => order.GetValueOrDefault(clip.Id, int.MaxValue)).ThenBy(clip => clip.Id, StringComparer.Ordinal).ToArray();
            var path = Path.Combine(_folder, heldOut ? HeldOutManifest : TuningManifest);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(new Manifest(clips), RecorderJson.Default.Manifest));
            File.Move(path + ".tmp", path, overwrite: true);
        }
    }

    /// <summary>Loads the prompt list in a fixed shuffled order, so a sitting mixes categories.</summary>
    public static Prompt[] LoadPrompts(string path)
    {
        var prompts = JsonSerializer.Deserialize(File.ReadAllText(path), RecorderJson.Default.PromptFile)!.Prompts;
        var duplicate = prompts.GroupBy(prompt => prompt.Id, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null) throw new InvalidDataException("Duplicate prompt id: " + duplicate.Key);
        return [.. prompts.OrderBy(prompt => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(prompt.Id))), StringComparer.Ordinal)];
    }
}

/// <summary>16 kHz mono IEEE float WAV, so a clip holds exactly the samples capture produced.</summary>
internal static class Wave
{
    public static byte[] Encode(float[] samples)
    {
        var dataBytes = samples.Length * sizeof(float);
        var bytes = new byte[58 + dataBytes];
        var span = bytes.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], bytes.Length - 8);
        "WAVE"u8.CopyTo(span[8..]);
        "fmt "u8.CopyTo(span[12..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 18);
        BinaryPrimitives.WriteUInt16LittleEndian(span[20..], 3);
        BinaryPrimitives.WriteUInt16LittleEndian(span[22..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], AudioChunk.SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], AudioChunk.SampleRate * sizeof(float));
        BinaryPrimitives.WriteUInt16LittleEndian(span[32..], sizeof(float));
        BinaryPrimitives.WriteUInt16LittleEndian(span[34..], 32);
        BinaryPrimitives.WriteUInt16LittleEndian(span[36..], 0);
        "fact"u8.CopyTo(span[38..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[42..], 4);
        BinaryPrimitives.WriteInt32LittleEndian(span[46..], samples.Length);
        "data"u8.CopyTo(span[50..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[54..], dataBytes);
        for (var index = 0; index < samples.Length; index++)
            BinaryPrimitives.WriteSingleLittleEndian(span[(58 + (index * sizeof(float)))..], samples[index]);
        return bytes;
    }
}
