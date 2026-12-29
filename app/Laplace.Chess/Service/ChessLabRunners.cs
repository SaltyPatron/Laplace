using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Laplace.Engine.Core;
using Laplace.Modality;
using Laplace.Modality.Chess;
using Microsoft.Extensions.Logging;

namespace Laplace.Chess.Service;

public static partial class ChessLabRunners
{
    public static string LabDir => ChessLabPaths.LabDir;

    public static async Task RunSubstrateTestAsync(
        ChessLabService lab, ChessLabService.JobSlot slot, CancellationToken ct)
    {
        var cfg = slot.Job.Config;
        string mode = Config(cfg, "mode", "transition");
        int games = ParseInt(cfg, "games", 20, 1, 1000);
        int depth = ParseInt(cfg, "depth", 4, 1, 20);
        int maxPlies = ParseInt(cfg, "maxPlies", 160, 1, 1000);
        int concurrency = ResolveConcurrency(cfg);
        bool openings = ParseBool(cfg, "openings", false);
        bool persistPgn = ChessLabStorage.PersistPgn(cfg);

        var liveHost = await lab.GetLiveHostAsync(ct);

        var nativeRuntime = lab.ResolveNativeRuntime(liveHost.DataSource);
        bool read = mode switch
        {
            "off" => false,
            "edge" or "fold" or "transition" => true,
            _ => throw new ArgumentException($"Unsupported substrate mode {mode}.")
        };
        lab.Publish(slot, new ChessLabLogEvent("info",
            $"substrate-test [{mode}] {games} games depth {depth} (native) — recording to substrate"));
        var counters = new NativeMatchCounters();
        var guided = MatchRunner.SearcherFactory(depth, nativeRuntime, read, ct, counters);
        var pure = MatchRunner.SearcherFactory(depth, nativeRuntime, false, ct);
        var book = openings ? OpeningSeed.Fens(OpeningSeed.DefaultDir) : null;
        ConcurrentBag<MatchPgnGame>? pgnSink = persistPgn ? new() : null;

        var progress = new Progress<(int Done, int AWins, int Draws, int BWins)>(p =>
        {
            lab.UpdateSummary(slot, new ChessLabJobSummary(p.Done, games, $"W{p.AWins}-D{p.Draws}-L{p.BWins}"));
            lab.Publish(slot, new ChessLabProgressEvent(p.Done, games));
        });

        var r = await MatchRunner.PlayAsync(
            guided, pure, games, maxPlies, seed: 99, concurrency: concurrency,
            openingFens: book, pgnSink: pgnSink, progress: progress, ct: ct,
            liveHost: liveHost,
            liveLearnContext: $"chess/lab/substrate-test/{mode}",
            onPly: LiveBoardPublisher(lab, slot, "Laplace", "Classical control"),
            aPlayerName: "Laplace",
            bPlayerName: "Classical-control",
            eventName: $"Laplace substrate lift ({mode})",
            externalIdPrefix: $"laplace-lab/substrate/{mode}/seed-99").ConfigureAwait(false);

        if (pgnSink is not null)
            AddPgnArtifact(lab, slot, pgnSink, $"chess-lab/substrate-test/{mode}");

        int recorded = r.Games;
        string elo = (r.EloDiff >= 0 ? "+" : "") + r.EloDiff.ToString("F0");
        lab.Publish(slot, new ChessLabMetricEvent("games_recorded", recorded));
        lab.Publish(slot, new ChessLabMetricEvent("elo_diff", r.EloDiff));
        lab.Publish(slot, new ChessLabMetricEvent("search_depth", depth));
        lab.Publish(slot, new ChessLabMetricEvent("search_roots", counters.Roots));
        lab.Publish(slot, new ChessLabMetricEvent("search_db_probes", counters.Probes));
        lab.Publish(slot, new ChessLabMetricEvent("search_nodes", counters.Nodes));
        lab.Publish(slot, new ChessLabMetricEvent("syzygy_hits", counters.TablebaseHits));
        lab.Publish(slot, new ChessLabTableEvent("substrate-test", ["W", "D", "L", "Elo"],
            [[r.AWins.ToString(), r.Draws.ToString(), r.BWins.ToString(), elo]]));
        lab.UpdateSummary(slot, new ChessLabJobSummary(games, games,
            r.Incomplete > 0
                ? $"Elo {elo} · {recorded} recorded ({r.Incomplete} incomplete)"
                : $"Elo {elo} · {recorded} recorded"));
        Finish(lab, slot, ChessLabJobState.Completed);
    }

