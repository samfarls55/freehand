using Freehand.Core;
using Freehand.Dictionary;
using Freehand.Testing;
using Shouldly;
using Xunit;

namespace Freehand.CoreTests;

public sealed class TranscriptCleanupTests
{
    [Fact]
    public async Task Cleanup_removes_a_filler_and_keeps_the_original_for_recovery()
    {
        var (text, result) = await DictateAsync("Um, can you send the draft before lunch?");

        text.ShouldBe("Can you send the draft before lunch? ");
        result.Text.ShouldBe("Can you send the draft before lunch?");
        result.OriginalText.ShouldBe("Um, can you send the draft before lunch?");
        result.CleanupOutcome.ShouldBe(TranscriptCleanupOutcome.Applied);
    }

    [Fact]
    public async Task Clean_text_is_unchanged()
    {
        var (_, result) = await DictateAsync("Can you send the draft before lunch?");

        result.Text.ShouldBe("Can you send the draft before lunch?");
        result.CleanupOutcome.ShouldBe(TranscriptCleanupOutcome.Unchanged);
    }

    [Fact]
    public async Task Turning_cleanup_off_delivers_the_transcript_as_recognized()
    {
        var (text, result) = await DictateAsync("Um, can you send the draft before lunch?", enabled: false);

        text.ShouldBe("Um, can you send the draft before lunch? ");
        result.OriginalText.ShouldBeNull();
        result.CleanupOutcome.ShouldBe(TranscriptCleanupOutcome.Disabled);
    }

    [Theory]
    [InlineData("Um, ask cloud code today.", "um", "Ask um today.")]
    [InlineData("Um, ask the cloud code today.", "the", "Ask the the today.")]
    [InlineData("Um, ask cloud code", "Claude  Code \r\n", "Ask Claude  Code \r\n")]
    public async Task Dictionary_replacements_survive_cleanup_byte_for_byte(string spoken, string replacement, string expected)
    {
        var (_, result) = await DictateAsync(spoken, entries: [DictionaryEntry.Correction("cloud code", replacement)]);

        result.Text.ShouldBe(expected);
        result.CleanupOutcome.ShouldBe(TranscriptCleanupOutcome.Applied);
    }

    [Fact]
    public void History_remains_compatible_with_old_records_and_retains_cleanup_fields()
    {
        var directory = Path.Combine(Path.GetTempPath(), "freehand-cleanup-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "history.jsonl");
            File.WriteAllText(path, "{\"Text\":\"Old transcript\"}\n");
            var store = new TranscriptStore(path);
            store.Records.ShouldHaveSingleItem().OriginalText.ShouldBeNull();
            store.Add(new TranscriptRecord { Text = "Monday.", OriginalText = "Um, Monday.", CleanupOutcome = TranscriptCleanupOutcome.Applied, CleanupSeconds = 0.5 });
            var record = new TranscriptStore(path).Records[0];
            record.Text.ShouldBe("Monday."); record.OriginalText.ShouldBe("Um, Monday.");
            record.CleanupOutcome.ShouldBe(TranscriptCleanupOutcome.Applied); record.CleanupSeconds.ShouldBe(0.5);
        }
        finally { Directory.Delete(directory, true); }
    }

    private static async Task<(string Delivered, DictationResult Result)> DictateAsync(string spoken, bool enabled = true,
        IReadOnlyList<DictionaryEntry>? entries = null)
    {
        var key = new FakeHotkeySource(); var injector = new RecordingTextInjector();
        await using var engine = new DictationEngine(FakeAudioCapture.Tone(0.2), key, new FakeTranscriber(spoken), injector,
            () => entries ?? [], cleanupEnabled: () => enabled);
        var captured = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Changed += (_, _) => { if (engine.Level > 0) captured.TrySetResult(); };
        key.Press();
        await captured.Task.WaitAsync(TimeSpan.FromSeconds(5));
        key.Release();
        await LifecycleTests.WaitUntilAsync(() => engine.State == DictationState.Idle);
        return (injector.Injected.ShouldHaveSingleItem(), engine.LastResult!);
    }
}
