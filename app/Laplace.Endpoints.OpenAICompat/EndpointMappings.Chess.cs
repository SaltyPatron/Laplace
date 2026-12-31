using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Laplace.Api.Contracts;
using Laplace.Chess.Service;
using Laplace.Engine.Core;
using Laplace.Endpoints.OpenAICompat.Auth;

namespace Laplace.Endpoints.OpenAICompat;

internal interface IChessFideLinkWitnesser
{
    Task WitnessAsync(string rootDir, string filePath, CancellationToken ct);
}

internal static class ChessEndpoints
{
    private static readonly JsonSerializerOptions LabEventJson = new(JsonSerializerDefaults.Web);

    public static void MapChessEndpoints(this WebApplication app)
    {
        app.MapGet("/chess/lichess/control", async (HttpContext context, LichessControlClient control, CancellationToken ct) =>
            await control.StatusAsync(context, ct)).WithTags("chess");
        app.MapPost("/chess/lichess/selection", async (HttpContext context, LichessProfileSelectionRequest request,
            LichessControlClient control, CancellationToken ct) => await control.SelectAsync(context, request, ct)).WithTags("chess");
        app.MapGet("/chess/new", (ChessEngineService svc) =>
            Results.Json(new { fen = svc.NewGameFen() })).WithTags("chess");

        app.MapPost("/chess/legal", (FenRequest req, ChessEngineService svc, CancellationToken ct) =>
            WithChessValidation(async () => Results.Json(await svc.LegalAsync(req.Fen, ct)))).WithTags("chess");

        app.MapPost("/chess/move", (MoveRequest req, ChessEngineService svc, CancellationToken ct) =>
            WithChessValidation(async () => Results.Json(await svc.ApplyMoveAsync(req.Fen, req.Uci, req.Moves, ct)))).WithTags("chess");

        app.MapPost("/chess/eval", (EvalRequest req, ChessEngineService svc, CancellationToken ct) =>
            WithChessValidation(async () => Results.Json(await svc.EvalPositionAsync(req.Fen, req.Depth ?? 4, req.Substrate ?? true, ct)))).WithTags("chess");

        app.MapPost("/chess/bestmove", (BestMoveRequest req, ChessEngineService svc, CancellationToken ct) =>
            WithChessValidation(async () => Results.Json(await svc.BestMoveSearchAsync(req.Fen, req.Depth ?? 4, req.Substrate ?? true, req.Moves, ct)))).WithTags("chess");

        // The moves recorded games played from a position: each one's Native standing, the most played first.
        app.MapPost("/chess/explore", (ExploreRequest req, ChessEngineService svc, CancellationToken ct) =>
            WithChessValidation(async () => Results.Json(await svc.ExploreAsync(req.Fen, req.Limit ?? 12, ct)))).WithTags("chess");

        MapChessDbEndpoints(app);

        app.MapPost("/chess/train/start", (double? temperature, double? weight, int? maxPlies, int? games, ChessEngineService svc) =>
        {
            if (temperature is { } t && (!double.IsFinite(t) || t < 0 || t > 10_000))
                return EndpointJson.BadRequest("invalid_chess_request", "temperature must be between 0 and 10000.");
            if (weight is { } w && (!double.IsFinite(w) || w <= 0 || w > 100))
                return EndpointJson.BadRequest("invalid_chess_request", "weight must be between 0 and 100.");
            if (maxPlies is < 1 or > 1000)
                return EndpointJson.BadRequest("invalid_chess_request", "maxPlies must be between 1 and 1000.");
            if (games is < 0 or > 10_000)
                return EndpointJson.BadRequest("invalid_chess_request", "games must be between 0 and 10000.");

            return Results.Json(new { started = svc.StartTraining(temperature ?? 120d, weight ?? 0.5d, maxPlies ?? 400, games ?? 0) });
        }).WithTags("chess");

        app.MapPost("/chess/train/stop", (ChessEngineService svc) =>
            Results.Json(new { stopped = svc.StopTraining() })).WithTags("chess");

        app.MapGet("/chess/train/status", (ChessEngineService svc) =>
            Results.Json(svc.Status())).WithTags("chess");

        app.MapPost("/chess/play/start", async (HttpContext ctx, PlayStartRequest req,
            ChessEngineService svc, Auth.ITenantResolver resolver, CancellationToken ct) =>
        {
            var tenant = await resolver.ResolveAsync(ctx, ct);
            if (RequestPrincipal(tenant) is not { } requester) return Results.Unauthorized();
            return await WithChessValidation(async () => Results.Json(await svc.StartPlaySessionAsync(
                req.Record ?? true, req.Moves, requester.TenantId, requester.Subject,
                req.Variant, req.StartFen ?? req.Fen, requester, ct)));
        }).WithTags("chess");

        app.MapGet("/chess/play/{sessionId:guid}", async (HttpContext ctx, Guid sessionId,
            Auth.ITenantResolver resolver, CancellationToken ct) =>
        {
            var requester = RequestPrincipal(await resolver.ResolveAsync(ctx, ct));
            if (requester is null) return Results.Unauthorized();
            var operation = ChessPlayOperation.Read(sessionId);
            return operation?.Requester == requester ? Results.Json(operation with
            { PositionFens = operation.ReplayStates().Select(state => state.Board.ToFen()).ToArray() }) : Results.NotFound();
        }).WithTags("chess");

        app.MapPost("/chess/play/move", async (HttpContext ctx, PlayMoveRequest req,
            ChessEngineService svc, ChessRuntimeService runtime,
            Auth.ITenantResolver resolver, CancellationToken ct) =>
        {
            return await WithPlaySession(ctx, req.SessionId, runtime, resolver,
                () => WithChessValidation(async () => Results.Json(await svc.PlayMoveAsync(req.SessionId, req.Fen, req.Uci, ct))), ct, req.Fen);
        }).WithTags("chess");

        app.MapPost("/chess/play/bestmove", async (HttpContext ctx, PlayBestMoveRequest req,
            ChessEngineService svc, ChessRuntimeService runtime,
            Auth.ITenantResolver resolver, CancellationToken ct) =>
        {
            return await WithPlaySession(ctx, req.SessionId, runtime, resolver,
                () => WithChessValidation(async () => Results.Json(await svc.PlayBestMoveAsync(
                    req.SessionId, req.Fen, req.Depth ?? 4, req.Substrate ?? true, ct))), ct, req.Fen);
        }).WithTags("chess");

        app.MapPost("/chess/play/finish", async (HttpContext ctx, PlayFinishRequest req,
            ChessEngineService svc, ChessRuntimeService runtime,
            Auth.ITenantResolver resolver, CancellationToken ct) =>
        {
            return await WithPlaySession(ctx, req.SessionId, runtime, resolver, () => WithChessValidation(async () =>
            {
                await svc.FinishPlaySessionAsync(req.SessionId, req.Status, req.Adjudicated, ct);
                return Results.Json(new { finished = true });
            }), ct, finish: true);
        }).WithTags("chess");

        app.MapPost("/chess/play/{sessionId:guid}/recording/retry", async (HttpContext ctx, Guid sessionId,
            ChessRuntimeService runtime, Auth.ITenantResolver resolver, CancellationToken ct) =>
        {
            return await WithPlaySession(ctx, sessionId, runtime, resolver, async () =>
            {
                var live = await runtime.GetAsync(ct);
                if (ChessPlayOperation.Read(sessionId)?.CanRetryRecording != true)
                    return Results.Conflict(new { error = "play_has_no_pending_recording" });
                await live.RetryPlayRecordingAsync(sessionId, ct);
                return Results.Json(new { finished = true, operation = ChessPlayOperation.Read(sessionId) });
            }, ct, finish: true);
        }).WithTags("chess");

        app.MapGet("/chess/lichess/games/{gameId}/chat", async (string gameId, ILichessStatusClient lichess, CancellationToken ct) =>
            Results.Json(await lichess.ChatAsync(gameId, ct))).WithTags("chess");

        app.MapGet("/chess/lichess/status", async (LichessStatusReader lichess, CancellationToken ct) =>
            Results.Json(await lichess.ReadAsync(ct))).WithTags("chess").Produces<LichessStatusView>(200);

        // The account has one controller. A local service-manager start would bypass
        // its selection and could create a second consumer of the same bot account.
        foreach (var action in new[] { "start", "stop" })
            app.MapPost($"/chess/lichess/{action}", () => Results.Json(new
            { error = "Use /chess/lichess/selection to select a profile or turn the shared bot off." }, statusCode: 410)).WithTags("chess");

        app.MapGet("/chess/lab/calibration", async (CancellationToken ct) =>
            Results.Json(await ChessCalibration.ReadAsync(ct))).WithTags("chess");

        app.MapGet("/chess/lab/catalog", () =>
        {
            var engines = ChessLabPaths.Catalog.ToDictionary(
                kv => kv.Key,
                kv => new { path = kv.Value.Path, found = kv.Value.Found, source = kv.Value.Source });
            return Results.Json(new
            {
                jobs = new object[]
                {
                    new { kind = "substrate-test", label = "Substrate test (guided vs pure)", @default = new { games = "20", depth = "4", mode = "transition", concurrency = "0" } },
                    new { kind = "ladder", label = "Eval overlay ladder", @default = new { games = "20", depth = "4", maxPlies = "160", concurrency = "0" } },
                    new { kind = "tactics", label = "Tactics solve rate", @default = new { depth = "6" } },
                    new { kind = "review", label = "PGN review triage", @default = new { depth = "4", maxGames = "10" } },
                    new { kind = "cutechess", label = "Laplace vs Stockfish", @default = new { rounds = "10", st = "1", elo = "2000", depth = "0", concurrency = "1", ingest = "true", conductor = "fastchess", affinity = "", stockfishThreads = "", stockfishHashMb = "", stockfishNumaPolicy = "", stockfishSyzygyPath = "" } },
                    new { kind = "player-games-fetch", label = "Ingest player games", @default = new { site = "chesscom", all = "true", max = "1000", ingest = "true" } },
                    new { kind = "player-profile", label = "Acquire and associate player profiles", @default = new { site = "chesscom", ingest = "true" } },
                    new { kind = "fide-search", label = "Search FIDE players", @default = new { limit = "25" } },
                    new { kind = "fide-profile", label = "Ingest FIDE player's linked games", @default = new { site = "auto", all = "false", max = "500", ingest = "true" } },
                    new { kind = "fide-roster", label = "Browse or seed FIDE top players", @default = new { cohort = "open", population = "ranked", limit = "25", site = "auto", everyAccount = "false", all = "false", maxPerPlayer = "200", ingest = "false" } },
                },
                engines,
                connections = ReadConnections(out var connectionError),
                connectionError,
            });
        }).WithTags("chess-lab");

        // The argv a cutechess job would run on this host, built by the same
        // CutechessRunner.BuildArguments the job uses.
        app.MapGet("/chess/lab/cutechess/preview", (
            int? rounds, int? depth, double? st, int? elo, int? concurrency, bool? limitStrength,
            string? stockfishThreads, string? stockfishHashMb, string? stockfishNumaPolicy, string? stockfishSyzygyPath,
            string? conductor, string? affinity, string? laplaceProfile, string? stockfishProfile) =>
        {
            if (rounds is < 1 or > 1000)
                return EndpointJson.BadRequest("invalid_chess_request", "rounds must be between 1 and 1000.");
            if (depth is < 0 or > 20)
                return EndpointJson.BadRequest("invalid_chess_request", "depth must be between 0 and 20.");
            if (st is { } stVal && (!double.IsFinite(stVal) || stVal < 0.05 || stVal > 3600))
                return EndpointJson.BadRequest("invalid_chess_request", "st must be between 0.05 and 3600.");
            if (elo is < 100 or > 4000)
                return EndpointJson.BadRequest("invalid_chess_request", "elo must be between 100 and 4000.");
            if (concurrency is < 1 or > 256)
                return EndpointJson.BadRequest("invalid_chess_request", "concurrency must be between 1 and 256.");

            int concCap = Math.Max(1, Environment.ProcessorCount / 2);
            var options = new CutechessOptions
            {
                Rounds = rounds ?? 10,
                Depth = depth ?? 0,
                SecondsPerMove = st ?? 1,
                StockfishElo = elo ?? 2000,
                StockfishLimitStrength = limitStrength ?? true,
                Concurrency = Math.Clamp(concurrency ?? 1, 1, concCap),
                Conductor = string.IsNullOrWhiteSpace(conductor) ? "fastchess" : conductor.Trim().ToLowerInvariant(),
                Affinity = string.IsNullOrWhiteSpace(affinity) ? null : affinity.Trim(),
                PgnOut = Path.Combine(ChessLabPaths.LabDir, "{job}", "games.pgn"),
                Event = "chess-lab/cutechess/{job}",
            };
            try
            {
                var stockfishConfig = new Dictionary<string, string>
                {
                    ["stockfishThreads"] = stockfishThreads ?? "",
                    ["stockfishHashMb"] = stockfishHashMb ?? "",
                    ["stockfishNumaPolicy"] = stockfishNumaPolicy ?? "",
                    ["stockfishSyzygyPath"] = stockfishSyzygyPath ?? "",
                    ["laplaceProfile"] = laplaceProfile ?? "",
                    ["stockfishProfile"] = stockfishProfile ?? "",
                };
                // the same effective tablebase path the job gives Stockfish
                options = ChessEngineConnections.Select(options.WithStockfishConfiguration(stockfishConfig), stockfishConfig)
                    .WithInstalledSyzygy(stockfishConfig, ChessLabPaths.InstalledSyzygyEnginePath);
                options.ValidateStockfishConfiguration();
            }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }

            var catalog = ChessLabPaths.Catalog.ToDictionary(kv => kv.Key, kv => kv.Value);
            if (options.LaplaceConnection is { } laplaceConnection) catalog["laplaceUci"] = laplaceConnection.Probe;
            if (options.StockfishConnection is { } stockfishConnection) catalog["stockfish"] = stockfishConnection.Probe;
            bool fastchess = options.Conductor == "fastchess";
            var required = new List<(string Name, string Key, string Hint)>
            {
                fastchess ? ("fastchess", "fastchess", "LAPLACE_FASTCHESS") : ("cutechess", "cutechess", "LAPLACE_CUTECHESS"),
                ("stockfish", "stockfish", "LAPLACE_STOCKFISH"),
                ("laplaceUci", "laplaceUci", "publish the API host — laplace-uci ships beside it"),
            };
            if (!fastchess) required.Add(("qt", "qt", "LAPLACE_QT_BIN"));   // fastchess needs no Qt
            var missing = required
                .Where(r => !catalog[r.Key].Found)
                .Select(r => new { name = r.Name, hint = r.Hint, looked = catalog[r.Key].Path, source = catalog[r.Key].Source })
                .ToArray();

            var args = CutechessRunner.BuildArguments(
                options,
                catalog["laplaceUci"].Path ?? "<laplace-uci>",
                catalog["stockfish"].Path ?? "<stockfish>");
            var command = new ChessLabCommandEvent(
                catalog[options.Conductor].Path ?? (fastchess ? "<fastchess>" : "<cutechess-cli>"), args, ChessLabPaths.LabDir);

            return Results.Json(new
            {
                fileName = command.FileName,
                arguments = args,
                commandLine = command.CommandLine,
                workingDirectory = command.WorkingDirectory,
                games = options.Rounds,
                stockfish = new
                {
                    threads = options.StockfishThreads,
                    hashMb = options.StockfishHashMb,
                    numaPolicy = options.StockfishNumaPolicy,
                    syzygyPath = options.StockfishSyzygyPath,
                },
                ready = missing.Length == 0,
                missing,
            });
        }).WithTags("chess-lab");

