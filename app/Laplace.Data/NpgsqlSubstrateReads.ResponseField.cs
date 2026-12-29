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

    // A caller with an open repeatable-read transaction exports the same view
    // to the native reader for field selection and final label resolution.
    public static async Task<string> ExportSnapshotAsync(NpgsqlConnection connection, CancellationToken ct) =>
        await NpgsqlRead.ExecuteScalarAsync<string>(connection, "SELECT pg_catalog.pg_export_snapshot()",
            ct: ct, label: "field_snapshot").ConfigureAwait(false)
        ?? throw new InvalidOperationException("Cannot share the response field snapshot.");
}
