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
internal static partial class IngestAdminEndpoints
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


        app.MapIngestEstateEndpoints(studio);
    }
}
