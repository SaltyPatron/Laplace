using Laplace.Api.Contracts;
using Laplace.Chess.Service;
using Laplace.Data;
using Laplace.Engine.Core;
using Npgsql;

namespace Laplace.Endpoints.OpenAICompat;

/// <summary>
/// Shape-dispatched structural reads. Every dial the native functions accept is passed
/// through from the caller's <see cref="QueryDials"/>.
/// </summary>
internal sealed partial class SubstrateClient
{
    /// <summary>Read shapes, straight from the substrate's own catalog.</summary>
    public async Task<IReadOnlyList<QueryShape>> QueryShapesAsync(CancellationToken ct)
    {
        var rows = await NpgsqlSubstrateReads.QueryShapesAsync(_dataSource, ct, TranslateReadError);
        return rows.Select(static r => new QueryShape(
            r.Shape, r.Summary, r.NeedsTopic2, r.NeedsType, r.AcceptsLang)).ToList();
    }

    /// <summary>Salience bands with live consensus counts.</summary>
    public async Task<IReadOnlyList<RelationBand>> RelationBandsAsync(CancellationToken ct)
    {
        var rows = await NpgsqlSubstrateReads.RelationBandsAsync(_dataSource, ct, TranslateReadError);
        return rows.Select(static r => new RelationBand(
            r.Band, r.Name, r.Rank, r.RelationTypes, r.ConsensusRows)).ToList();
    }

    public async Task<HighwayPopulationStatus> HighwayPopulationAsync(CancellationToken ct)
    {
        var rows = await NpgsqlSubstrateReads.HighwayPopulationAsync(
            _dataSource, ct, TranslateReadError);
        var row = rows.Single();
        return new HighwayPopulationStatus(
            row.RegistryReady, null, null, null, null, row.HasMatchingMask);
    }

    /// <summary>Resolve Native identities and return labels in the same batch read.</summary>
    public async Task<(byte[] Id, string Label)?> ResolveTopicAsync(string reference, CancellationToken ct)
        => (await ResolveTopicsAsync([reference], ct).ConfigureAwait(false))[0];

