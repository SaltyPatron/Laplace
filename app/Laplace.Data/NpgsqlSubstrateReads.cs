using Npgsql;
using NpgsqlTypes;

namespace Laplace.Data;

/// <summary>
/// Typed read-only queries against zero-SPI <c>public.laplace_*</c> PostgreSQL C operators.
/// </summary>
public static partial class NpgsqlSubstrateReads
{
    internal static int RequestedLimit(int limit) => Math.Max(0, limit);

    public readonly record struct SalientFactRow(string Type, string Fact, decimal EffMu, long Witnesses);

    private const string SalientFactsSql = """
        SELECT relation_label,
               object_label,
               confidence::numeric,
               witnesses
        FROM public.laplace_entity_claims(ARRAY[$1::bytea], 1::smallint, greatest(0, $2), $3, false, 160)
        """;

    public static Task<IReadOnlyList<SalientFactRow>> SalientFactsAsync(
        NpgsqlDataSource dataSource, byte[] id, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null, bool filterMeta = false) =>
        NpgsqlRead.ReadRowsAsync(dataSource, SalientFactsSql,
            static r => new SalientFactRow(r.GetString(0), r.GetString(1), r.GetDecimal(2), r.GetInt64(3)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.AddWithValue(limit);
                p.AddWithValue(filterMeta);
            }, ct: ct, label: "salient_facts", onError: onError);

    public static Task<IReadOnlyList<SalientFactRow>> SalientFactsAsync(
        NpgsqlConnection conn, byte[] id, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null, bool filterMeta = false) =>
        NpgsqlRead.ReadRowsAsync(conn, SalientFactsSql,
            static r => new SalientFactRow(r.GetString(0), r.GetString(1), r.GetDecimal(2), r.GetInt64(3)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.AddWithValue(limit);
                p.AddWithValue(filterMeta);
            }, ct: ct, label: "salient_facts", onError: onError);

