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

    public readonly record struct BranchVertex(short Tier, int Ordinal, string ChildId, int Run,
        string Flags, long Total);

    // Navigation never reads text. Preserve placements and runs,
    // including multiple paths for an entity. Flags cross JSON as decimal strings.
    public static Task<IReadOnlyList<BranchVertex>> BranchAsync(
        NpgsqlConnection conn, byte[] id, int offset, int limit, CancellationToken ct) =>
        NpgsqlRead.ReadRowsAsync(conn, """
            SELECT tier, ordinal, encode(child,'hex'), run, flags, total
            FROM (
                SELECT p.tier, v.ordinality::integer AS ordinal,
                       public.blake3_send((public.laplace_vertex_ids(v.geom))[1]) AS child,
                       public.laplace_path_length(v.geom)::integer AS run,
                       public.ST_M(v.geom)::bigint::text AS flags, count(*) OVER () AS total
                FROM public.laplace_physicalities(ARRAY[public.blake3_from_bytea($1)]) p
                CROSS JOIN LATERAL public.ST_DumpPoints(p.path) WITH ORDINALITY AS v
                ORDER BY p.tier, v.ordinality OFFSET $2 LIMIT $3
            ) page ORDER BY tier, ordinal
            """,
            static r => new BranchVertex(r.GetInt16(0), r.GetInt32(1), r.GetString(2), r.GetInt32(3),
                r.GetString(4), r.GetInt64(5)),
            p => {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.AddWithValue(offset);
                p.AddWithValue(limit);
            }, ct: ct, label: "branch");

    // Ask for one extra parent to indicate continuation without estimating a total.
    public static Task<IReadOnlyList<string>> BranchParentsAsync(
        NpgsqlConnection conn, byte[] id, int offset, int limit, CancellationToken ct) =>
        NpgsqlRead.ReadRowsAsync(conn, """
            SELECT encode(public.blake3_send(entity), 'hex')
            FROM public.laplace_above(ARRAY[public.blake3_from_bytea($1)], 1, $2)
                 WITH ORDINALITY AS a
            ORDER BY a.ordinality OFFSET $3
            """,
            static r => r.GetString(0),
            p => {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.AddWithValue((long)offset + limit + 1);
                p.AddWithValue(offset);
            }, ct: ct, label: "branch_parents");

    public readonly record struct BranchShape(string Id, short MaxTier, long Length, bool HasMetadata);

    public static Task<IReadOnlyList<BranchShape>> BranchShapesAsync(
        NpgsqlConnection conn, byte[][] ids, CancellationToken ct) =>
        NpgsqlRead.ReadRowsAsync(conn, """
            SELECT encode(public.blake3_send(entity),'hex'), max(tier),
                   max(public.laplace_path_length(path)),
                   bool_or(public.laplace_path_has_roles(path, (1 << 4)::smallint)) -- LP_SAID_METADATA
            FROM public.laplace_physicalities(
                ARRAY(SELECT public.blake3_from_bytea(id) FROM unnest($1::bytea[]) AS id))
            GROUP BY entity
            """,
            static r => new BranchShape(r.GetString(0), r.GetInt16(1), r.GetInt64(2), r.GetBoolean(3)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = ids }),
            ct: ct, label: "branch_shapes");

    public static Task<IReadOnlyList<string?>> BranchLabelsAsync(
        NpgsqlConnection conn, byte[][] ids, CancellationToken ct) =>
        NpgsqlRead.ReadRowsAsync(conn, """
            SELECT left(label, 128)
            FROM unnest(public.laplace_label_array($1::bytea[], true)) WITH ORDINALITY AS l(label, ord)
            ORDER BY ord
            """,
            static r => r.IsDBNull(0) ? null : r.GetString(0),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = ids }),
            ct: ct, label: "branch_labels");

    public static Task<IReadOnlyList<string?>> PreviewLabelsAsync(
        NpgsqlConnection conn, byte[][] ids, int maxChars, CancellationToken ct) =>
        NpgsqlRead.ReadRowsAsync(conn, """
            SELECT label
            FROM unnest(public.laplace_preview_labels($1::bytea[], $2)) WITH ORDINALITY AS l(label, ord)
            ORDER BY ord
            """,
            static r => r.IsDBNull(0) ? null : r.GetString(0),
            p => {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = ids });
                p.AddWithValue(Math.Max(16, maxChars));
            }, ct: ct, label: "preview_labels");

    // A graph preview needs the file's metadata. Enumerating every declaration
    // below each file can dominate a bounded walk even when text is disabled.
    public static Task<IReadOnlyList<(string Id, string Path)>> BranchFileNamesAsync(
        NpgsqlConnection conn, byte[][] ids, CancellationToken ct) =>
        NpgsqlRead.ReadRowsAsync(conn, """
            SELECT encode(public.blake3_send(entity),'hex'), pathname
            FROM public.laplace_file_metadata(
                ARRAY(SELECT public.blake3_from_bytea(id) FROM unnest($1::bytea[]) AS id))
            WHERE is_file AND pathname <> ''
            """,
            static r => (r.GetString(0), r.GetString(1)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = ids }),
            ct: ct, label: "branch_file_names");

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
