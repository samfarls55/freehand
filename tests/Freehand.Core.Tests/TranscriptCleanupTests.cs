using Freehand.Core;
using Shouldly;
using Xunit;

namespace Freehand.CoreTests;

public sealed class TranscriptCleanupTests
{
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

}
