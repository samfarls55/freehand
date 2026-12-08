using System.Text.Json;
using Freehand.Core;
using Shouldly;
using Xunit;

namespace Freehand.CoreTests;

public sealed class CleanupTaggerTests
{
    private static readonly JsonElement[] Vectors = JsonDocument.Parse(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "cleanup-tagger-vectors.json"))).RootElement.EnumerateArray().ToArray();

    [Fact]
    public void Token_ids_match_the_reference_tokenizer()
    {
        var failures = Vectors
            .Select(v => (Text: v.GetProperty("text").GetString()!, Expected: v.GetProperty("ids").EnumerateArray().Select(i => i.GetInt32()).ToArray()))
            .Select(v => (v.Text, v.Expected, Actual: CleanupTagger.Bundled.Encode(v.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Ids))
            .Where(v => !v.Actual.SequenceEqual(v.Expected))
            .Select(v => $"{v.Text}\n  expected: {string.Join(',', v.Expected)}\n  actual:   {string.Join(',', v.Actual)}")
            .ToList();
        failures.ShouldBeEmpty(string.Join("\n", failures));
    }

    [Fact]
    public void Delete_probabilities_match_the_reference_model()
    {
        foreach (var vector in Vectors)
        {
            var words = vector.GetProperty("text").GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var expected = vector.GetProperty("probs").EnumerateArray().Select(p => p.GetSingle()).ToArray();
            var actual = CleanupTagger.Bundled.DeleteProbabilities(words);
            for (var i = 0; i < words.Length; i++)
                Math.Abs(actual[i] - expected[i]).ShouldBeLessThan(2e-3f, $"{words[i]} in: {string.Join(' ', words)}");
        }
    }

    [Fact]
    public void Mark_probabilities_match_the_reference_model()
    {
        CleanupTagger.Bundled.HasPunctuation.ShouldBe(Vectors.All(v => v.TryGetProperty("marks", out _)));
        foreach (var vector in Vectors.Where(v => v.TryGetProperty("marks", out _)))
        {
            var words = vector.GetProperty("text").GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var expected = vector.GetProperty("marks").EnumerateArray().SelectMany(row => row.EnumerateArray().Select(p => p.GetSingle())).ToArray();
            var actual = CleanupTagger.Bundled.Predict(words).Marks;
            for (var i = 0; i < expected.Length; i++)
                Math.Abs(actual[i] - expected[i]).ShouldBeLessThan(2e-3f, $"{words[i / 4]} mark {i % 4} in: {string.Join(' ', words)}");
        }
    }

    [Fact]
    public void Tagger_then_rules_match_the_reference_pipeline()
    {
        using var vectors = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "cleanup-pipeline-vectors.json")));
        var failures = vectors.RootElement.GetProperty("vectors").EnumerateArray()
            .Select(v => (Input: v.GetProperty("input").GetString()!, Expected: v.GetProperty("output").GetString()!))
            .Select(v => (v.Input, v.Expected, Actual: DictationCleanup.Clean(CleanupTagger.Bundled.Apply(v.Input))))
            .Where(v => v.Actual != v.Expected)
            .Select(v => $"{v.Input}\n  expected: {v.Expected}\n  actual:   {v.Actual}")
            .ToList();
        failures.ShouldBeEmpty(string.Join("\n", failures));
    }

    [Fact]
    public void Words_past_the_token_limit_are_not_scored()
    {
        var words = Enumerable.Repeat("hello", 600).ToArray();
        CleanupTagger.Bundled.Encode(words).FirstPiece[^1].ShouldBe(-1);
        CleanupTagger.Bundled.DeleteProbabilities(words)[^1].ShouldBe(0f);
    }
}
