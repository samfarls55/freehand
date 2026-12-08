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
    [InlineData("Replace the doors.", "the doors, we should", "We should save money.", "Replace the doors. We should save money.")]
    // The bridge heard different words around the cut, so it can't say.
    [InlineData("Then we record.", "we recorded it", "It went well.", "Then we record. It went well.")]
    // A segment that ends with a question mark keeps it.
    [InlineData("Can we move it?", "move it to ten", "To ten thirty.", "Can we move it? To ten thirty.")]
    public void A_bridge_decides_the_period_at_a_cut(string before, string bridge, string after, string joined) =>
        SpeechPauses.Join([(before, false), (bridge, true), (after, false)]).ShouldBe(joined);

    [Theory]
    // A word that cannot end a sentence: the period is a pause, at a cut or inside a segment.
    [InlineData("First pass worked pretty well. Now it's time for me to. See how it handles long pauses.",
        "First pass worked pretty well. Now it's time for me to see how it handles long pauses.")]
    [InlineData("We found the. Camping stove.", "We found the camping stove.")]
    // A word that continues the sentence before it.
    [InlineData("It puts a period in that sentence. When it's really one sentence.",
        "It puts a period in that sentence when it's really one sentence.")]
    [InlineData("Replace the doors. Which should save money.", "Replace the doors which should save money.")]
    // "I", acronyms and mixed-case names keep their capitals.
    [InlineData("It works because. I tested it.", "It works because I tested it.")]
    [InlineData("Send it to. NASA today.", "Send it to NASA today.")]
    [InlineData("Send it to. OpenAI.", "Send it to OpenAI.")]
    // A question is a sentence of its own.
    [InlineData("It's ready. When should we leave?", "It's ready. When should we leave?")]
    // Real sentence ends stay, including a sentence that opens with a clause and goes on to its own point.
    [InlineData("I'd love that. Then we can go.", "I'd love that. Then we can go.")]
    [InlineData("We'll go with plan A. Then we ship.", "We'll go with plan A. Then we ship.")]
    [InlineData("People aren't aware of. It should be funny.", "People aren't aware of. It should be funny.")]
    [InlineData("Piggybacking off the first one. When I look at this box, I want a snappy title.",
        "Piggybacking off the first one. When I look at this box, I want a snappy title.")]
    [InlineData("I really like this. When you click the button it should flip over and show a blurb.",
        "I really like this. When you click the button it should flip over and show a blurb.")]
    [InlineData("Call Dr. Smith. When you can.", "Call Dr. Smith when you can.")]
    [InlineData("Is it the? When does it start?", "Is it the? When does it start?")]
    public void A_period_between_words_that_cannot_part_is_a_pause(string transcript, string joined) =>
        SpeechPauses.Join([(transcript, false)]).ShouldBe(joined);

    [Theory]
    // Two clauses that each open with their subject: the GPU model's comma at the pause between sentences.
    [InlineData("It doesn't do a good job of filling it in, I just said Claude Code.",
        "It doesn't do a good job of filling it in. I just said Claude Code.")]
    [InlineData("And then also, it cleans up your input, it supports unlimited offline dictation.",
        "And then also, it cleans up your input. It supports unlimited offline dictation.")]
    [InlineData("You were right the first time, you can cut it back.", "You were right the first time. You can cut it back.")]
    // An opening clause, a tag, a restart, a cue or a list number keeps its comma.
    [InlineData("When I look at this box, I want a snappy title.", "When I look at this box, I want a snappy title.")]
    [InlineData("If you already have those numbers, that's fine too.", "If you already have those numbers, that's fine too.")]
    [InlineData("But I'm noticing that in the table above, you said one machine.", "But I'm noticing that in the table above, you said one machine.")]
    [InlineData("It works well, I think.", "It works well, I think.")]
    [InlineData("It was broken, I was told, before we arrived.", "It was broken, I was told, before we arrived.")]
    [InlineData("I think we should, I think we should push it.", "I think we should, I think we should push it.")]
    [InlineData("I want to send it to Mark, I mean Mike, today.", "I want to send it to Mark, I mean Mike, today.")]
    [InlineData("Two, it's faster and three, it uses less memory.", "Two, it's faster and three, it uses less memory.")]
    [InlineData("I trust your taste, but I want you to be ambitious.", "I trust your taste, but I want you to be ambitious.")]
    [InlineData("It works fine, I  just said so.", "It works fine, I  just said so.")]
    public void A_comma_between_two_sentences_is_a_pause(string transcript, string joined) =>
        SpeechPauses.Join([(transcript, false)]).ShouldBe(joined);

    [Fact]
    public void A_cut_the_bridge_cannot_read_still_joins_a_broken_sentence() =>
        SpeechPauses.Join([("Now it's time for me to.", false), ("me to. See how", true), ("See how it goes.", false)])
            .ShouldBe("Now it's time for me to see how it goes.");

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

    [Fact]
    public void A_bridge_skips_a_thinking_pause_at_the_cut_to_carry_speech_from_both_sides()
    {
        // "I'm gonna ... try to figure out": a 2.5 second pause, with the cut inside it.
        var bridge = SpeechPauses.Bridge(Speech(3).Concat(Silence(1.5)).ToArray(), Silence(1).Concat(Speech(3)).ToArray());
        bridge.Length.ShouldBe(2 * SpeechPauses.BridgeSideSamples);
        // A quarter second of the pause is kept on each side; the rest of the bridge is speech.
        bridge.Count(sample => Math.Abs(sample) == 0.0002f).ShouldBe(2 * 12 * AudioChunk.SampleRate / 50);
    }

    [Fact]
    public void A_release_just_after_a_cut_bridges_less_than_a_frame() =>
        SpeechPauses.Bridge(Speech(3), Speech(0.01)).Length.ShouldBe(SpeechPauses.BridgeSideSamples + 160);

    // A tone at the given RMS level, and room noise well under speech.
    private static float[] Speech(double seconds, float level = 0.1f) => Enumerable.Range(0, (int)(seconds * AudioChunk.SampleRate))
        .Select(i => level * MathF.Sqrt(2) * MathF.Sin(i * 0.1f)).ToArray();

    private static float[] Silence(double seconds) => Enumerable.Range(0, (int)(seconds * AudioChunk.SampleRate))
        .Select(i => i % 2 == 0 ? 0.0002f : -0.0002f).ToArray();
}