    public async Task<IReadOnlyList<(byte[] Id, string Label)?>> ResolveTopicsAsync(
        IReadOnlyList<string> references, CancellationToken ct)
    {
        var result = new (byte[] Id, string Label)?[references.Count];
        var stored = new List<string>();
        var positions = new List<int>();
        for (int i = 0; i < references.Count; i++)
        {
            if (ChessPositionRef.TryComposeId(references[i], out var position))
            {
                var id = position.ToBytes();
                result[i] = (id, Convert.ToHexStringLower(id));
            }
            else { stored.Add(references[i]); positions.Add(i); }
        }
        var rows = await NpgsqlSubstrateReads.ResolveRefsWithLabelsAsync(
            _dataSource, stored, ct, TranslateReadError).ConfigureAwait(false);
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i] is { } row)
            {
                result[positions[i]] = (row.Id, row.Label);
            }
        }
        return result;
    }

    /// <summary>
    /// A shape-dispatched read. band_facts, beam, path, neighbors, and generate call their
    /// native entry points with the caller's dials; every other shape goes to recall_intent.
    /// </summary>
    public async Task<IReadOnlyList<QueryRow>> QueryAsync(
        string shape, byte[] topic, byte[]? topic2, string? relationType, string? lang,
        byte[][]? contextIds, int[]? bands, QueryDials dials, CancellationToken ct)
    {
        if (((RecallShape.UsesFrontier(shape) || shape is "beam" or "path") && dials.Depth == 0) ||
            ((RecallShape.UsesFrontier(shape) || shape is "beam" or "generate") && dials.Breadth == 0) ||
            ((RecallShape.Supports(shape) || shape is "beam" or "band_facts" or "neighbors") && dials.Limit == 0) ||
            (shape == "generate" && (dials.Steps == 0 || dials.MaxStride == 0))) return [];
        switch (shape)
        {
            case "band_facts":
                return await BandFactsAsync(topic, bands, dials.Limit, ct);
            case "beam":
                return await BeamAsync(topic, relationType, bands, dials, ct);
            case "path":
                return await PathAsync(topic, topic2, dials, ct);
            case "neighbors":
                return await GeometricNeighborsAsync(topic, dials.Limit, ct);
            case "generate":
                return await GenerateAsync(topic, dials, ct);
            default:
                return await RecallIntentAsync(shape, topic, topic2, relationType, lang, contextIds, dials, ct);
        }
    }

    private async Task<IReadOnlyList<QueryRow>> RecallIntentAsync(
        string shape, byte[] topic, byte[]? topic2, string? relationType, string? lang,
        byte[][]? contextIds, QueryDials dials, CancellationToken ct)
    {
        var rows = await NpgsqlSubstrateReads.RecallIntentAsync(
            _dataSource, shape, topic, topic2, relationType, lang, contextIds, ct, TranslateReadError,
            depth: RecallShape.UsesFrontier(shape) ? dials.Depth : null,
            breadth: RecallShape.UsesFrontier(shape) ? dials.Breadth : null, rowLimit: dials.Limit);
        return MapQueryRows(rows);
    }

    /// <summary>
    /// Every edge of a topic inside the selected bands, both directions, ranked by
    /// eff_mu. Bands narrow the read without naming a relation type or a language.
    /// </summary>
    private async Task<IReadOnlyList<QueryRow>> BandFactsAsync(
        byte[] topic, int[]? bands, int limit, CancellationToken ct)
    {
        var rows = await NpgsqlSubstrateReads.BandFactsAsync(
            _dataSource, topic, bands, limit, ct, TranslateReadError);
        return MapQueryRows(rows);
    }

    /// <summary>
    /// Best-first search over rated claims (public.laplace_pull), optionally restricted to a
    /// relation's Native middle. Highway bands have no Native walk analog.
    /// </summary>
    private async Task<IReadOnlyList<QueryRow>> BeamAsync(
        byte[] topic, string? relationType, int[]? bands, QueryDials dials, CancellationToken ct)
    {
        var rows = await NpgsqlSubstrateReads.WalkBranchesBeamAsync(
            _dataSource, topic, relationType, bands, dials.Depth, dials.Breadth, dials.Limit,
            ct, TranslateReadError);
        return MapQueryRows(rows);
    }

    /// <summary>Admissible geometric A* between two topics; Dijkstra by default.</summary>
    private async Task<IReadOnlyList<QueryRow>> PathAsync(
        byte[] topic, byte[]? topic2, QueryDials dials, CancellationToken ct)
    {
        if (topic2 is null)
            return [new QueryRow("path needs a second topic.", null, null)];

        var rows = await NpgsqlSubstrateReads.AstarPathAsync(
            _dataSource, topic, topic2, dials.Depth, dials.Directed, dials.UseGeometry,
            ct, TranslateReadError);
        return MapQueryRows(rows);
    }

    /// <summary>Nearest content by position on S³ and by trajectory shape.</summary>
    private async Task<IReadOnlyList<QueryRow>> GeometricNeighborsAsync(
        byte[] topic, int limit, CancellationToken ct)
    {
        var rows = await NpgsqlSubstrateReads.StructuralNeighborsAsync(
            _dataSource, topic, limit, ct, TranslateReadError);
        return rows.OrderBy(static n => n.Geodesic ?? double.PositiveInfinity).Select(static n =>
        {
            var label = n.Label ?? "";
            var geodesic = n.Geodesic is double distance ? Math.Round(distance, 4).ToString() : "unavailable";
            var frechet = n.Frechet is null
                ? "unavailable"
                : Math.Round((decimal)n.Frechet.Value, 4).ToString();
            return new QueryRow(
                $"{label}  (geodesic {geodesic}, frechet {frechet})",
                null, null);
        }).ToList();
    }

    /// <summary>Trajectory descent. Seeded, so a generation is reproducible.</summary>
    private async Task<IReadOnlyList<QueryRow>> GenerateAsync(
        byte[] topic, QueryDials dials, CancellationToken ct)
    {
        var rows = await NpgsqlSubstrateReads.WalkContinuationsAsync(
            _dataSource, topic, dials.Steps, dials.MaxStride, dials.Spread, dials.Breadth,
            dials.Seed, ct, TranslateReadError);
        return MapQueryRows(rows);
    }

    private static IReadOnlyList<QueryRow> MapQueryRows(
        IReadOnlyList<NpgsqlSubstrateReads.ConverseReplyRow> rows)
        => rows.Select(static r => new QueryRow(r.Reply, r.EffMu, r.Witnesses)).ToList();

    private static Exception TranslateReadError(Exception failure, string label) => failure switch
    {
        PostgresException pg => new SubstrateQueryException(
            $"{label} query failed [{pg.SqlState}] {pg.MessageText}"
            + (pg.Where is null ? "" : $" @ {pg.Where}"), pg),
        _ => new SubstrateUnavailableException("Substrate is unreachable.", failure),
    };
}

