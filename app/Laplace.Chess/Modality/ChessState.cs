using System.Collections.Immutable;
using Laplace.Engine.Core;

namespace Laplace.Modality.Chess;

public sealed class ChessState
{
    public Board Board { get; }

    public ImmutableList<Hash128> RepetitionHistory { get; }
    internal string StartFen { get; }
    internal ImmutableList<string> Played { get; }

    public ChessState(Board board, ImmutableList<Hash128>? repetitionHistory = null)
        : this(board, repetitionHistory, board.ToFen(), ImmutableList<string>.Empty) { }

    internal ChessState(Board board, ImmutableList<Hash128>? repetitionHistory,
        string startFen, ImmutableList<string> played)
    {
        StartFen = startFen;
        Played = played;
        Board = board;
        RepetitionHistory = repetitionHistory ?? ImmutableList<Hash128>.Empty;
    }
}
