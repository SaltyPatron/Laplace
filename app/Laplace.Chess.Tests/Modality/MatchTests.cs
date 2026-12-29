using Laplace.Engine.Core;
using Xunit;

namespace Laplace.Modality.Chess.Tests;

public sealed class MatchTests
{
    [Fact]
    [Trait("Category", "RequiresQualification")]
    [Trait("Tier", "perf")]
    public void Search_CrushesRandomMover()
    {
        using var runtime = new LaplaceEngineRuntime();
        var r = MatchRunner.Play(
            MatchRunner.Searcher(2, runtime, true), MatchRunner.RandomChooser,
            games: 20, maxPlies: 120, seed: 7);
        Assert.True(r.Score >= 0.90, $"depth-2 search vs random scored {r.Score:F3} ({r.AWins}-{r.Draws}-{r.BWins})");
    }

    [Fact]
    [Trait("Category", "RequiresQualification")]
    [Trait("Tier", "perf")]
    public void DeeperSearch_BeatsShallower()
    {
        using var runtime = new LaplaceEngineRuntime();
        var r = MatchRunner.Play(
            MatchRunner.Searcher(3, runtime, true), MatchRunner.Searcher(1, runtime, true),
            games: 12, maxPlies: 100, seed: 3);
        Assert.True(r.Score > 0.60, $"depth-3 vs depth-1 scored {r.Score:F3} ({r.AWins}-{r.Draws}-{r.BWins}); Elo +{r.EloDiff:F0}");
    }
}
