using System.Text.Json;
using Freehand.Evaluation;
using Xunit;

namespace Freehand.Evaluation.Tests;

public sealed class BootstrapTests
{
    [Fact]
    public void A_candidate_that_halves_the_errors_on_every_clip_has_an_interval_that_excludes_zero()
    {
        // Every clip: 10 words, 2 baseline errors, 1 candidate error. Any resample removes 1 error per 10 words.
        var clips = Enumerable.Range(0, 4).Select(index => "clip-" + index).ToArray();
        var baseline = Report(clips.Select(id => (id, 10, 2)).ToArray());
        var candidate = Report(clips.Select(id => (id, 10, 1)).ToArray());

        var result = PairedBootstrap.Compare(baseline, candidate, seed: 20261030, resamples: 10_000);

        Assert.Equal(4, result.Clips);
        Assert.Equal(40, result.ReferenceWords);
        Assert.Equal(8, result.BaselineErrors);
        Assert.Equal(4, result.CandidateErrors);
        Assert.Equal(0.5, result.RelativeErrorReduction, 9);
        Assert.Equal(0.1, result.ErrorRateReduction, 9);
        Assert.Equal(0.1, result.Lower, 9);
        Assert.Equal(0.1, result.Upper, 9);
        Assert.True(result.ExcludesZero);
        Assert.Equal(20261030, result.Seed);
        Assert.Equal(10_000, result.Resamples);
    }

    [Fact]
    public void A_candidate_that_trades_errors_between_clips_has_an_interval_that_includes_zero()
    {
        // Resampling two of the same clip gives +0.4 or -0.4, a quarter of the time each.
        var baseline = Report(("a", 10, 4), ("b", 10, 0));
        var candidate = Report(("a", 10, 0), ("b", 10, 4));

        var first = PairedBootstrap.Compare(baseline, candidate, seed: 7, resamples: 10_000);
        var again = PairedBootstrap.Compare(baseline, candidate, seed: 7, resamples: 10_000);

        Assert.Equal(0, first.ErrorRateReduction, 9);
        Assert.Equal(-0.4, first.Lower, 9);
        Assert.Equal(0.4, first.Upper, 9);
        Assert.False(first.ExcludesZero);
        Assert.Equal(first, again);
    }

    [Fact]
    public void Silence_clips_are_left_out_and_reports_with_different_clips_are_refused()
    {
        var baseline = Report(("a", 10, 1), ("b", 10, 1));
        var withSilence = JsonDocument.Parse("""
            {"Accuracy":{"Clips":[
              {"Id":"a","Final":{"ReferenceWords":10,"Substitutions":0,"Deletions":0,"Insertions":0}},
              {"Id":"b","Final":{"ReferenceWords":10,"Substitutions":0,"Deletions":0,"Insertions":0}},
              {"Id":"silence-01","Final":null}]}}
            """).RootElement;

        Assert.Equal(2, PairedBootstrap.Compare(baseline, withSilence, 1, 100).Clips);
        Assert.Throws<InvalidDataException>(() => PairedBootstrap.Compare(baseline, Report(("a", 10, 1)), 1, 100));
    }

    private static JsonElement Report(params (string Id, int Words, int Errors)[] clips) =>
        JsonSerializer.SerializeToElement(new
        {
            Accuracy = new
            {
                Clips = clips.Select(clip => new
                {
                    clip.Id,
                    Final = new { ReferenceWords = clip.Words, Substitutions = clip.Errors, Deletions = 0, Insertions = 0 },
                }),
            },
        });
}
