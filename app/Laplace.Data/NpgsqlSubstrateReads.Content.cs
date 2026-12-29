using Laplace.Engine.Core;
using Npgsql;
using NpgsqlTypes;

namespace Laplace.Data;

public static partial class NpgsqlSubstrateReads
{
    public readonly record struct EntityPlacementRow(
        short Tier, double X, double Y, double Z, double M, double Radius, long Constituents);

    private static EntityPlacementRow MapPlacement(NpgsqlDataReader r) => new(
        r.GetInt16(0), r.GetDouble(1), r.GetDouble(2), r.GetDouble(3),
        r.GetDouble(4), r.GetDouble(5), r.GetInt64(6));

    // Only the coordinate belongs to the entity. Each path has its own tier
    // and native logical length, including repeats.
    private const string EntityPhysicalitiesSql = SqlCatalog.Content.EntityPhysicalities;

    public readonly record struct PathVertex(short Tier, int Ordinal, string ChildId, int Run, long StoredFlags);

    // Ask for one extra parent to indicate continuation without estimating a total.
    public static Task<IReadOnlyList<string>> BranchParentsAsync(
        NpgsqlConnection conn, byte[] id, int offset, int limit, CancellationToken ct) =>
        NpgsqlRead.ReadRowsAsync(conn, SqlCatalog.Content.BranchParents,
            static r => r.GetString(0),
            p => {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.AddWithValue((long)offset + limit + 1);
                p.AddWithValue(offset);
            }, ct: ct, label: "branch_parents");

    public readonly record struct BranchShape(string Id, short MaxTier, long Length, bool HasMetadata);

