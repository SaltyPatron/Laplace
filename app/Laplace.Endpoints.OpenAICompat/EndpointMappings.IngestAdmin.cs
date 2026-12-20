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

/// <summary>
/// Starts and stops <c>laplace ingest</c> processes, inspects the corpus estate
/// (<c>recipes/order</c>, <c>source</c>, <c>*.recipe</c>, <c>LAPLACE_DATA</c> staging),
/// runs native <c>--plan</c>, <c>forget</c>, and <c>sweep</c>, and exposes the Recipe Studio
/// linter, auto-drafter, and isolated <c>--claims --no-load</c> packaging inspector.
/// </summary>
internal static class IngestAdminEndpoints
{
    internal sealed record StartRequest(
        string Source,
        string? Path = null,
        string[]? Arguments = null);

    internal sealed record StopRequest(int Pid);

    internal sealed record SourceActionRequest(string Source);

    internal sealed record CategoryIngestRequest(string Category);

    private static readonly IReadOnlyDictionary<string, (string Label, string Description)> CategoryMetadata =
        new Dictionary<string, (string Label, string Description)>(StringComparer.OrdinalIgnoreCase)
        {
            ["foundation"] = (
                "Foundation (Lexical + Social)",
                "Complete deduplication-ordered bootstrap ladder: 21 lexical & linguistic standards followed by 10 social & safety corpora (smallest to largest)."),
            ["lexical"] = (
                "Lexical & Linguistic Standards",
                "Unicode codepoint atoms, ISO-639 languages, UD schema vocabulary, CILI concept anchors, WordNets, frames, VerbNet, PropBank, and commonsense lexicons (included in Foundation)."),
            ["social"] = (
                "Social & Safety Corpora",
                "Normative, hate-speech, bias, toxicity, and prosocial dialogue corpora ordered smallest to largest for lexical deduplication (included in Foundation)."),
            ["geography"] = (
                "Geography & Cartography",
                "Natural Earth boundaries followed by the GeoNames global gazetteer — ordered smallest to largest to reuse country/language entities."),
            ["models"] = (
                "Models & Tokenizers",
                "Conventional model tokenizer vocabularies and cross-model anchor vocabularies."),
            ["mathematics"] = (
                "Mathematics & Formal Proofs",
                "Unicode Math, OpenMath, LaTeX notation, Wikidata math cartridges, Metamath, Lean 4 Mathlib4, OEIS, and research preprints."),
            ["chess"] = (
                "Chess",
                "ECO opening lines, FIDE player identities, curated handle links, study books, games, and Syzygy tablebases (identities & openings first)."),
            ["media"] = (
                "Media & Visual Assets",
                "Reference media assets and COCO visual dataset."),
            ["reference"] = (
                "Reference, Dictionaries & Usage",
                "Historical dictionaries, encyclopedias, literature, WSD corpora, Universal Dependencies treebanks, Wiktionary, ConceptNet, Tatoeba, and OpenSubtitles."),
            ["opt-in"] = (
                "Opt-in & Local / Personal",
                "Personal agent transcripts, local workspace repositories, operational seeds, and validated slices. Strictly excluded from Foundation and bulk sweeps — select individually only."),
        };

    private static (string Label, string Description) DescribeCategory(string slug) =>
        CategoryMetadata.TryGetValue(slug, out var info)
            ? info
            : (CultureInfo.InvariantCulture.TextInfo.ToTitleCase(slug.Replace('-', ' ')), $"Registered corpus category '{slug}'.");

    internal sealed record SourceFetchRequest(
        string Source,
        [property: JsonPropertyName("start_ingest")] bool StartIngest = false);

    internal sealed record CloseRunRequest(string? Status = null);

    internal sealed record RecipeLintRequest(
        [property: JsonPropertyName("recipe_dsl")] string RecipeDsl,
        string? Filename = null);

    internal sealed record RecipeInspectRequest(
        string Filename,
        string Sample,
        [property: JsonPropertyName("recipe_dsl")] string RecipeDsl);

    internal sealed record RecipeDraftRequest(
        string Filename,
        string Sample = "");

    internal sealed record RecipeAdmitRequest(
        string Filename,
        string Sample,
        [property: JsonPropertyName("recipe_dsl")] string RecipeDsl,
        [property: JsonPropertyName("source_name")] string? SourceName = null,
        [property: JsonPropertyName("witness_name")] string? WitnessName = null);

