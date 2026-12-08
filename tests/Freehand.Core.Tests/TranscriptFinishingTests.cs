using Freehand.Core;
using Freehand.Dictionary;
using Shouldly;
using Xunit;

namespace Freehand.CoreTests;

public sealed class TranscriptFinishingTests
{
    [Fact]
    public void Cleanup_removes_a_filler_and_keeps_the_original_for_recovery()
    {
        var finished = TranscriptFinishing.Finish("Um, can you send the draft before lunch?", [], cleanupEnabled: true);

        finished.Text.ShouldBe("Can you send the draft before lunch?");
        finished.OriginalText.ShouldBe("Um, can you send the draft before lunch?");
        finished.CleanupOutcome.ShouldBe(TranscriptCleanupOutcome.Applied);
    }

    [Fact]
    public void Clean_text_is_unchanged()
    {
        var finished = TranscriptFinishing.Finish("Can you send the draft before lunch?", [], cleanupEnabled: true);

        finished.Text.ShouldBe("Can you send the draft before lunch?");
        finished.CleanupOutcome.ShouldBe(TranscriptCleanupOutcome.Unchanged);
    }

    [Fact]
    public void Turning_cleanup_off_keeps_the_transcript_as_recognized()
    {
        var finished = TranscriptFinishing.Finish("Um, can you send the draft before lunch?", [], cleanupEnabled: false);

        finished.Text.ShouldBe("Um, can you send the draft before lunch?");
        finished.OriginalText.ShouldBeNull();
        finished.CleanupOutcome.ShouldBe(TranscriptCleanupOutcome.Disabled);
        finished.CleanupTime.ShouldBe(TimeSpan.Zero);
    }

    [Theory]
    [InlineData("Um, ask cloud code today.", "um", "Ask um today.")]
    [InlineData("Um, ask the cloud code today.", "the", "Ask the the today.")]
    [InlineData("Um, ask cloud code", "Claude  Code \r\n", "Ask Claude  Code \r\n")]
    public void Dictionary_replacements_survive_cleanup_byte_for_byte(string spoken, string replacement, string expected)
    {
        var finished = TranscriptFinishing.Finish(spoken, [DictionaryEntry.Correction("cloud code", replacement)], cleanupEnabled: true);

        finished.Text.ShouldBe(expected);
        finished.CleanupOutcome.ShouldBe(TranscriptCleanupOutcome.Applied);
    }

    [Fact]
    public void Repeated_replacements_side_by_side_survive_filler_cleanup()
    {
        var finished = TranscriptFinishing.Finish("Um, ask cloud code cloud code today.",
            [DictionaryEntry.Correction("cloud code", "um")], cleanupEnabled: true);

        finished.Text.ShouldBe("Ask um um today.");
    }

    [Fact]
    public void A_spelling_heard_correctly_is_protected_from_cleanup_without_being_reported()
    {
        var finished = TranscriptFinishing.Finish("iPhone is ready", [DictionaryEntry.Correction("iphone", "iPhone")], cleanupEnabled: true);

        finished.Text.ShouldBe("iPhone is ready");
        finished.Corrections.ShouldBeEmpty();
    }

    [Fact]
    public void A_term_heard_split_and_plural_is_written_as_the_term()
    {
        var finished = TranscriptFinishing.Finish("I made two work trees today", [DictionaryEntry.Term("worktree")], cleanupEnabled: false);

        finished.Text.ShouldBe("I made two worktrees today");
    }

    [Fact]
    public void A_term_made_of_number_words_is_not_formatted_as_a_number()
    {
        var finished = TranscriptFinishing.Finish("Twenty Five costs fifty dollars.", [DictionaryEntry.Term("twenty five")], cleanupEnabled: false);

        finished.Text.ShouldBe("twenty five costs $50.");
    }

    [Fact]
    public void Corrections_report_what_was_heard_and_what_was_written()
    {
        var finished = TranscriptFinishing.Finish("I use cloud code every day", [DictionaryEntry.Correction("cloud code", "Claude Code")], cleanupEnabled: false);

        finished.Text.ShouldBe("I use Claude Code every day");
        finished.Corrections.ShouldHaveSingleItem().To.ShouldBe("Claude Code");
    }

    [Theory]
    [InlineData("Wait for like 30 minutes.")]
    [InlineData("Wait for like five minutes.")]
    [InlineData("The gap is 5 mm wide.")]
    [InlineData("Take him to the ER immediately.")]
    public void Finishing_keeps_quantities_units_and_acronyms(string text) =>
        TranscriptFinishing.Finish(text, [], cleanupEnabled: true).Text.ShouldBe(text);
}