        // Lab jobs are authorized by the /chess/* tenancy and API-key middleware.
        // Curated external acquisition/linking jobs are strictly admin corpus operations (ingestion.manage).
        app.MapPost("/chess/lab/start", async (HttpContext ctx, LabStartRequest req, ChessLabService lab,
            ITenantResolver resolver, PlatformAuthorization authorization, CancellationToken ct) =>
        {
            if (!Enum.TryParse<ChessLabJobKind>(req.Kind?.Replace("-", ""), ignoreCase: true, out var kind)
                && !TryParseKind(req.Kind, out kind))
                return Results.BadRequest(new { error = $"unknown kind '{req.Kind}'" });
            if (kind == ChessLabJobKind.LichessBot)
                return Results.Conflict(new { error = "managed_service", message = "Use the Lichess service controls; the API must not start a second bot." });
            if (RequiresIngestAuthority(kind) && !await authorization.AllowsAsync(ctx, PlatformPolicy.Ingest, ct))
                return Forbidden("Curated chess corpus ingestion requires ingestion.manage permission.");
            var config = req.Config?.ToDictionary(kv => kv.Key, kv => kv.Value.ToString()) ?? new Dictionary<string, string>();
            try
            {
                ChessLabRunners.ValidateConfig(kind, config);
                if (kind == ChessLabJobKind.PlayerGamesFetch &&
                    string.Equals(config.GetValueOrDefault("linkedOnly")?.Trim(), "true", StringComparison.OrdinalIgnoreCase))
                    await ChessFideLinkStore.ValidateAccountAsync(config.GetValueOrDefault("site", ""),
                        config.GetValueOrDefault("user", ""), config.GetValueOrDefault("fideId", ""), true, ct);
                if (kind == ChessLabJobKind.Cutechess)
                {
                    var options = new CutechessOptions
                    {
                        Conductor = config.GetValueOrDefault("conductor", "fastchess").Trim().ToLowerInvariant(),
                        Affinity = config.GetValueOrDefault("affinity"),
                    }.WithStockfishConfiguration(config);
                    options.ValidateStockfishConfiguration();
                    _ = ChessEngineConnections.Select(options, config);
                }
            }
            catch (ArgumentException ex)
            {
                return EndpointJson.BadRequest("invalid_chess_request", ex.Message);
            }

            var requester = RequestPrincipal(await resolver.ResolveAsync(ctx, ct));
            if (requester is null) return Results.Unauthorized();
            try
            {
                var id = lab.StartJob(kind, config, requester);
                return id is null
                    ? Results.Json(
                        new ErrorResponse(new ErrorBody("rate_limit_error", "chess_lab_busy",
                            "A conflicting Chess Lab job is already running or host capacity has been reached.")),
                        statusCode: StatusCodes.Status429TooManyRequests)
                    : Results.Json(new { jobId = id });
            }
            catch (ArgumentException ex)
            {
                return EndpointJson.BadRequest("invalid_chess_request", ex.Message);
            }
        }).WithTags("chess-lab");

