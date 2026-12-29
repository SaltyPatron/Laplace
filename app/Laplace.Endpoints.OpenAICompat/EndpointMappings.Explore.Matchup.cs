using Laplace.Api.Contracts;
using Laplace.Data;

namespace Laplace.Endpoints.OpenAICompat;

internal static partial class ExploreEndpoints
{
    // Each visited parent admits at most fanout new vertices. The root plus
    // the geometric sum bounds even a disjoint tree. This is an output bound,
    // never a candidate scan limit. PostgreSQL takes a signed int4 node count.
    internal static int? DeriveGraphNodeCapacity(int hops, int fanout)
    {
        if (hops <= 0 || fanout <= 0) return 1;
        if (fanout == 1) return hops == int.MaxValue ? null : hops + 1;

        long total = 1;
        long width = 1;
        for (var hop = 0; hop < hops; hop++)
        {
            if (width > (int.MaxValue - total) / fanout) return null;
            width *= fanout;
            total += width;
        }
        return (int)total;
    }

    private static void MapMatchupEndpoints(WebApplication app)
    {
        // Mesh, source roster, taxonomy, and verdict record are served without the
        // billing gate, as the entity preview is.
        app.MapGet("/v1/explore/entities/{idHex}/mesh", async (
            string idHex, int? relations, int? members,
            ISubstrateClient substrate, CancellationToken ct) =>
        {
            var mesh = await substrate.MeshAsync(
                idHex, Math.Max(0, relations ?? 40), Math.Max(0, members ?? 60), ct);
            return mesh is null
                ? EndpointJson.NotFound("entity_not_found", $"'{idHex}' is not a 32-hex entity id.")
                : Results.Json(mesh);
        })
        .WithTags("explore")
        .Produces<MeshResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/sources/{idHex}/roster", async (string idHex, int? limit, ISubstrateClient substrate, CancellationToken ct) =>
        {
            byte[] sid;
            try { sid = Convert.FromHexString(idHex); }
            catch (FormatException) { return EndpointJson.NotFound("source_not_found", $"'{idHex}' is not a hex source id."); }

            var rows = await substrate.SourceRosterAsync(sid, Math.Max(0, limit ?? 40), ct);
            return Results.Json(new SourceRosterResponse("source.roster", idHex.ToLowerInvariant(), rows));
        })
        .WithTags("explore")
        .Produces<SourceRosterResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/entities/{idHex}/taxonomy", async (
            string idHex, int? depth, int? children,
            ISubstrateClient substrate, CancellationToken ct) =>
        {
            if (depth < 1 || children is < 0 or int.MaxValue)
                return EndpointJson.BadRequest("invalid_request_error", "Depth must be positive and children must leave room for the root in an int4 result.");
            var tax = await substrate.TaxonomyAsync(
                idHex, depth ?? 10, children ?? 24, ct);
            return tax is null
                ? EndpointJson.NotFound("entity_not_found", $"'{idHex}' is not a 32-hex entity id.")
                : Results.Json(tax);
        })
        .WithTags("explore")
        .Produces<TaxonomyResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/entities/{idHex}/record", async (string idHex, ISubstrateClient substrate, CancellationToken ct) =>
        {
            var record = await substrate.EntityRecordAsync(idHex, ct);
            return record is null
                ? EndpointJson.NotFound("entity_not_found", $"'{idHex}' is not a 32-hex entity id.")
                : Results.Json(record);
        })
        .WithTags("explore")
        .Produces<EntityRecordResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        // Head-to-head cards and tape, gated as an inspect-class read.
        app.MapGet("/v1/explore/matchup", async (string? x, string? y, HttpRequest request, ISubstrateClient substrate, IBillingOrchestrator billing, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(x) || string.IsNullOrWhiteSpace(y))
                return EndpointJson.BadRequest("invalid_request_error", "Query parameters 'x' and 'y' are required.");
            return await RunGatedExploreAsync(request, billing, "inspect", ct, async gateQuote =>
            {
                var matchup = await substrate.MatchupAsync(x.Trim(), y.Trim(), ct);
                if (matchup is null)
                    return EndpointJson.NotFound("topic_not_witnessed", "One of the topics resolves to nothing witnessed.");
                if (gateQuote is not null) await billing.MarkConsumedAndRecordAsync(gateQuote, ct);
                return Results.Json(matchup);
            });
        })
        .WithTags("explore")
        .Produces<MatchupResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/lexicon", async (string? x, string? y, string? lang, int? rounds,
            HttpRequest request, ISubstrateClient substrate, IBillingOrchestrator billing, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(x))
                return EndpointJson.BadRequest("invalid_request_error", "Query parameter 'x' is required.");
            var preferredLang = OperatorLanguage.Resolve(request, lang)?.Code;
            return await RunGatedExploreAsync(request, billing, "inspect", ct, async gateQuote =>
            {
                if (rounds is not (null or 1 or 2))
                    return EndpointJson.BadRequest("invalid_request_error", "Lexicon rounds must be 1 or 2.");
                var response = await substrate.LexiconAsync(x.Trim(), string.IsNullOrWhiteSpace(y) ? null : y.Trim(), preferredLang, rounds ?? 2, ct);
                if (response is null)
                    return EndpointJson.NotFound("topic_not_witnessed", "One of the topics resolves to nothing witnessed.");
                if (gateQuote is not null) await billing.MarkConsumedAndRecordAsync(gateQuote, ct);
                return Results.Json(response);
            });
        }).WithTags("explore").Produces<ResponseFieldResponse>();

        // The response field is an inspection of all Native coupling routes. It
        // remains separate from the fast cards and the direct-claim summary.
        app.MapGet("/v1/explore/response-field", async (string? x, string? y, int? fanout, int? nearest, string? lang,
            HttpRequest request, ISubstrateClient substrate, IBillingOrchestrator billing, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(x) || string.IsNullOrWhiteSpace(y))
                return EndpointJson.BadRequest("invalid_request_error", "Query parameters 'x' and 'y' are required.");
            // Omitted breadth requests the complete field. A shape query has
            // its own explicit nomination count, independent of evidence.
            if (fanout is < 1 || nearest is < 0)
                return EndpointJson.BadRequest("invalid_request_error", "Fanout must be positive and nearest must be nonnegative.");
            var preferredLang = OperatorLanguage.Resolve(request, lang)?.Code;
            return await RunGatedExploreAsync(request, billing, "inspect", ct, async gateQuote =>
            {
                var response = await substrate.ResponseFieldAsync(x.Trim(), y.Trim(), fanout, nearest ?? 0, preferredLang, ct);
                if (response is null)
                    return EndpointJson.NotFound("topic_not_witnessed", "One of the topics resolves to nothing witnessed.");
                if (gateQuote is not null) await billing.MarkConsumedAndRecordAsync(gateQuote, ct);
                return Results.Json(response);
            });
        }).WithTags("explore").Produces<ResponseFieldResponse>();

        // Direct-claim summary; it does not decide whether an indirect route exists.
        app.MapGet("/v1/explore/matchup/verdict", async (string? x, string? y, HttpRequest request, ISubstrateClient substrate, IBillingOrchestrator billing, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(x) || string.IsNullOrWhiteSpace(y))
                return EndpointJson.BadRequest("invalid_request_error", "Query parameters 'x' and 'y' are required.");
            return await RunGatedExploreAsync(request, billing, "inspect", ct, async gateQuote =>
            {
                var verdict = await substrate.MatchupVerdictAsync(x.Trim(), y.Trim(), ct);
                if (verdict is null)
                    return EndpointJson.NotFound("topic_not_witnessed", "One of the topics resolves to nothing witnessed.");
                if (gateQuote is not null) await billing.MarkConsumedAndRecordAsync(gateQuote, ct);
                return Results.Json(verdict);
            });
        })
        .WithTags("explore")
        .Produces<MatchupVerdictResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<IResult> RunGatedExploreAsync(
        HttpRequest request,
        IBillingOrchestrator billing,
        string serviceId,
        CancellationToken ct,
        Func<BillingQuote?, Task<IResult>> produce)
    {
        var gate = await QuoteGate.RequireQuoteAsync(request, billing, serviceId, ct);
        if (!gate.Allowed)
            return EndpointJson.PaymentRequired(gate.Code, gate.Message, gate.Quote is null ? null : new QuotePendingDetail(gate.Quote.QuoteId, gate.Quote.Status, gate.Quote.StripeCheckoutUrl));

        return await produce(gate.Quote);
    }
}