    public static async Task RunLadderAsync(ChessLabService lab, ChessLabService.JobSlot slot, CancellationToken ct)
    {
        int games = ParseInt(slot.Job.Config, "games", 20, 1, 1000);
        int depth = ParseInt(slot.Job.Config, "depth", 4, 1, 20);
        int maxPlies = ParseInt(slot.Job.Config, "maxPlies", 160, 1, 1000);
        int budget = ResolveConcurrency(slot.Job.Config);
        bool record = ParseBool(slot.Job.Config, "record", false);
        bool persistPgn = ChessLabStorage.PersistPgn(slot.Job.Config);
        var runtime = lab.ResolveNativeRuntime((await lab.GetLiveHostAsync(ct)).DataSource);
        string[] terms = ["trajectory"];
        int perTerm = Math.Max(1, budget / terms.Length);
        int totalGames = games * terms.Length;

        var liveHost = record ? await lab.GetLiveHostAsync(ct) : null;
        ConcurrentBag<MatchPgnGame>? pgnSink = persistPgn ? new() : null;

        lab.Publish(slot, new ChessLabLogEvent("info",
            $"ladder depth {depth} × {games} games × {terms.Length} terms "
            + $"(parallel terms, {perTerm} games/term-slot, {budget} core budget, "
            + (record ? "recording to substrate)" : "read-only)")));
        lab.UpdateSummary(slot, new ChessLabJobSummary(0, totalGames, "starting"));

        var rows = new IReadOnlyList<string>?[terms.Length];
        var termDone = new int[terms.Length];
        var progressLock = new object();

        await Parallel.ForEachAsync(Enumerable.Range(0, terms.Length), new ParallelOptions
        {
            MaxDegreeOfParallelism = terms.Length,
            CancellationToken = ct,
        }, async (ti, token) =>
        {
            var term = terms[ti];
            lab.Publish(slot, new ChessLabLogEvent("info", $"term {ti + 1}/{terms.Length}: {term}"));

            var full = MatchRunner.SearcherFactory(depth, runtime, true, token);
            var minus = MatchRunner.SearcherFactory(depth, runtime, false, token);
            var progress = new Progress<(int Done, int AWins, int Draws, int BWins)>(p =>
            {
                int overall;
                lock (progressLock)
                {
                    termDone[ti] = p.Done;
                    overall = 0;
                    foreach (var d in termDone) overall += d;
                    lab.UpdateSummary(slot, new ChessLabJobSummary(
                        overall, totalGames, $"{term}: {p.AWins}-{p.Draws}-{p.BWins}"));
                }
                lab.Publish(slot, new ChessLabProgressEvent(overall, totalGames, term.ToString()));
            });

            var r = await MatchRunner.PlayAsync(full, minus, games, maxPlies, seed: 7 + ti, concurrency: perTerm,
                pgnSink: pgnSink, progress: progress, ct: token,
                liveHost: liveHost,
                liveLearnContext: $"chess/lab/ladder/{term}",
                onPly: LiveBoardPublisher(lab, slot, "Laplace-full", $"minus-{term}"),
                aPlayerName: "Laplace-full",
                bPlayerName: $"Laplace-minus-{term}",
                eventName: $"Laplace evaluation ladder ({term})",
                externalIdPrefix: $"laplace-lab/ladder/{term}/seed-{7 + ti}").ConfigureAwait(false);
            string elo = (r.EloDiff >= 0 ? "+" : "") + r.EloDiff.ToString("F0");
            rows[ti] = [term.ToString(), $"{r.AWins}-{r.Draws}-{r.BWins}", elo];
            lab.Publish(slot, new ChessLabLogEvent("info", $"{term}: {r.AWins}-{r.Draws}-{r.BWins} Elo {elo}"));
        }).ConfigureAwait(false);

        if (pgnSink is not null)
            AddPgnArtifact(lab, slot, pgnSink, "chess-lab/ladder");

        lab.Publish(slot, new ChessLabMetricEvent("games_generated", totalGames));
        lab.Publish(slot, new ChessLabMetricEvent("games_recorded", record ? totalGames : 0));
        lab.Publish(slot, new ChessLabTableEvent("native substrate ladder", ["evidence", "W-D-L", "Elo"],
            rows.Select(r => r!).ToList()));
        lab.UpdateSummary(slot, new ChessLabJobSummary(totalGames, totalGames,
            record ? $"complete · {totalGames} recorded" : $"complete · {totalGames} generated · read-only"));
        Finish(lab, slot, ChessLabJobState.Completed);
    }

