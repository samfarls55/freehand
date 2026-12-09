using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Freehand.Abstractions;

namespace Freehand.Speech;

/// <summary>Named deadlines for measurements and later tuning.</summary>
public sealed record WorkerOptions
{
    /// <summary>Process connection and model load deadline.</summary>
    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Deadline for each segment, always at most sixty seconds of audio.</summary>
    public TimeSpan InferenceTimeout { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>Graceful process shutdown deadline.</summary>
    public TimeSpan ShutdownTimeout { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>Default model idle interval.</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>Prepares a ready GPU worker during accepted work, stopping between requests when work finishes.</summary>
    public bool PrepareWhileActive { get; init; }
}
internal sealed record WorkerMessage(int Version, Guid RequestId, string Kind, string? Value = null, int SampleCount = 0, int ProcessId = 0,
    string[]? BiasPhrases = null, ModelManifest? Model = null, string? Prefix = null);
internal enum WorkerFailure { InvalidAudio, ModelLoad, Inference, Preparation, Shutdown, Protocol, NoDiscreteGpu }
internal static class WorkerProtocol
{
    internal const int Version = 4;
    internal const int MaxBiasPhrases = 40;
    internal const int MaxBiasPhraseLength = 256;
    // About ten minutes of speech; the decoder context runs out long before.
    internal const int MaxPrefixLength = 16384;
    internal const int MaxSamples = 60 * AudioChunk.SampleRate;
    internal static async Task WriteAsync(Stream stream, WorkerMessage message, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, WorkerJsonContext.Default.WorkerMessage);
        var header = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        await stream.WriteAsync(header, token).ConfigureAwait(false);
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }
    internal static async Task<WorkerMessage> ReadAsync(Stream stream, CancellationToken token)
    {
        var header = new byte[4]; await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
        var size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size is < 1 or > 1048576) throw new InvalidDataException("Invalid message length");
        var body = new byte[size]; await stream.ReadExactlyAsync(body, token).ConfigureAwait(false);
        var message = JsonSerializer.Deserialize(body, WorkerJsonContext.Default.WorkerMessage) ?? throw new InvalidDataException("Empty message");
        if (message.Version != Version) throw new InvalidDataException("Unsupported protocol version");
        if ((message.Kind is "prepare" or "prepared" or "abort") && (message.RequestId == Guid.Empty || message.Value is not null ||
            message.SampleCount != 0 || message.ProcessId != 0 || message.BiasPhrases is not null || message.Model is not null
            || message.Prefix is not null))
            throw new InvalidDataException("Invalid " + message.Kind + " message");
        if (message.Prefix?.Length > MaxPrefixLength)
            throw new InvalidDataException("Prefix too long");
        return message;
    }
    internal static async Task WriteAudioAsync(Stream stream, ReadOnlyMemory<float> samples, CancellationToken token)
    {
        if (samples.Length > MaxSamples) throw new InvalidDataException("Segment exceeds sixty seconds");
        var bytes = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            for (var offset = 0; offset < samples.Length;)
            {
                var count = Math.Min(bytes.Length / sizeof(float), samples.Length - offset);
                MemoryMarshal.AsBytes(samples.Span.Slice(offset, count)).CopyTo(bytes);
                await stream.WriteAsync(bytes.AsMemory(0, count * sizeof(float)), token).ConfigureAwait(false);
                offset += count;
            }
            await stream.FlushAsync(token).ConfigureAwait(false);
        }
        finally { ArrayPool<byte>.Shared.Return(bytes, clearArray: true); }
    }
    internal static async Task<float[]> ReadAudioAsync(Stream stream, int count, CancellationToken token)
    {
        if (count is < 1 or > MaxSamples) throw new InvalidDataException("Invalid sample count");
        var audio = new float[count];
        var bytes = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            for (var offset = 0; offset < count;)
            {
                var length = Math.Min(bytes.Length / sizeof(float), count - offset);
                await stream.ReadExactlyAsync(bytes.AsMemory(0, length * sizeof(float)), token).ConfigureAwait(false);
                MemoryMarshal.Cast<byte, float>(bytes.AsSpan(0, length * sizeof(float))).CopyTo(audio.AsSpan(offset));
                offset += length;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(bytes, clearArray: true); }
        foreach (var sample in audio) if (!float.IsFinite(sample) || sample is < -1 or > 1) throw new InvalidDataException("Invalid audio");
        return audio;
    }
}
[JsonSerializable(typeof(WorkerMessage))]
internal sealed partial class WorkerJsonContext : JsonSerializerContext;
