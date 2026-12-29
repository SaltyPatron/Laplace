using System.Collections.Immutable;
using Laplace.Engine.Core;
using Xunit;

namespace Laplace.Modality.Chess.Tests;

public sealed class SearchTests
{
    private const int MateThreshold = 29_000;

    private static (ChessMove? BestMove, int Score, int Depth) Think(string fen, int depth)
    {
        using var runtime = new LaplaceEngineRuntime();
        var state = new ChessModality().FromFen(fen);
        var result = NativeAnalysis.Analyze(runtime, state, depth, true);
        return (MoveGen.Legal(state.Board).Single(m => m.ToUci() == result.BestUci), result.ScoreCp, result.DepthReached);
    }

    [Fact]
    public void CompletedIterations_ReportCumulativeWorkAndExactCompletedResult()
    {
        using var runtime = new LaplaceEngineRuntime();
        var iterations = new List<EngineChessIteration>();
        var result = NativeAnalysis.Analyze(runtime, new ChessModality().Initial(), 3, false, completed: iterations.Add);
        Assert.NotEmpty(iterations);
        Assert.Equal(result.BestUci, iterations[^1].Pv[0]);
        Assert.Equal(result.ScoreCp, iterations[^1].ScoreCp);
        Assert.Equal(result.DepthReached, iterations[^1].Depth);
        Assert.True(iterations.Zip(iterations.Skip(1)).All(pair =>
            pair.First.Nodes <= pair.Second.Nodes && pair.First.Depth < pair.Second.Depth));
    }

    [Fact]
    public void PreRootThreefold_IsTerminalBeforeMoveSelection()
    {
        var modality = new ChessModality();
        var state = modality.Initial();
        for (int repetition = 1; repetition <= 2; repetition++)
        {
            foreach (var uci in new[] { "g1f3", "g8f6", "f3g1", "f6g8" })
                state = modality.Apply(state, MoveGen.Legal(state.Board).Single(m => m.ToUci() == uci));
            if (repetition == 1) Assert.Null(modality.Terminal(state));
        }
        Assert.True(modality.Terminal(state)?.IsDraw);
        Assert.Equal(8, state.Played.Count);
        Assert.Equal(ChessModality.StartFen, state.StartFen);
    }

    [Fact]
    public void CancellationIsNotConvertedToALocalMove()
    {
        using var runtime = new LaplaceEngineRuntime();
        var state = new ChessModality().Initial();
        Assert.Throws<OperationCanceledException>(() =>
            NativeAnalysis.Analyze(runtime, state, 2, true, new CancellationToken(true)));
    }

    [Fact]
    public void FindsMateInOne_BackRank()
    {
        var r = Think("6k1/5ppp/8/8/8/8/8/4R1K1 w - - 0 1", depth: 3);
        Assert.NotNull(r.BestMove);
        Assert.Equal("e1e8", r.BestMove!.Value.ToUci());
        Assert.True(r.Score >= MateThreshold, $"should see forced mate, score={r.Score}");
    }

    [Fact]
    public void RejectsSearchWhenPreviousMoverIsStillInCheck()
    {
        using var runtime = new LaplaceEngineRuntime();
        var result = runtime.ChessPlay(new EngineChessRequest("7k/5K2/8/8/8/8/8/7Q w - - 0 1",
            MaxDepth: 4, ReadSubstrate: true));
        Assert.Equal(2, result.StatusCode);
        Assert.True(string.IsNullOrEmpty(result.BestUci));
    }

    [Fact]
    public void FindsForcedMateInTwo()
    {
        // Qd7 leaves only Kg8, then Qg7#. Check the returned move against
        // every legal defence, including any equivalent mating line.
        const string fen = "7k/8/5K2/8/Q7/8/PPPPP3/8 w - - 0 1";
        var modality = new ChessModality();
        var root = modality.FromFen(fen);
        Assert.DoesNotContain(modality.LegalActions(root), m => ChessMate.IsMate(modality.Apply(root, m).Board));
        var r = Think(fen, depth: 4);
        Assert.True(r.Score >= MateThreshold, $"should force mate in two, score={r.Score}");
        Assert.NotNull(r.BestMove);
        var after = modality.Apply(root, r.BestMove.Value);
        var replies = modality.LegalActions(after);
        Assert.NotEmpty(replies);
        foreach (var reply in replies)
        {
            var finish = modality.Apply(after, reply);
            Assert.Contains(modality.LegalActions(finish), m => ChessMate.IsMate(modality.Apply(finish, m).Board));
        }
    }