    public static Task RunTacticsAsync(ChessLabService lab, ChessLabService.JobSlot slot, CancellationToken ct)
        => Task.Run(async () =>
        {
            int depth = ParseInt(slot.Job.Config, "depth", 6, 1, 20);
            var (solved, total, results) = ChessTactics.Run(ChessTactics.Builtin, depth, ct,
                lab.ResolveNativeRuntime((await lab.GetLiveHostAsync(ct)).DataSource));
            lab.Publish(slot, new ChessLabMetricEvent("solve_rate", total > 0 ? 100.0 * solved / total : 0, "%"));
            lab.Publish(slot, new ChessLabTableEvent("tactics", ["id", "ok", "engine", "expected"],
                results.Select(r => (IReadOnlyList<string>)[r.Id, r.Solved ? "ok" : "miss", r.Engine, r.Expected]).ToList()));
            Finish(lab, slot, ChessLabJobState.Completed);
        }, ct);

    public static Task RunReviewAsync(ChessLabService lab, ChessLabService.JobSlot slot, CancellationToken ct)
        => Task.Run(async () =>
        {
            string path = Config(slot.Job.Config, "path", "");
            if (!IsReviewablePath(path))
            {
                lab.Publish(slot, new ChessLabLogEvent("error",
                    $"path must be a .pgn under the lab dir or the chess games dir (got '{path}')"));
                Finish(lab, slot, ChessLabJobState.Failed, "path outside allowed dirs");
                return;
            }
            int depth = ParseInt(slot.Job.Config, "depth", 4, 1, 20);
            int max = ParseInt(slot.Job.Config, "maxGames", 10, 1, 1000);
            var games = ChessGameReview.ReviewFile(path, depth, max, ct,
                lab.ResolveNativeRuntime((await lab.GetLiveHostAsync(ct)).DataSource));
            var rows = games.Select(g => (IReadOnlyList<string>)[
                Short(g.White), Short(g.Black),
                g.Result is { IsUnknown: true } ? "*" : g.Result?.IsDraw == true ? "1/2" : g.Result?.Winner == 0 ? "1-0" : "0-1",
                g.WhiteAcpl.ToString("F0"), g.BlackAcpl.ToString("F0"),
                g.CrazyWin ? "crazy" : ""]).ToList();
            lab.Publish(slot, new ChessLabTableEvent("review", ["white", "black", "res", "wAcpl", "bAcpl", "flag"], rows));
            Finish(lab, slot, ChessLabJobState.Completed);
        }, ct);

    public static async Task RunCutechessAsync(ChessLabService lab, ChessLabService.JobSlot slot, CancellationToken ct)
    {
        var outcome = await RunCutechessCoreAsync(lab, slot, ct);
        Finish(lab, slot, outcome.State, outcome.Message);
    }