/// <summary>Normalized dials for one read. Caller work budgets pass through unchanged.</summary>
internal readonly record struct QueryDials(
    int Depth, int Breadth, int Limit, int Steps, double Spread, int MaxStride,
    long? Seed, bool Directed, bool UseGeometry)
{
    internal static string? InvalidInput(QueryRequest req, string shape)
    {
        bool recall = RecallShape.Supports(shape);
        if (!recall && shape is not ("beam" or "band_facts" or "path" or "neighbors" or "generate"))
            return $"Unknown shape '{shape}'. GET /v1/query/shapes lists available operations.";
        if (recall)
        {
            var error = RecallShape.InvalidInput(shape, !string.IsNullOrWhiteSpace(req.Topic2),
                req.RelationType, req.Lang, req.Depth, req.Breadth, req.Limit);
            if (error != null) return error;
        }
        else
        {
            if ((shape == "path") == string.IsNullOrWhiteSpace(req.Topic2))
                return shape == "path" ? "Shape 'path' requires topic2." : $"Shape '{shape}' does not accept topic2.";
            if (req.RelationType != null && shape != "beam") return $"Shape '{shape}' does not accept relation_type.";
            if (req.Lang != null) return $"Shape '{shape}' does not accept lang.";
        }
        if (req.Context is { Length: > 0 } && shape is not ("define" or "describe" or "what_is" or "related" or "complete" or "walk"))
            return $"Shape '{shape}' does not accept context.";
        if (req.Bands is { Length: > 0 } && shape is not ("band_facts" or "beam")) return $"Shape '{shape}' does not accept bands.";
        if (!recall && req.Depth != null && shape is not ("beam" or "path")) return $"Shape '{shape}' does not accept depth.";
        if (!recall && req.Breadth != null && shape is not ("beam" or "generate")) return $"Shape '{shape}' does not accept breadth.";
        if (!recall && req.Limit != null && shape is not ("beam" or "neighbors" or "band_facts")) return $"Shape '{shape}' does not accept limit.";
        if (shape != "generate" && (req.Steps != null || req.MaxStride != null || req.Seed != null || req.Spread != null))
            return $"Shape '{shape}' does not accept generation settings.";
        if (shape != "path" && (req.Directed != null || req.UseGeometry != null)) return $"Shape '{shape}' does not accept path settings.";
        if (req.Depth < 0 || req.Breadth < 0 || req.Limit < 0 || req.Steps < 0 || req.MaxStride < 0 || req.Spread is < 0 or > 1)
            return "Work counts must be nonnegative and spread must be between zero and one.";
        return null;
    }

    public static QueryDials From(QueryRequest req) => new(
        Depth: Math.Max(0, req.Depth ?? RecallShape.Depth),
        Breadth: Math.Max(0, req.Breadth ?? RecallShape.Breadth),
        Limit: Math.Max(0, req.Limit ?? RecallShape.Limit),
        Steps: Math.Max(0, req.Steps ?? 24),
        Spread: Math.Clamp(req.Spread ?? 0.7, 0.0, 1.0),
        MaxStride: Math.Max(0, req.MaxStride ?? 5),
        Seed: req.Seed,
        Directed: req.Directed ?? false,
        UseGeometry: req.UseGeometry ?? false);
}
