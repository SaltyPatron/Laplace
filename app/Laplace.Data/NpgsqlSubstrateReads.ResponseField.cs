using Npgsql;
using NpgsqlTypes;

namespace Laplace.Data;

public static partial class NpgsqlSubstrateReads
{
    public sealed record LexiconRelationRow(byte[] Id, string? Canonical, bool Inverse, bool Descriptive, bool Textual);

    public static Task<IReadOnlyList<LexiconRelationRow>> LexiconRelationsAsync(
        NpgsqlConnection connection, byte[][] relations, string[] criteria, CancellationToken ct = default)
    {
        if (relations.Length == 0)
            return Task.FromResult<IReadOnlyList<LexiconRelationRow>>(Array.Empty<LexiconRelationRow>());

        const string sql = """
            SELECT public.blake3_send(l.entity),
                   l.content,
                   false,
                   l.content IS NOT NULL AND lower(l.content) = ANY(coalesce($2::text[], ARRAY[]::text[])),
                   true
            FROM public.laplace_labels(ARRAY(SELECT public.blake3_from_bytea(r) FROM unnest($1::bytea[]) AS r WHERE r IS NOT NULL)) l
            """;
        return NpgsqlRead.ReadRowsAsync(connection, sql,
            static r => new LexiconRelationRow(
                r.GetFieldValue<byte[]>(0),
                r.IsDBNull(1) ? null : r.GetString(1),
                !r.IsDBNull(2) && r.GetBoolean(2),
                r.GetBoolean(3),
                r.GetBoolean(4)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = relations });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = criteria });
            }, ct: ct, label: "lexicon_relations");
    }

    public sealed record LexiconDescriptionRow(byte[] Id, string? Label, bool Identifier);

    public static Task<IReadOnlyList<LexiconDescriptionRow>> LexiconDescriptionsAsync(
        NpgsqlConnection connection, byte[][] ids, CancellationToken ct = default)
    {
        if (ids.Length == 0)
            return Task.FromResult<IReadOnlyList<LexiconDescriptionRow>>(Array.Empty<LexiconDescriptionRow>());

        const string sql = """
            SELECT public.blake3_send(l.entity),
                   l.content,
                   false
            FROM public.laplace_labels(ARRAY(SELECT public.blake3_from_bytea(u) FROM unnest($1::bytea[]) AS u WHERE u IS NOT NULL)) l
            """;
        return NpgsqlRead.ReadRowsAsync(connection, sql,
            static r => new LexiconDescriptionRow(r.GetFieldValue<byte[]>(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetBoolean(2)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = ids }),
            ct: ct, label: "lexicon_descriptions");
    }

    public sealed record ResponseFieldRow(
        int Round, int Occurrence, byte[]? Anchor, string? AnchorLabel,
        byte[] Entity, string Label, short Route, byte[]? Via, byte[]? Relation, string? RelationLabel,
        double? Rating, double? Deviation, double? Volatility, long? Matches, long? Witnesses,
        short Tier, double? Distance, bool? Outbound, int[] Origins, int[] Targets,
        byte[][] BindingClaims, int[] Anchors, bool Textual, int[] ReadingOrigins);

    public static Task<IReadOnlyList<ResponseFieldRow>> ResponseFieldAsync(
        NpgsqlConnection connection, IReadOnlyList<byte[]> occurrences, int fanout, int nearest,
        CancellationToken ct = default, string? preferredLang = null) =>
        ReadFieldAsync(connection, occurrences, fanout, nearest, false, preferredLang, ct);

    public static Task<IReadOnlyList<ResponseFieldRow>> LexiconFieldAsync(
        NpgsqlConnection connection, IReadOnlyList<byte[]> occurrences,
        CancellationToken ct = default, string? preferredLang = null) =>
        ReadFieldAsync(connection, occurrences, 0, 0, true, preferredLang, ct);

    private static Task<IReadOnlyList<ResponseFieldRow>> ReadFieldAsync(
        NpgsqlConnection connection, IReadOnlyList<byte[]> occurrences, int fanout, int nearest,
        bool lexical, string? preferredLang, CancellationToken ct)
    {
        if (occurrences.Count == 0)
            return Task.FromResult<IReadOnlyList<ResponseFieldRow>>(Array.Empty<ResponseFieldRow>());

        const string sql = """
            SELECT rf.round,
                   rf.occ,
                   rf.source,
                   rf.source_label,
                   rf.target,
                   coalesce(rf.target_label, encode(rf.target, 'hex')),
                   rf.route,
                   rf.claim,
                   rf.relation,
                   rf.relation_label,
                   rf.rating,
                   rf.deviation,
                   rf.volatility,
                   rf.matches,
                   rf.witnesses,
                   rf.tier,
                   rf.distance,
                   rf.outbound,
                   rf.origins,
                   rf.targets,
                   rf.binding_claims
            FROM public.laplace_response_field($1::bytea[], $2::int4, $3::int4, $4::int4, $5::int4, $6::text) rf
            """;

        return NpgsqlRead.ReadRowsAsync(connection, sql,
            static r =>
            {
                var origins = r.GetFieldValue<int[]>(18);
                return new ResponseFieldRow(
                    r.GetInt32(0), r.GetInt32(1),
                    r.IsDBNull(2) ? null : r.GetFieldValue<byte[]>(2),
                    r.IsDBNull(3) ? null : r.GetString(3),
                    r.GetFieldValue<byte[]>(4), r.GetString(5), r.GetInt16(6),
                    r.IsDBNull(7) ? null : r.GetFieldValue<byte[]>(7),
                    r.IsDBNull(8) ? null : r.GetFieldValue<byte[]>(8),
                    r.IsDBNull(9) ? null : r.GetString(9),
                    r.IsDBNull(10) ? null : r.GetDouble(10),
                    r.IsDBNull(11) ? null : r.GetDouble(11),
                    r.IsDBNull(12) ? null : r.GetDouble(12),
                    r.IsDBNull(13) ? null : r.GetInt64(13),
                    r.IsDBNull(14) ? null : r.GetInt64(14),
                    r.GetInt16(15),
                    r.IsDBNull(16) ? null : r.GetDouble(16),
                    r.IsDBNull(17) ? null : r.GetBoolean(17),
                    origins,
                    r.GetFieldValue<int[]>(19),
                    r.GetFieldValue<byte[][]>(20),
                    origins,
                    true,
                    origins);
            },
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = occurrences.ToArray() });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = lexical ? 24 : Math.Max(1, fanout) });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = 2 });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = lexical ? 0 : Math.Max(0, nearest) });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = 0 });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)preferredLang ?? DBNull.Value });
            }, ct: ct, label: lexical ? "lexicon_field" : "response_field");
    }
}
