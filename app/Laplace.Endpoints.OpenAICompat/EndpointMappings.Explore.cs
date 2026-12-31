using Laplace.Api.Contracts;
using Laplace.Data;
using Laplace.Engine.Core;

namespace Laplace.Endpoints.OpenAICompat;

internal static partial class ExploreEndpoints
{
    private static readonly Lock MediaCacheLock = new();
    private static readonly Dictionary<(Hash128 Id, long Frame), LinkedListNode<((Hash128 Id, long Frame) Key, SubstrateMediaBlob Blob)>> MediaBlobMap = new();
    private static readonly LinkedList<((Hash128 Id, long Frame) Key, SubstrateMediaBlob Blob)> MediaBlobLru = new();
    private static long MediaCacheBytes;
    private const long MaxMediaCacheBytes = 64L * 1024 * 1024;

    private static bool TryGetCachedMedia((Hash128 Id, long Frame) key, out SubstrateMediaBlob? blob)
    {
        lock (MediaCacheLock)
        {
            if (MediaBlobMap.TryGetValue(key, out var node))
            {
                MediaBlobLru.Remove(node);
                MediaBlobLru.AddFirst(node);
                blob = node.Value.Blob;
                return true;
            }
        }
        blob = null;
        return false;
    }

    private static void CacheMedia((Hash128 Id, long Frame) key, SubstrateMediaBlob blob)
    {
        if (blob.Bytes.Length > MaxMediaCacheBytes / 2) return;
        lock (MediaCacheLock)
        {
            if (MediaBlobMap.ContainsKey(key)) return;
            var node = MediaBlobLru.AddFirst((key, blob));
            MediaBlobMap[key] = node;
            MediaCacheBytes += blob.Bytes.Length;
            while (MediaCacheBytes > MaxMediaCacheBytes && MediaBlobLru.Last is { } oldest)
            {
                MediaBlobLru.RemoveLast();
                MediaBlobMap.Remove(oldest.Value.Key);
                MediaCacheBytes -= oldest.Value.Blob.Bytes.Length;
            }
        }
    }

    private static IResult Unavailable(WebApplication app, string code, InvalidOperationException exception)
    {
        app.Logger.LogError(exception, "Explore operation unavailable: {FailureCode}", code);
        return EndpointJson.ServiceUnavailable(code, exception.Message);
    }