    [Fact]
    public void WinsHangingQueen()
    {
        var r = Think("4k3/8/8/8/7q/8/8/4K2R w - - 0 1", depth: 4);
        Assert.NotNull(r.BestMove);
        Assert.Equal("h1h4", r.BestMove!.Value.ToUci());
    }

    [Fact]
    public void Quiescence_DoesNotGrabDefendedPawn()
    {
        var r = Think("4k3/8/2p5/3p4/8/8/8/3RK3 w - - 0 1", depth: 4);
        Assert.NotNull(r.BestMove);
        Assert.NotEqual("d1d5", r.BestMove!.Value.ToUci());
    }

    [Fact]
    public void KQvK_IsRecognisedWinning()
    {
        var r = Think("7k/8/8/8/8/8/5Q2/4K3 w - - 0 1", depth: 4);
        Assert.True(r.Score > 500, $"K+Q vs K is winning, score={r.Score}");
    }

    [Fact]
    public void RespectsTimeBudget_StillReturnsLegalMove()
    {
        var b = Board.FromFen("r1bqkbnr/pppp1ppp/2n5/1B2p3/4P3/5N2/PPPP1PPP/RNBQK2R w KQkq - 3 3");
        using var runtime = new LaplaceEngineRuntime();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = runtime.ChessPlay(new EngineChessRequest(b.ToFen(), MaxDepth: 64, MaxWallUs: 100_000, ReadSubstrate: false));
        Assert.Equal(0, result.StatusCode);
        var r = (BestMove: (ChessMove?)MoveGen.Legal(b).Single(m => m.ToUci() == result.BestUci), Depth: result.DepthReached);
        sw.Stop();
        Assert.NotNull(r.BestMove);
        Assert.Contains(r.BestMove!.Value.ToUci(), MoveGen.Legal(b).Select(m => m.ToUci()));
        Assert.True(sw.ElapsedMilliseconds < 1500, $"100ms budget overran: {sw.ElapsedMilliseconds}ms");
        Assert.True(r.Depth >= 1);
    }

    [Fact]
    public void ReturnsLegalMove_FromStartPosition()
    {
        var b = Board.FromFen(ChessModality.StartFen);
        var r = Think(b.ToFen(), 4);
        Assert.NotNull(r.BestMove);
        var legal = MoveGen.Legal(b).Select(m => m.ToUci());
        Assert.Contains(r.BestMove!.Value.ToUci(), legal);
    }

    [Fact]
    public void ContinuationTable_UsesPositionIdentityAndLetsTheActiveGameOutrankTheOpening()
    {
        var start = Board.FromFen(ChessModality.StartFen);
        ChessMove e4 = MoveGen.Legal(start).Single(m => m.ToUci() == "e2e4");
        ChessMove d4 = MoveGen.Legal(start).Single(m => m.ToUci() == "d2d4");
        Hash128 id = ChessEngineIdentity.PositionId(start);

        var table = new SearchContinuationTable();
        table.SeedOpening(start, [e4]);
        table.SeedActiveGame(start.Clone(), [d4]);
        table.SeedWitnessedEvaluation(start.Clone(), 40);

        Assert.Equal(id, ChessEngineIdentity.PositionId(start.Clone()));
        Assert.True(table.TryGet(id, out var entry));
        Assert.Equal(d4, entry.PreferredMove);
        Assert.Equal(d4, entry.ActiveGameMove);
        Assert.Equal(e4, entry.OpeningMove);
        Assert.Equal(40, entry.WitnessedEvaluationCp);
    }

    [Fact]
    public void OpeningFallback_SuppliesTheMoveTheActiveGameDoesNot()
    {
        var start = Board.FromFen(ChessModality.StartFen);
        ChessMove e4 = MoveGen.Legal(start).Single(m => m.ToUci() == "e2e4");
        var book = new SearchContinuationTable();
        book.SeedOpening(start, [e4]);
        book.SeedOpening(start, [MoveGen.Legal(start).Single(m => m.ToUci() == "d2d4")]);
        var overlay = new SearchContinuationTable(book);
        Assert.True(overlay.TryGet(ChessEngineIdentity.PositionId(start), out var entry));
        Assert.Equal(e4, entry.PreferredMove);
    }

    [Fact]
    public void TablebaseProbe_IgnoresPositionsAboveFiveMen()
    {
        using var runtime = new LaplaceEngineRuntime();
        var r = NativeAnalysis.Analyze(runtime, new ChessModality().Initial(), 2, true);
        Assert.False(r.FromSyzygy);
    }
}
