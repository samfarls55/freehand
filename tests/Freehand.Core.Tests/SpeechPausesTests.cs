using Freehand.Abstractions;
using Freehand.Core;
using Shouldly;
using Xunit;

namespace Freehand.CoreTests;

public sealed class SpeechPausesTests
{
    [Theory]
    // The bridge reads straight through the cut: the period goes and the next word joins the sentence.
    [InlineData("We had decided to.", "had decided to keep the", "Keep the doors.", "We had decided to keep the doors.")]
    // The bridge capitalizes the next word, as for a name.
    [InlineData("Did you talk to.", "talk to Maya about", "Maya about it?", "Did you talk to Maya about it?")]
    // The bridge also ends a sentence there.
    [InlineData("That's the remodel.", "the remodel. We had", "We had decided.", "That's the remodel. We had decided.")]
    // A comma at the cut is no better than the period, so the period stays.
    [InlineData("Replace the doors.", "the doors, which should", "Which should save money.", "Replace the doors. Which should save money.")]
    // The bridge heard different words around the cut, so it can't say.
    [InlineData("While a.", "while a recording is", "Cording is in progress.", "While a. Cording is in progress.")]
    // A segment that ends with a question mark keeps it.
    [InlineData("Can we move it?", "move it to ten", "To ten thirty.", "Can we move it? To ten thirty.")]
    public void A_bridge_decides_the_period_at_a_cut(string before, string bridge, string after, string joined) =>
        SpeechPauses.Join([(before, false), (bridge, true), (after, false)]).ShouldBe(joined);

    [Fact]
    public void Silent_segments_and_their_bridges_are_skipped() =>
        SpeechPauses.Join([("One.", false), ("one two", true), ("", false), ("three four", true), ("Two.", false)])
            .ShouldBe("One. Two.");

    [Fact]
    public void A_pause_between_words_is_shortened_to_half_a_second()
    {
        var audio = Speech(1).Concat(Silence(1.5)).Concat(Speech(1)).ToArray();
        var shortened = SpeechPauses.ShortenPauses(audio).ToArray();
        shortened.Length.ShouldBe(AudioChunk.SampleRate * 5 / 2);
        shortened[..AudioChunk.SampleRate].ShouldBe(audio[..AudioChunk.SampleRate]);
        shortened[^AudioChunk.SampleRate..].ShouldBe(audio[^AudioChunk.SampleRate..]);
    }

    [Fact]
    public void Silence_before_and_after_speech_and_short_pauses_are_kept()
    {
        var audio = Silence(1.5).Concat(Speech(1)).Concat(Silence(0.4)).Concat(Speech(1)).Concat(Silence(1.5)).ToArray();
        SpeechPauses.ShortenPauses(audio).ToArray().ShouldBe(audio);
    }

    [Fact]
    public void A_quiet_phrase_between_louder_words_is_speech_not_a_pause()
    {
        var audio = Speech(1).Concat(Speech(2, 0.005f)).Concat(Speech(1)).ToArray();
        SpeechPauses.ShortenPauses(audio).ToArray().ShouldBe(audio);
    }

    [Fact]
    public void Retained_segments_replay_with_a_bridge_across_each_cut()
    {
        ReadOnlyMemory<float>[] segments = [Speech(3), Speech(1), Speech(3)];
        var pieces = SpeechPauses.Pieces(segments).ToArray();
        pieces.Select(p => p.IsBridge).ShouldBe([false, true, false, true, false]);
        pieces[1].Audio.Length.ShouldBe(SpeechPauses.BridgeSideSamples + AudioChunk.SampleRate);
        pieces[3].Audio.Length.ShouldBe(AudioChunk.SampleRate + SpeechPauses.BridgeSideSamples);
    }

    // A tone at speech level, and room noise well under it.
    // A tone with the given RMS level.
    private static float[] Speech(double seconds, float level = 0.1f) => Enumerable.Range(0, (int)(seconds * AudioChunk.SampleRate))
        .Select(i => level * MathF.Sqrt(2) * MathF.Sin(i * 0.1f)).ToArray();

    private static float[] Silence(double seconds) => Enumerable.Range(0, (int)(seconds * AudioChunk.SampleRate))
        .Select(i => i % 2 == 0 ? 0.0002f : -0.0002f).ToArray();
}
