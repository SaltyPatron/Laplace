using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Laplace.Api.Contracts;
using Laplace.Data;
using Laplace.Endpoints.OpenAICompat.Auth;
using Laplace.Engine.Core;
using Laplace.Ops;

namespace Laplace.Endpoints.OpenAICompat;

internal static partial class IngestAdminEndpoints
{
    private static void MapIngestEstateEndpoints(this WebApplication app, RecipeStudioService studio)
    {
        // ---- Wikidata Catalog & ID-Addressable Cartridges -----------------

        app.MapGet("/v1/admin/ingest/wikidata/cartridges", async (HttpContext http, PlatformAuthorization authorization, CancellationToken ct) =>
        {
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Read, ct))
                return Forbidden("Reading Wikidata cartridges requires platform.read permission.");

            var estate = studio.GetEstate();
            var dataDir = estate.DataDir;
            var catalogPath = ResolveWikidataFile("wikidata_cartridges.json");
            var scriptPath = ResolveWikidataFile("wikidata_cartridge.py");
            var dumpPath = ResolveWikidataDump(dataDir);
            var rows = new JsonArray();

            if (!string.IsNullOrWhiteSpace(catalogPath) && File.Exists(catalogPath))
            {
                using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(catalogPath, ct));
                if (doc.RootElement.TryGetProperty("cartridges", out var carts) && carts.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in carts.EnumerateObject())
                    {
                        var cid = prop.Name;
                        var el = prop.Value;
                        string? stageDir = !string.IsNullOrWhiteSpace(dataDir) ? ResolveCartridgeStageDir(dataDir, cid) : null;
                        int stagedFiles = 0;
                        if (!string.IsNullOrWhiteSpace(stageDir) && Directory.Exists(stageDir))
                            stagedFiles = Directory.EnumerateFiles(stageDir, "*", SearchOption.AllDirectories).Count();

                        bool emitFormulas = el.TryGetProperty("emit_formulas", out var ef) && ef.GetBoolean();
                        bool emitFideLinks = el.TryGetProperty("emit_fide_links", out var efl) && efl.GetBoolean();
                        string? dedicatedSource = estate.Sources.FirstOrDefault(s =>
                            string.Equals(s.Name, $"wikidata-{cid}", StringComparison.OrdinalIgnoreCase))?.Name;
                        string ingestSource = dedicatedSource
                            ?? (cid == "catalog" ? "wikidata-catalog"
                                : cid == "mathematics" || emitFormulas ? "wikidata-math"
                                : "wikidata-catalog");

                        rows.Add(new JsonObject
                        {
                            ["id"] = cid,
                            ["description"] = el.TryGetProperty("description", out var desc) ? desc.GetString() : "",
                            ["emit_formulas"] = emitFormulas,
                            ["emit_fide_links"] = emitFideLinks,
                            ["include_all_properties"] = el.TryGetProperty("include_all_properties", out var iap) && iap.GetBoolean(),
                            ["closure_hops"] = el.TryGetProperty("closure_hops", out var ch) ? ch.GetInt32() : 0,
                            ["property_selectors"] = el.TryGetProperty("property_selectors", out var ps) ? JsonNode.Parse(ps.GetRawText()) : new JsonArray(),
                            ["class_selectors"] = el.TryGetProperty("class_selectors", out var cs) ? JsonNode.Parse(cs.GetRawText()) : new JsonArray(),
                            ["sparql_selectors"] = el.TryGetProperty("sparql_selectors", out var ss) ? JsonNode.Parse(ss.GetRawText()) : new JsonArray(),
                            ["seed_ids"] = el.TryGetProperty("seed_ids", out var si) ? JsonNode.Parse(si.GetRawText()) : new JsonArray(),
                            ["staged_on_disk"] = stagedFiles > 0,
                            ["staged_path"] = stageDir,
                            ["staged_files"] = stagedFiles,
                            ["ingest_source"] = ingestSource,
                        });
                    }
                }
            }

            return Results.Json(new JsonObject
            {
                ["object"] = "list",
                ["catalog_path"] = catalogPath,
                ["extractor_available"] = !string.IsNullOrWhiteSpace(scriptPath),
                ["data_dir"] = dataDir,
                ["dump_present"] = !string.IsNullOrWhiteSpace(dumpPath),
                ["dump_path"] = dumpPath,
                ["cartridges"] = rows,
            });
        }).WithTags("admin");

        app.MapPost("/v1/admin/ingest/wikidata/extract", async (HttpContext http, PlatformAuthorization authorization, IngestQueueService queue, CancellationToken ct) =>
        {
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Ingest, ct))
                return Forbidden("Extracting Wikidata cartridges requires ingestion.manage permission.");

            var request = await EndpointJson.ReadJsonAsync<WikidataExtractRequest>(http.Request, ct);
            if (request is null)
                return EndpointJson.BadRequest("invalid_json", "Request body must be valid JSON with 'cartridge' or 'qids'.");

            var scriptPath = ResolveWikidataFile("wikidata_cartridge.py");
            var catalogPath = ResolveWikidataFile("wikidata_cartridges.json");
            if (string.IsNullOrWhiteSpace(scriptPath) || string.IsNullOrWhiteSpace(catalogPath))
                return EndpointJson.ServiceUnavailable("wikidata_extractor_unavailable", "wikidata_cartridge.py or wikidata_cartridges.json is not installed on this host.");

            var dataDir = studio.GetEstate().DataDir;
            if (string.IsNullOrWhiteSpace(dataDir))
                return EndpointJson.ServiceUnavailable("data_dir_unavailable", "LAPLACE_DATA is not configured on this host.");

            string? cartridge = string.IsNullOrWhiteSpace(request.Cartridge) ? null : request.Cartridge.Trim();
            string[] qids = (request.Qids ?? []).Select(static q => q.Trim().ToUpperInvariant()).Where(static q => q.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
            if (cartridge is null && qids.Length == 0)
                return EndpointJson.BadRequest("invalid_wikidata_request", "Supply either a named 'cartridge' or one or more Wikidata 'qids' (e.g. Q187235).");
            if (qids.Length > 256)
                return EndpointJson.BadRequest("invalid_wikidata_request", "At most 256 custom Wikidata IDs may be extracted per request.");
            foreach (var qid in qids)
            {
                if (!WikidataIdRegex.IsMatch(qid))
                    return EndpointJson.BadRequest("invalid_wikidata_id", $"Invalid Wikidata identifier '{qid}'. Expected Q<digits> or P<digits>.");
            }
            bool cartridgeEmitsFormulas = false;
            bool cartridgeEmitsFideLinks = false;
            if (cartridge is not null)
            {
                using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(catalogPath, ct));
                if (!doc.RootElement.TryGetProperty("cartridges", out var carts) || !carts.TryGetProperty(cartridge, out var cartEl))
                    return EndpointJson.BadRequest("unknown_wikidata_cartridge", $"Unknown Wikidata cartridge '{cartridge}'.");
                cartridgeEmitsFormulas = cartEl.TryGetProperty("emit_formulas", out var ef) && ef.GetBoolean();
                cartridgeEmitsFideLinks = cartEl.TryGetProperty("emit_fide_links", out var efl) && efl.GetBoolean();
            }

            string targetName = cartridge ?? (string.IsNullOrWhiteSpace(request.SourceName) ? "custom-" + qids[0].ToLowerInvariant() : Regex.Replace(request.SourceName.Trim().ToLowerInvariant(), @"[^a-z0-9_-]", "-"));
            string outDir = cartridge is not null ? ResolveCartridgeStageDir(dataDir, cartridge) : Path.Combine(dataDir, "Wikidata", "cartridges", targetName);
            try
            {
                Directory.CreateDirectory(outDir);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                return Results.Json(new JsonObject
                {
                    ["error"] = new JsonObject
                    {
                        ["code"] = "data_dir_not_writable",
                        ["message"] = $"Cannot write Wikidata cartridge directory '{outDir}': {ex.Message}",
                    }
                }, statusCode: 500);
            }

            var psi = new ProcessStartInfo(ResolvePythonExecutable())
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            psi.ArgumentList.Add("-u");
            psi.ArgumentList.Add(scriptPath);
            if (cartridge is not null)
            {
                psi.ArgumentList.Add("--cartridge");
                psi.ArgumentList.Add(cartridge);
            }
            if (qids.Length > 0)
            {
                psi.ArgumentList.Add("--ids");
                psi.ArgumentList.Add(string.Join(",", qids));
            }
            psi.ArgumentList.Add("--out");
            psi.ArgumentList.Add(outDir);
            string? fideLinksOut = null;
            if (cartridgeEmitsFideLinks)
            {
                fideLinksOut = Path.Combine(dataDir, "Games", "Chess", "fide", "links", "wikidata-fide-links.json");
                psi.ArgumentList.Add("--fide-links-out");
                psi.ArgumentList.Add(fideLinksOut);
            }
            var dumpPath = ResolveWikidataDump(dataDir);
            if (!string.IsNullOrWhiteSpace(dumpPath))
            {
                psi.ArgumentList.Add("--dump");
                psi.ArgumentList.Add(dumpPath);
            }
            else
            {
                psi.ArgumentList.Add("--online");
            }

            string jobLabel = cartridge is not null ? $"wikidata-extract:{cartridge}" : $"wikidata-extract:{targetName}";
            Func<IngestProcessRunner.CompletionReceipt, IReadOnlyList<IngestQueueService.EnqueueItemSpec>>? onSuccessChain = null;
            if (request.StartIngest)
            {
                var estateSources = studio.GetEstate().Sources;
                string? dedicatedSource = cartridge is not null
                    ? estateSources.FirstOrDefault(s => string.Equals(s.Name, $"wikidata-{cartridge}", StringComparison.OrdinalIgnoreCase))?.Name
                    : null;
                var ingestSource = dedicatedSource
                    ?? (cartridge == "catalog" ? "wikidata-catalog"
                        : cartridge == "mathematics" || cartridgeEmitsFormulas ? "wikidata-math"
                        : "wikidata-catalog");
                onSuccessChain = _ =>
                {
                    var followUps = new List<IngestQueueService.EnqueueItemSpec>
                    {
                        new("source", ingestSource, outDir),
                    };
                    if (fideLinksOut is not null && File.Exists(fideLinksOut))
                        followUps.Add(new("source", "fide-links", fideLinksOut));
                    return followUps;
                };
            }

            var enqueued = await queue.EnqueueAsync(
                [new IngestQueueService.EnqueueItemSpec("wikidata_extract", jobLabel, outDir, null, request.StartIngest, psi, onSuccessChain)],
                canonicalOrder: false, allowDuplicate: false, insertAtFront: false, ct);
            var item = enqueued.Items.FirstOrDefault() ?? enqueued.Deduplicated[0];
            bool startedNow = item.Status == "running";

            return Results.Json(new JsonObject
            {
                ["object"] = "wikidata.extract",
                ["ok"] = true,
                ["status"] = startedNow ? "started" : "queued",
                ["queue_id"] = item.QueueId.ToString("D"),
                ["pid"] = item.Pid ?? 0,
                ["process_run_id"] = item.ProcessRunId?.ToString("D"),
                ["started_at"] = (item.StartedAt ?? item.CreatedAt).ToString("O"),
                ["cartridge"] = cartridge,
                ["qids"] = new JsonArray(qids.Select(static q => (JsonNode)JsonValue.Create(q)!).ToArray()),
                ["output_dir"] = outDir,
                ["mode"] = !string.IsNullOrWhiteSpace(dumpPath) ? "local_dump" : "online_api",
                ["start_ingest"] = request.StartIngest,
                ["note"] = startedNow
                    ? (request.StartIngest
                        ? "Wikidata cartridge extraction started; ingestion will run next in the sequential queue once extraction succeeds."
                        : "Wikidata cartridge extraction started. Follow live job output below and refresh cartridges when complete.")
                    : "Wikidata cartridge extraction added to the sequential ingest queue.",
            });
        }).WithTags("admin").Accepts<WikidataExtractRequest>("application/json");

        // ---- Corpus Estate Manager ----------------------------------------

        app.MapGet("/v1/admin/ingest/estate", async (HttpContext http, PlatformAuthorization authorization, CancellationToken ct) =>
        {
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Read, ct))
                return Forbidden("Reading the corpus estate requires platform.read permission.");
            return Results.Ok(studio.GetEstate());
        }).WithTags("admin");

        app.MapPost("/v1/admin/ingest/fetch", async (HttpContext http, PlatformAuthorization authorization, IngestQueueService queue, CancellationToken ct) =>
        {
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Ingest, ct))
                return Forbidden("Fetching a declared dataset requires ingestion.manage permission.");

            var request = await EndpointJson.ReadJsonAsync<SourceFetchRequest>(http.Request, ct);
            if (request is null || string.IsNullOrWhiteSpace(request.Source))
                return EndpointJson.BadRequest("invalid_json", "Request body must be valid JSON with a 'source' field.");

            var opsDir = RecipeStudioService.ResolveOperationsDir();
            if (string.IsNullOrWhiteSpace(opsDir))
                return EndpointJson.ServiceUnavailable("operations_unavailable", "Laplace-Operations (data.tsv) is not available on this host.");

            var estate = studio.GetEstate();
            var dataDir = estate.DataDir;
            if (string.IsNullOrWhiteSpace(dataDir))
                return EndpointJson.ServiceUnavailable("data_dir_unavailable", "LAPLACE_DATA is not configured on this host.");

            string selector = request.Source.Trim();
            var manifestRows = RecipeStudioService.LoadDataManifest();
            var matchedEntry = estate.Sources.FirstOrDefault(s =>
                string.Equals(s.Name, selector, StringComparison.OrdinalIgnoreCase)
                || s.Aliases.Any(a => string.Equals(a, selector, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(s.DataSet) && string.Equals(s.DataSet, selector, StringComparison.OrdinalIgnoreCase)));

            string? targetSet = matchedEntry?.DataSet;
            if (string.IsNullOrWhiteSpace(targetSet))
            {
                var directRow = manifestRows.FirstOrDefault(r =>
                    string.Equals(r.Set, selector, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(r.Set.Replace("-{edition}", "", StringComparison.Ordinal), selector, StringComparison.OrdinalIgnoreCase));
                if (directRow is not null)
                    targetSet = directRow.Set.Replace("-{edition}", "", StringComparison.Ordinal);
            }

            if (string.IsNullOrWhiteSpace(targetSet))
                return EndpointJson.BadRequest("unknown_dataset", $"Source '{selector}' has no declared dataset entry in data.tsv.");

            var setRows = manifestRows.Where(r =>
                string.Equals(r.Set, targetSet, StringComparison.OrdinalIgnoreCase)
                || string.Equals(r.Set.Replace("-{edition}", "", StringComparison.Ordinal), targetSet, StringComparison.OrdinalIgnoreCase)).ToArray();
            var fetchRow = setRows.FirstOrDefault(r => !string.Equals(r.Kind, "held", StringComparison.Ordinal));
            if (fetchRow is null)
                return EndpointJson.BadRequest("held_dataset", $"Dataset '{targetSet}' is declared 'held' in data.tsv and cannot be fetched automatically.");

            Directory.CreateDirectory(dataDir);
            string canonicalSet = fetchRow.Set.Replace("-{edition}", "", StringComparison.Ordinal);
            string ingestSourceName = matchedEntry?.Name ?? selector;

            if (!TryBuildDatasetFetchProcess(opsDir, dataDir, canonicalSet, fetchRow, out var psi, out var prepError))
                return EndpointJson.ServiceUnavailable("fetch_runner_unavailable", prepError ?? "Dataset fetch runner is unavailable on this host.");

            bool chainIngest = request.StartIngest && matchedEntry is not null;
            Func<IngestProcessRunner.CompletionReceipt, IReadOnlyList<IngestQueueService.EnqueueItemSpec>>? onSuccessChain = chainIngest
                ? _ => [new IngestQueueService.EnqueueItemSpec("source", ingestSourceName)]
                : null;
            var enqueued = await queue.EnqueueAsync(
                [new IngestQueueService.EnqueueItemSpec("fetch", $"fetch:{canonicalSet}", dataDir, null, chainIngest, psi, onSuccessChain)],
                canonicalOrder: false, allowDuplicate: false, insertAtFront: false, ct);
            var item = enqueued.Items.FirstOrDefault() ?? enqueued.Deduplicated[0];
            bool startedNow = item.Status == "running";

            return Results.Json(new JsonObject
            {
                ["object"] = "ingest.fetch",
                ["queue_id"] = item.QueueId.ToString("D"),
                ["pid"] = item.Pid ?? 0,
                ["process_run_id"] = item.ProcessRunId?.ToString("D"),
                ["source"] = ingestSourceName,
                ["dataset"] = canonicalSet,
                ["kind"] = fetchRow.Kind,
                ["data_dir"] = dataDir,
                ["start_ingest"] = chainIngest,
                ["started_at"] = (item.StartedAt ?? item.CreatedAt).ToString("O"),
                ["status"] = startedNow ? "started" : "queued",
                ["note"] = startedNow
                    ? (chainIngest
                        ? "Dataset fetch started; ingestion will run next in the sequential queue once fetch succeeds."
                        : "Dataset fetch started. Follow live job output below and refresh sources when complete.")
                    : "Dataset fetch added to the sequential ingest queue.",
            });
        }).WithTags("admin").Accepts<SourceFetchRequest>("application/json");

        app.MapPost("/v1/admin/ingest/plan", async (HttpContext http, PlatformAuthorization authorization, CancellationToken ct) =>
        {
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Ingest, ct))
                return Forbidden("Running an ingestion dry-run plan requires ingestion.manage permission.");

            var request = await EndpointJson.ReadJsonAsync<SourceActionRequest>(http.Request, ct);
            if (request is null)
                return EndpointJson.BadRequest("invalid_json", "Request body must be valid JSON with a 'source' field.");

            try
            {
                var cli = await studio.PlanSourceAsync(request.Source, ct);
                return Results.Ok(new
                {
                    @object = "ingest.plan",
                    source = request.Source.Trim(),
                    ok = cli.Ok,
                    exit_code = cli.ExitCode,
                    timed_out = cli.TimedOut,
                    elapsed_ms = cli.ElapsedMs,
                    cli = cli.Cli,
                    arguments = cli.Arguments,
                    stdout = cli.Stdout,
                    stderr = cli.Stderr,
                    output_incomplete = cli.OutputIncomplete,
                });
            }
            catch (ArgumentException ex)
            {
                return EndpointJson.BadRequest("invalid_ingest_request", ex.Message);
            }
            catch (FileNotFoundException ex)
            {
                return EndpointJson.ServiceUnavailable("native_cli_unavailable", ex.Message);
            }
        }).WithTags("admin").Accepts<SourceActionRequest>("application/json");

        app.MapPost("/v1/admin/ingest/forget", async (HttpContext http, PlatformAuthorization authorization, CancellationToken ct) =>
        {
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Maintain, ct))
                return Forbidden("Forgetting a source requires platform.maintain permission.");

            var request = await EndpointJson.ReadJsonAsync<SourceActionRequest>(http.Request, ct);
            if (request is null)
                return EndpointJson.BadRequest("invalid_json", "Request body must be valid JSON with a 'source' field.");

            try
            {
                var cli = await studio.ForgetSourceAsync(request.Source, ct);
                return Results.Ok(new
                {
                    @object = "ingest.forget",
                    source = request.Source.Trim(),
                    ok = cli.Ok,
                    exit_code = cli.ExitCode,
                    timed_out = cli.TimedOut,
                    elapsed_ms = cli.ElapsedMs,
                    cli = cli.Cli,
                    arguments = cli.Arguments,
                    stdout = cli.Stdout,
                    stderr = cli.Stderr,
                    output_incomplete = cli.OutputIncomplete,
                });
            }
            catch (ArgumentException ex)
            {
                return EndpointJson.BadRequest("invalid_ingest_request", ex.Message);
            }
            catch (FileNotFoundException ex)
            {
                return EndpointJson.ServiceUnavailable("native_cli_unavailable", ex.Message);
            }
        }).WithTags("admin").Accepts<SourceActionRequest>("application/json");

        app.MapPost("/v1/admin/ingest/sweep", async (HttpContext http, PlatformAuthorization authorization, CancellationToken ct) =>
        {
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Maintain, ct))
                return Forbidden("Sweeping unreferenced entities requires platform.maintain permission.");

            try
            {
                var cli = await studio.SweepAsync(ct);
                return Results.Ok(new
                {
                    @object = "ingest.sweep",
                    ok = cli.Ok,
                    exit_code = cli.ExitCode,
                    timed_out = cli.TimedOut,
                    elapsed_ms = cli.ElapsedMs,
                    cli = cli.Cli,
                    arguments = cli.Arguments,
                    stdout = cli.Stdout,
                    stderr = cli.Stderr,
                    output_incomplete = cli.OutputIncomplete,
                });
            }
            catch (FileNotFoundException ex)
            {
                return EndpointJson.ServiceUnavailable("native_cli_unavailable", ex.Message);
            }
        }).WithTags("admin");

        // ---- Interactive Recipe Studio ------------------------------------

        app.MapGet("/v1/recipe-studio/catalog", async (HttpContext http, PlatformAuthorization authorization, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Read, ct))
                return Forbidden("Reading the Recipe Studio catalog requires platform.read permission.");
            return Results.Ok(studio.GetCatalog());
        }).WithTags("recipe-studio");

        app.MapPost("/v1/recipe-studio/lint", async (HttpContext http, PlatformAuthorization authorization, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Read, ct))
                return Forbidden("Using Recipe Studio requires platform.read permission.");

            var request = await EndpointJson.ReadJsonAsync<RecipeLintRequest>(http.Request, ct);
            if (request is null)
                return EndpointJson.BadRequest("invalid_json", "Request body must be valid JSON with 'recipe_dsl'.");

            return Results.Ok(studio.LintRecipe(request.RecipeDsl ?? "", request.Filename));
        }).WithTags("recipe-studio").Accepts<RecipeLintRequest>("application/json");

        app.MapPost("/v1/recipe-studio/inspect", async (HttpContext http, PlatformAuthorization authorization, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Read, ct))
                return Forbidden("Inspecting recipes requires platform.read permission.");

            var request = await EndpointJson.ReadJsonAsync<RecipeInspectRequest>(http.Request, ct);
            if (request is null)
                return EndpointJson.BadRequest("invalid_json", "Request body must be valid JSON with 'filename', 'sample', and 'recipe_dsl'.");

            try
            {
                var result = await studio.InspectAsync(request.Filename ?? "", request.Sample ?? "", request.RecipeDsl ?? "", ct);
                return Results.Ok(result);
            }
            catch (ArgumentException ex)
            {
                return EndpointJson.BadRequest("invalid_recipe_studio_request", ex.Message);
            }
            catch (FileNotFoundException ex)
            {
                return EndpointJson.ServiceUnavailable("native_cli_unavailable", ex.Message);
            }
        }).WithTags("recipe-studio").Accepts<RecipeInspectRequest>("application/json");

        app.MapPost("/v1/recipe-studio/draft", async (HttpContext http, PlatformAuthorization authorization, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Read, ct))
                return Forbidden("Drafting recipes requires platform.read permission.");

            var request = await EndpointJson.ReadJsonAsync<RecipeDraftRequest>(http.Request, ct);
            if (request is null)
                return EndpointJson.BadRequest("invalid_json", "Request body must be valid JSON with 'filename' and 'sample'.");

            try
            {
                return Results.Ok(studio.DraftRecipe(request.Filename ?? "", request.Sample ?? ""));
            }
            catch (ArgumentException ex)
            {
                return EndpointJson.BadRequest("invalid_recipe_studio_request", ex.Message);
            }
        }).WithTags("recipe-studio").Accepts<RecipeDraftRequest>("application/json");

        app.MapPost("/v1/recipe-studio/admit", async (HttpContext http, PlatformAuthorization authorization, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Ingest, ct))
                return Forbidden("Admitting samples via Recipe Studio requires ingestion.manage permission.");

            var request = await EndpointJson.ReadJsonAsync<RecipeAdmitRequest>(http.Request, ct);
            if (request is null)
                return EndpointJson.BadRequest("invalid_json", "Request body must be valid JSON with 'filename', 'sample', and 'recipe_dsl'.");

            try
            {
                var result = await studio.AdmitAsync(
                    request.Filename ?? "",
                    request.Sample ?? "",
                    request.RecipeDsl ?? "",
                    request.SourceName,
                    request.WitnessName,
                    ct);
                return Results.Ok(result);
            }
            catch (ArgumentException ex)
            {
                return EndpointJson.BadRequest("invalid_recipe_studio_request", ex.Message);
            }
            catch (FileNotFoundException ex)
            {
                return EndpointJson.ServiceUnavailable("native_cli_unavailable", ex.Message);
            }
        }).WithTags("recipe-studio").Accepts<RecipeAdmitRequest>("application/json");
    }


    private static bool TryBuildDatasetFetchProcess(
        string opsDir,
        string dataDir,
        string canonicalSet,
        RecipeStudioService.DataManifestRow row,
        out ProcessStartInfo? psi,
        out string? error)
    {
        psi = null;
        error = null;
        var pyExe = ResolvePythonExecutable();
        if (OperatingSystem.IsWindows() && !Path.IsPathRooted(pyExe) && string.Equals(pyExe, "python", StringComparison.OrdinalIgnoreCase))
        {
            error = "No usable Python 3 runtime found on this host (set LAPLACE_PYTHON or install Python).";
            return false;
        }
        string pythonExe = pyExe;
        string corporaDir = Path.Combine(opsDir, "corpora");

        ProcessStartInfo MakePython(params string[] args)
        {
            var p = new ProcessStartInfo(pythonExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = opsDir,
            };
            p.Environment["LAPLACE_DATA"] = dataDir;
            p.Environment["PYTHONUNBUFFERED"] = "1";
            foreach (var a in args) p.ArgumentList.Add(a);
            return p;
        }

        switch (row.Kind)
        {
            case "alpoge":
                psi = MakePython(Path.Combine(corporaDir, "alpoge.py"), "--root", dataDir);
                return true;
            case "erh":
                psi = MakePython(Path.Combine(corporaDir, "riemann.py"), "--root", dataDir);
                return true;
            case "openmath":
                psi = MakePython(Path.Combine(corporaDir, "openmath.py"), Path.Combine(dataDir, canonicalSet), "--fetch", "--dictionaries-only");
                return true;
            case "unicode-math":
                psi = MakePython(Path.Combine(corporaDir, "unicode_math.py"), Path.Combine(dataDir, canonicalSet), "--fetch");
                return true;
            case "wikidata-cartridge":
                psi = MakePython(Path.Combine(corporaDir, "wikidata_cartridge.py"), Path.Combine(dataDir, "Wikidata", row.Into), "--cartridge", row.Origin, "--fetch");
                return true;
            case "metamath":
                psi = MakePython(Path.Combine(corporaDir, "metamath.py"), Path.Combine(dataDir, canonicalSet), "--fetch");
                return true;
            case "oeis":
                psi = MakePython(Path.Combine(corporaDir, "oeis.py"), Path.Combine(dataDir, canonicalSet), "--fetch");
                return true;
            case "mathlib4":
                psi = MakePython(Path.Combine(corporaDir, "mathlib4.py"), Path.Combine(dataDir, canonicalSet), "--fetch");
                return true;
            case "the-algorithms":
                psi = MakePython(Path.Combine(corporaDir, "the_algorithms.py"), Path.Combine(dataDir, canonicalSet), "--fetch");
                return true;
            case "notation":
                psi = MakePython("-c",
                    "import pathlib,shutil,sys; src=pathlib.Path(sys.argv[1]); dst=pathlib.Path(sys.argv[2]); dst.parent.mkdir(parents=True,exist_ok=True); "
                    + "tmp=dst.with_suffix(dst.suffix+'.partial'); shutil.copyfile(src,tmp); tmp.replace(dst); print('Staged', dst)",
                    Path.Combine(opsDir, row.Origin), Path.Combine(dataDir, canonicalSet, row.Into));
                return true;
            default:
            {
                string dataSh = Path.Combine(opsDir, "data.sh");
                if (!File.Exists(dataSh))
                {
                    error = $"Dataset fetcher script missing: {dataSh}";
                    return false;
                }
                string? bashExe = OperatingSystem.IsWindows() ? ResolveWindowsBash() : "/bin/bash";
                if (string.IsNullOrWhiteSpace(bashExe) || !File.Exists(bashExe))
                {
                    error = "Bash runtime required by data.sh is not installed on this host.";
                    return false;
                }
                var p = new ProcessStartInfo(bashExe)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = opsDir,
                };
                p.Environment["LAPLACE_DATA"] = dataDir.Replace('\\', '/');
                if (OperatingSystem.IsWindows())
                {
                    var pyDir = Path.GetDirectoryName(pythonExe);
                    if (!string.IsNullOrWhiteSpace(pyDir))
                        p.Environment["PATH"] = pyDir + ";" + (Environment.GetEnvironmentVariable("PATH") ?? "");
                }
                p.ArgumentList.Add(dataSh.Replace('\\', '/'));
                p.ArgumentList.Add("fetch");
                p.ArgumentList.Add(canonicalSet);
                psi = p;
                return true;
            }
        }
    }

    private static string ResolvePythonExecutable()
    {
        var configured = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_PYTHON");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured.Trim()))
            return configured.Trim();
        if (!OperatingSystem.IsWindows()) return "python3";
        var candidates = new List<string>();
        var depsRoot = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_DEPS");
        if (!string.IsNullOrWhiteSpace(depsRoot))
        {
            var pyRoot = Path.Combine(depsRoot.Trim(), "python");
            if (Directory.Exists(pyRoot))
            {
                foreach (var d in Directory.EnumerateDirectories(pyRoot).OrderByDescending(static s => s, StringComparer.OrdinalIgnoreCase))
                    candidates.Add(Path.Combine(d, "python.exe"));
            }
        }
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            var pyInstallMgr = Path.Combine(localAppData, "Python");
            if (Directory.Exists(pyInstallMgr))
            {
                foreach (var d in Directory.EnumerateDirectories(pyInstallMgr, "pythoncore-*").OrderByDescending(static s => s, StringComparer.OrdinalIgnoreCase))
                    candidates.Add(Path.Combine(d, "python.exe"));
                candidates.Add(Path.Combine(pyInstallMgr, "bin", "python.exe"));
            }
            var pyPrograms = Path.Combine(localAppData, "Programs", "Python");
            if (Directory.Exists(pyPrograms))
            {
                foreach (var d in Directory.EnumerateDirectories(pyPrograms, "Python*").OrderByDescending(static s => s, StringComparer.OrdinalIgnoreCase))
                    candidates.Add(Path.Combine(d, "python.exe"));
            }
        }
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            foreach (var d in Directory.EnumerateDirectories(programFiles, "Python*").OrderByDescending(static s => s, StringComparer.OrdinalIgnoreCase))
                candidates.Add(Path.Combine(d, "python.exe"));
        }
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = dir.Trim();
            if (trimmed.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)) continue;
            candidates.Add(Path.Combine(trimmed, "python.exe"));
            candidates.Add(Path.Combine(trimmed, "python3.exe"));
        }
        if (!string.IsNullOrWhiteSpace(programFiles))
            candidates.Add(Path.Combine(programFiles, "pgAdmin 4", "python", "python.exe"));
        return candidates.FirstOrDefault(File.Exists) ?? "python";
    }

    private static string? ResolveWindowsBash()
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (var cand in new[]
        {
            Path.Combine(pf, "Git", "bin", "bash.exe"),
            Path.Combine(pf, "Git", "usr", "bin", "bash.exe"),
        })
        {
            if (File.Exists(cand)) return cand;
        }
        return null;
    }

    private static IResult Forbidden(string message) => Results.Json(
        new ErrorResponse(new ErrorBody("authorization_error", "platform_permission_required", message)),
        statusCode: StatusCodes.Status403Forbidden);
}
