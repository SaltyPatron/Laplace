using Laplace.Engine.Core;
using Xunit;

namespace Laplace.Modality.Chess.Tests;

public sealed class NativeEvaluationTests
{
    [Theory]
    [InlineData(ChessModality.StartFen)]
    [InlineData("rnbqkbnr/pppppppp/8/8/4P3/8/PPPP1PPP/RNBQKBNR b KQkq e3 0 1")]
    [InlineData("r1bqkbnr/pppp1ppp/2n5/1B2p3/4P3/5N2/PPPP1PPP/RNBQK2R w KQkq - 3 3")]
    public void NativeDepthAndMoveRemainStableOnRepeat(string fen)
    {
        using var runtime = new LaplaceEngineRuntime();
        var state = new ChessModality().FromFen(fen);
        var first = NativeAnalysis.Analyze(runtime, state, 2, false);
        var second = NativeAnalysis.Analyze(runtime, state, 2, false);
        Assert.Equal(2, first.DepthReached);
        Assert.Equal(first.BestUci, second.BestUci);
        Assert.Equal(first.ScoreCp, second.ScoreCp);
        Assert.Equal(first.NodesSearched, second.NodesSearched);
        Assert.Equal(first.PrincipalVariation, second.PrincipalVariation);
        Assert.Contains(first.BestUci, MoveGen.Legal(state.Board).Select(x => x.ToUci()));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65)]
    public void InvalidDepthFailsExplicitly(int depth)
    {
        using var runtime = new LaplaceEngineRuntime();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            NativeAnalysis.Analyze(runtime, new ChessModality().Initial(), depth, true));
    }
}
