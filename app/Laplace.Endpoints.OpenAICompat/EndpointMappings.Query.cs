using Laplace.Api.Contracts;

namespace Laplace.Endpoints.OpenAICompat;

/// <summary>
/// Structural query endpoints. Shapes and bands are served from the substrate's own
/// catalog, and each read carries its own dials.
/// </summary>
internal static class QueryEndpoints
{
    /// <summary>Shapes that call native entry points directly rather than recall_intent.</summary>
    private static readonly string[] NativeShapes =
        ["band_facts", "beam", "path", "neighbors", "generate"];

    public static void MapQueryEndpoints(this WebApplication app)
    {
        app.MapGet("/v1/query/shapes", async (ISubstrateClient substrate, CancellationToken ct) =>
        {
            var published = await substrate.QueryShapesAsync(ct);
            var shapes = published.Concat([
                new QueryShape("band_facts", "every edge of the topic inside the selected bands", false, false, true),
                new QueryShape("beam", "beam search over consensus, gated by the band mask", false, true, false),
                new QueryShape("path", "shortest witnessed path between two topics", true, false, false),
                new QueryShape("neighbors", "nearest content by position on S³ and trajectory shape", false, false, false),
                new QueryShape("generate", "seeded trajectory descent from the topic", false, false, false),
            ]).ToList();
            return Results.Json(new QueryShapesResponse("list", shapes));
        })
        .WithTags("query")
        .Produces<QueryShapesResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/query/bands", async (ISubstrateClient substrate, CancellationToken ct) =>
        {
            var bands = await substrate.RelationBandsAsync(ct);
            return Results.Json(new RelationBandsResponse("list", bands));
        })
        .WithTags("query")
        .Produces<RelationBandsResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        // The governed relation vocabulary as the native manifest registry holds it:
        // the relation id is the identifier, the canonical name one realization.
        app.MapGet("/v1/query/relations", () =>
        {
            var relations = RelationTypeCatalog.AllCanonical()
                .Select(r => new RelationTypeView(r.Canonical, Convert.ToHexString(r.Id.ToBytes()).ToLowerInvariant(), r.Rank,
                    r.Symmetry == RelationTypeCatalog.Symmetry.Symmetric))
                .OrderBy(r => r.Name, StringComparer.Ordinal)
                .ToArray();
            return Results.Json(new RelationTypesResponse("list", relations));
        })
        .WithTags("query")
        .Produces<RelationTypesResponse>();

        app.MapGet("/v1/query/highway-status", async (ISubstrateClient substrate, CancellationToken ct) =>
            Results.Json(await substrate.HighwayPopulationAsync(ct)))
        .WithTags("query")
        .Produces<HighwayPopulationStatus>()
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        // The home preview has a fixed server-owned shape. Query-string inputs
        // cannot expand its band set or page size.
        app.MapGet("/v1/query/leaders/home", async (HttpRequest request, string? lang, ISubstrateClient substrate, CancellationToken ct) =>
        {
            var preferredLang = OperatorLanguage.Resolve(request, lang)?.Code;
            var leaders = await substrate.LeadersAsync([1, 2, 4, 5], 5, preferredLang, ct);
            return Results.Json(new LeadersResponse("list", leaders));
        })
        .RequireRateLimiting("public-query")
        .WithTags("query")
        .Produces<LeadersResponse>();

        // Top consensus edges per salience band, labeled; ungated and rate-limited.
        app.MapGet("/v1/query/leaders", async (HttpRequest request, string? bands, int? limit, string? lang, ISubstrateClient substrate, CancellationToken ct) =>
        {
            // An anonymous read, so the per-band limit is bounded server-side.
            if (limit is < 1 or > 20)
                return EndpointJson.BadRequest("invalid_request_error", "Query parameter 'limit' must be between 1 and 20.");
            var rawBands = (bands ?? "1,2,4,5")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var bandList = new List<int>(rawBands.Length);
            foreach (var raw in rawBands)
            {
                if (!int.TryParse(raw, out var b) || b is < 0 or > 5)
                    return EndpointJson.BadRequest("invalid_request_error", "Query parameter 'bands' must name bands 0-5.");
                if (!bandList.Contains(b))
                    bandList.Add(b);
            }
            if (bandList.Count == 0)
                return EndpointJson.BadRequest("invalid_request_error", "Query parameter 'bands' must name bands 0-5.");
            var bandIds = bandList.ToArray();
            var per = limit ?? 5;
            var preferredLang = OperatorLanguage.Resolve(request, lang)?.Code;
            var leaders = await substrate.LeadersAsync(bandIds, per, preferredLang, ct);
            return Results.Json(new LeadersResponse("list", leaders));
        })
        .RequireRateLimiting("public-query")
        .WithTags("query")
        .Produces<LeadersResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapPost("/v1/query", async (QueryRequest payload, ISubstrateClient substrate, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(payload.Topic))
                return EndpointJson.BadRequest("invalid_request_error", "Field 'topic' is required.");

            var shape = string.IsNullOrWhiteSpace(payload.Shape) ? "describe" : payload.Shape.Trim();

            try
            {
                if (QueryDials.InvalidInput(payload, shape) is { } error)
                    return EndpointJson.BadRequest("invalid_request_error", error);
                var references = new List<string> { payload.Topic };
                bool hasSecond = !string.IsNullOrWhiteSpace(payload.Topic2);
                if (hasSecond) references.Add(payload.Topic2!);
                int contextStart = references.Count;
                if (payload.Context is { Length: > 0 })
                {
                    if (payload.Context.Any(string.IsNullOrWhiteSpace))
                        return EndpointJson.BadRequest("invalid_request_error", "Each context entry must contain a reference.");
                    references.AddRange(payload.Context);
                }
                var resolved = await substrate.ResolveTopicsAsync(references, ct);
                for (int i = 0; i < references.Count; i++)
                    if (resolved[i] is null)
                        return EndpointJson.NotFound("topic_not_witnessed",
                            $"No content is witnessed for '{references[i]}'.");
                var topic = resolved[0]!.Value;
                var topic2 = hasSecond ? resolved[1] : null;
                byte[][]? contextIds = references.Count == contextStart ? null :
                    resolved.Skip(contextStart).Select(row => row!.Value.Id).ToArray();

                var rows = await substrate.QueryAsync(
                    shape, topic.Id, topic2?.Id, payload.RelationType, payload.Lang,
                    contextIds, payload.Bands, QueryDials.From(payload), ct);

                return Results.Json(new QueryResponse(
                    "query.result", shape,
                    Convert.ToHexStringLower(topic.Id), topic.Label,
                    topic2 is null ? null : Convert.ToHexString(topic2.Value.Id).ToLowerInvariant(),
                    topic2?.Label,
                    payload.Bands, rows));
            }
            catch (ArgumentException ex)
            {
                return EndpointJson.BadRequest("invalid_request_error", ex.Message);
            }
            catch (SubstrateQueryException ex) when (ex.Message.Contains("unknown shape", StringComparison.Ordinal))
            {
                return EndpointJson.BadRequest("invalid_request_error",
                    $"Unknown shape '{shape}'. GET /v1/query/shapes lists what is served.");
            }
        })
        .WithTags("query")
        .Produces<QueryResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);
    }
}
