using System.Globalization;
using Laplace.Engine.Core;
using Npgsql;
using NpgsqlTypes;

namespace Laplace.Data;

public static partial class NpgsqlSubstrateReads
{
    public readonly record struct EntityFacetDetailRow(
        bool Present,
        short? Tier,
        long EntityMask,
        string? PathMask,
        string? Category,
        string? HighwayList,
        string? HighwaySay,
        string? BanksJson,
        string Label,
        long? Hilbert,
        double? X,
        double? Y,
        double? Z,
        double? M,
        double? Radius,
        int? PathLen,
        double? Rating,
        double? Deviation,
        double? Confidence,
        long? Matches,
        long? Witnesses,
        string? PartsJson);

    public static async Task<EntityFacetDetailRow?> EntityFacetsDetailAsync(
        NpgsqlConnection conn, byte[] id, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = SqlCatalog.Explore.EntityFacetsDetail;

        var rows = await NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new EntityFacetDetailRow(
                Present: r.GetBoolean(0),
                Tier: r.IsDBNull(1) ? null : r.GetInt16(1),
                EntityMask: r.GetInt64(2),
                PathMask: r.IsDBNull(3) ? null : r.GetString(3),
                Category: r.IsDBNull(4) ? null : r.GetString(4),
                HighwayList: r.IsDBNull(5) ? null : r.GetString(5),
                HighwaySay: r.IsDBNull(6) ? null : r.GetString(6),
                BanksJson: r.IsDBNull(7) ? null : r.GetString(7),
                Label: r.GetString(8),
                Hilbert: r.IsDBNull(9) ? null : r.GetInt64(9),
                X: r.IsDBNull(10) ? null : r.GetDouble(10),
                Y: r.IsDBNull(11) ? null : r.GetDouble(11),
                Z: r.IsDBNull(12) ? null : r.GetDouble(12),
                M: r.IsDBNull(13) ? null : r.GetDouble(13),
                Radius: r.IsDBNull(14) ? null : r.GetDouble(14),
                PathLen: r.IsDBNull(15) ? null : r.GetInt32(15),
                Rating: r.IsDBNull(16) ? null : r.GetDouble(16),
                Deviation: r.IsDBNull(17) ? null : r.GetDouble(17),
                Confidence: r.IsDBNull(18) ? null : r.GetDouble(18),
                Matches: r.IsDBNull(19) ? null : r.GetInt64(19),
                Witnesses: r.IsDBNull(20) ? null : r.GetInt64(20),
                PartsJson: r.IsDBNull(21) ? null : r.GetString(21)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id }),
            ct: ct, label: "entity_facets_detail", onError: onError).ConfigureAwait(false);
        return rows.Count == 0 ? null : rows[0];
    }

    public readonly record struct EntityAdjacencyRow(
        string Direction, string PeerIdHex, string PeerLabel, long Occurrences, long Paths);

    public static Task<IReadOnlyList<EntityAdjacencyRow>> EntityAdjacencyAsync(
        NpgsqlConnection conn, byte[] id, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = SqlCatalog.Explore.EntityAdjacency;

        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new EntityAdjacencyRow(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetInt64(4)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.AddWithValue(Math.Max(1, limit));
            }, ct: ct, label: "entity_adjacency", onError: onError);
    }

    public readonly record struct EntityCooccurrenceRow(
        string? PeerIdHex, string? PeerLabel, long? CoPaths, double? Salience,
        long PathsExamined, long PathsTotal, long RadiusClipped, bool Truncated);

    public static Task<IReadOnlyList<EntityCooccurrenceRow>> EntityCooccurrenceAsync(
        NpgsqlConnection conn, byte[] id, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = SqlCatalog.Explore.EntityCooccurrence;

        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new EntityCooccurrenceRow(
                r.IsDBNull(0) ? null : r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1),
                r.IsDBNull(2) ? null : r.GetInt64(2), r.IsDBNull(3) ? null : r.GetDouble(3),
                r.GetInt64(4), r.GetInt64(5), r.GetInt64(6), r.GetBoolean(7)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.AddWithValue(Math.Max(1, limit));
            }, ct: ct, label: "entity_cooccurrence", onError: onError);
    }

    public readonly record struct MeshPositionRow(
        string Dir, string IdHex, string Label, string Relation, string? HubType,
        decimal? EffMu, long Witnesses);

    public static Task<IReadOnlyList<MeshPositionRow>> MeshPositionAsync(
        NpgsqlDataSource dataSource, byte[] id, int relationLimit, int memberLimit,
        CancellationToken ct, NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = SqlCatalog.Explore.MeshPosition;

        return NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new MeshPositionRow(
                r.GetString(0), r.GetString(1),
                r.IsDBNull(2) ? "" : r.GetString(2),
                r.IsDBNull(3) ? "" : r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4),
                r.IsDBNull(5) ? null : r.GetDecimal(5),
                r.IsDBNull(6) ? 0L : r.GetInt64(6)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.AddWithValue(RequestedLimit(relationLimit));
                p.AddWithValue(RequestedLimit(memberLimit));
            }, ct: ct, label: "mesh_position", onError: onError);
    }

    public readonly record struct ExploreResolveRow(byte[] Id, string Label, string RefKind, bool Exists);

    public static async Task<ExploreResolveRow?> ExploreResolveAsync(
        NpgsqlConnection conn, string reference, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = SqlCatalog.Explore.ExploreResolve;
        var rows = await NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new ExploreResolveRow(
                r.GetFieldValue<byte[]>(0), r.GetString(1), r.GetString(2), r.GetBoolean(3)),
            p => BindCanonicalReference(p, reference.Trim()),
            ct: ct, label: "explore_resolve", onError: onError).ConfigureAwait(false);
        return rows.Count == 0 ? null : rows[0];
    }

    public readonly record struct AnchorNeighborRow(
        string Axis, string IdHex, string? Label, short? Tier, double? Geodesic, double? Frechet);

    private static double[]? ParseWktCoords4D(string? wkt)
    {
        if (string.IsNullOrWhiteSpace(wkt)) return null;
        int open = wkt.IndexOf('(');
        int close = wkt.LastIndexOf(')');
        if (open < 0 || close <= open) return null;

        var span = wkt.AsSpan(open + 1, close - open - 1);
        var vals = new List<double>();
        int i = 0;
        while (i < span.Length)
        {
            while (i < span.Length && (char.IsWhiteSpace(span[i]) || span[i] == ',' || span[i] == '(' || span[i] == ')'))
                i++;
            int start = i;
            while (i < span.Length && !char.IsWhiteSpace(span[i]) && span[i] != ',' && span[i] != '(' && span[i] != ')')
                i++;
            if (i > start && double.TryParse(span.Slice(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                vals.Add(d);
        }
        return vals.Count >= 4 && vals.Count % 4 == 0 ? vals.ToArray() : null;
    }

    public static Task<IReadOnlyList<AnchorNeighborRow>> ExploreAnchorNeighborsAsync(
        NpgsqlConnection conn, double cx, double cy, double cz, double cm, string? trajectoryWkt,
        int geodesicK, int frechetK, double frechetMax, int timeoutSeconds, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        double[]? trajCoords = ParseWktCoords4D(trajectoryWkt);
        const string sql = SqlCatalog.Explore.ExploreAnchorNeighbors;

        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new AnchorNeighborRow(
                r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2),
                r.IsDBNull(3) ? null : r.GetInt16(3), r.IsDBNull(4) ? null : r.GetDouble(4),
                r.IsDBNull(5) ? null : r.GetDouble(5)),
            p =>
            {
                p.AddWithValue(cx);
                p.AddWithValue(cy);
                p.AddWithValue(cz);
                p.AddWithValue(cm);
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Double, Value = (object?)trajCoords ?? DBNull.Value });
                p.AddWithValue(geodesicK);
                p.AddWithValue(frechetK);
                p.AddWithValue(frechetMax);
            }, timeoutSeconds: timeoutSeconds, ct: ct, label: "explore_anchor_neighbors", onError: onError);
    }

    public readonly record struct WitnessedWordRow(string Surface, string IdHex, long Witnesses);

    public static Task<IReadOnlyList<WitnessedWordRow>> WitnessedWordsAsync(
        NpgsqlConnection conn, string[] surfaces, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = SqlCatalog.Explore.WitnessedWords;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new WitnessedWordRow(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? 0L : r.GetInt64(2)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = surfaces }),
            ct: ct, label: "witnessed_words", onError: onError);
    }

    public readonly record struct StructuralNeighborRow(
        string? IdHex, string? Label, double? Geodesic, double? Frechet,
        double? X, double? Y, double? Z, double? M, double? Radius);

    private const string StructuralNeighborsSql = SqlCatalog.Explore.StructuralNeighbors;

    public static Task<IReadOnlyList<StructuralNeighborRow>> StructuralNeighborsAsync(
        NpgsqlConnection conn, byte[] id, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null) =>
        NpgsqlRead.ReadRowsAsync(conn, StructuralNeighborsSql,
            static r => new StructuralNeighborRow(
                r.IsDBNull(0) ? null : r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1),
                r.IsDBNull(2) ? null : r.GetDouble(2), r.IsDBNull(3) ? null : r.GetDouble(3), r.IsDBNull(4) ? null : r.GetDouble(4),
                r.IsDBNull(5) ? null : r.GetDouble(5), r.IsDBNull(6) ? null : r.GetDouble(6),
                r.IsDBNull(7) ? null : r.GetDouble(7), r.IsDBNull(8) ? null : r.GetDouble(8)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.AddWithValue(limit);
            }, ct: ct, label: "structural_neighbors", onError: onError);

    public static Task<IReadOnlyList<StructuralNeighborRow>> StructuralNeighborsAsync(
        NpgsqlDataSource dataSource, byte[] id, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null) =>
        NpgsqlRead.ReadRowsAsync(dataSource, StructuralNeighborsSql,
            static r => new StructuralNeighborRow(
                r.IsDBNull(0) ? null : r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1),
                r.IsDBNull(2) ? null : r.GetDouble(2), r.IsDBNull(3) ? null : r.GetDouble(3), r.IsDBNull(4) ? null : r.GetDouble(4),
                r.IsDBNull(5) ? null : r.GetDouble(5), r.IsDBNull(6) ? null : r.GetDouble(6),
                r.IsDBNull(7) ? null : r.GetDouble(7), r.IsDBNull(8) ? null : r.GetDouble(8)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.AddWithValue(limit);
            }, ct: ct, label: "structural_neighbors", onError: onError);

    public readonly record struct ContainerRow(
        string IdHex, short Tier, string? Type, int Hops, string Label,
        long? TotalCount = null, string? SourceIdHex = null, string? SourceLabel = null);

    public static Task<IReadOnlyList<ContainerRow>> ContainersAsync(
        NpgsqlConnection conn, byte[] id, int hops, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null, int offset = 0)
    {
        const string sql = SqlCatalog.Explore.Containers;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new ContainerRow(
                r.GetString(0), r.GetInt16(1),
                r.IsDBNull(2) ? null : r.GetString(2),
                r.GetInt32(3), r.GetString(4),
                r.IsDBNull(5) ? null : r.GetInt64(5),
                r.IsDBNull(6) ? null : r.GetString(6),
                r.IsDBNull(7) ? null : r.GetString(7)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.AddWithValue(hops);
                p.AddWithValue(limit);
                p.AddWithValue(Math.Max(0, offset));
            }, ct: ct, label: "containers", onError: onError);
    }

    public static async Task<ResolvedRefRow?> ResolveSalientWordAsync(
        NpgsqlDataSource dataSource, IReadOnlyList<string> words,
        CancellationToken ct, NpgsqlRead.ErrorTranslator? onError = null)
    {
        if (words.Count == 0) return null;
        var prepared = words.Select(w => (Id: Engine.Core.Hash128.Text(w).ToBytes(), Surface: w)).ToArray();
        const string sql = SqlCatalog.Explore.ResolveSalientWord;
        var rows = await NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => (
                Id: r.GetFieldValue<byte[]>(0),
                Label: r.GetString(1),
                Salience: r.GetDouble(2),
                InfoBits: r.GetDouble(3)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = prepared.Select(x => x.Id).ToArray() });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = prepared.Select(x => x.Surface).ToArray() });
            }, ct: ct, label: "resolve_salient_word", onError: onError).ConfigureAwait(false);
        if (rows.Count == 0) return null;
        var top = rows[0];
        return top.Salience > 0.0 && top.InfoBits > 0.0
            ? new ResolvedRefRow(top.Id, top.Label)
            : null;
    }

    public sealed record ShapePlacement(short? Tier, double X, double Y, double Z, double M, double Radius, string? Hilbert);
    public readonly record struct ShapeCurvePointRow(
        int Side, int Ordinal, double X, double Y, double Z, double M,
        double? Frechet, double? Dtw, double? Hausdorff, string ChildId, string? ChildLabel, ShapePlacement? Placement);

    public static Task<IReadOnlyList<ShapeCurvePointRow>> CompareShapeCurvesAsync(
        NpgsqlConnection conn, byte[] xId, byte[] yId, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = SqlCatalog.Explore.CompareShapeCurves;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new ShapeCurvePointRow(
                r.GetInt32(0), r.GetInt32(1),
                r.GetDouble(2), r.GetDouble(3), r.GetDouble(4), r.GetDouble(5),
                r.IsDBNull(6) ? null : r.GetDouble(6),
                r.IsDBNull(7) ? null : r.GetDouble(7),
                r.IsDBNull(8) ? null : r.GetDouble(8),
                Convert.ToHexStringLower(r.GetFieldValue<byte[]>(9)),
                r.IsDBNull(10) ? null : r.GetString(10),
                r.IsDBNull(12) ? null : new ShapePlacement(r.IsDBNull(11) ? null : r.GetInt16(11),
                    r.GetDouble(12), r.GetDouble(13), r.GetDouble(14), r.GetDouble(15), r.GetDouble(16),
                    r.IsDBNull(17) ? null : r.GetString(17))),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = xId });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = yId });
            }, ct: ct, label: "compare_shape_curves", onError: onError);
    }

    public readonly record struct EmbeddingLookupRow(
        int Kind, long Ord, byte[]? EntityId,
        double? X, double? Y, double? Z, double? M, double? Radius, int? Constituents,
        string? Relation, string? ObjectLabel, decimal? EffMu, long? Witnesses);

    public static Task<IReadOnlyList<EmbeddingLookupRow>> EmbeddingLookupAsync(
        NpgsqlConnection conn, string target, int meaningLimit, bool includeMeaning, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null, string[]? constituentTerms = null)
    {
        static EmbeddingLookupRow MapRow(NpgsqlDataReader r) => new(
            r.GetInt32(0), r.GetInt64(1), r.IsDBNull(2) ? null : (byte[])r[2],
            r.IsDBNull(3) ? null : r.GetDouble(3),
            r.IsDBNull(4) ? null : r.GetDouble(4),
            r.IsDBNull(5) ? null : r.GetDouble(5),
            r.IsDBNull(6) ? null : r.GetDouble(6),
            r.IsDBNull(7) ? null : r.GetDouble(7),
            r.IsDBNull(8) ? null : r.GetInt32(8),
            r.IsDBNull(9) ? null : r.GetString(9),
            r.IsDBNull(10) ? null : r.GetString(10),
            r.IsDBNull(11) ? null : r.GetDecimal(11),
            r.IsDBNull(12) ? null : r.GetInt64(12));

        // Keep the form-only plan free of the response-field probe. The combined
        // projection returns both native row sets in one database round trip.
        const string facet = SqlCatalog.Explore.EmbeddingFacet;
        if (!includeMeaning || meaningLimit <= 0)
            return NpgsqlRead.ReadRowsAsync(conn, facet, MapRow, p => p.AddWithValue(target),
                ct: ct, label: "embedding_lookup_facet", onError: onError);

        // Route zero carries the witnessed claim. Containment and shape rows
        // have no claim standing and cannot supply a meaning or witness count.
        const string withMeaning = SqlCatalog.Explore.EmbeddingWithMeaning;
        var terms = constituentTerms?.Select(t => Hash128.Text(t).ToBytes()).ToArray() ?? [];
        return NpgsqlRead.ReadRowsAsync(conn, withMeaning, MapRow,
            p =>
            {
                p.AddWithValue(target);
                p.AddWithValue(meaningLimit);
                p.AddWithValue(NpgsqlDbType.Array | NpgsqlDbType.Bytea, terms);
            }, ct: ct, label: "embedding_lookup", onError: onError);
    }

    public readonly record struct ExploreWebEdgeRow(
        string SourceIdHex, string TypeIdHex, string ObjectIdHex, short Hop, decimal EffMu,
        long WitnessCount, double CompleteWeight, bool Refuted);

    public static Task<IReadOnlyList<ExploreWebEdgeRow>> ExploreWebAsync(
        NpgsqlConnection conn, byte[] seed, int hops, int fanout, int maxNodes, int timeoutSeconds,
        CancellationToken ct, NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = SqlCatalog.Explore.ExploreWeb;

        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new ExploreWebEdgeRow(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt16(3), r.GetDecimal(4),
                r.GetInt64(5), r.GetDouble(6), r.GetBoolean(7)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = seed });
                p.AddWithValue(hops);
                p.AddWithValue(fanout);
                p.AddWithValue(maxNodes);
            }, timeoutSeconds: timeoutSeconds, ct: ct, label: "explore_web", onError: onError);
    }

    public readonly record struct ExploreInducedEdgeRow(
        string SourceIdHex, string TypeIdHex, string ObjectIdHex,
        decimal Rating, decimal Rd, decimal Volatility, decimal EffMu,
        long WitnessCount, double CompleteWeight, bool Refuted);

    public static Task<IReadOnlyList<ExploreInducedEdgeRow>> ExploreInducedEdgesAsync(
        NpgsqlConnection conn, byte[][] nodes, int timeoutSeconds, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = SqlCatalog.Explore.ExploreInducedEdges;

        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new ExploreInducedEdgeRow(
                r.GetString(0), r.GetString(1), r.GetString(2),
                r.GetDecimal(3), r.GetDecimal(4), r.GetDecimal(5), r.GetDecimal(6),
                r.GetInt64(7), r.GetDouble(8), r.GetBoolean(9)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = nodes }),
            timeoutSeconds: timeoutSeconds, ct: ct, label: "explore_induced_edges", onError: onError);
    }

    public readonly record struct FastLabelRow(string IdHex, string? Label, short? Tier);

    public static Task<IReadOnlyList<FastLabelRow>> LabelsFastAsync(
        NpgsqlConnection conn, byte[][] ids, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = SqlCatalog.Explore.LabelsFast;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new FastLabelRow(
                r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetInt16(2)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = ids }),
            ct: ct, label: "labels_fast", onError: onError);
    }
}