    public static Task<IReadOnlyList<BranchShape>> BranchShapesAsync(
        NpgsqlConnection conn, byte[][] ids, CancellationToken ct) =>
        NpgsqlRead.ReadRowsAsync(conn, SqlCatalog.Content.BranchShapes,
            static r => new BranchShape(r.GetString(0), r.GetInt16(1), r.GetInt64(2), r.GetBoolean(3)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = ids }),
            ct: ct, label: "branch_shapes");

    public static Task<IReadOnlyList<string?>> BranchLabelsAsync(
        NpgsqlConnection conn, byte[][] ids, CancellationToken ct) =>
        NpgsqlRead.ReadRowsAsync(conn, SqlCatalog.Content.BranchLabels,
            static r => r.IsDBNull(0) ? null : r.GetString(0),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = ids }),
            ct: ct, label: "branch_labels");

    public static Task<IReadOnlyList<string?>> PreviewLabelsAsync(
        NpgsqlConnection conn, byte[][] ids, int maxChars, CancellationToken ct) =>
        NpgsqlRead.ReadRowsAsync(conn, SqlCatalog.Content.PreviewLabels,
            static r => r.IsDBNull(0) ? null : r.GetString(0),
            p => {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = ids });
                p.AddWithValue(Math.Max(16, maxChars));
            }, ct: ct, label: "preview_labels");

    // A graph preview needs the file's metadata. Enumerating every declaration
    // below each file can dominate a bounded walk even when text is disabled.
    public static Task<IReadOnlyList<(string Id, string Path)>> BranchFileNamesAsync(
        NpgsqlConnection conn, byte[][] ids, CancellationToken ct) =>
        NpgsqlRead.ReadRowsAsync(conn, SqlCatalog.Content.BranchFileNames,
            static r => (r.GetString(0), r.GetString(1)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = ids }),
            ct: ct, label: "branch_file_names");

    // Fetch each physicality's packed EWKB once and decode vertices locally via Laplace-Native
    // Each path preserves its own ordinal space and occurrence metadata.
    public static async Task<IReadOnlyList<PathVertex>> PathVerticesAsync(
        NpgsqlConnection conn, byte[] id, CancellationToken ct)
    {
        var paths = await NpgsqlRead.ReadRowsAsync(conn, SqlCatalog.Content.PathVertices,
            static r => (Tier: r.GetInt16(0), Ewkb: r.IsDBNull(1) ? Array.Empty<byte>() : (byte[])r[1]),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id }),
            ct: ct, label: "physicality_vertices").ConfigureAwait(false);

        if (paths.Count == 0)
            return Array.Empty<PathVertex>();

        var result = new List<PathVertex>();
        foreach (var (tier, ewkb) in paths)
        {
            var vertices = PathDecoder.DecodeVertices(ewkb);
            for (int i = 0; i < vertices.Length; i++)
            {
                var v = vertices[i];
                result.Add(new PathVertex(tier, i + 1, v.ChildId.ToHex(), v.Run, v.StoredFlags));
            }
        }
        return result;
    }

    public readonly record struct TrajectoryRow(
        int Ordinal, string ChildIdHex, string ChildLabel, int RunLength, long Flags,
        double CarrierX, double CarrierY, double CarrierZ, double CarrierM,
        double X, double Y, double Z, double M, double Radius);

    public static Task<IReadOnlyList<TrajectoryRow>> TrajectoryAsync(
        NpgsqlConnection conn, byte[] id, CancellationToken ct)
    {
        const string sql = SqlCatalog.Content.Trajectory;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new TrajectoryRow(
                r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetInt64(4),
                r.GetDouble(5), r.GetDouble(6), r.GetDouble(7), r.GetDouble(8),
                r.GetDouble(9), r.GetDouble(10), r.GetDouble(11), r.GetDouble(12), r.GetDouble(13)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id }),
            ct: ct, label: "entity_trajectory");
    }

    public static Task<IReadOnlyList<EntityPlacementRow>> EntityPhysicalitiesAsync(
        NpgsqlConnection conn, byte[] id, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null) =>
        NpgsqlRead.ReadRowsAsync(conn, EntityPhysicalitiesSql, MapPlacement,
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id }),
            ct: ct, label: "entity_physicalities", onError: onError);

    public static Task<IReadOnlyList<EntityPlacementRow>> EntityPhysicalitiesAsync(
        NpgsqlDataSource dataSource, byte[] id, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null) =>
        NpgsqlRead.ReadRowsAsync(dataSource, EntityPhysicalitiesSql, MapPlacement,
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id }),
            ct: ct, label: "entity_physicalities", onError: onError);

    public readonly record struct ConstellationSampleRow(
        int Ordinal, string IdHex, short PhysicalityType,
        double X, double Y, double Z, double M, double Radius,
        int Constituents, string HilbertHex);

    public static Task<IReadOnlyList<ConstellationSampleRow>> ConstellationSampleAsync(
        NpgsqlConnection conn, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = SqlCatalog.Content.ConstellationSample;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new ConstellationSampleRow(
                r.GetInt32(0), r.GetString(1), r.GetInt16(2),
                r.GetDouble(3), r.GetDouble(4), r.GetDouble(5), r.GetDouble(6),
                r.GetDouble(7), r.GetInt32(8), r.GetString(9)),
            p => p.AddWithValue(Math.Max(0, limit)),
            ct: ct, label: "constellation_sample", onError: onError);
    }

    public readonly record struct EntityConstituentRow(
        int Ordinal, string ChildIdHex, int RunLength, long Flags, string ChildLabel);

    public static Task<IReadOnlyList<EntityConstituentRow>> ConstituentsAsync(
        NpgsqlConnection conn, byte[] id, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = SqlCatalog.Content.Constituents;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new EntityConstituentRow(r.GetInt32(0), r.GetString(1), r.GetInt32(2), r.GetInt64(3), r.GetString(4)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id }),
            ct: ct, label: "constituents", onError: onError);
    }

    public readonly record struct PackedTrajectoryVertexRow(
        int Ordinal, double X, double Y, double Z, double M,
        string ChildIdHex, int RunLength, long Flags);

    public static Task<IReadOnlyList<PackedTrajectoryVertexRow>> PackedTrajectoryVerticesAsync(
        NpgsqlConnection conn, byte[] id, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = SqlCatalog.Content.PackedTrajectoryVertices;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new PackedTrajectoryVertexRow(
                r.GetInt32(0), r.GetDouble(1), r.GetDouble(2), r.GetDouble(3), r.GetDouble(4),
                r.GetString(5), r.GetInt32(6), r.GetInt64(7)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id }),
            ct: ct, label: "packed_trajectory_vertices", onError: onError);
    }

    public readonly record struct RealizedTrajectoryVertexRow(
        int Ordinal, double X, double Y, double Z, double M,
        string ChildIdHex, string ChildLabel, double Radius);

    public static Task<IReadOnlyList<RealizedTrajectoryVertexRow>> RealizedTrajectoryVerticesAsync(
        NpgsqlConnection conn, byte[] id, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = SqlCatalog.Content.RealizedTrajectoryVertices;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new RealizedTrajectoryVertexRow(
                r.GetInt32(0), r.GetDouble(1), r.GetDouble(2), r.GetDouble(3), r.GetDouble(4),
                r.GetString(5), r.GetString(6), r.GetDouble(7)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id }),
            ct: ct, label: "realized_trajectory_vertices", onError: onError);
    }
}