    internal sealed record WikidataExtractRequest(
        string? Cartridge = null,
        string[]? Qids = null,
        [property: JsonPropertyName("source_name")] string? SourceName = null,
        [property: JsonPropertyName("start_ingest")] bool StartIngest = false);

    private static readonly Regex WikidataIdRegex = new(@"^[QP][1-9][0-9]{0,11}$", RegexOptions.Compiled);

    private static string? ResolveWikidataFile(string filename)
    {
        var candidates = new List<string>();
        var src = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_SRC");
        if (!string.IsNullOrWhiteSpace(src))
            candidates.Add(Path.Combine(src, "Laplace-Operations", "corpora", filename));
        if (LaplaceInstall.TryRepoRoot(out var repoRoot))
        {
            var parent = Path.GetDirectoryName(repoRoot);
            if (!string.IsNullOrWhiteSpace(parent))
                candidates.Add(Path.Combine(parent, "Laplace-Operations", "corpora", filename));
        }
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
            candidates.Add(Path.Combine(dir.FullName, "Laplace-Operations", "corpora", filename));
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? ResolveWikidataDump(string? dataDir)
    {
        if (string.IsNullOrWhiteSpace(dataDir)) return null;
        string[] candidates =
        [
            Path.Combine(dataDir, "Wikidata", "latest-all.json.bz2"),
            Path.Combine(dataDir, "Wikidata", "latest-all.json.gz"),
            Path.Combine(dataDir, "Wikidata", "latest-all.json"),
            Path.Combine(dataDir, "wikidata", "latest-all.json.bz2"),
            Path.Combine(dataDir, "wikidata", "latest-all.json.gz"),
            Path.Combine(dataDir, "wikidata", "latest-all.json"),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string ResolveCartridgeStageDir(string dataDir, string cartridgeId) =>
        Path.Combine(dataDir, "Wikidata", "cartridges", cartridgeId);

    private static string ResolveCartridgeIngestSource(string cartridgeId) => cartridgeId switch
    {
        "catalog" => "wikidata-catalog",
        "mathematics" => "wikidata-math",
        _ => "wikidata-math",
    };

    public static void MapIngestAdminEndpoints(this WebApplication app)
    {
        var studio = new RecipeStudioService(app.Logger);

        app.MapGet("/v1/admin/ingest/sources", async (ISubstrateClient substrate, IngestJournalService journal, CancellationToken ct) =>
        {
            var estate = studio.GetEstate();
            var registrations = new Dictionary<string, string[]>(StringComparer.Ordinal);
            string? issue = null;
            if (substrate is SubstrateClient realSubstrate)
            {
                try
                {
                    await using var conn = await realSubstrate.DataSource.OpenConnectionAsync(ct);
                    var live = await NpgsqlSubstrateReads.SourceCountsApproxAsync(conn, ct);
                    var ids = live.Select(w => w.IdHex).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    var names = estate.Sources.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
                    var links = await journal.RegisteredRecipesAsync(ids, ct);
                    registrations = links.Where(pair => names.Contains(pair.Value))
                        .GroupBy(pair => pair.Value, StringComparer.Ordinal)
                        .ToDictionary(g => g.Key, g => g.Select(pair => pair.Key).Order(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
                }
                catch (Exception ex) when (ex is Npgsql.NpgsqlException or InvalidOperationException or TimeoutException)
                {
                    app.Logger.LogWarning(ex, "Could not reconcile current witnesses with recipe receipts");
                    issue = "Registration links unavailable. Check the substrate and application journal.";
                }
            }
            else issue = "No substrate connection for registration links.";

            var entries = new List<JsonObject>();
            foreach (var entry in estate.Sources)
            {
                registrations.TryGetValue(entry.Name, out var registered);
                entries.Add(new JsonObject
                {
                    ["kind"] = "recipe_source",
                    ["order"] = entry.Order,
                    ["name"] = entry.Name,
                    ["category"] = entry.Category,
                    ["foundation"] = entry.Foundation,
                    ["opt_in"] = entry.OptIn,
                    ["witness"] = entry.Witness,
                    ["witness_id"] = entry.WitnessId,
                    ["staged_on_disk"] = entry.StagedOnDisk,
                    ["stage_status"] = entry.StageStatus,
                    ["matched_path"] = entry.MatchedPath,
                    ["trust_class"] = entry.TrustClass,
                    ["after"] = new JsonArray(entry.After.Select(static a => (JsonNode)JsonValue.Create(a)!).ToArray()),
                    ["recipes_count"] = entry.Recipes.Count,
                    ["data_set"] = entry.DataSet,
                    ["fetchable"] = entry.Fetchable,
                    ["fetch_kind"] = entry.FetchKind,
                    ["admitted_attestations"] = null,
                    ["registration_count"] = registered?.Length,
                    ["registered_witness_ids"] = new JsonArray((registered ?? []).Select(id => (JsonNode)JsonValue.Create(id)!).ToArray()),
                });
            }

            var categories = new JsonArray();
            JsonObject BuildCategorySummary(string id, IReadOnlyList<EstateSourceEntry> members, bool isVirtual, bool isOptInGroup)
            {
                var (label, description) = DescribeCategory(id);
                int stagedCount = members.Count(static m => m.StagedOnDisk);
                int admittedCount = members.Count(m => registrations.ContainsKey(m.Name));
                return new JsonObject
                {
                    ["id"] = id,
                    ["label"] = label,
                    ["description"] = description,
                    ["virtual"] = isVirtual,
                    ["opt_in"] = isOptInGroup,
                    ["source_count"] = members.Count,
                    ["staged_count"] = stagedCount,
                    ["admitted_count"] = admittedCount,
                    ["sources"] = new JsonArray(members.Select(static m => (JsonNode)JsonValue.Create(m.Name)!).ToArray()),
                };
            }

            var foundationMembers = estate.Sources.Where(static s => s.Foundation && !s.OptIn).ToArray();
            if (foundationMembers.Length > 0)
                categories.Add(BuildCategorySummary("foundation", foundationMembers, isVirtual: true, isOptInGroup: false));

            foreach (var slug in estate.Sources.Select(static s => s.Category).Where(static c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.Ordinal))
            {
                if (string.Equals(slug, "opt-in", StringComparison.Ordinal)) continue;
                var members = estate.Sources.Where(s => string.Equals(s.Category, slug, StringComparison.Ordinal) && !s.OptIn).ToArray();
                if (members.Length > 0)
                    categories.Add(BuildCategorySummary(slug, members, isVirtual: false, isOptInGroup: false));
            }

            var optInMembers = estate.Sources.Where(static s => s.OptIn || string.Equals(s.Category, "opt-in", StringComparison.Ordinal)).ToArray();
            if (optInMembers.Length > 0)
                categories.Add(BuildCategorySummary("opt-in", optInMembers, isVirtual: false, isOptInGroup: true));

            var inputs = new JsonArray();
            foreach (var lane in new[] { "file", "folder", "code", "gguf", "pgn", "media" })
            {
                inputs.Add(new JsonObject
                {
                    ["kind"] = "direct_lane",
                    ["name"] = lane,
                    ["witness"] = null,
                    ["witness_id"] = null,
                    ["staged_on_disk"] = true,
                    ["stage_status"] = "direct_path",
                    ["matched_path"] = null,
                    ["trust_class"] = lane is "code" or "media" or "file" or "folder" ? "UserPromptContent" : "ExternalModel",
                    ["after"] = new JsonArray(),
                    ["recipes_count"] = 0,
                    ["admitted_attestations"] = null,
                });
            }

            var sources = estate.Sources.Select(s => s.Name)
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            return Results.Ok(new JsonObject
            {
                ["sources"] = new JsonArray(sources.Select(static s => (JsonNode)JsonValue.Create(s)!).ToArray()),
                ["entries"] = new JsonArray(entries.ToArray()),
                ["direct_inputs"] = inputs,
                ["categories"] = categories,
                ["data_dir"] = estate.DataDir,
                ["recipes_dir"] = estate.RecipesDir,
                ["scope"] = "recipe_sources",
                ["registration_issue"] = issue,
                ["host"] = Environment.MachineName,
                ["cliAvailable"] = IngestProcessRunner.ResolveCliBinary() is not null,
            });
        }).WithTags("admin");
        app.MapGet("/v1/admin/ingest/processes", () =>
        {
            var rows = IngestProcessRunner.ActiveProcessSnapshots()
                .Select(snap =>
                {
                    var receipt = snap.Start;
                    return (JsonNode)new JsonObject
                    {
                        ["pid"] = receipt.ProcessId,
                        ["process_run_id"] = receipt.ProcessRunId,
                        ["source"] = receipt.Source,
                        ["path"] = receipt.Path,
                        ["cli"] = receipt.CliPath,
                        ["arguments"] = new JsonArray(receipt.Arguments
                            .Select(value => (JsonNode)JsonValue.Create(value)!).ToArray()),
                        ["started_at"] = receipt.StartedAt,
                        ["stdout"] = snap.Stdout,
                        ["stderr"] = snap.Stderr,
                    };
                })
                .ToArray();
            return Results.Json(new JsonObject
            {
                ["object"] = "list",
                ["data"] = new JsonArray(rows),
                ["completed"] = new JsonArray(IngestProcessRunner.CompletedProcesses().Select(receipt => (JsonNode)new JsonObject
                {
                    ["pid"] = receipt.Start.ProcessId,
                    ["process_run_id"] = receipt.Start.ProcessRunId,
                    ["source"] = receipt.Start.Source,
                    ["path"] = receipt.Start.Path,
                    ["cli"] = receipt.Start.CliPath,
                    ["arguments"] = new JsonArray(receipt.Start.Arguments
                        .Select(value => (JsonNode)JsonValue.Create(value)!).ToArray()),
                    ["started_at"] = receipt.Start.StartedAt,
                    ["ended_at"] = receipt.EndedAt,
                    ["status"] = receipt.Status,
                    ["exit_code"] = receipt.ExitCode,
                    ["output_incomplete"] = receipt.OutputIncomplete,
                    ["stdout"] = receipt.Stdout,
                    ["stderr"] = receipt.Stderr,
                }).ToArray()),
            });
        }).WithTags("admin");

        app.MapPost("/v1/admin/ingest/category", async (HttpContext http, PlatformAuthorization authorization, CancellationToken ct) =>
        {
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Ingest, ct))
                return Forbidden("Starting a category ingestion requires ingestion.manage permission.");

            var request = await EndpointJson.ReadJsonAsync<CategoryIngestRequest>(http.Request, ct);
            if (request is null || string.IsNullOrWhiteSpace(request.Category))
                return EndpointJson.BadRequest("invalid_json", "Request body must be valid JSON with a 'category' field.");

            string slug = request.Category.Trim().ToLowerInvariant();
            if (slug == "opt-in")
                return EndpointJson.BadRequest("opt_in_isolated", "Opt-in / local sources (such as agent-transcripts) cannot be bulk-ingested. Select an individual source explicitly.");

            var estate = studio.GetEstate();
            var members = slug == "foundation"
                ? estate.Sources.Where(static s => s.Foundation && !s.OptIn).ToArray()
                : estate.Sources.Where(s => string.Equals(s.Category, slug, StringComparison.Ordinal) && !s.OptIn).ToArray();
            if (members.Length == 0)
            {
                bool hasOptInOnly = estate.Sources.Any(s => string.Equals(s.Category, slug, StringComparison.Ordinal) && s.OptIn);
                if (hasOptInOnly)
                    return EndpointJson.BadRequest("opt_in_isolated", $"Category '{slug}' contains only opt-in/local sources; select an individual source explicitly.");
                return EndpointJson.BadRequest("unknown_category", $"Unknown corpus category '{slug}'.");
            }

            try
            {
                var receipt = slug == "foundation"
                    ? IngestProcessRunner.Start("foundation")
                    : IngestProcessRunner.Start("category", null, [slug]);
                return Results.Json(new JsonObject
                {
                    ["object"] = "ingest.process",
                    ["pid"] = receipt.ProcessId,
                    ["process_run_id"] = receipt.ProcessRunId,
                    ["source"] = slug == "foundation" ? "foundation" : $"category:{slug}",
                    ["category"] = slug,
                    ["sources"] = new JsonArray(members.Select(static m => (JsonNode)JsonValue.Create(m.Name)!).ToArray()),
                    ["path"] = receipt.Path,
                    ["cli"] = receipt.CliPath,
                    ["arguments"] = new JsonArray(receipt.Arguments.Select(static value => (JsonNode)JsonValue.Create(value)!).ToArray()),
                    ["started_at"] = receipt.StartedAt,
                    ["status"] = "started",
                    ["note"] = $"Started deduplication-ordered ingestion for {DescribeCategory(slug).Label} ({members.Length} sources). Follow live output and the ingestion journal below.",
                });
            }
            catch (ArgumentException ex)
            {
                return EndpointJson.BadRequest("invalid_ingest_request", ex.Message);
            }
            catch (FileNotFoundException ex)
            {
                return EndpointJson.BadRequest("ingest_path_not_found", ex.Message);
            }
            catch (Exception ex)
            {
                app.Logger.LogError(ex, "Category ingest start failed for category={Category}", slug);
                return Results.Problem("The category ingest process could not start. See the correlated server log.", statusCode: 503);
            }
        }).WithTags("admin").Accepts<CategoryIngestRequest>("application/json");

        app.MapPost("/v1/admin/ingest/start", (StartRequest request) =>
        {
            try
            {
                var receipt = IngestProcessRunner.Start(
                    request.Source,
                    request.Path,
                    request.Arguments);
                return Results.Json(new JsonObject
                {
                    ["object"] = "ingest.process",
                    ["pid"] = receipt.ProcessId,
                    ["process_run_id"] = receipt.ProcessRunId,
                    ["source"] = receipt.Source,
                    ["path"] = receipt.Path,
                    ["cli"] = receipt.CliPath,
                    ["arguments"] = new JsonArray(receipt.Arguments
                        .Select(value => (JsonNode)JsonValue.Create(value)!).ToArray()),
                    ["started_at"] = receipt.StartedAt,
                    ["status"] = "started",
                    ["note"] = "Follow the canonical ingest journal for run progress and completion.",
                });
            }
            catch (ArgumentException ex)
            {
                return EndpointJson.BadRequest("invalid_ingest_request", ex.Message);
            }
            catch (FileNotFoundException ex)
            {
                return EndpointJson.BadRequest("ingest_path_not_found", ex.Message);
            }
            catch (Exception ex)
            {
                app.Logger.LogError(ex, "Ingest child start failed for source={Source}", request.Source);
                return Results.Problem("The ingest process could not start. See the correlated server log.", statusCode: 503);
            }
        }).WithTags("admin");

        app.MapPost("/v1/admin/ingest/stop", (StopRequest request) =>
        {
            try
            {
                var receipt = IngestProcessRunner.Stop(request.Pid);
                return Results.Json(new JsonObject
                {
                    ["object"] = "ingest.process.stop",
                    ["pid"] = receipt.ProcessId,
                    ["found"] = receipt.Found,
                    ["was_running"] = receipt.WasRunning,
                    ["stop_requested"] = receipt.StopRequested,
                    ["note"] = !receipt.Found
                        ? "This server no longer owns that process. It may have exited already or the server may have restarted."
                        : receipt.StopRequested
                        ? "Stop requested for the CLI process tree. Refresh the canonical journal to observe final run state."
                        : "The owned CLI process had already exited.",
                });
            }
            catch (ArgumentOutOfRangeException ex)
            {
                return EndpointJson.BadRequest("invalid_ingest_process", ex.Message);
            }
            catch (Exception ex)
            {
                app.Logger.LogError(ex, "Ingest child stop failed for process={ChildProcessId}", request.Pid);
                return Results.Problem("The ingest process could not be stopped. See the correlated server log.", statusCode: 503);
            }
        }).WithTags("admin");

        // ---- Live Ingest Run Journal --------------------------------------

        string[]? LinkedRecipes(bool? linked)
        {
            if (linked != true) return null;
            return RecipeStudioService.RecipeNames();
        }

        app.MapGet("/v1/admin/ingest/runs", async (
            IngestJournalService journal,
            SubstrateClient substrate,
            int? limit,
            bool? all,
            string? source_id,
            bool? linked,
            CancellationToken ct) =>
        {
            if (limit is <= 0 || (all == true && limit.HasValue))
                return EndpointJson.BadRequest("invalid_limit", "Choose all or a positive limit.");
            if (source_id is not null && (source_id.Length != 32 || !source_id.All(Uri.IsHexDigit)))
                return EndpointJson.BadRequest("invalid_source_id", "A 32-digit hexadecimal witness ID is required.");
            int count = all == true ? int.MaxValue : limit ?? 25;
            JsonArray rows;
            try { rows = await journal.ListRunsAsync(count == int.MaxValue ? count : count + 1, substrate, ct,
                    source_id?.ToLowerInvariant(), LinkedRecipes(linked)); }
            catch (IngestJournalUnavailableException ex) { return EndpointJson.ServiceUnavailable("journal_unavailable", ex.Message); }
            bool more = rows.Count > count;
            if (more) rows.RemoveAt(count);
            return Results.Json(new JsonObject
            {
                ["object"] = "list",
                ["name"] = "app.ingest_runs",
                ["truncated_at"] = more ? (int?)count : null,
                ["rows"] = rows,
            });
        }).WithTags("admin");

        app.MapGet("/v1/admin/ingest/runs/{runId}/files", async (
            string runId,
            IngestJournalService journal,
            SubstrateClient substrate,
            int? limit,
            bool? all,
            bool? linked,
            bool? failures,
            CancellationToken ct) =>
        {
            if (!Guid.TryParse(runId, out _)) return EndpointJson.BadRequest("invalid_run_id", "A UUID run_id is required.");
            if (limit is <= 0 || (all == true && limit.HasValue))
                return EndpointJson.BadRequest("invalid_limit", "Choose all or a positive limit.");
            int count = all == true ? int.MaxValue : limit ?? 250;
            JsonArray rows;
            try { rows = await journal.ListFilesAsync(runId, count == int.MaxValue ? count : count + 1,
                    substrate, ct, LinkedRecipes(linked), failures == true); }
            catch (IngestJournalUnavailableException ex) { return EndpointJson.ServiceUnavailable("journal_unavailable", ex.Message); }
            bool more = rows.Count > count;
            if (more) rows.RemoveAt(count);
            return Results.Json(new JsonObject
            {
                ["object"] = "list",
                ["name"] = "app.ingest_run_files",
                ["truncated_at"] = more ? (int?)count : null,
                ["rows"] = rows,
            });
        }).WithTags("admin");

        app.MapPost("/v1/admin/ingest/runs/{runId}/close", async (
            string runId,
            HttpContext http,
            PlatformAuthorization authorization,
            IngestJournalService journal,
            CancellationToken ct) =>
        {
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Ingest, ct))
                return Forbidden("Closing an ingest journal run requires ingestion.manage permission.");
            if (!Guid.TryParse(runId, out var guid))
                return EndpointJson.BadRequest("invalid_run_id", "A UUID run_id is required to close an ingest run.");

            CloseRunRequest? request = null;
            if (http.Request.ContentLength is > 0)
                request = await EndpointJson.ReadJsonAsync<CloseRunRequest>(http.Request, ct);

            var result = await journal.CloseRunAsync(guid, request?.Status ?? "cancelled", ct,
                http.RequestServices.GetRequiredService<SubstrateClient>());
            return Results.Json(new JsonObject
            {
                ["object"] = "list",
                ["name"] = "app.ingest_run_close",
                ["rows"] = new JsonArray(result),
            });
        }).WithTags("admin");

        app.MapPost("/v1/admin/ingest/runs/clear", async (
            HttpContext http,
            PlatformAuthorization authorization,
            IngestJournalService journal,
            CancellationToken ct) =>
        {
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Ingest, ct))
                return Forbidden("Clearing ingest journal history requires ingestion.manage permission.");

            var result = await journal.ClearHistoryAsync(ct, http.RequestServices.GetRequiredService<SubstrateClient>());
            return Results.Json(new JsonObject
            {
                ["object"] = "list",
                ["name"] = "app.ingest_runs_clear",
                ["rows"] = new JsonArray(result),
            });
        }).WithTags("admin");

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

