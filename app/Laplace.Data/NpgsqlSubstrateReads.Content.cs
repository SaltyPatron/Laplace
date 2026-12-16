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
    private const string EntityPhysicalitiesSql = """
        SELECT p.tier, f.x, f.y, f.z, f.m, f.radius, public.laplace_path_length(p.path)
        FROM public.laplace_physicalities(ARRAY[public.blake3_from_bytea($1)]) p
        CROSS JOIN public.laplace_entity_facets(ARRAY[$1::bytea], 0) f
        WHERE f.present AND f.x IS NOT NULL
        ORDER BY p.tier
        """;

    public readonly record struct PathVertex(short Tier, int Ordinal, string ChildId, int Run, long StoredFlags);

    // Fetch each physicality's packed EWKB once and decode vertices locally via Laplace-Native
    // (avoiding per-vertex ST_DumpPoints / laplace_vertex_ids / ST_M calls inside PostgreSQL).
    public static async Task<IReadOnlyList<PathVertex>> PathVerticesAsync(
        NpgsqlConnection conn, byte[] id, CancellationToken ct)
    {
        var paths = await NpgsqlRead.ReadRowsAsync(conn, """
            SELECT p.tier, public.ST_AsEWKB(p.path)
            FROM public.laplace_physicalities(ARRAY[public.blake3_from_bytea($1)]) p
            ORDER BY p.tier
            """,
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
        const string sql = """
            SELECT ordinal, encode(child_id, 'hex'), coalesce(child_label, encode(child_id, 'hex')),
                   run_length, flags, carrier_x, carrier_y, carrier_z, carrier_m,
                   coord_x, coord_y, coord_z, coord_m, radius
            FROM public.laplace_trajectory_vertices($1::bytea, 160)
            ORDER BY ordinal
            """;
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
        const string sql = """
            SELECT ord,
                   encode(public.blake3_send(id), 'hex'),
                   0::smallint,
                   x, y, z, m, radius, path_len,
                   lpad(to_hex(hilbert), 16, '0')
            FROM public.laplace_constellation_sample(greatest(1, $1))
            """;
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
        const string sql = """
            SELECT ordinal,
                   encode(child_id, 'hex'),
                   run_length,
                   flags,
                   coalesce(child_label, encode(child_id, 'hex'))
            FROM public.laplace_trajectory_vertices($1::bytea, 160)
            ORDER BY ordinal
            """;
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
        const string sql = """
            SELECT ordinal,
                   carrier_x,
                   carrier_y,
                   carrier_z,
                   carrier_m,
                   encode(child_id, 'hex'),
                   run_length,
                   flags
            FROM public.laplace_trajectory_vertices($1::bytea, 0)
            ORDER BY ordinal
            """;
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
        const string sql = """
            SELECT ordinal,
                   coord_x,
                   coord_y,
                   coord_z,
                   coord_m,
                   encode(child_id, 'hex'),
                   coalesce(child_label, encode(child_id, 'hex')),
                   radius
            FROM public.laplace_trajectory_vertices($1::bytea, 160)
            ORDER BY ordinal
            """;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new RealizedTrajectoryVertexRow(
                r.GetInt32(0), r.GetDouble(1), r.GetDouble(2), r.GetDouble(3), r.GetDouble(4),
                r.GetString(5), r.GetString(6), r.GetDouble(7)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id }),
            ct: ct, label: "realized_trajectory_vertices", onError: onError);
    }
}