    public static void MapExploreEndpoints(this WebApplication app)
    {
        MapMatchupEndpoints(app);

        app.MapGet("/v1/explore/browse", async (
            string? q,
            int? offset,
            int? limit,
            int? capacity,
            string? mode,
            EngineRuntimeService engine,
            ISubstrateClient substrate,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(q))
                return EndpointJson.BadRequest("invalid_request_error", "Query parameter 'q' is required.");

            if (offset < 0 || limit < 0 || capacity < 1)
                return EndpointJson.BadRequest("invalid_request_error", "Offset and limit must be nonnegative and capacity must be positive.");
            bool discover = !string.Equals(mode, "direct", StringComparison.OrdinalIgnoreCase);
            if (mode is not null && discover && !string.Equals(mode, "discover", StringComparison.OrdinalIgnoreCase))
                return EndpointJson.BadRequest("invalid_request_error", "Mode must be discover or direct.");
            if (engine.Runtime is not INameReader reader)
                return EndpointJson.ServiceUnavailable("decompose_unavailable",
                    engine.Unavailable ?? "Engine name reader unavailable.");
            NameKeys keys;
            try
            {
                ct.ThrowIfCancellationRequested();
                keys = reader.ResolveNameKeys(q, discover);
            }
            catch (InvalidOperationException ex)
            {
                return Unavailable(app, "decompose_unavailable", ex);
            }

            var result = await substrate.ExploreBrowseAsync(
                q,
                keys.Root.ToHex(),
                keys.Members.Select(static id => id.ToHex()).ToArray(),
                keys.Variants.Select(static id => id.ToHex()).ToArray(),
                discover,
                offset ?? 0,
                limit ?? 50,
                capacity ?? 2048,
                ct);
            return Results.Json(result);
        })
        .RequireRateLimiting("public-query")
        .WithTags("explore")
        .Produces<ExploreBrowseResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/catalog", async (ISubstrateClient substrate, bool? fresh, bool? include_relations, CancellationToken ct) =>
        {
            var catalog = await substrate.ExploreCatalogAsync(ct, fresh == true, include_relations != false);
            return Results.Json(catalog);
        })
        .RequireRateLimiting("public-query")
        .WithTags("explore")
        .Produces<ExploreCatalogResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/leaderboard", async (
            HttpRequest request,
            int? offset,
            int? limit,
            string? sort,
            short? tier,
            string? lang,
            ISubstrateClient substrate,
            CancellationToken ct) =>
        {
            if (offset < 0 || limit < 1)
                return EndpointJson.BadRequest("invalid_request_error", "Offset must be nonnegative and limit must be positive.");
            var normalizedSort = string.IsNullOrWhiteSpace(sort) ? "standing" : sort.Trim().ToLowerInvariant();
            if (tier < 0 || normalizedSort is not ("standing" or "rating" or "confidence" or "witnesses" or "matches"))
                return EndpointJson.BadRequest("invalid_request_error", "Specify a nonnegative tier and a supported leaderboard order.");
            var preferredLang = OperatorLanguage.Resolve(request, lang)?.Code;
            var page = await substrate.ExploreLeaderboardAsync(
                offset ?? 0,
                limit ?? 25,
                normalizedSort,
                tier,
                preferredLang,
                ct);
            return Results.Json(page);
        })
        .RequireRateLimiting("public-query")
        .WithTags("explore")
        .Produces<ExploreLeaderboardResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/resolve", async (string? reference, ISubstrateClient substrate, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(reference))
                return EndpointJson.BadRequest("invalid_request_error", "Query parameter 'reference' is required.");

            var resolved = await substrate.ExploreResolveAsync(reference, ct);
            if (resolved is null)
                return EndpointJson.NotFound("entity_not_found", $"No entity for reference '{reference}'.");

            return Results.Json(resolved);
        })
        .WithTags("explore")
        .Produces<ExploreResolveResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/entities/{idHex}/parents", async (
            HttpRequest request, string idHex, int? offset, int? limit, ISubstrateClient substrate,
            IBillingOrchestrator billing, CancellationToken ct) =>
        {
            if (offset < 0 || limit < 1)
                return EndpointJson.BadRequest("invalid_request_error", "Use a nonnegative offset and a positive limit.");
            return await RunGatedExploreAsync(request, billing, "visualization.deep_export", ct, async gateQuote =>
            {
                var page = await substrate.ExploreParentsAsync(idHex, offset ?? 0, limit ?? 24, ct);
                if (page is null)
                    return EndpointJson.BadRequest("invalid_request_error", "Invalid entity ID or page outside this branch.");
                if (gateQuote is not null) await billing.MarkConsumedAndRecordAsync(gateQuote, ct);
                return Results.Json(page);
            });
        })
        .RequireRateLimiting("public-query")
        .WithTags("explore")
        .Produces<ExploreParents>()
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status402PaymentRequired)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/entities/{idHex}/branch", async (
            HttpRequest request, string idHex, int? offset, int? limit, ISubstrateClient substrate,
            IBillingOrchestrator billing, CancellationToken ct) =>
        {
            if (offset < 0 || limit < 1)
                return EndpointJson.BadRequest("invalid_request_error", "Use a nonnegative offset and a positive limit.");
            return await RunGatedExploreAsync(request, billing, "inspect", ct, async gateQuote =>
            {
                var page = await substrate.ExploreBranchAsync(idHex, offset ?? 0, limit ?? 24, ct);
                if (page is null)
                    return EndpointJson.BadRequest("invalid_request_error", "Invalid entity ID or page outside this branch.");
                if (gateQuote is not null) await billing.MarkConsumedAndRecordAsync(gateQuote, ct);
                return Results.Json(page);
            });
        })
        .RequireRateLimiting("public-query")
        .WithTags("explore")
        .Produces<ExploreBranch>()
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapPost("/v1/explore/entities/labels", async (
            string[] ids, short? max_tier, ISubstrateClient substrate, CancellationToken ct) =>
        {
            if (max_tier < 0)
                return EndpointJson.BadRequest("invalid_request_error", "The inline text tier must be nonnegative.");
            var labels = await substrate.ExploreLabelsAsync(ids, max_tier ?? 7, ct);
            return labels is null
                ? EndpointJson.BadRequest("invalid_request_error", "Supply one or more entity IDs, each 32 hexadecimal characters.")
                : Results.Json(labels);
        })
        .RequireRateLimiting("public-query")
        .WithTags("explore")
        .Produces<Dictionary<string, string?>>()
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/entities/{idHex}", async (
            string idHex,
            ISubstrateClient substrate,
            EngineRuntimeService engine,
            CancellationToken ct) =>
        {
            if (!Hash128.TryParseHex(idHex, out var id))
                return EndpointJson.BadRequest("invalid_request_error", "Invalid entity id hex.");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var previewTask = substrate.ExploreEntityPreviewAsync(idHex, ct);
            var recordTask = substrate.EntityRecordAsync(idHex, ct);
            await Task.WhenAll(previewTask, recordTask);
            var preview = previewTask.Result;
            if (preview is null)
                return EndpointJson.BadRequest("invalid_request_error", "Invalid entity id hex.");
            var record = recordTask.Result;

            EntitySheetMediaMeta? media = null;
            if ((preview.Tier ?? 0) >= 2 && engine.Runtime is IMediaReader reader)
            {
                var info = await Task.Run(() => reader.ProbeMedia(id, ct), ct);
                if (info is not null)
                {
                    media = new EntitySheetMediaMeta(
                        info.MediaKind, info.MimeType, info.Codec,
                        info.Width, info.Height, info.Channels,
                        info.SampleRate, info.FrameCount);
                }
            }

            var highways = new List<string>();
            if (!string.IsNullOrWhiteSpace(preview.HighwayList))
                highways.AddRange(preview.HighwayList.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (!string.IsNullOrWhiteSpace(preview.HighwaySay))
                highways.Add(preview.HighwaySay);

            var modalities = DetectBootstrapModalities(preview, media, highways);
            sw.Stop();

            return Results.Json(new EntitySheetBootstrapResponse(
                IdHex: preview.IdHex.ToLowerInvariant(),
                Label: preview.Label,
                Tier: preview.Tier,
                Type: preview.Type,
                Category: preview.Category,
                Exists: preview.Exists,
                Hilbert: preview.Hilbert,
                EntityMask: preview.EntityMask,
                PathMask: preview.PathMask,
                Banks: preview.Banks,
                Highways: highways,
                Media: media,
                Standing: record,
                EvidenceCount: preview.EvidenceCount,
                Statement: preview.Statement,
                PreviewFacts: preview.PreviewFacts,
                DetectedModalities: modalities,
                ElapsedMs: sw.ElapsedMilliseconds));
        })
        .WithTags("explore")
        .Produces<EntitySheetBootstrapResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/entities/{idHex}/preview", async (
            string idHex, ISubstrateClient substrate, CancellationToken ct) =>
        {
            var preview = await substrate.ExploreEntityPreviewAsync(idHex, ct);
            if (preview is null)
                return EndpointJson.BadRequest("invalid_request_error", "Invalid entity id hex.");

            return Results.Json(preview);
        })
        .WithTags("explore")
        .Produces<ExploreEntityPreviewResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        // An unwitnessed reference, keyed by its surface because a content id does
        // not reverse to text. Its anchor is computed in-process from content and its
        // neighbours come from the bound-anchor KNN; absence of the entity is answered
        // with navigable structure, not an error.
        app.MapGet("/v1/explore/notfound", async (
            string? reference,
            int? geodesic_k,
            int? frechet_k,
            double? frechet_max,
            int? suggestion_limit,
            ExploreDecomposeService decompose,
            ISubstrateClient substrate,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(reference))
                return EndpointJson.BadRequest("invalid_request_error", "Query parameter 'reference' is required.");

            if (geodesic_k < 0 || frechet_k < 0 || suggestion_limit < 0 ||
                (frechet_max is double distance && (!double.IsFinite(distance) || distance < 0)))
                return EndpointJson.BadRequest("invalid_request_error", "Neighbor counts and distance must be finite and nonnegative.");
            var surface = reference;
            var anchor = decompose.ComputeAnchor(surface);
            var neighbors = await substrate.ExploreAnchorNeighborsAsync(
                anchor,
                geodesic_k ?? 12,
                frechet_k ?? 12,
                frechet_max ?? 0.5,
                ct);

            // Only nominate recorded neighbors. Confirm the exact label's own
            // identity before ranking it, excluding shortened display strings.
            var surfaces = neighbors.Where(n => !string.IsNullOrEmpty(n.Label) && n.Label != surface)
                .Select(n => n.Label).Distinct(StringComparer.Ordinal).ToArray();
            var witnessed = suggestion_limit == 0 ? [] : await substrate.WitnessedWordsAsync(surfaces, ct);
            var confirmed = witnessed.Where(w => neighbors.Any(n => n.Label == w.Surface &&
                StringComparer.OrdinalIgnoreCase.Equals(n.IdHex, w.IdHex))).ToArray();
            var suggestionRows = LaplaceEngineAbi.RankForms(surface,
                    confirmed.Select(w => (w.Surface, w.Witnesses)).ToArray())
                .Take(suggestion_limit ?? 8)
                .Select(m => new ExploreSuggestion(confirmed[m.Ordinal].Surface, confirmed[m.Ordinal].IdHex, m.Edits))
                .ToList();

            return Results.Json(new ExploreNotFoundResponse(
                Reference: surface,
                WordIdHex: anchor.WordIdHex,
                Exists: false,
                Coord: new[] { anchor.Cx, anchor.Cy, anchor.Cz, anchor.Cm },
                Decomposition: anchor.Decomposition,
                Neighbors: neighbors,
                Suggestions: suggestionRows,
                DidYouMean: suggestionRows.Count > 0 ? suggestionRows[0].Surface : null));
        })
        .WithTags("explore")
        .Produces<ExploreNotFoundResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/media", async (
            int? limit,
            ISubstrateClient substrate,
            EngineRuntimeService engine,
            CancellationToken ct) =>
        {
            if (engine.Runtime is not IMediaReader reader)
                return Results.Json(new ErrorResponse(new ErrorBody("service_unavailable", "media_unavailable",
                    engine.Unavailable ?? "Engine media reader is unavailable.")), statusCode: StatusCodes.Status503ServiceUnavailable);
            int maxItems = Math.Clamp(limit ?? 24, 1, 64);
            var catalog = await substrate.ExploreCatalogAsync(ct, fresh: false, includeRelations: false);
            var mediaSources = catalog.Sources
                .Where(s => string.Equals(s.Layer, "media", StringComparison.OrdinalIgnoreCase)
                         || string.Equals(s.SourceSlug, "laplace-assets", StringComparison.OrdinalIgnoreCase))
                .Where(s => !string.IsNullOrWhiteSpace(s.IdHex))
                .ToArray();

            var items = new List<object>();
            var byAssetKey = new Dictionary<(string Source, string Label), (int Index, string Codec)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var src in mediaSources)
            {
                if (items.Count >= maxItems) break;
                var trunkBranch = await substrate.ExploreBranchAsync(src.IdHex!, 0, 16, ct);
                if (trunkBranch is null) continue;
                var candidateIds = new List<string>();
                foreach (var v in trunkBranch.Vertices)
                {
                    if (string.IsNullOrWhiteSpace(v.ChildIdHex)) continue;
                    var sub = await substrate.ExploreBranchAsync(v.ChildIdHex, 0, maxItems * 2, ct);
                    if (sub is not null && sub.Vertices.Count > 0)
                    {
                        foreach (var child in sub.Vertices)
                            if (!string.IsNullOrWhiteSpace(child.ChildIdHex))
                                candidateIds.Add(child.ChildIdHex);
                    }
                    else
                    {
                        candidateIds.Add(v.ChildIdHex);
                    }
                }
                foreach (var cid in candidateIds)
                {
                    if (!seen.Add(cid) || !Hash128.TryParseHex(cid, out var h)) continue;
                    var info = await Task.Run(() => reader.ProbeMedia(h, ct), ct);
                    if (info is null) continue;
                    string label = cid[..12];
                    var preview = await substrate.ExploreBranchAsync(cid, 0, 2, ct);
                    if (preview?.Vertices.FirstOrDefault()?.ChildIdHex is { } metaId)
                    {
                        var labels = await substrate.ExploreLabelsAsync([metaId], 7, ct);
                        if (labels is not null && labels.TryGetValue(metaId, out var rawLbl) && !string.IsNullOrWhiteSpace(rawLbl))
                        {
                            var match = System.Text.RegularExpressions.Regex.Match(rawLbl, @"filename\s*[·:]\s*([^\]]+)");
                            label = match.Success ? match.Groups[1].Value.Trim() : rawLbl.Trim();
                        }
                    }
                    var entry = new
                    {
                        id_hex = cid.ToLowerInvariant(),
                        label,
                        source = src.Key,
                        media_kind = info.MediaKind,
                        mime_type = info.MimeType,
                        codec = info.Codec,
                        width = info.Width,
                        height = info.Height,
                        channels = info.Channels,
                        sample_rate = info.SampleRate,
                        frame_count = info.FrameCount
                    };
                    var assetKey = (src.Key ?? string.Empty, label);
                    if (byAssetKey.TryGetValue(assetKey, out var existing))
                    {
                        // Prefer lp-image-v2 (2D patch DAG) over superseded lp-image-v1 scanline encoding.
                        if (string.Equals(info.Codec, "lp-image-v2", StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(existing.Codec, "lp-image-v2", StringComparison.OrdinalIgnoreCase))
                        {
                            items[existing.Index] = entry;
                            byAssetKey[assetKey] = (existing.Index, info.Codec);
                        }
                        continue;
                    }
                    if (items.Count >= maxItems) continue;
                    byAssetKey[assetKey] = (items.Count, info.Codec);
                    items.Add(entry);
                }
            }
            return Results.Json(new { items, total = items.Count });
        })
        .WithTags("explore");

        app.MapGet("/v1/explore/entities/{idHex}/media/meta", async (
            string idHex,
            EngineRuntimeService engine,
            CancellationToken ct) =>
        {
            if (!Hash128.TryParseHex(idHex, out var id))
                return EndpointJson.BadRequest("invalid_request_error", "Invalid entity id hex.");
            if (engine.Runtime is not IMediaReader reader)
                return Results.Json(new ErrorResponse(new ErrorBody("service_unavailable", "media_unavailable",
                    engine.Unavailable ?? "Engine media reader is unavailable.")), statusCode: StatusCodes.Status503ServiceUnavailable);
            var info = await Task.Run(() => reader.ProbeMedia(id, ct), ct);
            if (info is null)
                return Results.NotFound(new ErrorResponse(new ErrorBody("not_found", "not_media", "Entity is not a realizable media codec root.")));
            return Results.Json(new
            {
                id_hex = id.ToHex(),
                media_kind = info.MediaKind,
                mime_type = info.MimeType,
                codec = info.Codec,
                width = info.Width,
                height = info.Height,
                channels = info.Channels,
                sample_rate = info.SampleRate,
                frame_count = info.FrameCount
            });
        })
        .WithTags("explore");

        app.MapGet("/v1/explore/entities/{idHex}/media", async (
            HttpContext http,
            string idHex,
            long? frame,
            bool? thumb,
            EngineRuntimeService engine,
            CancellationToken ct) =>
        {
            if (!Hash128.TryParseHex(idHex, out var id))
                return EndpointJson.BadRequest("invalid_request_error", "Invalid entity id hex.");
            if (engine.Runtime is not IMediaReader reader)
                return Results.Json(new ErrorResponse(new ErrorBody("service_unavailable", "media_unavailable",
                    engine.Unavailable ?? "Engine media reader is unavailable.")), statusCode: StatusCodes.Status503ServiceUnavailable);
            long effectiveFrame = thumb == true ? -2L : (frame ?? 0L);
            string etag = thumb == true ? $"\"{id.ToHex()}-thumb\"" : $"\"{id.ToHex()}-f{effectiveFrame}\"";
            if (string.Equals(http.Request.Headers.IfNoneMatch.ToString(), etag, StringComparison.Ordinal))
                return Results.StatusCode(StatusCodes.Status304NotModified);
            var cacheKey = (id, effectiveFrame);
            if (!TryGetCachedMedia(cacheKey, out var blob) || blob is null)
            {
                blob = await Task.Run(() => reader.RealizeMedia(id, effectiveFrame, ct), ct);
                if (blob is null)
                    return Results.NotFound(new ErrorResponse(new ErrorBody("not_found", "not_media", "Entity is not a realizable media codec root.")));
                CacheMedia(cacheKey, blob);
            }
            http.Response.Headers.ETag = etag;
            http.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            return Results.File(blob.Bytes, blob.Info.MimeType);
        })
        .WithTags("explore");

        app.MapGet("/v1/explore/entities/{idHex}", async (
            HttpRequest request,
            string idHex,
            int? consensus_limit,
            int? evidence_limit,
            int? lexicon_rounds,
            bool? full,
            int? hops,
            int? fanout,
            int? max_nodes,
            string? families,
            short? min_tier,
            short? max_tier,
            long? min_witnesses,
            string? lang,
            ISubstrateClient substrate,
            IBillingOrchestrator billing,
            CancellationToken ct) =>
        {
            if (!ExploreWindow.Valid(consensus_limit) || !ExploreWindow.Valid(evidence_limit))
                return EndpointJson.BadRequest("invalid_request_error", "Limits must be -1 for all rows or between 0 and 2147483646.");
            if (lexicon_rounds is < 1)
                return EndpointJson.BadRequest("invalid_request_error", "Lexicon rounds must be positive.");
            if (hops < 0 || fanout < 1 || max_nodes < 0)
                return EndpointJson.BadRequest("invalid_request_error", "Hops and max_nodes must be nonnegative. Lexicon fanout must be positive.");
            if (max_nodes is null && DeriveGraphNodeCapacity(hops ?? 0, fanout ?? 24) is null)
                return EndpointJson.BadRequest("invalid_request_error", "Specify max_nodes when the full graph exceeds the int4 node range.");
            if (!TryParseGraphWalkOptions(families, min_tier, max_tier, min_witnesses, out var graphOptions, out var graphError))
                return EndpointJson.BadRequest("invalid_request_error", graphError!);

            bool fullScan = full == true;
            var options = new ExploreEntityReadOptions(
                ConsensusLimit: fullScan ? -1 : (consensus_limit ?? 80),
                EvidenceLimit: fullScan ? -1 : (evidence_limit ?? 40),
                PreferredLang: OperatorLanguage.Resolve(request, lang)?.Code,
                Full: fullScan,
                LexiconRounds: lexicon_rounds,
                Hops: hops ?? 0,
                Fanout: fanout ?? 24,
                MaxNodes: max_nodes,
                GraphOptions: graphOptions);

            return await RunGatedExploreAsync(request, billing, "inspect", ct, async gateQuote =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var entity = await substrate.ExploreEntityAsync(idHex, options, ct);
                if (entity is null)
                    return EndpointJson.BadRequest("invalid_request_error", "Invalid entity id hex.");
                sw.Stop();

                if (gateQuote is not null) await billing.MarkConsumedAndRecordAsync(gateQuote, ct);

                bool truncated = entity.Scan?.ConsensusOutTruncated == true || entity.Scan?.ConsensusInTruncated == true || entity.Scan?.EvidenceTruncated == true;
                int loaded = entity.ConsensusOut.Count + entity.ConsensusIn.Count;
                return Results.Json(new ExploreEntityDetailResponse(
                    Id: $"entity-{Guid.NewGuid():N}",
                    Object: "laplace.explore.entity",
                    Created: DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    Entity: entity,
                    Billing: gateQuote is null ? null : QuoteGate.MakeReceipt(gateQuote),
                    Coverage: new CoverageMeta(
                        Loaded: loaded,
                        Total: truncated ? null : loaded,
                        Limit: fullScan ? null : options.ConsensusLimit,
                        Truncated: truncated,
                        TruncationReason: truncated ? "limit" : null,
                        Scope: "consensus_relations",
                        ElapsedMs: sw.ElapsedMilliseconds)));
            });
        })
        .WithTags("explore")
        .Produces<ExploreEntityDetailResponse>()
        .Produces<PaymentRequiredResponse>(StatusCodes.Status402PaymentRequired)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapPost("/v1/explore/decompose", async (
            HttpRequest request, ExploreDecomposeService decompose, CancellationToken ct) =>
        {
            var payload = await EndpointJson.ReadJsonAsync<DecomposeRequest>(request, ct);
            if (payload is null || string.IsNullOrWhiteSpace(payload.Text))
                return EndpointJson.BadRequest("invalid_request_error", "Field 'text' is required.");

            try
            {
                return Results.Json(decompose.Decompose(payload.Text));
            }
            catch (InvalidOperationException ex)
            {
                return Unavailable(app, "decompose_unavailable", ex);
            }
        })
        .WithTags("explore")
        .Accepts<DecomposeRequest>("application/json")
        .Produces<DecomposeResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/unicode/cloud", (ExploreDecomposeService decompose) =>
        {
            try { return Results.Json(decompose.UnicodeCloud()); }
            catch (InvalidOperationException ex) { return Unavailable(app, "unicode_cloud_unavailable", ex); }
        }).WithTags("explore").Produces<UnicodeCloudResponse>();

        app.MapGet("/v1/explore/unicode/positions/{receipt}.bin", (
            HttpContext http,
            string receipt,
            ExploreDecomposeService decompose) =>
        {
            try
            {
                UnicodeCloudResponse meta = decompose.UnicodeCloud();
                if (!string.Equals(receipt, meta.PerfcacheReceiptHex, StringComparison.OrdinalIgnoreCase))
                    return EndpointJson.NotFound("unicode_generation_not_found", "The requested T0 generation is not active.");
                http.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
                http.Response.Headers.ETag = $"\"{meta.PerfcacheReceiptHex}\"";
                return Results.Bytes(decompose.UnicodeCloudPositions(), "application/octet-stream");
            }
            catch (InvalidOperationException ex)
            {
                return Unavailable(app, "unicode_cloud_unavailable", ex);
            }
        }).WithTags("explore").Produces(StatusCodes.Status200OK, contentType: "application/octet-stream");

        app.MapGet("/v1/explore/unicode/{codepoint:min(0):max(1114111)}", (uint codepoint, ExploreDecomposeService decompose) =>
        {
            try { return Results.Json(decompose.UnicodePoint(codepoint)); }
            catch (ArgumentOutOfRangeException) { return EndpointJson.NotFound("unicode_codepoint_not_found", $"U+{codepoint:X} is outside the selected Unicode window."); }
            catch (InvalidOperationException ex) { return Unavailable(app, "unicode_point_unavailable", ex); }
        }).WithTags("explore").Produces<UnicodePointResponse>();

        app.MapPost("/v1/explore/storage-proof", async (
            HttpRequest request,
            ExploreDecomposeService decompose,
            ISubstrateClient substrate,
            CancellationToken ct) =>
        {
            var payload = await EndpointJson.ReadJsonAsync<DecomposeRequest>(request, ct);
            if (payload is null || string.IsNullOrWhiteSpace(payload.Text))
                return EndpointJson.BadRequest("invalid_request_error", "Field 'text' is required.");

            try
            {
                StorageProofResponse proof = decompose.StorageProof(payload.Text);
                string? databaseReceipt = null;
                string? databaseReceiptError = null;
                try
                {
                    databaseReceipt = await substrate.PerfcacheReceiptHexAsync(ct);
                    if (string.IsNullOrWhiteSpace(databaseReceipt))
                        databaseReceiptError = "PostgreSQL returned no T0 perfcache receipt.";
                }
                catch (SubstrateUnavailableException ex)
                {
                    app.Logger.LogWarning(ex, "Storage proof could not obtain the database perfcache receipt.");
                    databaseReceiptError = ex.Message;
                }

                return Results.Json(proof with
                {
                    DatabasePerfcacheReceiptHex = databaseReceipt,
                    DatabasePerfcacheError = databaseReceiptError,
                    PerfcacheAligned = databaseReceipt is null
                        ? null
                        : string.Equals(
                            proof.PerfcacheReceiptHex,
                            databaseReceipt,
                            StringComparison.OrdinalIgnoreCase),
                });
            }
            catch (InvalidOperationException ex)
            {
                return Unavailable(app, "storage_proof_unavailable", ex);
            }
        })
        .WithTags("explore")
        .Accepts<DecomposeRequest>("application/json")
        .Produces<StorageProofResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapPost("/v1/explore/entities/{idHex}/export", async (
            HttpRequest request,
            string idHex,
            ISubstrateClient substrate,
            IBillingOrchestrator billing,
            IReportQuoteCalculator quotes,
            CancellationToken ct) =>
        {
            var payload = await EndpointJson.ReadJsonAsync<ExploreTrainingExportRequest>(request, ct)
                ?? new ExploreTrainingExportRequest();

            if (!ExploreWindow.Valid(payload.ConsensusLimit) || !ExploreWindow.Valid(payload.EvidenceLimit)
                || !ExploreWindow.Valid(payload.MembersLimit) || !ExploreWindow.Valid(payload.PeersLimit))
                return EndpointJson.BadRequest("invalid_request_error", "Export limits must be -1 for all rows or between 0 and 2147483646.");
            if (payload.Hops < 0 || payload.Fanout < 1 || payload.MaxNodes < 0)
                return EndpointJson.BadRequest("invalid_request_error", "Hops and max_nodes must be nonnegative. Lexicon fanout must be positive.");
            if (!TryParseGraphWalkOptions(payload.Families, payload.MinTier, payload.MaxTier, payload.MinWitnesses, out var graphOptions, out var graphError))
                return EndpointJson.BadRequest("invalid_request_error", graphError!);

            bool fullScan = payload.Full;
            int effectiveHops = payload.Hops ?? (payload.IncludeGraph ? 2 : 0);
            if (payload.MaxNodes is null && DeriveGraphNodeCapacity(effectiveHops, payload.Fanout ?? 24) is null)
                return EndpointJson.BadRequest("invalid_request_error", "Specify max_nodes when the full graph exceeds the int4 node range.");
            var options = new ExploreEntityReadOptions(
                ConsensusLimit: fullScan ? -1 : (payload.ConsensusLimit ?? 120),
                EvidenceLimit: fullScan ? -1 : (payload.EvidenceLimit ?? 80),
                PreferredLang: OperatorLanguage.Resolve(request, null)?.Code,
                Full: fullScan,
                Hops: effectiveHops,
                Fanout: payload.Fanout ?? 24,
                MaxNodes: payload.MaxNodes,
                GraphOptions: graphOptions);

            return await RunGatedExploreAsync(request, billing, "recipe.export", ct, async gateQuote =>
            {
                var export = await substrate.ExploreTrainingExportAsync(
                    idHex,
                    options,
                    payload.IncludeMembers,
                    payload.IncludePeers,
                    fullScan ? -1 : (payload.MembersLimit ?? 100),
                    fullScan ? -1 : (payload.PeersLimit ?? 48),
                    ct);
                if (export is null)
                    return EndpointJson.BadRequest("invalid_request_error", "Invalid entity id hex.");

                if (gateQuote is not null) await billing.MarkConsumedAndRecordAsync(gateQuote, ct);

                return Results.Json(new ExploreTrainingExportDetailResponse(
                    Id: $"export-{Guid.NewGuid():N}",
                    Object: "laplace.explore.training_export",
                    Created: DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    Export: export,
                    Billing: gateQuote is null ? null : QuoteGate.MakeReceipt(gateQuote)));
            });
        })
        .WithTags("explore")
        .Accepts<ExploreTrainingExportRequest>("application/json")
        .Produces<ExploreTrainingExportDetailResponse>()
        .Produces<PaymentRequiredResponse>(StatusCodes.Status402PaymentRequired)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/entities/{idHex}/neighbors", async (
            HttpRequest request,
            string idHex,
            int? k,
            ISubstrateClient substrate,
            IBillingOrchestrator billing,
            CancellationToken ct) =>
        {
            return await RunGatedExploreAsync(request, billing, "nn", ct, async gateQuote =>
            {
                var neighbors = await substrate.ExploreNeighborsAsync(idHex, k ?? 10, ct);
                if (neighbors is null)
                    return EndpointJson.BadRequest("invalid_request_error", "Invalid entity id hex.");

                if (gateQuote is not null) await billing.MarkConsumedAndRecordAsync(gateQuote, ct);

                return Results.Json(new ExploreNeighborsDetailResponse(
                    Id: $"neighbors-{Guid.NewGuid():N}",
                    Object: "laplace.explore.neighbors",
                    Created: DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    Neighbors: neighbors,
                    Billing: gateQuote is null ? null : QuoteGate.MakeReceipt(gateQuote)));
            });
        })
        .WithTags("explore")
        .Produces<ExploreNeighborsDetailResponse>()
        .Produces<PaymentRequiredResponse>(StatusCodes.Status402PaymentRequired)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/entities/{idHex}/members", async (
            HttpRequest request,
            string idHex,
            int? limit,
            ISubstrateClient substrate,
            IBillingOrchestrator billing,
            CancellationToken ct) =>
        {
            if (!ExploreWindow.Valid(limit))
                return EndpointJson.BadRequest("invalid_request_error", "Use -1 for all links or a nonnegative limit below 2147483647.");
            return await RunGatedExploreAsync(request, billing, "visualization.deep_export", ct, async gateQuote =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var members = await substrate.ExploreMembersAsync(idHex, limit ?? 100, ct);
                if (members is null)
                    return EndpointJson.BadRequest("invalid_request_error", "Invalid entity id hex.");
                sw.Stop();

                if (gateQuote is not null) await billing.MarkConsumedAndRecordAsync(gateQuote, ct);

                bool truncated = members.Truncated == true;
                return Results.Json(new ExploreMembersDetailResponse(
                    Id: $"members-{Guid.NewGuid():N}",
                    Object: "laplace.explore.members",
                    Created: DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    Members: members,
                    Billing: gateQuote is null ? null : QuoteGate.MakeReceipt(gateQuote),
                    Coverage: new CoverageMeta(
                        Loaded: members.Members.Count,
                        Total: truncated ? null : members.Members.Count,
                        Limit: members.Limit ?? limit,
                        Truncated: truncated,
                        TruncationReason: truncated ? "limit" : null,
                        Scope: "members",
                        ElapsedMs: sw.ElapsedMilliseconds)));
            });
        })
        .WithTags("explore")
        .Produces<ExploreMembersDetailResponse>()
        .Produces<PaymentRequiredResponse>(StatusCodes.Status402PaymentRequired)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/entities/{idHex}/peers", async (
            HttpRequest request,
            string idHex,
            int? limit,
            ISubstrateClient substrate,
            IBillingOrchestrator billing,
            CancellationToken ct) =>
        {
            if (!ExploreWindow.Valid(limit))
                return EndpointJson.BadRequest("invalid_request_error", "Use -1 for all links or a nonnegative limit below 2147483647.");
            return await RunGatedExploreAsync(request, billing, "visualization.deep_export", ct, async gateQuote =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var peers = await substrate.ExplorePeersAsync(idHex, limit ?? 48, ct);
                if (peers is null)
                    return EndpointJson.BadRequest("invalid_request_error", "Invalid entity id hex.");
                sw.Stop();

                if (gateQuote is not null) await billing.MarkConsumedAndRecordAsync(gateQuote, ct);

                bool truncated = peers.Truncated == true;
                return Results.Json(new ExplorePeersDetailResponse(
                    Id: $"peers-{Guid.NewGuid():N}",
                    Object: "laplace.explore.peers",
                    Created: DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    Peers: peers,
                    Billing: gateQuote is null ? null : QuoteGate.MakeReceipt(gateQuote),
                    Coverage: new CoverageMeta(
                        Loaded: peers.Peers.Count,
                        Total: truncated ? null : peers.Peers.Count,
                        Limit: peers.Limit ?? limit,
                        Truncated: truncated,
                        TruncationReason: truncated ? "limit" : null,
                        Scope: peers.PeerScope ?? "peers",
                        ElapsedMs: sw.ElapsedMilliseconds)));
            });
        })
        .WithTags("explore")
        .Produces<ExplorePeersDetailResponse>()
        .Produces<PaymentRequiredResponse>(StatusCodes.Status402PaymentRequired)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/entities/{idHex}/containers", async (
            HttpRequest request,
            string idHex,
            int? max_hops,
            int? limit,
            int? offset,
            ISubstrateClient substrate,
            IBillingOrchestrator billing,
            CancellationToken ct) =>
        {
            if (max_hops < 0 || limit < 0 || offset < 0)
                return EndpointJson.BadRequest("invalid_request_error", "Container walk bounds must be nonnegative.");
            return await RunGatedExploreAsync(request, billing, "visualization.deep_export", ct, async gateQuote =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                int reqLimit = limit ?? 200;
                int reqOffset = offset ?? 0;
                var containers = await substrate.ExploreContainersAsync(
                    idHex, max_hops ?? 2, reqLimit, reqOffset, ct);
                if (containers is null)
                    return EndpointJson.BadRequest("invalid_request_error", "Invalid entity id hex.");
                sw.Stop();

                if (gateQuote is not null) await billing.MarkConsumedAndRecordAsync(gateQuote, ct);

                bool truncated = containers.TotalCount is long tc
                    ? (reqOffset + containers.Containers.Count) < tc
                    : containers.Containers.Count >= reqLimit;
                return Results.Json(new ExploreContainersDetailResponse(
                    Id: $"containers-{Guid.NewGuid():N}",
                    Object: "laplace.explore.containers",
                    Created: DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    Containers: containers,
                    Billing: gateQuote is null ? null : QuoteGate.MakeReceipt(gateQuote),
                    Coverage: new CoverageMeta(
                        Loaded: containers.Containers.Count,
                        Total: containers.TotalCount,
                        Offset: reqOffset,
                        Limit: reqLimit,
                        Truncated: truncated,
                        TruncationReason: truncated ? "limit" : null,
                        Scope: "containers",
                        ElapsedMs: sw.ElapsedMilliseconds)));
            });
        })
        .WithTags("explore")
        .Produces<ExploreContainersDetailResponse>()
        .Produces<PaymentRequiredResponse>(StatusCodes.Status402PaymentRequired)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/shape", async (
            string? x,
            string? y,
            ExploreDecomposeService decompose,
            ISubstrateClient substrate,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(x) || string.IsNullOrWhiteSpace(y))
                return EndpointJson.BadRequest("invalid_request_error", "Query parameters 'x' and 'y' are required.");

            var comparison = await substrate.ExploreShapeAsync(x, y, ct);
            if (comparison is null)
                return EndpointJson.BadRequest("invalid_request_error", "Could not resolve shape targets.");

            // Only a literal, unrecorded surface may be decomposed locally.
            ExploreShapeSide WithFallbackPoints(ExploreShapeSide side)
            {
                if (side.Points.Count > 0 || side.Exists) return side;
                var trace = decompose.ComputeTrace(side.Reference);
                var pts = new List<ShapePoint4D>(Math.Max(1, trace.Trajectory.Length / 4));
                for (int i = 0; i + 3 < trace.Trajectory.Length; i += 4)
                    pts.Add(new ShapePoint4D((i / 4) + 1, trace.Trajectory[i], trace.Trajectory[i + 1], trace.Trajectory[i + 2], trace.Trajectory[i + 3]));
                if (pts.Count == 0)
                    pts.Add(new ShapePoint4D(1, trace.X, trace.Y, trace.Z, trace.M));
                return side with { Points = pts };
            }

            return Results.Json(comparison with
            {
                X = WithFallbackPoints(comparison.X),
                Y = WithFallbackPoints(comparison.Y),
            });
        })
        .WithTags("explore")
        .Produces<ExploreShapeComparisonResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/entities/{idHex}/graph", async (
            HttpRequest request,
            string idHex,
            int? hops,
            int? fanout,
            int? max_nodes,
            string? families,
            short? min_tier,
            short? max_tier,
            long? min_witnesses,
            ISubstrateClient substrate,
            IBillingOrchestrator billing,
            CancellationToken ct) =>
        {
            return await RunGatedExploreAsync(request, billing, "visualization.deep_export", ct, async gateQuote =>
            {
                if (hops < 0 || fanout < 1 || max_nodes < 0)
                    return EndpointJson.BadRequest("invalid_request_error", "Graph bounds cannot be negative.");
                if (!TryParseGraphWalkOptions(families, min_tier, max_tier, min_witnesses, out var graphOptions, out var graphError))
                    return EndpointJson.BadRequest("invalid_request_error", graphError!);
                var normalizedHops = hops ?? 2;
                var normalizedFanout = fanout ?? 10;
                var derivedNodes = DeriveGraphNodeCapacity(normalizedHops, normalizedFanout);
                if (max_nodes is null && derivedNodes is null)
                    return EndpointJson.BadRequest(
                        "invalid_request_error",
                        "The derived graph node capacity exceeds the supported integer coordinate range; provide max_nodes explicitly.");

                var sw = System.Diagnostics.Stopwatch.StartNew();
                var graph = await substrate.ExploreConsensusGraphAsync(
                    idHex, normalizedHops, normalizedFanout,
                    max_nodes ?? derivedNodes!.Value, graphOptions, ct);
                if (graph is null)
                    return EndpointJson.BadRequest("invalid_request_error", "Invalid entity id hex.");
                sw.Stop();

                if (gateQuote is not null) await billing.MarkConsumedAndRecordAsync(gateQuote, ct);

                return Results.Json(new ExploreGraphDetailResponse(
                    Id: $"graph-{Guid.NewGuid():N}",
                    Object: "laplace.explore.consensus_graph",
                    Created: DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    Graph: graph,
                    Billing: gateQuote is null ? null : QuoteGate.MakeReceipt(gateQuote),
                    Coverage: new CoverageMeta(
                        Loaded: graph.Nodes.Count,
                        Total: graph.Truncated ? null : graph.Nodes.Count,
                        Limit: graph.MaxNodes > 0 ? graph.MaxNodes : (max_nodes ?? derivedNodes!.Value),
                        Truncated: graph.Truncated,
                        TruncationReason: graph.Truncated ? "hop_budget" : null,
                        Scope: $"{graph.Hops}-hop graph",
                        ElapsedMs: sw.ElapsedMilliseconds)));
            });
        })
        .WithTags("explore")
        .Produces<ExploreGraphDetailResponse>()
        .Produces<PaymentRequiredResponse>(StatusCodes.Status402PaymentRequired)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/entities/{idHex}/next-to", async (
            string idHex,
            int? limit,
            int? offset,
            ISubstrateClient substrate,
            CancellationToken ct) =>
        {
            var page = new ExploreWindow(limit ?? 24, offset ?? 0);
            if (!page.CanPage)
                return EndpointJson.BadRequest("invalid_request_error", "Use a positive limit and nonnegative offset with room for one more row.");
            var result = await substrate.ExploreAdjacencyAsync(idHex, page.Probe, ct);
            if (result is null)
                return EndpointJson.BadRequest("invalid_request_error", "Invalid entity id hex.");
            return Results.Json(page.Page(result));
        })
        .RequireRateLimiting("public-query")
        .WithTags("explore")
        .Produces<ExploreAdjacencyResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/entities/{idHex}/occurs-with", async (
            string idHex,
            int? limit,
            int? offset,
            ISubstrateClient substrate,
            CancellationToken ct) =>
        {
            var page = new ExploreWindow(limit ?? 24, offset ?? 0);
            if (!page.CanPage)
                return EndpointJson.BadRequest("invalid_request_error", "Use a positive limit and nonnegative offset with room for one more row.");
            var result = await substrate.ExploreCooccurrenceAsync(idHex, page.Probe, ct);
            if (result is null)
                return EndpointJson.BadRequest("invalid_request_error", "Invalid entity id hex.");
            return Results.Json(page.Page(result));
        })
        .RequireRateLimiting("public-query")
        .WithTags("explore")
        .Produces<ExploreCooccurrenceResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/highway", async (
            string? division,
            int? limit,
            int? offset,
            ISubstrateClient substrate,
            CancellationToken ct) =>
        {
            try
            {
                var result = await substrate.ExploreHighwayAsync(
                    division, limit ?? 50, offset ?? 0, ct);
                return Results.Json(result);
            }
            catch (ArgumentException ex)
            {
                return EndpointJson.BadRequest("invalid_request_error", ex.Message);
            }
        })
        .RequireRateLimiting("public-query")
        .WithTags("explore")
        .Produces<ExploreHighwayResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);
    }

    private static bool TryParseGraphWalkOptions(
        string? familiesCsv,
        short? minTier,
        short? maxTier,
        long? minWitnesses,
        out ExploreGraphWalkOptions? options,
        out string? error)
    {
        string[]? families = null;
        if (familiesCsv is not null)
        {
            var raw = familiesCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (raw.Length == 0)
            {
                options = null;
                error = "Graph families parameter cannot be empty; omit it for all families or supply consensus, attestation, and/or path.";
                return false;
            }
            families = raw;
        }
        return TryParseGraphWalkOptions(families, minTier, maxTier, minWitnesses, out options, out error);
    }

    private static bool TryParseGraphWalkOptions(
        string[]? rawFamilies,
        short? minTier,
        short? maxTier,
        long? minWitnesses,
        out ExploreGraphWalkOptions? options,
        out string? error)
    {
        options = null;
        error = null;
        if (minTier < 0 || maxTier < 0)
        {
            error = "Graph tier bounds (min_tier, max_tier) must be >= 0.";
            return false;
        }
        if (minTier.HasValue && maxTier.HasValue && minTier.Value > maxTier.Value)
        {
            error = $"min_tier ({minTier.Value}) cannot exceed max_tier ({maxTier.Value}).";
            return false;
        }
        if (minWitnesses < 0)
        {
            error = "min_witnesses cannot be negative.";
            return false;
        }

        string[]? normalized = null;
        if (rawFamilies is not null)
        {
            if (rawFamilies.Length == 0)
            {
                error = "Graph families array cannot be empty; omit it for all families or supply consensus, attestation, and/or path.";
                return false;
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var list = new List<string>(3);
            foreach (var item in rawFamilies)
            {
                var token = item?.Trim().ToLowerInvariant() ?? string.Empty;
                var canonical = token switch
                {
                    "consensus" or "claim" or "claims" => "consensus",
                    "attestation" or "attestations" => "attestation",
                    "path" or "paths" or "constituent" or "constituents" or "tuple" => "path",
                    _ => null,
                };
                if (canonical is null)
                {
                    error = $"Unknown graph edge family '{item}'. Expected consensus, attestation, or path.";
                    return false;
                }
                if (seen.Add(canonical)) list.Add(canonical);
            }
            normalized = list.ToArray();
        }

        long witnesses = minWitnesses ?? 0;
        if (normalized is not null || minTier.HasValue || maxTier.HasValue || witnesses > 0)
            options = new ExploreGraphWalkOptions(normalized, minTier, maxTier, witnesses);
        return true;
    }

    private static IReadOnlyList<string> DetectBootstrapModalities(
        ExploreEntityPreviewResponse preview,
        EntitySheetMediaMeta? media,
        IReadOnlyList<string> highways)
    {
        var list = new List<string>(4);
        void Add(string m) { if (!list.Contains(m, StringComparer.Ordinal)) list.Add(m); }

        if (media is not null)
        {
            if (media.MediaKind is "image" or "audio" or "video") Add(media.MediaKind);
            else if (media.MediaKind == "pdf") Add("document");
        }

        var banks = preview.Banks;
        bool HasBank(string k) => banks is not null && banks.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v);

        if (preview.Statement is { Parts.Count: > 0 } || (banks?.TryGetValue("kind", out var kindVal) == true && kindVal == "claim"))
            Add("claim");
        if (HasBank("chess_phase") || HasBank("chess_state") || HasBank("chess_game") || HasBank("chess_variant")
            || string.Equals(preview.Type, "Chess_Game", StringComparison.OrdinalIgnoreCase))
            Add("chess-game");
        if (string.Equals(preview.Type, "chess_player", StringComparison.OrdinalIgnoreCase)
            || highways.Any(h => h.StartsWith("fide:", StringComparison.OrdinalIgnoreCase)))
            Add("chess-player");
        if (HasBank("math_class") || HasBank("math_kind") || HasBank("math_domain") || HasBank("math_proof") || HasBank("math_form"))
            Add("math");
        if (string.Equals(preview.Category, "code", StringComparison.OrdinalIgnoreCase)
            || string.Equals(preview.Type, "code", StringComparison.OrdinalIgnoreCase))
            Add("code");
        if (highways.Any(h => h.Length > 1 && h[0] == 'Q' && char.IsDigit(h[1])))
            Add("world");
        if (HasBank("upos") || HasBank("lexfile") || HasBank("wnframe")
            || highways.Any(h => h.Length > 1 && h[0] == 'i' && char.IsDigit(h[1])))
            Add("lexical");
        if (banks?.TryGetValue("kind", out var docKind) == true && docKind == "file" && media is null)
            Add("document");
        if (preview.Tier == 0)
            Add("unicode");
        if (string.Equals(preview.Type, "witness", StringComparison.OrdinalIgnoreCase)
            || string.Equals(preview.Category, "witness", StringComparison.OrdinalIgnoreCase))
            Add("witness");

        if (list.Count == 0) Add("lexical");
        return list;
    }
}