                        rows.Add(new JsonObject
                        {
                            ["id"] = cid,
                            ["description"] = el.TryGetProperty("description", out var desc) ? desc.GetString() : "",
                            ["emit_formulas"] = el.TryGetProperty("emit_formulas", out var ef) && ef.GetBoolean(),
                            ["include_all_properties"] = el.TryGetProperty("include_all_properties", out var iap) && iap.GetBoolean(),
                            ["closure_hops"] = el.TryGetProperty("closure_hops", out var ch) ? ch.GetInt32() : 0,
                            ["property_selectors"] = el.TryGetProperty("property_selectors", out var ps) ? JsonNode.Parse(ps.GetRawText()) : new JsonArray(),
                            ["class_selectors"] = el.TryGetProperty("class_selectors", out var cs) ? JsonNode.Parse(cs.GetRawText()) : new JsonArray(),
                            ["seed_ids"] = el.TryGetProperty("seed_ids", out var si) ? JsonNode.Parse(si.GetRawText()) : new JsonArray(),
                            ["staged_on_disk"] = stagedFiles > 0,
                            ["staged_path"] = stageDir,
                            ["staged_files"] = stagedFiles,
                            ["ingest_source"] = ResolveCartridgeIngestSource(cid),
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

        app.MapPost("/v1/admin/ingest/wikidata/extract", async (HttpContext http, PlatformAuthorization authorization, CancellationToken ct) =>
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
            if (cartridge is not null)
            {
                using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(catalogPath, ct));
                if (!doc.RootElement.TryGetProperty("cartridges", out var carts) || !carts.TryGetProperty(cartridge, out _))
                    return EndpointJson.BadRequest("unknown_wikidata_cartridge", $"Unknown Wikidata cartridge '{cartridge}'.");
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
            var startedJob = IngestProcessRunner.Start(psi, jobLabel, outDir);
            if (request.StartIngest)
            {
                var ingestSource = cartridge is not null ? ResolveCartridgeIngestSource(cartridge) : "wikidata-math";
                var logger = app.Logger;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var done = await IngestProcessRunner.WaitForCompletionAsync(startedJob.ProcessRunId).ConfigureAwait(false);
                        if (done.ExitCode == 0)
                            IngestProcessRunner.Start(ingestSource, outDir);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Chained ingest after Wikidata cartridge extract failed for cartridge={Cartridge} outDir={OutDir}", cartridge ?? targetName, outDir);
                    }
                });
            }