    private static async Task<(ChessLabJobState State, string? Message)> RunCutechessCoreAsync(
        ChessLabService lab, ChessLabService.JobSlot slot, CancellationToken ct)
    {
        var cfg = slot.Job.Config;
        bool ingest = ParseBool(cfg, "ingest", true);
        bool persistPgn = ChessLabStorage.PersistPgn(cfg, defaultValue: !ingest);
        bool persistTranscript = ChessLabStorage.PersistTranscript(cfg);
        var spoolDir = ChessLabStorage.CreateJobSpool(slot.Job.Id);
        var pgnOut = Path.Combine(spoolDir, "games.pgn");

        int concCap = Math.Max(1, Environment.ProcessorCount / 2);
        var options = new CutechessOptions
        {
            Rounds = ParseInt(cfg, "rounds", 10, 1, 1000),
            Depth = ParseInt(cfg, "depth", 0, 0, 20),
            SecondsPerMove = ParseDouble(cfg, "st", 1.0, 0.05, 3600.0),
            StockfishElo = ParseInt(cfg, "elo", 2000, 100, 4000),
            StockfishLimitStrength = ParseBool(cfg, "limitStrength", true),
            Concurrency = Math.Clamp(ParseInt(cfg, "concurrency", 1, 1, 256), 1, concCap),
            Conductor = Config(cfg, "conductor", "fastchess").Trim().ToLowerInvariant(),
            Affinity = cfg.TryGetValue("affinity", out var affinity) && !string.IsNullOrWhiteSpace(affinity) ? affinity.Trim() : null,
            PgnOut = pgnOut,
            Event = $"chess-lab/cutechess/{slot.Job.Id}",
        }.WithStockfishConfiguration(cfg);
        options = ChessEngineConnections.Select(options, cfg)
            .WithInstalledSyzygy(cfg, ChessLabPaths.InstalledSyzygyEnginePath);
        options.ValidateStockfishConfiguration();

        // PGN Event already carries this stable experiment id. Keep its original description;
        // the same id addresses the exact configuration/artifact receipt after PGN cleanup.
        var receipt = new CutechessExperimentReceipt(slot.Job.Id, options, cfg) { Requester = slot.Job.Requester };
        string receiptPath = Path.Combine(spoolDir, "experiment.json");
        string? persistedReceiptPath = null;

        var final = ChessLabJobState.Completed;
        string? finalMessage = null;
        StreamWriter? transcript = null;
        string? transcriptPath = null;
        if (persistTranscript)
        {
            var transcriptDir = Path.Combine(LabDir, slot.Job.Id);
            Directory.CreateDirectory(transcriptDir);
            transcriptPath = Path.Combine(transcriptDir, "transcript.log");
            transcript = new StreamWriter(transcriptPath) { AutoFlush = false };
        }

        long playStarted = Stopwatch.GetTimestamp();
        try
        {
            await foreach (var evt in CutechessRunner.RunAsync(options, ct))
            {
                await receipt.ObserveAsync(evt, ct);
                if (evt is ChessLabCommandEvent) await receipt.WriteAsync(receiptPath);
                switch (evt)
                {
                    case ChessLabTerminalEvent terminal:
                    {
                        var line = ChessLabTerminal.Format(lab.AppendTerminal(slot, terminal));
                        if (transcript is not null) await transcript.WriteLineAsync(line);
                        break;
                    }
                    case ChessLabProgressEvent prog:
                        lab.UpdateSummary(slot, new ChessLabJobSummary(prog.Done, prog.Total, prog.Label));
                        lab.Publish(slot, prog);
                        break;
                    case ChessLabDoneEvent done:
                        final = done.FinalState;
                        finalMessage = done.Message;
                        break;
                    default:
                        lab.Publish(slot, evt);
                        break;
                }
            }
            if (!await receipt.VerifyArtifactsAsync(ct))
            {
                final = ChessLabJobState.Failed;
                finalMessage = "experiment artifacts changed during the match; configuration identity could not be verified";
                receipt.Complete(final, finalMessage);
                lab.Publish(slot, new ChessLabLogEvent("error", finalMessage));
            }
        }
        catch (OperationCanceledException)
        {
            receipt.Complete(ChessLabJobState.Cancelled, "cancelled");
            throw;
        }
        catch (Exception ex)
        {
            receipt.Complete(ChessLabJobState.Failed, ex.Message);
            throw;
        }
        finally
        {
            lab.Publish(slot, new ChessLabMetricEvent("play_seconds", Stopwatch.GetElapsedTime(playStarted).TotalSeconds));
            if (transcript is not null)
            {
                await transcript.FlushAsync(CancellationToken.None);
                await transcript.DisposeAsync();
                lab.AddArtifact(slot, "transcript.log", transcriptPath!);
            }
            await receipt.WriteAsync(receiptPath);
            persistedReceiptPath = ChessLabStorage.PersistArtifact(receiptPath, LabDir, slot.Job.Id, "experiment.json");
            lab.AddArtifact(slot, "experiment.json", persistedReceiptPath);
            if ((receipt.MatchState is ChessLabJobState.Failed or ChessLabJobState.Cancelled) && File.Exists(pgnOut))
                lab.AddArtifact(slot, "games.pgn", pgnOut);
        }

        bool ingestSucceeded = !ingest;
        try
        {
            if (final == ChessLabJobState.Completed && !File.Exists(pgnOut))
            {
                final = ChessLabJobState.Failed;
                finalMessage = "completed gauntlet did not produce games.pgn";
                lab.Publish(slot, new ChessLabLogEvent("error", finalMessage));
            }
            if (final == ChessLabJobState.Completed && ingest)
            {
                ChessLabIngestRun? journal = null;
                try
                {
                    int games = PgnGames.StreamGames(pgnOut).Count();
                    if (games != options.Rounds)
                        throw new InvalidDataException($"expected {options.Rounds} PGN games but the match wrote {games}");
                    lab.Publish(slot, new ChessLabLogEvent("info", "recording games.pgn through the Engine (witness Laplace)…"));
                    var liveHost = await lab.GetLiveHostAsync(ct);
                    journal = await ChessLabIngestRun.StartAsync(
                        liveHost, lab.Log, slot.Job.Id, $"cutechess/{slot.Job.Id}", ChessGameRecorder.Witness, ct);
                    await journal.IngestUnitAsync("games.pgn", pgnOut, ct);
                    lab.Publish(slot, new ChessLabMetricEvent("pgn_games_processed", games));
                    ingestSucceeded = true;
                    journal.Complete();
                }
                catch (OperationCanceledException) { journal?.Cancel(); throw; }
                catch (Exception ex)
                {
                    journal?.Fail(ex);
                    final = ChessLabJobState.Failed;
                    finalMessage = $"substrate ingest failed: {ex.Message}";
                    lab.Publish(slot, new ChessLabLogEvent("error",
                        $"substrate ingest failed ({ex.Message}) — PGN remains only in temporary spool for retry"));
                }
            }
        }
        finally
        {
            // Cancellation can arrive after some chunks were admitted. Keep the PGN
            // addressable for an idempotent retry and finish receipt bookkeeping anyway.
            if (File.Exists(pgnOut))
            {
                if (persistPgn)
                {
                    var artifact = ChessLabStorage.PersistArtifact(pgnOut, LabDir, slot.Job.Id, "games.pgn");
                    lab.AddArtifact(slot, "games.pgn", artifact);
                }
                else if (ingestSucceeded && final == ChessLabJobState.Completed)
                {
                    ChessLabStorage.DeleteFile(pgnOut);
                }
                else
                {
                    lab.AddArtifact(slot, "games.pgn", pgnOut);
                }
            }
            ChessLabStorage.DeleteDirectoryIfEmpty(spoolDir);
            receipt.Ingested = ingest ? ingestSucceeded : null;
            await receipt.WriteAsync(persistedReceiptPath!);
        }

        return (final, finalMessage);
    }
}