        app.MapPost("/chess/lab/stop/{jobId}", async (HttpContext ctx, string jobId, ChessLabService lab,
            ITenantResolver resolver, CancellationToken ct) =>
            OwnsLabJob(lab.GetJob(jobId), (await resolver.ResolveAsync(ctx, ct)).TenantId)
                ? Results.Json(new { stopped = lab.StopJob(jobId) }) : Results.NotFound()).WithTags("chess-lab");

        app.MapGet("/chess/lab/jobs", async (HttpContext ctx, ChessLabService lab, ITenantResolver resolver, CancellationToken ct) =>
        {
            var tenant = await resolver.ResolveAsync(ctx, ct);
            return Results.Json(lab.ListJobs().Where(job => OwnsLabJob(job, tenant.TenantId)));
        }).WithTags("chess-lab");

        app.MapGet("/chess/lab/jobs/{jobId}", async (HttpContext ctx, string jobId, ChessLabService lab,
            ITenantResolver resolver, CancellationToken ct) =>
        {
            var job = lab.GetJob(jobId);
            return OwnsLabJob(job, (await resolver.ResolveAsync(ctx, ct)).TenantId) ? Results.Json(job) : Results.NotFound();
        }).WithTags("chess-lab");

        app.MapGet("/chess/lab/jobs/{jobId}/events", async (HttpContext ctx, string jobId, long? after, ChessLabService lab, ITenantResolver resolver, CancellationToken ct) =>
        {
            if (!OwnsLabJob(lab.GetJob(jobId), (await resolver.ResolveAsync(ctx, ct)).TenantId)) { ctx.Response.StatusCode = 404; return; }
            var events = lab.Events(jobId);
            if (events is null) { ctx.Response.StatusCode = 404; return; }

            long lastSeen = 0;
            if (after is { } afterSeq)
            {
                lastSeen = Math.Max(0, afterSeq);
            }
            else if (ctx.Request.Headers.TryGetValue("Last-Event-ID", out var headerValues)
                     && long.TryParse(headerValues.FirstOrDefault()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long headerSeq))
            {
                lastSeen = Math.Max(0, headerSeq);
            }

            ctx.Response.Headers.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-cache";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";
            await foreach (var item in events.ReadAsync(lastSeen, ct))
            {
                // camelCase, matching Results.Json elsewhere.
                var json = JsonSerializer.Serialize(item.Event, item.Event.GetType(), LabEventJson);
                await ctx.Response.WriteAsync($"id: {item.Seq}\ndata: {json}\n\n", ct);
                await ctx.Response.Body.FlushAsync(ct);
            }
        }).WithTags("chess-lab");