            return Results.Json(new JsonObject
            {
                ["object"] = "wikidata.extract",
                ["ok"] = true,
                ["status"] = "started",
                ["pid"] = startedJob.ProcessId,
                ["process_run_id"] = startedJob.ProcessRunId,
                ["started_at"] = startedJob.StartedAt,
                ["cartridge"] = cartridge,
                ["qids"] = new JsonArray(qids.Select(static q => (JsonNode)JsonValue.Create(q)!).ToArray()),
                ["output_dir"] = outDir,
                ["mode"] = !string.IsNullOrWhiteSpace(dumpPath) ? "local_dump" : "online_api",
                ["start_ingest"] = request.StartIngest,
                ["note"] = request.StartIngest
                    ? "Wikidata cartridge extraction started; ingestion will start automatically once extraction succeeds."
                    : "Wikidata cartridge extraction started. Follow live job output below and refresh cartridges when complete.",
            });
        }).WithTags("admin").Accepts<WikidataExtractRequest>("application/json");

        // ---- Corpus Estate Manager ----------------------------------------

        app.MapGet("/v1/admin/ingest/estate", async (HttpContext http, PlatformAuthorization authorization, CancellationToken ct) =>
        {
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Read, ct))
                return Forbidden("Reading the corpus estate requires platform.read permission.");
            return Results.Ok(studio.GetEstate());
        }).WithTags("admin");

        app.MapPost("/v1/admin/ingest/fetch", async (HttpContext http, PlatformAuthorization authorization, CancellationToken ct) =>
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

            var receipt = IngestProcessRunner.Start(psi!, $"fetch:{canonicalSet}", dataDir);
            if (request.StartIngest && matchedEntry is not null)
            {
                var logger = app.Logger;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var done = await IngestProcessRunner.WaitForCompletionAsync(receipt.ProcessRunId).ConfigureAwait(false);
                        if (done.ExitCode == 0)
                            IngestProcessRunner.Start(ingestSourceName);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Chained ingest after dataset fetch failed for source={Source} dataset={DataSet}", ingestSourceName, canonicalSet);
                    }
                });
            }

            return Results.Json(new JsonObject
            {
                ["object"] = "ingest.fetch",
                ["pid"] = receipt.ProcessId,
                ["process_run_id"] = receipt.ProcessRunId,
                ["source"] = ingestSourceName,
                ["dataset"] = canonicalSet,
                ["kind"] = fetchRow.Kind,
                ["data_dir"] = dataDir,
                ["start_ingest"] = request.StartIngest && matchedEntry is not null,
                ["started_at"] = receipt.StartedAt,
                ["status"] = "started",
                ["note"] = request.StartIngest && matchedEntry is not null
                    ? "Dataset fetch started; ingestion will start automatically once fetch succeeds."
                    : "Dataset fetch started. Follow live job output below and refresh sources when complete.",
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
