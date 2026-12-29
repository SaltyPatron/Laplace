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

    internal sealed record QueueItemRequest(
        string Source,
        string? Kind = null,
        string? Path = null,
        string[]? Arguments = null);

    internal sealed record EnqueueBasketRequest(
        QueueItemRequest[] Items,
        [property: JsonPropertyName("canonical_order")] bool CanonicalOrder = true,
        [property: JsonPropertyName("allow_duplicate")] bool AllowDuplicate = false);

    internal sealed record MoveQueueItemRequest(string Direction);

    internal sealed record ClearQueueRequest(string? Scope = null);

    private static readonly IReadOnlyDictionary<string, (string Label, string Description)> CategoryMetadata =
        new Dictionary<string, (string Label, string Description)>(StringComparer.OrdinalIgnoreCase)
        {
            ["foundation"] = (
                "Foundation",
                "Minimum required for inference and conversation: Unicode, ISO 639, CILI, the WordNets, frame and role lexicons, and Universal Dependencies."),
            ["lexical"] = (
                "Lexical & Linguistic Foundation",
                "Unicode codepoint atoms, ISO 639 languages, CILI concept anchors, WordNets, frame and role lexicons, and Universal Dependencies (Foundation)."),
            ["social"] = (
                "Social & Harm Sets",
                "Separate category of normative, hate-speech, bias, toxicity, and prosocial dialogue corpora (never included in Foundation)."),
            ["geography"] = (
                "Geography & Cartography",
                "Natural Earth boundaries in core; GeoNames global gazetteer available as an opt-in expansion."),
            ["models"] = (
                "Models & Tokenizers",
                "Conventional model tokenizer vocabularies and cross-model anchor vocabularies."),
            ["mathematics"] = (
                "Mathematics & Formal Proofs",
                "Unicode Math, OpenMath, LaTeX notation, Wikidata math cartridges, Metamath, Lean 4 Mathlib4, OEIS, TheAlgorithms, and research formalizations."),
            ["chess"] = (
                "Chess",
                "ECO opening lines, systems, FIDE identities, curated handle links, study books, TWIC, Lumbras OTB Elite (2400+), and Syzygy tablebases (bulk online/historical PGN archives are opt-in)."),
            ["media"] = (
                "Media & Visual Assets",
                "Reference media assets in core; COCO validation images available as an opt-in expansion."),
            ["reference"] = (
                "World Knowledge, Commonsense & Reference",
                "Wikidata property catalog, CILI world and world-core cartridges, ConceptNet, ATOMIC, FrameBase, curated dictionaries, Britannica, Gutenberg, Brown, and WSD (bulk Wiktionary, Tatoeba, OpenSubtitles, and full dumps are opt-in)."),
            ["opt-in"] = (
                "Opt-in, Bulk Expansions & Local",
                "Bulk-scale corpora (Wiktionary, Tatoeba, OpenSubtitles, GeoNames, Civil Comments, bulk Lumbras/Chess.com, COCO, UD docs) plus local/personal sources. Excluded from Foundation and bare default ingest — select explicitly."),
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
            var matchedWitnesses = new Dictionary<string, List<NpgsqlSubstrateReads.WitnessInventoryRow>>(StringComparer.Ordinal);
            var subWitnessCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            var rolledUpTestimony = new Dictionary<string, long>(StringComparer.Ordinal);
            var latestRuns = new Dictionary<string, IngestJournalService.LatestSourceRun>(StringComparer.Ordinal);
            string? issue = null;

            if (substrate is SubstrateClient realSubstrate)
            {
                try
                {
                    await using var conn = await realSubstrate.DataSource.OpenConnectionAsync(ct);
                    var live = await NpgsqlSubstrateReads.WitnessInventoryAsync(conn, ct, timeoutSeconds: 15);
                    var childrenByParent = live
                        .Where(w => !string.IsNullOrEmpty(w.ParentWitnessHex))
                        .GroupBy(w => w.ParentWitnessHex!, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);

                    // Optional journal enrichment: never gates substrate admission status.
                    Dictionary<string, string> journalLinks = new(StringComparer.OrdinalIgnoreCase);
                    try
                    {
                        var ids = live.Select(w => w.WitnessHex).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                        journalLinks = await journal.RegisteredRecipesAsync(ids, ct);
                        latestRuns = await journal.LatestRunsBySourceAsync(realSubstrate, ct);
                    }
                    catch (Exception jex) when (jex is Npgsql.NpgsqlException or InvalidOperationException or TimeoutException or IngestJournalUnavailableException)
                    {
                        app.Logger.LogWarning(jex, "App journal enrichment unavailable for /v1/admin/ingest/sources; serving live substrate inventory");
                    }

                    // Match each declared recipe source directly against live substrate witnesses
                    // using the exact record_id (BLAKE3 of source_called) rule used by laplace ingest/forget.
                    var topLevelByRecordId = live
                        .Where(w => string.IsNullOrEmpty(w.ParentWitnessHex) && !string.IsNullOrEmpty(w.RecordIdHex))
                        .GroupBy(w => w.RecordIdHex!, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);

                    foreach (var entry in estate.Sources)
                    {
                        var hits = new List<NpgsqlSubstrateReads.WitnessInventoryRow>();
                        if (!string.IsNullOrEmpty(entry.WitnessId) &&
                            topLevelByRecordId.TryGetValue(entry.WitnessId, out var byRec))
                        {
                            foreach (var w in byRec)
                            {
                                // Disambiguate "Laplace" corpus recipe from low-trust runtime turn/response witnesses.
                                if (string.Equals(w.Name, "Laplace", StringComparison.Ordinal) &&
                                    w.Trust < 0.45 &&
                                    (!journalLinks.TryGetValue(w.WitnessHex, out var jname) ||
                                     !string.Equals(jname, entry.Name, StringComparison.Ordinal)))
                                    continue;
                                hits.Add(w);
                            }
                        }
                        // Also include any live witness explicitly linked to this recipe in app.ingest_runs.
                        foreach (var w in live)
                        {
                            if (journalLinks.TryGetValue(w.WitnessHex, out var jname) &&
                                string.Equals(jname, entry.Name, StringComparison.Ordinal) &&
                                !hits.Any(h => string.Equals(h.WitnessHex, w.WitnessHex, StringComparison.OrdinalIgnoreCase)))
                            {
                                hits.Add(w);
                            }
                        }
                        if (hits.Count > 0)
                        {
                            matchedWitnesses[entry.Name] = hits;
                            int subCount = 0;
                            long testimony = 0;
                            foreach (var h in hits)
                            {
                                testimony += h.TestimonyApprox;
                                if (childrenByParent.TryGetValue(h.WitnessHex, out var kids))
                                {
                                    subCount += kids.Length;
                                    foreach (var k in kids) testimony += k.TestimonyApprox;
                                }
                            }
                            subWitnessCounts[entry.Name] = subCount;
                            rolledUpTestimony[entry.Name] = testimony;
                        }
                    }
                }
                catch (Exception ex) when (ex is Npgsql.NpgsqlException or InvalidOperationException or TimeoutException)
                {
                    app.Logger.LogWarning(ex, "Could not read live substrate witness inventory");
                    issue = "Live witness inventory unavailable. Check the substrate connection.";
                }
            }
            else issue = "No substrate connection for witness inventory.";

            var entries = new List<JsonObject>();
            foreach (var entry in estate.Sources)
            {
                matchedWitnesses.TryGetValue(entry.Name, out var hits);
                latestRuns.TryGetValue(entry.Name, out var lastRun);
                subWitnessCounts.TryGetValue(entry.Name, out var subCount);
                bool hasTestimony = rolledUpTestimony.TryGetValue(entry.Name, out var testimony);
                var witnessIds = hits?.Select(h => h.WitnessHex).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray() ?? [];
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
                    ["admitted_attestations"] = hasTestimony ? testimony : null,
                    ["registration_count"] = witnessIds.Length > 0 ? witnessIds.Length : null,
                    ["sub_witness_count"] = subCount > 0 ? subCount : null,
                    ["registered_witness_ids"] = new JsonArray(witnessIds.Select(id => (JsonNode)JsonValue.Create(id)!).ToArray()),
                    ["last_run_id"] = lastRun?.RunId,
                    ["last_run_status"] = lastRun?.Status,
                    ["last_run_at"] = (lastRun?.EndedAt ?? lastRun?.StartedAt)?.ToString("O"),
                });
            }

            var categories = new JsonArray();
            JsonObject BuildCategorySummary(string id, IReadOnlyList<EstateSourceEntry> members, bool isVirtual, bool isOptInGroup)
            {
                var (label, description) = DescribeCategory(id);
                int stagedCount = members.Count(static m => m.StagedOnDisk);
                int admittedCount = members.Count(m => matchedWitnesses.ContainsKey(m.Name));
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
        app.MapGet("/v1/admin/ingest/processes", async (IngestQueueService queue, CancellationToken ct) =>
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
            var queueSnap = await queue.GetSnapshotAsync(ct);
            return Results.Json(new JsonObject
            {
                ["object"] = "list",
                ["data"] = new JsonArray(rows),
                ["queue"] = IngestQueueService.ToJson(queueSnap),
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

        app.MapGet("/v1/admin/ingest/queue", async (IngestQueueService queue, CancellationToken ct) =>
        {
            var snap = await queue.GetSnapshotAsync(ct);
            return Results.Json(IngestQueueService.ToJson(snap));
        }).WithTags("admin");

        app.MapPost("/v1/admin/ingest/queue", async (
            HttpContext http,
            PlatformAuthorization authorization,
            IngestQueueService queue,
            CancellationToken ct) =>
        {
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Ingest, ct))
                return Forbidden("Queueing ingest runs requires ingestion.manage permission.");

            var request = await EndpointJson.ReadJsonAsync<EnqueueBasketRequest>(http.Request, ct);
            if (request is null || request.Items is null || request.Items.Length == 0)
                return EndpointJson.BadRequest("invalid_json", "Request body must include a non-empty 'items' array.");

            var estate = studio.GetEstate();
            var specs = new List<IngestQueueService.EnqueueItemSpec>(request.Items.Length);
            foreach (var item in request.Items)
            {
                string kind = string.IsNullOrWhiteSpace(item.Kind) ? "source" : item.Kind.Trim().ToLowerInvariant();
                string src = (item.Source ?? string.Empty).Trim();
                if (kind == "category")
                {
                    string slug = src.StartsWith("category:", StringComparison.OrdinalIgnoreCase)
                        ? src["category:".Length..].ToLowerInvariant()
                        : src.ToLowerInvariant();
                    if (slug == "opt-in")
                        return EndpointJson.BadRequest("opt_in_isolated", "Opt-in / local sources cannot be bulk-ingested as a category. Select them individually.");
                    var members = slug == "foundation"
                        ? estate.Sources.Where(static s => s.Foundation && !s.OptIn).ToArray()
                        : estate.Sources.Where(s => string.Equals(s.Category, slug, StringComparison.Ordinal) && !s.OptIn).ToArray();
                    if (members.Length == 0)
                        return EndpointJson.BadRequest("unknown_category", $"Unknown corpus category '{slug}'.");
                    specs.Add(new IngestQueueService.EnqueueItemSpec("category", slug == "foundation" ? "foundation" : $"category:{slug}"));
                }
                else
                {
                    specs.Add(new IngestQueueService.EnqueueItemSpec("source", src, item.Path, item.Arguments));
                }
            }

            try
            {
                var result = await queue.EnqueueAsync(specs, request.CanonicalOrder, request.AllowDuplicate, insertAtFront: false, ct);
                int startedCount = result.Items.Count(static x => x.Status == "running");
                int queuedCount = result.Items.Count(static x => x.Status == "queued");
                return Results.Json(new JsonObject
                {
                    ["object"] = "ingest.queue.enqueue",
                    ["enqueued_count"] = result.Items.Count,
                    ["started_count"] = startedCount,
                    ["queued_count"] = queuedCount,
                    ["deduplicated_count"] = result.Deduplicated.Count,
                    ["items"] = new JsonArray(result.Items.Select(x => (JsonNode)IngestQueueService.ToJson(x)).ToArray()),
                    ["queue"] = IngestQueueService.ToJson(result.Snapshot),
                    ["note"] = startedCount > 0 && queuedCount > 0
                        ? $"Started {result.Items[0].SourceName} immediately and queued {queuedCount} more item(s) sequentially."
                        : startedCount > 0
                        ? $"Started {result.Items[0].SourceName} immediately."
                        : queuedCount > 0
                        ? $"Added {queuedCount} item(s) to the sequential ingest queue."
                        : $"All {result.Deduplicated.Count} requested item(s) are already waiting in the queue.",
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
        }).WithTags("admin").Accepts<EnqueueBasketRequest>("application/json");

        app.MapPost("/v1/admin/ingest/queue/pause", async (
            HttpContext http, PlatformAuthorization authorization, IngestQueueService queue, CancellationToken ct) =>
        {
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Ingest, ct))
                return Forbidden("Pausing the ingest queue requires ingestion.manage permission.");
            var snap = await queue.SetPausedAsync(true, ct);
            return Results.Json(IngestQueueService.ToJson(snap));
        }).WithTags("admin");

        app.MapPost("/v1/admin/ingest/queue/resume", async (
            HttpContext http, PlatformAuthorization authorization, IngestQueueService queue, CancellationToken ct) =>
        {
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Ingest, ct))
                return Forbidden("Resuming the ingest queue requires ingestion.manage permission.");
            var snap = await queue.SetPausedAsync(false, ct);
            return Results.Json(IngestQueueService.ToJson(snap));
        }).WithTags("admin");

        app.MapPost("/v1/admin/ingest/queue/{queueId}/move", async (
            string queueId,
            HttpContext http,
            PlatformAuthorization authorization,
            IngestQueueService queue,
            CancellationToken ct) =>
        {
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Ingest, ct))
                return Forbidden("Reordering the ingest queue requires ingestion.manage permission.");
            if (!Guid.TryParse(queueId, out var id))
                return EndpointJson.BadRequest("invalid_queue_id", "A UUID queueId is required.");
            var request = await EndpointJson.ReadJsonAsync<MoveQueueItemRequest>(http.Request, ct);
            if (request is null || string.IsNullOrWhiteSpace(request.Direction))
                return EndpointJson.BadRequest("invalid_json", "Request body must specify direction: up, down, top, or bottom.");
            try
            {
                var snap = await queue.MoveAsync(id, request.Direction, ct);
                return Results.Json(IngestQueueService.ToJson(snap));
            }
            catch (ArgumentException ex) { return EndpointJson.BadRequest("invalid_direction", ex.Message); }
            catch (KeyNotFoundException ex) { return EndpointJson.NotFound("queue_item_not_found", ex.Message); }
        }).WithTags("admin").Accepts<MoveQueueItemRequest>("application/json");

        app.MapPost("/v1/admin/ingest/queue/{queueId}/cancel", async (
            string queueId,
            HttpContext http,
            PlatformAuthorization authorization,
            IngestQueueService queue,
            CancellationToken ct) =>
        {
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Ingest, ct))
                return Forbidden("Cancelling a queued ingest item requires ingestion.manage permission.");
            if (!Guid.TryParse(queueId, out var id))
                return EndpointJson.BadRequest("invalid_queue_id", "A UUID queueId is required.");
            var (cancelled, snap) = await queue.CancelItemAsync(id, ct);
            return Results.Json(new JsonObject
            {
                ["object"] = "ingest.queue.cancel",
                ["cancelled"] = cancelled is not null,
                ["queue"] = IngestQueueService.ToJson(snap),
            });
        }).WithTags("admin");

        app.MapPost("/v1/admin/ingest/queue/clear", async (
            HttpContext http,
            PlatformAuthorization authorization,
            IngestQueueService queue,
            CancellationToken ct) =>
        {
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Ingest, ct))
                return Forbidden("Clearing the ingest queue requires ingestion.manage permission.");
            ClearQueueRequest? request = null;
            if (http.Request.ContentLength is > 0)
                request = await EndpointJson.ReadJsonAsync<ClearQueueRequest>(http.Request, ct);
            try
            {
                var (affected, snap) = await queue.ClearAsync(request?.Scope ?? "finished", ct);
                return Results.Json(new JsonObject
                {
                    ["object"] = "ingest.queue.clear",
                    ["affected"] = affected,
                    ["queue"] = IngestQueueService.ToJson(snap),
                });
            }
            catch (ArgumentException ex)
            {
                return EndpointJson.BadRequest("invalid_scope", ex.Message);
            }
        }).WithTags("admin");

        app.MapPost("/v1/admin/ingest/category", async (HttpContext http, PlatformAuthorization authorization, IngestQueueService queue, CancellationToken ct) =>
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
                string sourceLabel = slug == "foundation" ? "foundation" : $"category:{slug}";
                var enqueued = await queue.EnqueueAsync(
                    [new IngestQueueService.EnqueueItemSpec("category", sourceLabel)],
                    canonicalOrder: false, allowDuplicate: false, insertAtFront: false, ct);
                var item = enqueued.Items.FirstOrDefault() ?? enqueued.Deduplicated[0];
                bool startedNow = item.Status == "running";
                int? qPos = startedNow ? null : enqueued.Snapshot.Pending.ToList().FindIndex(x => x.QueueId == item.QueueId) + 1;
                return Results.Json(new JsonObject
                {
                    ["object"] = "ingest.process",
                    ["queue_id"] = item.QueueId.ToString("D"),
                    ["queue_position"] = qPos is > 0 ? qPos : null,
                    ["pid"] = item.Pid ?? 0,
                    ["process_run_id"] = item.ProcessRunId?.ToString("D"),
                    ["source"] = sourceLabel,
                    ["category"] = slug,
                    ["sources"] = new JsonArray(members.Select(static m => (JsonNode)JsonValue.Create(m.Name)!).ToArray()),
                    ["path"] = item.TargetPath,
                    ["cli"] = IngestProcessRunner.ResolveCliBinary() ?? "laplace",
                    ["arguments"] = new JsonArray(
                        (slug == "foundation" ? new[] { "ingest", "foundation" } : new[] { "ingest", "category", slug })
                        .Select(static value => (JsonNode)JsonValue.Create(value)!).ToArray()),
                    ["started_at"] = (item.StartedAt ?? item.CreatedAt).ToString("O"),
                    ["status"] = startedNow ? "started" : "queued",
                    ["note"] = startedNow
                        ? $"Started deduplication-ordered ingestion for {DescribeCategory(slug).Label} ({members.Length} sources). Follow live output and the ingestion journal below."
                        : $"Queued {DescribeCategory(slug).Label} ({members.Length} sources) at position #{qPos} in the sequential ingest queue.",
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

        app.MapPost("/v1/admin/ingest/start", async (StartRequest request, IngestQueueService queue, CancellationToken ct) =>
        {
            try
            {
                var enqueued = await queue.EnqueueAsync(
                    [new IngestQueueService.EnqueueItemSpec("source", request.Source, request.Path, request.Arguments)],
                    canonicalOrder: false, allowDuplicate: false, insertAtFront: false, ct);
                var item = enqueued.Items.FirstOrDefault() ?? enqueued.Deduplicated[0];
                bool startedNow = item.Status == "running";
                int? qPos = startedNow ? null : enqueued.Snapshot.Pending.ToList().FindIndex(x => x.QueueId == item.QueueId) + 1;
                var argsList = new List<string> { "ingest", item.SourceName };
                if (item.TargetPath is not null) argsList.Add(item.TargetPath);
                argsList.AddRange(item.Arguments);
                return Results.Json(new JsonObject
                {
                    ["object"] = "ingest.process",
                    ["queue_id"] = item.QueueId.ToString("D"),
                    ["queue_position"] = qPos is > 0 ? qPos : null,
                    ["pid"] = item.Pid ?? 0,
                    ["process_run_id"] = item.ProcessRunId?.ToString("D"),
                    ["source"] = item.SourceName,
                    ["path"] = item.TargetPath,
                    ["cli"] = IngestProcessRunner.ResolveCliBinary() ?? "laplace",
                    ["arguments"] = new JsonArray(argsList
                        .Select(value => (JsonNode)JsonValue.Create(value)!).ToArray()),
                    ["started_at"] = (item.StartedAt ?? item.CreatedAt).ToString("O"),
                    ["status"] = startedNow ? "started" : "queued",
                    ["note"] = startedNow
                        ? "Follow the canonical ingest journal for run progress and completion."
                        : $"Queued {item.SourceName} at position #{qPos} — runs automatically after the active job completes.",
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
            string? kind,
            string? parent_run_id,
            bool? include_unmapped,
            CancellationToken ct) =>
        {
            if (limit is <= 0 || (all == true && limit.HasValue))
                return EndpointJson.BadRequest("invalid_limit", "Choose all or a positive limit.");
            if (source_id is not null && (source_id.Length != 32 || !source_id.All(Uri.IsHexDigit)))
                return EndpointJson.BadRequest("invalid_source_id", "A 32-digit hexadecimal witness ID is required.");
            Guid? parentGuid = null;
            if (!string.IsNullOrWhiteSpace(parent_run_id))
            {
                if (!Guid.TryParse(parent_run_id, out var parsedParent))
                    return EndpointJson.BadRequest("invalid_parent_run_id", "A UUID parent_run_id is required.");
                parentGuid = parsedParent;
            }
            string? effectiveKind = string.IsNullOrWhiteSpace(kind) ? "recipe" : kind.Trim().ToLowerInvariant();
            string[]? allowedRecipes = (include_unmapped != true && effectiveKind == "recipe" && source_id is null && parentGuid is null)
                ? RecipeStudioService.RecipeNames()
                : null;
            int count = all == true ? int.MaxValue : limit ?? 25;
            JsonArray rows;
            try { rows = await journal.ListRunsAsync(count == int.MaxValue ? count : count + 1, substrate, ct,
                    source_id?.ToLowerInvariant(), LinkedRecipes(linked), effectiveKind, parentGuid, allowedRecipes); }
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

        app.MapGet("/v1/admin/ingest/runs/{runId}/events", async (
            string runId,
            IngestJournalService journal,
            SubstrateClient substrate,
            int? limit,
            string? level,
            long? after,
            long? before,
            bool? latest,
            CancellationToken ct) =>
        {
            if (!Guid.TryParse(runId, out var guid))
                return EndpointJson.BadRequest("invalid_run_id", "A UUID run_id is required.");
            if (limit is <= 0)
                return EndpointJson.BadRequest("invalid_limit", "Choose a positive limit.");
            if (before is <= 0 || after is <= 0 || (before.HasValue && after.HasValue) ||
                (latest == true && (before.HasValue || after.HasValue)))
                return EndpointJson.BadRequest("invalid_cursor", "Use one positive event ID (before or after) or latest.");
            int count = limit ?? 250;
            JsonArray rows;
            try
            {
                rows = await journal.ListEventsAsync(guid, count, substrate, ct,
                    string.IsNullOrWhiteSpace(level) ? null : level.Trim().ToLowerInvariant(), after, before, latest == true);
            }
            catch (IngestJournalUnavailableException ex) { return EndpointJson.ServiceUnavailable("journal_unavailable", ex.Message); }
            bool more = rows.Count > count;
            if (more) rows.RemoveAt(count);
            bool reverse = latest == true || before.HasValue;
            string? first = rows.Count > 0 ? rows[0]!["event_id_text"]!.GetValue<string>() : null;
            string? last = rows.Count > 0 ? rows[^1]!["event_id_text"]!.GetValue<string>() : null;
            var result = new JsonObject
            {
                ["object"] = "list",
                ["name"] = "app.ingest_run_events",
                ["before"] = (reverse ? more : after.HasValue) ? first : null,
                ["after"] = (reverse ? before.HasValue : more) ? last : null,
                ["truncated_at"] = more ? (int?)count : null,
                ["rows"] = rows,
            };
            return Results.Json(result);
        }).WithTags("admin");

        app.MapPost("/v1/admin/ingest/runs/prune-unmapped", async (
            HttpContext http,
            PlatformAuthorization authorization,
            IngestJournalService journal,
            CancellationToken ct) =>
        {
            if (!await authorization.AllowsAsync(http, PlatformPolicy.Ingest, ct))
                return Forbidden("Pruning ingest journal history requires ingestion.manage permission.");

            var result = await journal.ClearHistoryAsync(ct, http.RequestServices.GetRequiredService<SubstrateClient>(),
                preserveRecipes: RecipeStudioService.RecipeNames());
            return Results.Json(new JsonObject
            {
                ["object"] = "list",
                ["name"] = "app.ingest_runs_prune",
                ["rows"] = new JsonArray(result),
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
