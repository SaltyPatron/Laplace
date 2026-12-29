using Laplace.Native;
using System.Runtime.InteropServices;

namespace Laplace.Engine.Core;

public sealed record PositionQuery(string Fen, string? Variant, IReadOnlyList<string>? UciMoves, double DeviationMultiplier);
public sealed record LegalContinuation(Hash128 Move, Hash128 Next, Hash128 Claim, string Uci, string San,
    long Games, double? Rating, double? Deviation, double? Confidence);
public sealed record ChessPositionEvidence(Hash128 Position, Hash128? Variant, TrajectoryMask Form, int Legal,
    int Supported, int Side, int Outcome, LegalContinuation[] Moves);

public interface IChessPositionReader
{
    ChessPositionEvidence ChessExplore(PositionQuery query, int limit, string? snapshot, CancellationToken ct);
    ChessPositionEvidence ChessPositionAudit(PositionQuery query, string? snapshot, CancellationToken ct);
}

public static unsafe partial class LaplaceEngineAbi
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativePositionQuery
    {
        public byte* fen, variant;
        public byte** moves;
        public int count, limit;
        public double multiplier;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeContinuation
    {
        public lp_id move, next, claim;
        public fixed byte uci[8], san[16];
        public long games;
        public double rating, deviation, confidence;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativePosition
    {
        public lp_id position, variant;
        public TrajectoryMask form;
        public NativeContinuation* moves;
        public int count, legal, supported, side, outcome, tagged;
    }

    private static ChessPositionEvidence ProjectPosition(NativePosition p)
    {
        if (p.count < 0 || p.count > p.legal || p.supported < 0 || p.supported > p.legal ||
            (p.count > 0 && p.moves == null)) throw new InvalidDataException("Invalid legal move page.");
        var moves = new LegalContinuation[p.count];
        for (int i = 0; i < moves.Length; i++)
        {
            var m = p.moves + i;
            moves[i] = new(Hash128.FromNative(m->move), Hash128.FromNative(m->next), Hash128.FromNative(m->claim),
                ReadFixedUtf8(m->uci, 8), ReadFixedUtf8(m->san, 16), m->games,
                m->games == 0 ? null : m->rating, m->games == 0 ? null : m->deviation, m->games == 0 ? null : m->confidence);
        }
        return new(Hash128.FromNative(p.position), p.tagged == 0 ? null : Hash128.FromNative(p.variant),
            p.form, p.legal, p.supported, p.side, p.outcome, moves);
    }

    internal static ChessPositionEvidence ReadPosition(nint handle, PositionQuery q, int? limit,
        string? snapshot, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(q.Fen);
        var allocations = new List<nint>();
        try
        {
            fixed (byte* fen = NativeStringArgument(q.Fen), variant = NativeStringArgument(q.Variant))
            {
                NativePositionQuery request = new()
                {
                    fen = fen, variant = variant, limit = limit.GetValueOrDefault(), multiplier = q.DeviationMultiplier,
                    moves = LaplaceEngineRuntime.AllocMoves(q.UciMoves, allocations), count = q.UciMoves?.Count ?? 0
                };
                return ReadProjection<NativePosition, ChessPositionEvidence>(handle, limit.HasValue ?
                    "lp_engine_chess_explore" : "lp_engine_chess_position_audit", "lp_engine_positions_free",
                    &request, snapshot, ct, ProjectPosition).Single();
            }
        }
        finally
        {
            foreach (var allocation in allocations) Marshal.FreeHGlobal(allocation);
        }
    }
}