        // The raw process transcript, a separate stream from /events: it replays the ring
        // to late viewers and serves any number of them. `after` is the last seq a client
        // rendered; the stream resumes from the next line the ring still holds.
        app.MapGet("/chess/lab/jobs/{jobId}/terminal", async (
            HttpContext ctx, string jobId, long? after, ChessLabService lab, ITenantResolver resolver, CancellationToken ct) =>
        {
            if (!OwnsLabJob(lab.GetJob(jobId), (await resolver.ResolveAsync(ctx, ct)).TenantId)) { ctx.Response.StatusCode = 404; return; }
            var terminal = lab.Terminal(jobId);
            if (terminal is null) { ctx.Response.StatusCode = 404; return; }
            ctx.Response.Headers.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-cache";
            // Disables proxy buffering of the event stream.
            ctx.Response.Headers["X-Accel-Buffering"] = "no";
            await foreach (var line in terminal.ReadAsync(after ?? -1, ct))
            {
                await ctx.Response.WriteAsync($"data: {JsonSerializer.Serialize(line, LabEventJson)}\n\n", ct);
                await ctx.Response.Body.FlushAsync(ct);
            }
        }).WithTags("chess-lab");

        app.MapGet("/chess/lab/jobs/{jobId}/terminal.txt", async (HttpContext ctx, string jobId, ChessLabService lab,
            ITenantResolver resolver, CancellationToken ct) =>
        {
            if (!OwnsLabJob(lab.GetJob(jobId), (await resolver.ResolveAsync(ctx, ct)).TenantId)) return Results.NotFound();
            // The on-disk transcript is complete; the in-memory ring is bounded.
            if (lab.GetJob(jobId)?.Artifacts.TryGetValue("transcript.log", out var file) == true
                && File.Exists(file))
                return Results.File(file, "text/plain; charset=utf-8", $"{jobId}-transcript.log");

            var terminal = lab.Terminal(jobId);
            if (terminal is null) return Results.NotFound();
            var sb = new System.Text.StringBuilder();
            foreach (var line in terminal.Snapshot()) sb.AppendLine(ChessLabTerminal.Format(line));
            return Results.Text(sb.ToString(), "text/plain; charset=utf-8");
        }).WithTags("chess-lab");