    public static async Task<(long Confirmed, long Contested, long Refuted, long Thin)> EntityRecordAsync(
        NpgsqlDataSource dataSource, byte[] id, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT confirmed, contested, refuted, thin
            FROM public.laplace_entity_record($1::bytea)
            """;
        var rows = await NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id }),
            ct: ct, label: "entity_record", onError: onError).ConfigureAwait(false);
        return rows.Count == 0 ? (0, 0, 0, 0) : rows[0];
    }

    public readonly record struct TapeRow(string Holder, string Type, string Fact, decimal? Mu);

    public static Task<IReadOnlyList<TapeRow>> ContrastAsync(
        NpgsqlDataSource dataSource, byte[] x, byte[] y, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT holder,
                   relation_label,
                   fact_label,
                   confidence::numeric
            FROM public.laplace_matchup_contrast($1::bytea, $2::bytea, greatest(0, $3), 160)
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new TapeRow(r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetDecimal(3)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = x });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = y });
                p.AddWithValue(limit);
            }, ct: ct, label: "contrast", onError: onError);
    }

    public readonly record struct RelationSummaryRow(
        string? Relation, string? Plane, decimal? Mu, long? Usage, double? Geodesic, string? Verdict);

    public static async Task<RelationSummaryRow?> RelationSummaryAsync(
        NpgsqlDataSource dataSource, byte[] x, byte[] y, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT relation,
                   plane,
                   confidence::numeric,
                   matches,
                   geodesic,
                   verdict
            FROM public.laplace_relation_summary($1::bytea, $2::bytea, 160)
            """;
        var rows = await NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new RelationSummaryRow(
                r.IsDBNull(0) ? null : r.GetString(0),
                r.IsDBNull(1) ? null : r.GetString(1),
                r.IsDBNull(2) ? null : r.GetDecimal(2),
                r.IsDBNull(3) ? null : r.GetInt64(3),
                r.IsDBNull(4) ? null : r.GetDouble(4),
                r.IsDBNull(5) ? null : r.GetString(5)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = x });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = y });
            }, ct: ct, label: "relation_summary", onError: onError).ConfigureAwait(false);
        return rows.Count == 0 ? null : rows[0];
    }

    public readonly record struct ConsensusOutLabeledRow(
        string TypeLabel, string ObjectLabel, string ObjectIdHex, decimal EffMu, long Witnesses, string? ClaimIdHex = null);

    public static Task<IReadOnlyList<ConsensusOutLabeledRow>> ConsensusOutLabeledAsync(
        NpgsqlConnection conn, byte[] id, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT relation_label,
                   object_label,
                   encode(object_id, 'hex'),
                   confidence::numeric,
                   witnesses,
                   encode(claim_id, 'hex')
            FROM public.laplace_entity_claims(ARRAY[$1::bytea], 1::smallint, $2, true, false, 160)
            """;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new ConsensusOutLabeledRow(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetDecimal(3), r.GetInt64(4),
                r.IsDBNull(5) ? null : r.GetString(5)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.AddWithValue(limit);
            }, ct: ct, label: "consensus_out_labeled", onError: onError);
    }

    public readonly record struct ConsensusInLabeledRow(
        string SubjectIdHex, string TypeLabel, string SubjectLabel, decimal EffMu, long Witnesses, string? ClaimIdHex = null);

    public static Task<IReadOnlyList<ConsensusInLabeledRow>> ConsensusInLabeledAsync(
        NpgsqlConnection conn, byte[] id, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT encode(subject_id, 'hex'),
                   relation_label,
                   subject_label,
                   confidence::numeric,
                   witnesses,
                   encode(claim_id, 'hex')
            FROM public.laplace_entity_claims(ARRAY[$1::bytea], 2::smallint, $2, true, false, 160)
            """;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new ConsensusInLabeledRow(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetDecimal(3), r.GetInt64(4),
                r.IsDBNull(5) ? null : r.GetString(5)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.AddWithValue(limit);
            }, ct: ct, label: "consensus_in_labeled", onError: onError);
    }

    public readonly record struct TopRelationEdgeRow(
        string SubjectIdHex, string Subject, string TypeIdHex, string Type,
        string ObjectIdHex, string Object, decimal EffMu, long Witnesses);

    public static async Task<IReadOnlyList<TopRelationEdgeRow>> TopRelationsAsync(
        NpgsqlConnection conn, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        if (limit <= 0)
            return Array.Empty<TopRelationEdgeRow>();

        const string sql = """
            SELECT l.parts_json, l.confidence::numeric, l.witnesses
            FROM public.laplace_leaderboard(ARRAY[1, 2, 3, 4], greatest(1, $1), 0, 1::bigint, 160, NULL, NULL::smallint, false) l
            ORDER BY l.confidence DESC, l.witnesses DESC
            """;
        var raw = await NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => (PartsJson: r.IsDBNull(0) ? null : r.GetString(0), Confidence: r.GetDecimal(1), Witnesses: r.GetInt64(2)),
            p => p.AddWithValue(limit),
            ct: ct, label: "top_relations", onError: onError).ConfigureAwait(false);

        var rows = new List<TopRelationEdgeRow>(Math.Min(raw.Count, limit));
        foreach (var (partsJson, confidence, witnesses) in raw)
        {
            if (rows.Count >= limit || string.IsNullOrEmpty(partsJson)) continue;
            using var doc = System.Text.Json.JsonDocument.Parse(partsJson);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array) continue;
            int len = doc.RootElement.GetArrayLength();
            if (len < 3) continue;
            var p0 = doc.RootElement[0];
            var p1 = doc.RootElement[1];
            var pLast = doc.RootElement[len - 1];
            string sId = p0.TryGetProperty("id", out var v0) ? (v0.GetString() ?? "") : "";
            string sLbl = p0.TryGetProperty("label", out var l0) && l0.ValueKind == System.Text.Json.JsonValueKind.String ? (l0.GetString() ?? sId) : sId;
            string tId = p1.TryGetProperty("id", out var v1) ? (v1.GetString() ?? "") : "";
            string tLbl = p1.TryGetProperty("label", out var l1) && l1.ValueKind == System.Text.Json.JsonValueKind.String ? (l1.GetString() ?? tId) : tId;
            string oId = pLast.TryGetProperty("id", out var v2) ? (v2.GetString() ?? "") : "";
            string oLbl = pLast.TryGetProperty("label", out var l2) && l2.ValueKind == System.Text.Json.JsonValueKind.String ? (l2.GetString() ?? oId) : oId;
            rows.Add(new TopRelationEdgeRow(sId, sLbl, tId, tLbl, oId, oLbl, confidence, witnesses));
        }
        return rows;
    }

    public readonly record struct SourceAttributionRow(
        string SourceIdHex, int ShareBp, long Games, double FisherWeight);

    public static Task<IReadOnlyList<SourceAttributionRow>> SourceAttributionAsync(
        NpgsqlConnection conn, byte[][] claimIds, byte[][] scopeIds, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT encode(public.blake3_send(a.source_id), 'hex'),
                   a.share_bp,
                   a.games,
                   a.fisher_weight
            FROM public.laplace_source_attribution(
                ARRAY(SELECT public.blake3_from_bytea(x) FROM unnest($1::bytea[]) AS x),
                ARRAY(SELECT public.blake3_from_bytea(y) FROM unnest($2::bytea[]) AS y)) a
            WHERE a.share_bp > 0
            ORDER BY a.share_bp DESC, a.source_id ASC
            """;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new SourceAttributionRow(r.GetString(0), r.GetInt32(1), r.GetInt64(2), r.GetDouble(3)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = claimIds });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = scopeIds });
            }, ct: ct, label: "source_attribution", onError: onError);
    }

    public static Task<IReadOnlyList<SourceAttributionRow>> SourceAttributionByScopeAsync(
        NpgsqlConnection conn, byte[][] scopeIds, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT encode(public.blake3_send(s.source_id), 'hex'),
                   s.share_bp,
                   s.games,
                   s.fisher_weight
            FROM (
                SELECT ARRAY(SELECT public.blake3_from_bytea(y) FROM unnest($1::bytea[]) AS y) AS ids
            ) sc,
            public.laplace_source_attribution(
                ARRAY(
                    SELECT DISTINCT cs.claim
                    FROM public.laplace_contained_series(sc.ids) cs
                    WHERE cs.claim IS NOT NULL AND cs.games > 0
                ),
                sc.ids) s
            WHERE s.share_bp > 0
            ORDER BY s.share_bp DESC, s.source_id ASC
            """;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new SourceAttributionRow(r.GetString(0), r.GetInt32(1), r.GetInt64(2), r.GetDouble(3)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = scopeIds }),
            ct: ct, label: "source_attribution_scope", onError: onError);
    }

    public readonly record struct ConstituentPartRow(
        string EntityHex, int Ordinal, string ChildHex, int RunLength, long Flags);

    public static Task<IReadOnlyList<ConstituentPartRow>> ConstituentsPairAsync(
        NpgsqlDataSource dataSource, byte[] firstId, byte[] secondId, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT encode(public.blake3_send(entity), 'hex'), ordinal,
                   encode(public.blake3_send(child), 'hex'), run_length, flags
            FROM public.laplace_constituents(ARRAY[public.blake3_from_bytea($1), public.blake3_from_bytea($2)])
            ORDER BY entity, ordinal
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new ConstituentPartRow(r.GetString(0), r.GetInt32(1), r.GetString(2), r.GetInt32(3), r.GetInt64(4)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = firstId });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = secondId });
            }, ct: ct, label: "constituents_pair", onError: onError);
    }

    public readonly record struct ClaimStandingSummaryRow(
        double Rating, double Deviation, long Matches, double Confidence);

    public static async Task<ClaimStandingSummaryRow?> ClaimStandingSummaryAsync(
        NpgsqlDataSource dataSource, byte[] claimId, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT s.rating, s.deviation, s.matches,
                   public.laplace_confidence(s.rating, s.deviation, 2::double precision)
            FROM public.laplace_standings(ARRAY[public.blake3_from_bytea($1)]) s
            LIMIT 1
            """;
        var rows = await NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new ClaimStandingSummaryRow(r.GetDouble(0), r.GetDouble(1), r.GetInt64(2), r.GetDouble(3)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = claimId }),
            ct: ct, label: "claim_standing_summary", onError: onError).ConfigureAwait(false);
        return rows.Count > 0 ? rows[0] : null;
    }

    public static async Task<byte[]?> RealizeUtf8BytesAsync(
        NpgsqlDataSource dataSource, byte[] contentId, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = "SELECT pg_catalog.textsend(public.laplace_text(public.blake3_from_bytea($1)))";
        var rows = await NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => r.IsDBNull(0) ? null : (byte[])r[0],
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = contentId }),
            ct: ct, label: "realize_utf8_bytes", onError: onError).ConfigureAwait(false);
        return rows.Count > 0 ? rows[0] : null;
    }

    public readonly record struct NamedWitnessIdRow(string WitnessHex, string Name);

    public static Task<IReadOnlyList<NamedWitnessIdRow>> NamedWitnessIdsAsync(
        NpgsqlDataSource dataSource, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT witness::text, coalesce(name, '')
            FROM public.laplace_witnesses_named()
            ORDER BY readings DESC NULLS LAST, witness
            LIMIT greatest(0, $1)
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new NamedWitnessIdRow(r.GetString(0), r.GetString(1)),
            p => p.AddWithValue(limit),
            ct: ct, label: "named_witness_ids", onError: onError);
    }

    public readonly record struct PromptLanguageRow(string Language, int Score);

    public static Task<IReadOnlyList<PromptLanguageRow>> PromptLanguagesAsync(
        NpgsqlDataSource dataSource, string prompt, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT language, score
            FROM public.laplace_prompt_languages($1::text, greatest(1, $2))
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new PromptLanguageRow(r.GetString(0), r.GetInt32(1)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = prompt });
                p.AddWithValue(Math.Max(1, limit));
            }, ct: ct, label: "prompt_languages", onError: onError);
    }
}
