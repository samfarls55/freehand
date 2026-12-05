using Freehand.Speech;
using Shouldly;
using Xunit;

namespace Freehand.CoreTests;

public sealed class VocabularyEchoTests
{
    private static readonly string[] Vocabulary = ["WisprFlow", "Claude Code", "T3", "Codex"];

    [Theory]
    // Sam said "Claude Code"; the GPU model returned its prompt list with T3 dropped.
    [InlineData("WisprFlow Claude Code Codex.")]
    [InlineData("WisprFlow, Claude Code, T3, Codex")]
    [InlineData("claude code t3")]
    [InlineData("WisprFlow Claude Code T3 Codex. Let's ship it.")]
    public void Two_or_more_dictionary_phrases_back_to_back_in_prompt_order_are_an_echo(string text) =>
        GgmlTranscriber.EchoesVocabulary(text, Vocabulary).ShouldBeTrue();

    [Theory]
    [InlineData("Claude Code.")]
    [InlineData("Claude Code and Codex are both open.")]
    [InlineData("Codex, then Claude Code.")]
    [InlineData("")]
    public void Ordinary_speech_with_dictionary_phrases_is_not_an_echo(string text) =>
        GgmlTranscriber.EchoesVocabulary(text, Vocabulary).ShouldBeFalse();

    [Fact]
    public void Phrases_without_words_are_ignored() =>
        GgmlTranscriber.EchoesVocabulary("Codex", ["...", "Codex"]).ShouldBeFalse();
}
