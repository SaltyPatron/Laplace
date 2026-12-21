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

        // Keep every outgoing claim until the relation and label are known.
        // DISTINCT ON selects one display label, with claim identity breaking ties.
        const string sql = """
            SELECT DISTINCT ON (c.subject_id)
                   c.subject_id,
                   c.object_label,
                   false
            FROM public.laplace_entity_claims($1::bytea[], 1::smallint, -1, false, false, 0) c
            WHERE c.object_label IS NOT NULL
              AND lower(c.relation_label) = ANY(ARRAY[
                  'label', 'rdfs:label', 'name',
                  'definition', 'definitions', 'definition of the synset',
                  'synset gloss', 'skos:definition', 'short definition', 'gloss'
              ])
            ORDER BY c.subject_id,
                     (lower(c.relation_label) = ANY(ARRAY['label', 'rdfs:label', 'name'])) DESC,
                     (left(c.object_label, 1) = '[') ASC,
                     c.confidence DESC,
                     c.matches DESC,
                     c.claim_id
            """;
        return NpgsqlRead.ReadRowsAsync(connection, sql,
            static r => new LexiconDescriptionRow(r.GetFieldValue<byte[]>(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetBoolean(2)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = ids }),
            ct: ct, label: "lexicon_descriptions");
    }

    public sealed record LexicalReadingRow(
        int Side, int Hop, byte[] Subject, string SubjectLabel,
        byte[] Relation, string RelationLabel, byte[] Target, string TargetLabel,
        byte[] Claim, byte[]? ViaClaim, double Rating, double Deviation,
        long Matches, long Witnesses, string[]? SubjectUpos = null);

    public static Task<IReadOnlyList<LexicalReadingRow>> LexiconReadingsAsync(
        NpgsqlConnection connection, IReadOnlyList<byte[]> occurrences, string[] criteria,
        int? limitPerSide = null, CancellationToken ct = default, string? preferredLang = null)
    {
        if (limitPerSide is < 0) throw new ArgumentOutOfRangeException(nameof(limitPerSide));
        if (occurrences.Count == 0 || criteria.Length == 0 || limitPerSide == 0)
            return Task.FromResult<IReadOnlyList<LexicalReadingRow>>(Array.Empty<LexicalReadingRow>());

        const string sql = """
            SELECT r.ordinal,
                   r.hop,
                   r.subject,
                   coalesce(r.subject_label, encode(r.subject, 'hex')),
                   r.relation,
                   coalesce(r.relation_label, encode(r.relation, 'hex')),
                   r.target,
                   coalesce(r.target_label, encode(r.target, 'hex')),
                   r.claim,
                   r.via_claim,
                   r.rating,
                   r.deviation,
                   r.matches,
                   r.witnesses,
                   r.subject_upos
            FROM public.laplace_lexical_readings($1::bytea[], $2::text[], $3::int, 0, $4::text) r
            """;
        return NpgsqlRead.ReadRowsAsync(connection, sql,
            static r => new LexicalReadingRow(
                r.GetInt32(0),
                r.GetInt32(1),
                r.GetFieldValue<byte[]>(2),
                r.GetString(3),
                r.GetFieldValue<byte[]>(4),
                r.GetString(5),
                r.GetFieldValue<byte[]>(6),
                r.GetString(7),
                r.GetFieldValue<byte[]>(8),
                r.IsDBNull(9) ? null : r.GetFieldValue<byte[]>(9),
                r.GetDouble(10),
                r.GetDouble(11),
                r.GetInt64(12),
                r.GetInt64(13),
                r.GetFieldValue<string[]>(14)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = occurrences.ToArray() });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = criteria });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = (object?)limitPerSide ?? DBNull.Value });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)preferredLang ?? DBNull.Value });
            }, ct: ct, label: "lexicon_readings");
    }

    public sealed record ResponseFieldRow(
        int Round, int Occurrence, byte[]? Anchor, string? AnchorLabel,
        byte[] Entity, string Label, short Route, byte[]? Via, byte[]? Relation, string? RelationLabel,
        double? Rating, double? Deviation, double? Volatility, long? Matches, long? Witnesses,
        short Tier, double? Distance, bool? Outbound, int[] Origins, int[] Targets,
        byte[][] BindingClaims, int[] Anchors, bool Textual, int[] ReadingOrigins);

    public static Task<IReadOnlyList<ResponseFieldRow>> ResponseFieldAsync(
        NpgsqlConnection connection, IReadOnlyList<byte[]> occurrences, int? fanout, int nearest,
        CancellationToken ct = default, string? preferredLang = null) =>
        ReadFieldAsync(connection, occurrences, fanout, nearest, false, preferredLang, ct);

    public static Task<IReadOnlyList<ResponseFieldRow>> LexiconFieldAsync(
        NpgsqlConnection connection, IReadOnlyList<byte[]> occurrences,
        CancellationToken ct = default, string? preferredLang = null,
        int? fanout = null, int rounds = 2) =>
        ReadFieldAsync(connection, occurrences, fanout, 0, true, preferredLang, ct, rounds);

    private static Task<IReadOnlyList<ResponseFieldRow>> ReadFieldAsync(
        NpgsqlConnection connection, IReadOnlyList<byte[]> occurrences, int? fanout, int nearest,
        bool lexical, string? preferredLang, CancellationToken ct, int rounds = 2)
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
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = (object?)fanout ?? DBNull.Value });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = rounds });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = lexical ? 0 : nearest });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = 0 });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)preferredLang ?? DBNull.Value });
            }, ct: ct, label: lexical ? "lexicon_field" : "response_field");
    }
}
