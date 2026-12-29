using System.Globalization;
using System.Text.Json;
using Laplace.Chess.Service;
using Laplace.Chess.Service.Uci;
using Laplace.Data;
using Laplace.Engine.Core;
using Laplace.Modality.Chess;
using Npgsql;

namespace Laplace.Chess.Uci.Backends;

public sealed class NativeChessBackend : IChessBackend
{
    private readonly ChessModality _modality = new();
    private ChessVariantRules _rules = ChessVariantRules.Standard;
    private ChessState _state;
    private string _start;
    private string[] _moves = [];
    private bool _readSubstrate;
    private LaplaceEngineRuntime? _engine;
    private NpgsqlDataSource? _identity;
    private double _temperature;
    private long _seed;

    public NativeChessBackend()
    {
        _state = _modality.Initial();
        _start = _state.Board.ToFen();
        _readSubstrate = Mode(LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_UCI_SUBSTRATE") ?? "substrate");
    }

    public string Name => "Laplace";
    public string Author => "Laplace";
    public IReadOnlyList<string> OptionLines =>
        [$"option name Substrate type combo default {(_readSubstrate ? "substrate" : "off")} var substrate var off",
         "option name Refresh Database Snapshot type button",
         "option name Temperature type string default 0",
         "option name Seed type string default 0",
         "option name UCI_Variant type combo default standard"
             + string.Concat(NativeChessRules.LawNames().Where(static n => !n.Contains(' ')).Select(static n => " var " + n))];

    private static bool Mode(string value) => value.Trim().ToLowerInvariant() switch
    {
        "off" or "false" or "none" => false,
        "substrate" or "fold" or "edge" or "true" or "on" => true,
        _ => throw new ArgumentException("Unknown Substrate setting."),
    };

    public void SetOption(string name, string value)
    {
        switch (name.ToUpperInvariant())
        {
            case "UCI_VARIANT":
                _rules = ChessVariants.ByLaw(value) ?? throw new ArgumentException("Unknown UCI variant.");
                SetPosition(null, []);
                break;
            case "REFRESH DATABASE SNAPSHOT":
                // Each go starts a fresh read transaction. Drop generation caches on explicit refresh.
                _engine?.Dispose();
                _engine = null;
                break;
            case "SUBSTRATE":
                _readSubstrate = Mode(value);
                if (!_readSubstrate) _engine ??= new LaplaceEngineRuntime();
                break;
            case "TEMPERATURE":
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double t)
                    || !double.IsFinite(t) || t < 0) throw new ArgumentException("Expected a nonnegative temperature.");
                _temperature = t;
                break;
            case "SEED":
                _seed = long.Parse(value, CultureInfo.InvariantCulture);
                break;
            default: throw new ArgumentException($"Unsupported UCI option {name}.");
        }
    }

    public void Prepare(Action<string> info)
    {
        try
        {
            if (_readSubstrate)
            {
                string basis = ChessEngineService.ResolveConnString();
                _identity ??= LaplaceDataSource.Create(SubstrateAccess.Serving, basis);
                var id = ChessDatabaseIdentity.Read(_identity);
                _engine ??= new LaplaceEngineRuntime(ChessGameRecorder.ToLibpqConnInfo(basis));
                var health = _engine.Health(default);
                if (!health.RegistryReady || !health.MaskPresent)
                    throw new InvalidOperationException("Native chess registry or mask is unavailable.");
                if (_modality.Terminal(_state) is null)
                    _engine.PrepareChessPosition(_state.Board.ToFen(), _rules.IsStandard ? null : _rules.Law, default);
                info(ChessDatabaseIdentity.ProtocolPrefix + JsonSerializer.Serialize(id));
            }
            else _engine ??= new LaplaceEngineRuntime();
        }
        catch (Exception ex)
        {
            _engine?.Dispose();
            _engine = null;
            info("native initialization failed: " + ex.Message.Split('\n')[0].TrimEnd());
        }
    }

    public void NewGame(Action<string> info) => SetPosition(null, []);

    public void SetPosition(string? fen, IReadOnlyList<string> moves)
    {
        var state = fen is null ? _modality.Initial(_rules) : _modality.FromFen(fen, _rules);
        string start = state.Board.ToFen();
        foreach (var uci in moves)
        {
            var move = ChessEngineService.ResolveNativeMove(state.Board, uci)
                ?? throw new FormatException($"Illegal UCI move {uci}.");
            state = _modality.Apply(state, move);
        }
        _state = state;
        _start = start;
        _moves = moves.ToArray();
    }

    public bool CanSearch(Action<string> info)
    {
        if (_engine is not null && (!_readSubstrate || _identity is not null)) return true;
        info("native search requires successful isready initialization");
        return false;
    }

    public Func<CancellationToken, Action<string>, ChessBackendResult> BeginSearch(UciLimits command)
    {
        var engine = _engine ?? throw new InvalidOperationException("Native Engine is unavailable.");
        var state = _state;
        var limits = ToSearchLimits(command);
        var start = _start;
        var moves = _moves;
        bool read = _readSubstrate;
        double temperature = _temperature;
        long seed = _seed;
        return (stop, emit) =>
        {
            if (_modality.Terminal(state) is { } outcome)
            {
                string terminal = outcome.IsDraw || outcome.IsUnknown ? "cp 0" : "mate 0";
                return new ChessBackendResult("0000", [$"info depth 0 score {terminal} nodes 0"]);
            }
            // A protocol stop in explicitly local mode still requests the first
            // completed iteration. No database work runs with deferred cancellation.
            using var local = new CancellationTokenSource();
            int completed = 0;
            using var registration = read ? default : stop.Register(() =>
            {
                if (Volatile.Read(ref completed) != 0) local.Cancel();
            });
            void Report(EngineChessIteration iteration)
            {
                Volatile.Write(ref completed, iteration.Depth);
                if (!read && stop.IsCancellationRequested) local.Cancel();
                ulong ms = iteration.WallUs / 1000;
                long nps = (long)(iteration.Nodes * 1000.0 / Math.Max(1UL, ms));
                string pv = string.Join(' ', iteration.Pv);
                emit($"info depth {iteration.Depth} score cp {iteration.ScoreCp} nodes {iteration.Nodes} time {ms} nps {nps} pv {pv}");
                emit($"info string providers depth {iteration.Depth} native db_probes={iteration.Probes}");
            }
            var response = engine.ChessPlay(new EngineChessRequest(start,
                Variant: state.Board.Rules.IsStandard ? null : state.Board.Rules.Law,
                MaxDepth: limits.MaxDepth, MaxNodes: (ulong)limits.MaxNodes,
                MaxWallUs: limits.SearchBudgetUs,
                Temperature: temperature, Seed: seed, UciMoves: moves, CancellationToken: read ? stop : local.Token,
                ReadSubstrate: read, Completed: Report));
            if (response.StatusCode != 0)
                throw new InvalidOperationException($"Native chess error {response.StatusCode} {response.Error}");
            var best = ChessEngineService.ResolveNativeMove(state.Board, response.BestUci)
                ?? throw new InvalidDataException("Native search returned an illegal move.");
            if (completed == 0)
                emit($"info depth {response.DepthReached} score cp {response.ScoreCp} nodes {response.NodesSearched} time {response.WallUs / 1000} pv {best.ToUci()}");
            return new ChessBackendResult(best.ToUci(),
                [$"info string providers native={response.Source} syzygy_wdl={response.SyzygyWdl} from_syzygy={response.FromSyzygy} db_probes={response.DbProbes}"]);
        };
    }

    internal readonly record struct SearchLimits(int MaxDepth, long MaxNodes, int MaxTimeMs)
    {
        // The native guard covers lane acquisition, replay and live libpq work.
        // Reserve time for PQcancel, draining the connection and writing bestmove.
        internal const int EmissionReserveMs = 20;
        public ulong SearchBudgetUs => MaxTimeMs == int.MaxValue ? ulong.MaxValue :
            (ulong)Math.Max(1, MaxTimeMs - EmissionReserveMs) * 1000;
    }
    internal SearchLimits ToSearchLimits(UciLimits l)
    {
        int depth = l.Depth is > 0 and var requestedDepth ? requestedDepth : 64;
        long nodes = l.Nodes is > 0 and var requestedNodes ? requestedNodes : long.MaxValue;
        int milliseconds = l.MoveTimeMs is { } movetime ? (int)Math.Clamp(movetime, 1, int.MaxValue) : int.MaxValue;
        bool white = _state.Board.WhiteToMove;
        if ((white ? l.WTimeMs : l.BTimeMs) is { } remaining)
        {
            long myTime = Math.Min(remaining, int.MaxValue);
            long myInc = Math.Min((white ? l.WIncMs : l.BIncMs) ?? 0, int.MaxValue);
            long moves = l.MovesToGo is > 0 and var movesToGo ? movesToGo : 30;
            // Apply the native UCI minimum thinking interval and half-clock guard to
            // the moves-to-go allocation. Never enlarge an explicit movetime.
            long share = myTime / moves + myInc * 4 / 5;
            int budget = (int)Math.Max(1, Math.Min(myTime / 2, Math.Max(50, share)));
            milliseconds = Math.Min(milliseconds, budget);
        }
        return new SearchLimits(MaxDepth: depth, MaxNodes: nodes, MaxTimeMs: milliseconds);
    }

    public void Dispose()
    {
        _engine?.Dispose();
        _identity?.Dispose();
    }
}
