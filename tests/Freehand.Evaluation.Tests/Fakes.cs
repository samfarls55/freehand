using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Freehand.Abstractions;
using Freehand.Evaluation;

namespace Freehand.Evaluation.Tests;

/// <summary>Writes a test set in the recorder's manifest format.</summary>
internal sealed class TestSetFolder(string folder)
{
    private readonly List<(string Id, string Category, string Reference, string? Cleaned, bool HeldOut, float[] Audio)> _clips = [];

    internal TestSetFolder Add(string id, string category, string reference, string? cleaned = null, bool heldOut = false, float[]? audio = null)
    {
        _clips.Add((id, category, reference, cleaned, heldOut, audio ?? Tone(1)));
        return this;
    }

    internal void Write()
    {
        Directory.CreateDirectory(Path.Combine(folder, "clips"));
        foreach (var heldOut in new[] { false, true })
        {
            var entries = _clips.Where(clip => clip.HeldOut == heldOut).Select(clip =>
            {
                var relative = "clips/" + clip.Id + ".wav";
                var bytes = Pcm16(clip.Audio);
                File.WriteAllBytes(Path.Combine(folder, relative), bytes);
                var entry = new Dictionary<string, object>
                {
                    ["id"] = clip.Id, ["audioPath"] = relative, ["reference"] = clip.Reference,
                    ["sha256"] = Convert.ToHexString(SHA256.HashData(bytes)), ["category"] = clip.Category, ["heldOut"] = clip.HeldOut,
                };
                if (clip.Cleaned is not null) entry["cleanedReference"] = clip.Cleaned;
                return entry;
            }).ToArray();
            File.WriteAllText(Path.Combine(folder, heldOut ? "manifest-heldout.json" : "manifest.json"),
                JsonSerializer.Serialize(new { clips = entries }));
        }
    }

    internal static float[] Tone(double seconds) =>
        Enumerable.Range(0, (int)(seconds * 16000)).Select(index => 0.2f * MathF.Sin(index * 0.05f)).ToArray();

    private static byte[] Pcm16(float[] samples)
    {
        var bytes = new byte[44 + samples.Length * 2];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 8);
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), 16000);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), 32000);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(34), 16);
        "data"u8.CopyTo(bytes.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40), samples.Length * 2);
        for (var index = 0; index < samples.Length; index++)
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(44 + index * 2), (short)(samples[index] * 32767));
        return bytes;
    }
}

/// <summary>A speech session that returns scripted text, in order, after a fixed delay. It fails once the script runs out.</summary>
internal sealed class ScriptedSpeech(params string[] responses) : ISpeechSession
{
    private int _next;
    internal TimeSpan Delay { get; init; }
    /// <summary>Each recognized segment's length in seconds, in order.</summary>
    internal List<double> SegmentSeconds { get; } = [];
    /// <summary>The bias phrases offered with each segment, in order.</summary>
    internal List<IReadOnlyList<string>> Bias { get; } = [];
    public bool IsReady => true;
    public ModelState State => ModelState.Ready;
    public event EventHandler? Changed { add { } remove { } }
    public ValueTask BeginWorkAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
    public void FinishWork() { }
    public void SetIdleTimeout(TimeSpan timeout) { }
    public ValueTask<bool> LoadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(true);
    public ValueTask ResetAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
    public async ValueTask<string> TranscribeAsync(ReadOnlyMemory<float> samples, IReadOnlyList<string> biasPhrases, CancellationToken cancellationToken)
    {
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);
        SegmentSeconds.Add(samples.Length / 16000d);
        Bias.Add(biasPhrases);
        if (_next == responses.Length) throw new IOException("The script has no response left.");
        return responses[_next++];
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Scores literally, as the evaluator's own scorer does, and records every pair it was given.</summary>
internal sealed class RecordingScorer : IContentScorer
{
    internal List<(string Reference, string Actual)> Raw { get; } = [];
    internal List<(string Reference, string Actual)> Final { get; } = [];

    public Task<ContentScores> ScoreAsync(string label, IReadOnlyList<(string Reference, string Actual)> pairs, CancellationToken cancellationToken)
    {
        (label == "raw" ? Raw : Final).AddRange(pairs);
        return Task.FromResult(new ContentScores("literal-test", null,
            pairs.Select(pair => Program.Score(pair.Reference, pair.Actual)).ToArray()));
    }
}
