using Laplace.Chess.Service;
using Laplace.Engine.Core;

namespace Laplace.Modality.Chess;

/// <summary>Replay the actual game through the native search ABI. The runtime owns
/// the connection pool, cancellation and the completed-iteration receipt.</summary>
public sealed class NativeMatchCounters
{
    private long _roots, _nodes, _probes, _tablebase;
    public long Roots => Interlocked.Read(ref _roots);
    public long Nodes => Interlocked.Read(ref _nodes);
    public long Probes => Interlocked.Read(ref _probes);
    public long TablebaseHits => Interlocked.Read(ref _tablebase);
    internal void Add(EngineChessResponse result)
    {
        Interlocked.Increment(ref _roots);
        Interlocked.Add(ref _nodes, checked((long)result.NodesSearched));
        Interlocked.Add(ref _probes, checked((long)result.DbProbes));
        if (result.FromSyzygy) Interlocked.Increment(ref _tablebase);
    }
}

public static class NativeAnalysis
{
    public static EngineChessResponse Analyze(ILaplaceEngineRuntime runtime, ChessState state, int depth,
        bool substrate, CancellationToken ct = default, Action<EngineChessIteration>? completed = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(depth, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(depth, 64);
        ct.ThrowIfCancellationRequested();
        var rules = state.Board.Rules;
        var result = runtime.ChessPlay(new EngineChessRequest(state.StartFen,
            Variant: rules.IsStandard ? null : rules.Law, MaxDepth: depth, MaxWallUs: ulong.MaxValue,
            ReadSubstrate: substrate, UciMoves: state.Played, CancellationToken: ct, Completed: completed));
        ct.ThrowIfCancellationRequested();
        if (result.StatusCode != 0)
            throw new InvalidOperationException($"Native chess search failed ({result.StatusCode}) {result.Error}");
        if (ChessEngineService.ResolveNativeMove(state.Board, result.BestUci) is null)
            throw new InvalidDataException("Native search returned an illegal move.");
        return result;
    }

    public static ChessMove Choose(ILaplaceEngineRuntime runtime, ChessState state, int depth,
        bool substrate, CancellationToken ct = default, NativeMatchCounters? counters = null)
    {
        var result = Analyze(runtime, state, depth, substrate, ct);
        counters?.Add(result);
        return ChessEngineService.ResolveNativeMove(state.Board, result.BestUci)!.Value;
    }
}