        app.MapGet("/chess/lab/jobs/{jobId}/artifact/{name}", async (HttpContext ctx, string jobId, string name, ChessLabService lab,
            ITenantResolver resolver, CancellationToken ct) =>
        {
            var job = lab.GetJob(jobId);
            if (!OwnsLabJob(job, (await resolver.ResolveAsync(ctx, ct)).TenantId)) return Results.NotFound();
            if (job is null || !job.Artifacts.TryGetValue(name, out var path) || !File.Exists(path))
                return Results.NotFound();
            // Content type follows the artifact's extension.
            var contentType = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".pgn" => "application/x-chess-pgn",
                ".json" => "application/json; charset=utf-8",
                ".log" or ".txt" => "text/plain; charset=utf-8",
                _ => "application/octet-stream",
            };
            return Results.File(path, contentType, name);
        }).WithTags("chess-lab");

        app.MapPost("/chess/lab/jobs/{jobId}/ingest", async (HttpContext ctx, string jobId,
            ChessLabService lab, ITenantResolver resolver, CancellationToken ct) =>
        {
            var job = lab.GetJob(jobId);
            if (!OwnsLabJob(job, (await resolver.ResolveAsync(ctx, ct)).TenantId)) return Results.NotFound();
            if (job is null || !job.Artifacts.TryGetValue("games.pgn", out var path) || !File.Exists(path))
                return Results.NotFound(new { error = "no games.pgn artifact" });
            if (job.State is ChessLabJobState.Pending or ChessLabJobState.Running)
                return Results.Conflict(new { error = "the retained PGN is still being written" });
            if (RequiresIngestAuthority(job.Kind))
                return Results.Conflict(new { error = "Use the provider import to preserve the source and witness of these games." });
            var result = await lab.IngestArtifactAsync(jobId, ct);
            return result is null ? Results.NotFound(new { error = "retained job is no longer available" })
                : Results.Json(result);
        }).WithTags("chess-lab");

        app.MapPost("/v1/admin/chess/fide-link", async (
            HttpContext ctx,
            PlatformAuthorization authorization,
            CancellationToken ct) =>
        {
            ctx.Response.Headers.CacheControl = "private, no-store";
            if (!await authorization.AllowsAsync(ctx, PlatformPolicy.Ingest, ct))
                return Forbidden("Linking chess players to FIDE identities requires ingestion.manage permission.");

            var request = await EndpointJson.ReadJsonAsync<AdminChessFideLinkRequest>(ctx.Request, ct);
            if (request is null)
                return EndpointJson.BadRequest("invalid_json", "Request body must be valid JSON with 'fide_id', 'provider', and 'username'.");

            ChessFideLinkWriteResult written;
            try
            {
                written = await ChessFideLinkStore.UpsertAsync(
                    request.FideId,
                    request.Provider,
                    request.Username,
                    ct: ct).ConfigureAwait(false);
            }
            catch (ArgumentException ex)
            {
                return EndpointJson.BadRequest("invalid_chess_fide_link", ex.Message);
            }

            try
            {
                var witnesser = ctx.RequestServices.GetService<IChessFideLinkWitnesser>();
                if (witnesser is not null)
                {
                    await witnesser.WitnessAsync(written.RootDirectory, written.FilePath, ct).ConfigureAwait(false);
                }
                else
                {
                    await ctx.RequestServices.GetRequiredService<EngineRuntimeService>().Native.PublishAsync(
                        new(written.RootDirectory, written.FilePath, DeclaredSource: ChessGameRecorder.CuratedFideLinksSource),
                        ct).ConfigureAwait(false);
                }
            }
            catch (InvalidOperationException ex)
            {
                return EndpointJson.ServiceUnavailable("fide_link_not_witnessed", ex.Message);
            }

            return Results.Json(new
            {
                ok = true,
                fide_id = written.FideId,
                provider = written.Provider,
                username = written.Username,
                path = written.FilePath,
                witness = ChessGameRecorder.CuratedFideLinkWitness,
                trust_class = ChessGameRecorder.CuratedFideLinkTrustClass,
            });
        }).WithTags("admin", "chess");
    }

    internal static bool RequiresIngestAuthority(ChessLabJobKind kind) => kind is
        ChessLabJobKind.PlayerGamesFetch
        or ChessLabJobKind.PlayerProfile
        or ChessLabJobKind.FideProfile
        or ChessLabJobKind.FideRoster;

    private static IResult Forbidden(string message) => Results.Json(
        new ErrorResponse(new ErrorBody("authorization_error", "platform_permission_required", message)),
        statusCode: StatusCodes.Status403Forbidden);

    internal static bool OwnsPlaySession(PlaySession? session, OperationPrincipal? requester) =>
        requester is not null && session?.Requester == requester;

    private static async Task<IResult> WithPlaySession(HttpContext context, Guid sessionId,
        ChessRuntimeService runtime, ITenantResolver resolver, Func<Task<IResult>> action, CancellationToken ct,
        string? expectedFen = null, bool finish = false)
    {
        var requester = RequestPrincipal(await resolver.ResolveAsync(context, ct));
        if (requester is null) return Results.Unauthorized();
        var operation = ChessPlayOperation.Read(sessionId);
        if (operation?.Requester != requester) return Results.NotFound();
        if (finish && operation.State == "completed")
            return Results.Json(new { finished = true, operation });
        if (operation.State != "ongoing" && !(finish && operation.CanRetryRecording))
            return Results.Conflict(new { error = "play_not_ongoing", operation });
        var live = await runtime.GetAsync(ct);
        var session = live.GetPlaySession(sessionId, resumeRecording: finish);
        if (!OwnsPlaySession(session, requester)) return Results.NotFound();
        await session!.Gate.WaitAsync(ct);
        try
        {
            operation = ChessPlayOperation.Read(sessionId);
            if (finish && operation?.State == "completed")
                return Results.Json(new { finished = true, operation });
            if (operation?.State != "ongoing" && !(finish && operation?.CanRetryRecording == true))
                return Results.Conflict(new { error = "play_not_ongoing", operation });
            if (!ReferenceEquals(live.GetPlaySession(sessionId, resumeRecording: finish), session)) return Results.NotFound();
            if (expectedFen is not null && session.State?.Board.ToFen() != expectedFen)
                return Results.Conflict(new { error = "play_position_changed", operation = ChessPlayOperation.Read(sessionId) });
            return await action();
        }
        finally { session.Gate.Release(); }
    }

    internal static bool OwnsLabJob(ChessLabJob? job, string tenantId) =>
        !string.IsNullOrWhiteSpace(tenantId) && job?.Requester is { } requester
        && string.Equals(requester.TenantId, tenantId, StringComparison.Ordinal);

    internal static OperationPrincipal? RequestPrincipal(TenantContext tenant) => string.IsNullOrWhiteSpace(tenant.TenantId) ? null : tenant.AuthKind switch
    {
        "browser" when tenant.Claims.TryGetValue("user_id", out var user) && !string.IsNullOrWhiteSpace(user)
            => new(tenant.TenantId, user, "browser", tenant.Claims.GetValueOrDefault("provider")),
        "api_key" when tenant.Claims.TryGetValue("key_prefix", out var key) && !string.IsNullOrWhiteSpace(key)
            => new(tenant.TenantId, key, "api_key"),
        "dev" => new(tenant.TenantId, tenant.TenantId, "dev"),
        _ => null,
    };

    private static object[] ReadConnections(out string? error)
    {
        try
        {
            error = null;
            return ChessEngineConnections.Read().Select(p => (object)new
            {
                p.Id, p.Label, p.Implementation, p.Environment, p.Knowledge, p.Host,
            }).ToArray();
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return [];
        }
    }

    private static bool TryParseKind(string? kind, out ChessLabJobKind parsed) => kind?.ToLowerInvariant() switch
    {
        "substrate-test" or "substratetest" => (parsed = ChessLabJobKind.SubstrateTest) == ChessLabJobKind.SubstrateTest,
        "ladder" => (parsed = ChessLabJobKind.Ladder) == ChessLabJobKind.Ladder,
        "tactics" => (parsed = ChessLabJobKind.Tactics) == ChessLabJobKind.Tactics,
        "review" => (parsed = ChessLabJobKind.Review) == ChessLabJobKind.Review,
        "cutechess" => (parsed = ChessLabJobKind.Cutechess) == ChessLabJobKind.Cutechess,
        "lichess-bot" or "lichessbot" => (parsed = ChessLabJobKind.LichessBot) == ChessLabJobKind.LichessBot,
        "player-games-fetch" or "playergamesfetch" or "lichess-fetch" or "lichessfetch"
            => (parsed = ChessLabJobKind.PlayerGamesFetch) == ChessLabJobKind.PlayerGamesFetch,
        "player-profile" or "playerprofile" => (parsed = ChessLabJobKind.PlayerProfile) == ChessLabJobKind.PlayerProfile,
        "fide-search" or "fidesearch" => (parsed = ChessLabJobKind.FideSearch) == ChessLabJobKind.FideSearch,
        "fide-profile" or "fideprofile" => (parsed = ChessLabJobKind.FideProfile) == ChessLabJobKind.FideProfile,
        "fide-roster" or "fideroster" => (parsed = ChessLabJobKind.FideRoster) == ChessLabJobKind.FideRoster,
        _ => (parsed = default) == default && false,
    };

    private static async Task<IResult> WithChessValidation(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (ArgumentException ex)
        {
            string code = ex.ParamName switch
            {
                "fen" or "startFen" => "invalid_fen",
                "moves" => "invalid_chess_move",
                "status" => "invalid_chess_status",
                _ => "invalid_chess_request",
            };
            return EndpointJson.BadRequest(code, ex.Message);
        }
        catch (FormatException ex)
        {
            return EndpointJson.BadRequest("invalid_fen", ex.Message);
        }
    }

    internal static bool ValidChessPage(int? limit, int? offset, int? opponents = null) =>
        limit is not (< 1 or > 200) && offset is not < 0 && opponents is not (< 0 or > 200);

    internal static bool ValidAuditLimit(int? limit) => limit is not (< 1 or > 100);

    private static void MapChessDbEndpoints(WebApplication app)
    {
        static bool IsId(string? id) => id is { Length: 32 } && id.All(Uri.IsHexDigit);
        static IResult InvalidPage() =>
            Results.BadRequest(new { error = "limit must be 1..200, offset nonnegative and opponents 0..200" });
        static IResult NativeAnswer(Laplace.Engine.Core.ChessDocument document) =>
            Results.Json(document.Body, statusCode: document.Status);

        app.MapGet("/chess/db/position", async (string? fen, NativeChessReaderService native, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(fen) || fen.Length > 128)
                return Results.BadRequest(new { error = "fen: a FEN, up to 128 characters" });
            return NativeAnswer(await native.ReadAsync("chess_position", new { fen = fen.Trim() }, ct));
        }).WithTags("chess");

        app.MapGet("/chess/db/tablebase", async (string? fen, NativeChessReaderService native, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(fen) || fen.Length > 128)
                return Results.BadRequest(new { error = "fen: a FEN, up to 128 characters" });
            return NativeAnswer(await native.ReadAsync("chess_tablebase", new { fen = fen.Trim() }, ct));
        }).WithTags("chess");

        app.MapPost("/chess/db/game-openings", async (JsonElement body, NativeChessReaderService native, CancellationToken ct) =>
        {
            if (body.ValueKind != JsonValueKind.Object)
                return Results.BadRequest(new { error = "a JSON object: { pgn } or { line } or { pgns: [...] } or { lines: [...] }" });
            if (body.TryGetProperty("lines", out var lines))
            {
                if (lines.ValueKind != JsonValueKind.Array || lines.GetArrayLength() > 512
                    || lines.EnumerateArray().Any(l => l.ValueKind != JsonValueKind.String || !IsId(l.GetString())))
                    return Results.BadRequest(new { error = "lines: up to 512 32-hex line IDs" });
                return NativeAnswer(await native.ReadAsync("chess_game_openings",
                    new { lines = lines.EnumerateArray().Select(l => l.GetString()!.ToLowerInvariant()).ToArray() }, ct));
            }
            if (body.TryGetProperty("pgns", out var pgns))
            {
                if (pgns.ValueKind != JsonValueKind.Array || pgns.GetArrayLength() > 512
                    || pgns.EnumerateArray().Any(p => p.ValueKind != JsonValueKind.String || p.GetString()!.Length > 65536))
                    return Results.BadRequest(new { error = "pgns: up to 512 PGN strings" });
                return NativeAnswer(await native.ReadAsync("chess_game_openings",
                    new { pgns = pgns.EnumerateArray().Select(p => p.GetString()).ToArray() }, ct));
            }
            if (body.TryGetProperty("pgn", out var pgn))
            {
                if (pgn.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(pgn.GetString()) || pgn.GetString()!.Length > 65536)
                    return Results.BadRequest(new { error = "pgn: a PGN string" });
                return NativeAnswer(await native.ReadAsync("chess_game_openings", new { pgn = pgn.GetString() }, ct));
            }
            if (body.TryGetProperty("line", out var line) && line.ValueKind == JsonValueKind.String && IsId(line.GetString()))
                return NativeAnswer(await native.ReadAsync("chess_game_openings", new { line = line.GetString()!.ToLowerInvariant() }, ct));
            return Results.BadRequest(new { error = "{ pgn } or { line } or { pgns: [...] } or { lines: [...] }" });
        }).WithTags("chess");

        app.MapGet("/chess/db/players", async (string? search, int? limit, int? offset, NativeChessReaderService native, CancellationToken ct) =>
        {
            var q = (search ?? "").Trim();
            if (q.Length > 200)
                return Results.BadRequest(new { error = "search: up to 200 characters" });
            if (!ValidChessPage(limit, offset)) return InvalidPage();
            return NativeAnswer(await native.ReadAsync("chess_players",
                new { search = q, limit = limit ?? 25, offset = offset ?? 0 }, ct));
        }).WithTags("chess");

        app.MapGet("/chess/db/player", async (string? name, int? limit, int? offset, int? opponents, NativeChessReaderService native, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 400)
                return Results.BadRequest(new { error = "name: as a White or Black tag writes it, up to 400 characters" });
            if (!ValidChessPage(limit, offset, opponents)) return InvalidPage();
            return NativeAnswer(await native.ReadAsync("chess_player",
                new { name, limit = limit ?? 25, offset = offset ?? 0, opponents = opponents ?? 25 }, ct));
        }).WithTags("chess");

        app.MapGet("/chess/db/games", async (string? witness, int? limit, int? offset, NativeChessReaderService native, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(witness) || witness.Length > 200)
                return Results.BadRequest(new { error = "witness: a source's witness, as its recipe names it" });
            if (!ValidChessPage(limit, offset)) return InvalidPage();
            return NativeAnswer(await native.ReadAsync("chess_games",
                new { witness = witness.Trim(), limit = limit ?? 25, offset = offset ?? 0 }, ct));
        }).WithTags("chess");

        app.MapGet("/chess/db/fide/leaders", async (string? cohort, string? title, int? limit, CancellationToken ct) =>
        {
            string normCohort = string.IsNullOrWhiteSpace(cohort) ? "open" : cohort.Trim().ToLowerInvariant();
            if (!ChessGameFetcher.FideCohorts.Contains(normCohort))
                return Results.BadRequest(new { error = $"Unknown FIDE cohort '{normCohort}'." });
            int lim = Math.Clamp(limit ?? 50, 1, 200);
            string? normTitle = string.IsNullOrWhiteSpace(title) ? null : title.Trim().ToUpperInvariant();
            var candidates = await FideRatingList.TopByTitleAsync(normCohort, normTitle, lim, ct);
            var links = await ChessFideLinkStore.ReadAllByFideIdAsync(ct: ct);
            return Results.Json(new
            {
                cohort = normCohort,
                title = normTitle,
                items = candidates.Select(c =>
                {
                    links.TryGetValue(c.FideId, out var link);
                    return new
                    {
                        rank = c.Rank,
                        fide_id = c.FideId,
                        name = c.Name,
                        title = c.Title,
                        federation = c.Federation,
                        standard = c.Standard > 0 ? (int?)c.Standard : null,
                        rapid = c.Rapid > 0 ? (int?)c.Rapid : null,
                        blitz = c.Blitz > 0 ? (int?)c.Blitz : null,
                        birth_year = c.BirthYear > 0 ? (int?)c.BirthYear : null,
                        chesscom = link?.ChessCom,
                        lichess = link?.Lichess,
                    };
                }).ToArray(),
            });
        }).WithTags("chess");

        app.MapGet("/chess/db/fide/search", async (string? q, int? limit, CancellationToken ct) =>
        {
            string query = (q ?? "").Trim();
            if (query.Length < 2 || query.Length > 120)
                return Results.BadRequest(new { error = "q: player name or FIDE ID (2-120 chars)" });
            if (limit is <= 0) return Results.BadRequest(new { error = "Use a positive candidate count." });
            int lim = limit ?? 15;
            IReadOnlyList<FidePlayerCandidate> candidates;
            try
            {
                candidates = query.Length is >= 4 and <= 12 && query.All(char.IsAsciiDigit)
                    ? [await FideRatingList.FindByIdAsync(query, ct)]
                    : await FideRatingList.SearchAsync(query, lim, ct);
            }
            catch (InvalidDataException)
            {
                candidates = [];
            }
            var links = await ChessFideLinkStore.ReadAllByFideIdAsync(ct: ct);
            return Results.Json(new
            {
                query,
                items = candidates.Select(c =>
                {
                    links.TryGetValue(c.FideId, out var link);
                    return new
                    {
                        fide_id = c.FideId,
                        name = c.Name,
                        title = c.Title,
                        federation = c.Federation,
                        standard = c.Standard > 0 ? (int?)c.Standard : null,
                        rapid = c.Rapid > 0 ? (int?)c.Rapid : null,
                        blitz = c.Blitz > 0 ? (int?)c.Blitz : null,
                        birth_year = c.BirthYear > 0 ? (int?)c.BirthYear : null,
                        chesscom = link?.ChessCom,
                        lichess = link?.Lichess,
                    };
                }).ToArray(),
            });
        }).WithTags("chess");

        app.MapGet("/chess/db/game", async (string? id, NativeChessReaderService native, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(id) || !IsId(id))
                return Results.BadRequest(new { error = "id: a record's 32-digit ID" });
            return NativeAnswer(await native.ReadAsync("chess_game", new { id = id.ToLowerInvariant() }, ct));
        }).WithTags("chess");

        app.MapGet("/chess/db/game/audit", async (string? id, NativeChessReaderService native, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(id) || !IsId(id))
                return Results.BadRequest(new { error = "id: a record's 32-digit ID" });
            return NativeAnswer(await native.ReadAsync("chess_game_audit", new { id = id.ToLowerInvariant() }, ct));
        }).WithTags("chess");

        app.MapGet("/chess/db/player/audit", async (string? name, int? limit, NativeChessReaderService native, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 400)
                return Results.BadRequest(new { error = "name: player handle or FIDE ID, up to 400 characters" });
            if (!ValidAuditLimit(limit)) return Results.BadRequest(new { error = "limit must be 1..100" });
            return NativeAnswer(await native.ReadAsync("chess_player_audit",
                new { name, limit = limit ?? 25 }, ct));
        }).WithTags("chess");
    }

    private sealed record FenRequest(string Fen);
    private sealed record MoveRequest(string Fen, string Uci, string[]? Moves);
    private sealed record EvalRequest(string Fen, int? Depth, bool? Substrate);
    private sealed record ExploreRequest(string Fen, int? Limit);
    private sealed record BestMoveRequest(string Fen, double? Temperature, int? Depth, bool? Substrate, string[]? Moves);
    private sealed record LabStartRequest(string? Kind, Dictionary<string, JsonElement>? Config);
    private sealed record LichessStartRequest(int? Depth = null, int? MaxConcurrent = null, bool? Substrate = null, string[]? Speeds = null);
    private sealed record PlayStartRequest(bool? Record, string[]? Moves, string? StartFen = null, string? Fen = null, string? Variant = null);
    private sealed record PlayMoveRequest(Guid SessionId, string Fen, string Uci);
    private sealed record PlayBestMoveRequest(Guid SessionId, string Fen, int? Depth, bool? Substrate);
    private sealed record PlayFinishRequest(Guid SessionId, string? Status, bool? Adjudicated);
    private sealed record AdminChessFideLinkRequest(
        [property: JsonPropertyName("fide_id")] string? FideId,
        [property: JsonPropertyName("provider")] string? Provider,
        [property: JsonPropertyName("username")] string? Username);
}
