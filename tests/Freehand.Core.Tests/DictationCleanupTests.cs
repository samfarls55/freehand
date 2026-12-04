using System.Text.Json;
using Freehand.Core;
using Shouldly;
using Xunit;

namespace Freehand.CoreTests;

public sealed class DictationCleanupTests
{
    [Fact]
    public void Output_matches_every_reference_vector()
    {
        using var vectors = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "dictation-cleanup-vectors.json")));
        var failures = vectors.RootElement.GetProperty("vectors").EnumerateArray()
            .Select(v => (Input: v.GetProperty("input").GetString()!, Expected: v.GetProperty("output").GetString()!))
            .Select(v => (v.Input, v.Expected, Actual: DictationCleanup.Clean(v.Input)))
            .Where(v => v.Actual != v.Expected)
            .Select(v => $"{v.Input}\n  expected: {v.Expected}\n  actual:   {v.Actual}")
            .ToList();
        failures.ShouldBeEmpty(string.Join("\n", failures));
    }

    [Theory]
    [InlineData("I'm so sorry, sorry, sorry about that.")]
    [InlineData("We saw brown bears, grizzly bears, and black bears.")]
    [InlineData("It was kind of like the old one.")]
    [InlineData("No, I don't think so.")]
    [InlineData("Wait for like 30 minutes.")]
    [InlineData("Wait for like five minutes.")]
    [InlineData("The gap is 5 mm wide.")]
    [InlineData("Take him to the ER immediately.")]
    public void Deliberate_speech_is_kept(string text) => DictationCleanup.Clean(text).ShouldBe(text);

    [Fact]
    public void Fillers_and_stutters_are_removed() =>
        DictationCleanup.Clean("Um, I, I think we should ship it uh.").ShouldBe("I think we should ship it.");

    [Fact]
    public void Split_file_names_are_rejoined() =>
        DictationCleanup.Clean("Open agents. md please.").ShouldBe("Open agents.md please.");
}
