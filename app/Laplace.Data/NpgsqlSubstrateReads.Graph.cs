using Laplace.Engine.Core;
using Npgsql;
using NpgsqlTypes;

namespace Laplace.Data;

public static partial class NpgsqlSubstrateReads
{
    public readonly record struct GraphLink(
        string From, string To, int FromHop, int ToHop, string Kind,
        long? Ordinal, long? Run, int? Said, string? Claim, string? Predicate,
        decimal Rating, decimal Deviation, decimal Volatility, long? Matches, long Witnesses,
        decimal Confidence, double Weight, bool Refuted, bool Truncated);

    public static Task<IReadOnlyList<GraphLink>> GraphWalkAsync(
        NpgsqlConnection conn, byte[] seed, int hops, int fanout, int maxNodes, CancellationToken ct) =>
        GraphWalkAsync(conn, seed, hops, fanout, maxNodes, null, null, null, 0, ct);

    public static Task<IReadOnlyList<GraphLink>> GraphWalkAsync(
        NpgsqlConnection conn, byte[] seed, int hops, int fanout, int maxNodes,
        string[]? families, short? minTier, short? maxTier, long minWitnesses,
        CancellationToken ct)
    {
        bool hasFilters = (families is { Length: > 0 }) || minTier.HasValue || maxTier.HasValue || minWitnesses > 0;
        if (!hasFilters)
        {
            return NpgsqlRead.ReadRowsAsync(conn, SqlCatalog.Graph.GraphWalk, MapGraphLink,
                p => {
                    p.AddWithValue(NpgsqlDbType.Bytea, seed);
                    p.AddWithValue(hops);
                    p.AddWithValue(fanout);
                    p.AddWithValue(maxNodes);
                }, ct: ct, label: "graph_walk");
        }

        return NpgsqlRead.ReadRowsAsync(conn, SqlCatalog.Graph.GraphWalkFiltered, MapGraphLink,
            p => {
                p.AddWithValue(NpgsqlDbType.Bytea, seed);
                p.AddWithValue(hops);
                p.AddWithValue(fanout);
                p.AddWithValue(maxNodes);
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = families is { Length: > 0 } ? families : DBNull.Value });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Smallint, Value = minTier.HasValue ? minTier.Value : DBNull.Value });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Smallint, Value = maxTier.HasValue ? maxTier.Value : DBNull.Value });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bigint, Value = minWitnesses });
            }, ct: ct, label: "graph_walk_filtered");
    }

    private static GraphLink MapGraphLink(NpgsqlDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.GetString(4),
        r.IsDBNull(5) ? null : r.GetInt64(5), r.IsDBNull(6) ? null : r.GetInt64(6),
        r.IsDBNull(7) ? null : r.GetInt32(7), r.IsDBNull(8) ? null : r.GetString(8),
        r.IsDBNull(9) ? null : r.GetString(9), r.IsDBNull(10) ? 0 : r.GetDecimal(10),
        r.IsDBNull(11) ? 0 : r.GetDecimal(11), r.IsDBNull(12) ? 0 : r.GetDecimal(12),
        r.IsDBNull(13) ? null : r.GetInt64(13), r.IsDBNull(14) ? 0 : r.GetInt64(14),
        r.IsDBNull(15) ? 0 : r.GetDecimal(15), r.IsDBNull(16) ? 0 : r.GetDouble(16),
        !r.IsDBNull(17) && r.GetBoolean(17), r.GetBoolean(18));

    public readonly record struct GraphPoint(string Id, short? Tier, double[] Coordinate);

    public static Task<IReadOnlyList<GraphPoint>> GraphPointsAsync(
        NpgsqlConnection conn, byte[][] ids, CancellationToken ct) =>
        NpgsqlRead.ReadRowsAsync(conn, SqlCatalog.Graph.GraphPoints, static r => new GraphPoint(r.GetString(0), r.IsDBNull(1) ? null : r.GetInt16(1),
                [r.GetDouble(2), r.GetDouble(3), r.GetDouble(4), r.GetDouble(5)]),
            p => p.AddWithValue(NpgsqlDbType.Array | NpgsqlDbType.Bytea, ids), ct: ct, label: "graph_points");
}
