using System.Text;
using Laplace.Engine.Core;
using Xunit;

namespace Laplace.Core.Tests.Core;

public sealed class StandardizationContractTests
{
    [Fact]
    public void NativeSyntax_ParsesInstalledGrammarsAndRejectsUnknownNames()
    {
        Assert.True(LaplaceEngineAbi.HasGrammar("pgn"));
        Assert.True(LaplaceEngineAbi.HasGrammar("pgn_moves"));
        Assert.True(LaplaceEngineAbi.HasGrammar("json"));
        Assert.True(LaplaceEngineAbi.HasGrammar("c"));
        Assert.False(LaplaceEngineAbi.HasGrammar("unknown/grammar"));
        Assert.Throws<InvalidDataException>(() => LaplaceEngineAbi.ParseAst("input"u8, "unknown/grammar"));
        using var cAst = LaplaceEngineAbi.ParseAst("int main(void) { return 0; }"u8, "c");
        Assert.True(cAst.Diagnostics.SyntaxComplete);
        using var jsonAst = LaplaceEngineAbi.ParseAst(Encoding.UTF8.GetBytes("{\"ok\":true}"), "json");
        Assert.True(jsonAst.Diagnostics.SyntaxComplete);
        using var pgnAst = LaplaceEngineAbi.ParseAst(Encoding.UTF8.GetBytes("1. e4 e5 1-0"), "pgn");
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
