using Freehand.Abstractions;

namespace Freehand.Core;

/// <summary>
/// Retains one recording as owned segments, ready for decoding as capture continues. A digitally
/// silent segment is dropped: there is nothing in it to hear, and the GPU model writes a word for it.
/// After each sent segment's cut it also sends a bridge across the cut, as soon as enough audio follows it.
/// </summary>
internal sealed class RecordingBuffer(int maxSegmentSeconds, Action<SpeechPiece> pieceReady)
{
    private readonly List<ReadOnlyMemory<float>> _pending = [];
    private readonly List<ReadOnlyMemory<float>> _segments = [];
    private int _pendingSamples;
    private double _energy;
    // Energy of the samples not yet segmented, kept while capturing so release adds no pass over the tail.
    private double _pendingEnergy;
    private const double SilentRms = 0.00001;
    private readonly int _segmentSamples = maxSegmentSeconds * AudioChunk.SampleRate;
    // The segment before the latest cut, while its bridge waits for the audio after the cut.
    private ReadOnlyMemory<float> _beforeCut;

    internal int Count { get; private set; }
    internal bool IsSilent => Count == 0 || Math.Sqrt(_energy / Count) < SilentRms;
    internal IReadOnlyList<ReadOnlyMemory<float>> Segments => _segments;

    internal void Append(ReadOnlyMemory<float> samples)
    {
        if (samples.IsEmpty) return;
        // Capture transfers ownership. Keep the original memory until it is segmented.
        _pending.Add(samples);
        Count += samples.Length;
        _pendingSamples += samples.Length;
        double added = 0;
        foreach (var sample in samples.Span) added += (double)sample * sample;
        _energy += added; _pendingEnergy += added;
        while (_pendingSamples > _segmentSamples)
        {
            if (!_beforeCut.IsEmpty) SendBridge();
            var window = CopyPending(_segmentSamples);
            var cut = AudioSegmenter.FindQuietestPoint(window,
                _segmentSamples - AudioSegmenter.SilenceSearchSeconds * AudioChunk.SampleRate, _segmentSamples);
            double energy = 0;
            foreach (var sample in window.AsSpan(0, cut)) energy += (double)sample * sample;
            _pendingEnergy = Math.Max(0, _pendingEnergy - energy);
            if (Emit(window.AsMemory(0, cut), energy)) _beforeCut = window.AsMemory(0, cut);
            Consume(cut);
        }
        if (!_beforeCut.IsEmpty && _pendingSamples >= SpeechPauses.BridgeSideSamples) SendBridge();
    }

    internal void Complete()
    {
        if (_pendingSamples > 0)
        {
            if (!_beforeCut.IsEmpty) SendBridge();
            Emit(CopyPending(_pendingSamples), _pendingEnergy);
        }
        _pending.Clear();
        _pendingSamples = 0;
        _beforeCut = default;
    }

    private bool Emit(ReadOnlyMemory<float> segment, double energy)
    {
        if (Math.Sqrt(energy / segment.Length) < SilentRms) return false;
        _segments.Add(segment); pieceReady(new SpeechPiece(segment, false));
        return true;
    }

    // A bridge into digital silence has no segment after it to join.
    private void SendBridge()
    {
        var after = CopyPending(Math.Min(_pendingSamples, SpeechPauses.BridgeSideSamples));
        double energy = 0;
        foreach (var sample in after) energy += (double)sample * sample;
        if (Math.Sqrt(energy / after.Length) >= SilentRms) pieceReady(new SpeechPiece(SpeechPauses.Bridge(_beforeCut.Span, after), true));
        _beforeCut = default;
    }

    private float[] CopyPending(int count)
    {
        var result = new float[count];
        var offset = 0;
        foreach (var chunk in _pending)
        {
            var take = Math.Min(chunk.Length, count - offset);
            chunk.Span[..take].CopyTo(result.AsSpan(offset));
            offset += take;
            if (offset == count) break;
        }
        return result;
    }

    private void Consume(int count)
    {
        _pendingSamples -= count;
        var consumed = 0;
        while (consumed < _pending.Count && count >= _pending[consumed].Length)
        {
            count -= _pending[consumed].Length;
            consumed++;
        }
        _pending.RemoveRange(0, consumed);
        if (count > 0) _pending[0] = _pending[0][count..];
    }
}
