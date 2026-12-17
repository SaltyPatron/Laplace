using System.Text;
using Laplace.Engine.Core;
using Xunit;

namespace Laplace.Core.Tests.Core;

public sealed class StandardizationContractTests
{
    [Fact]
    public void GrammarDecomposer_RejectsUnsupportedManagedModalitiesLoudly()
    {
        Assert.True(GrammarDecomposer.SupportsManagedParse("pgn"));
        Assert.True(GrammarDecomposer.SupportsManagedParse("json"));
        Assert.False(GrammarDecomposer.SupportsManagedParse("c"));
        Assert.False(GrammarDecomposer.SupportsManagedParse("python"));
        Assert.False(GrammarDecomposer.SupportsManagedParse("rust"));

        Assert.Throws<NotSupportedException>(() =>
            GrammarDecomposer.Parse(Encoding.UTF8.GetBytes("int main(void) { return 0; }"), "c"));
        Assert.Throws<NotSupportedException>(() =>
            GrammarDecomposer.Parse(Encoding.UTF8.GetBytes("def f(): return 1"), "python"));

        using var jsonAst = GrammarDecomposer.Parse(Encoding.UTF8.GetBytes("{\"ok\":true}"), "json");
        Assert.True(jsonAst.Diagnostics.SyntaxComplete);
        using var pgnAst = GrammarDecomposer.Parse(Encoding.UTF8.GetBytes("1. e4 e5 1-0"), "pgn");
        Assert.True(pgnAst.Diagnostics.SyntaxComplete);
    }

    [Fact]
    public void Glicko2_AccumulateGames_RejectsInvalidOrCustomTau()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Glicko2.AccumulateGames(
                Glicko2.DefaultRatingFp1e9, Glicko2.DefaultRdFp1e9, Glicko2.DefaultVolatilityFp1e9,
                Glicko2.DefaultRatingFp1e9, Glicko2.DefaultRdFp1e9, 1, Glicko2.ScoreWin, tauFp1e9: 0));
        Assert.Throws<NotSupportedException>(() =>
            Glicko2.AccumulateGames(
                Glicko2.DefaultRatingFp1e9, Glicko2.DefaultRdFp1e9, Glicko2.DefaultVolatilityFp1e9,
                Glicko2.DefaultRatingFp1e9, Glicko2.DefaultRdFp1e9, 1, Glicko2.ScoreWin, tauFp1e9: 750_000_000L));

        var updated = Glicko2.AccumulateGames(
            Glicko2.DefaultRatingFp1e9, Glicko2.DefaultRdFp1e9, Glicko2.DefaultVolatilityFp1e9,
            Glicko2.DefaultRatingFp1e9, Glicko2.DefaultRdFp1e9, 1, Glicko2.ScoreWin);
        Assert.True(updated.RatingFp1e9 > Glicko2.DefaultRatingFp1e9);
    }

    [Fact]
    public void Math4d_KarcherMean_RejectsInvalidOrCustomConvergenceParams()
    {
        double[] pts = [1, 0, 0, 0, 0, 1, 0, 0];
        Assert.Throws<ArgumentOutOfRangeException>(() => Math4d.KarcherMean(pts, tol: 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Math4d.KarcherMean(pts, maxIters: 0));
        Assert.Throws<NotSupportedException>(() => Math4d.KarcherMean(pts, tol: 1e-6));
        Assert.Throws<NotSupportedException>(() => Math4d.KarcherMean(pts, maxIters: 16));

        var mean = Math4d.KarcherMean(pts);
        Assert.Equal(4, mean.Length);
        Assert.True(Math.Abs(mean[0] - mean[1]) < 1e-9);
    }
}
