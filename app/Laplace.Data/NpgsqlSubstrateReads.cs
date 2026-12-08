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
        FROM public.laplace_entity_claims(ARRAY[$1::bytea], 1::smallint, greatest(0, $2), false, false, 160)
        """;

    public static Task<IReadOnlyList<SalientFactRow>> SalientFactsAsync(
        NpgsqlDataSource dataSource, byte[] id, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null) =>
        NpgsqlRead.ReadRowsAsync(dataSource, SalientFactsSql,
            static r => new SalientFactRow(r.GetString(0), r.GetString(1), r.GetDecimal(2), r.GetInt64(3)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.AddWithValue(limit);
            }, ct: ct, label: "salient_facts", onError: onError);

    public static Task<IReadOnlyList<SalientFactRow>> SalientFactsAsync(
        NpgsqlConnection conn, byte[] id, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null) =>
        NpgsqlRead.ReadRowsAsync(conn, SalientFactsSql,
            static r => new SalientFactRow(r.GetString(0), r.GetString(1), r.GetDecimal(2), r.GetInt64(3)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.AddWithValue(limit);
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
            FROM public.laplace_entity_claims(ARRAY[$1::bytea], 1::smallint, greatest(0, $2), true, false, 160)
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
            FROM public.laplace_entity_claims(ARRAY[$1::bytea], 2::smallint, greatest(0, $2), true, false, 160)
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

    public static Task<IReadOnlyList<TopRelationEdgeRow>> TopRelationsAsync(
        NpgsqlConnection conn, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT (lb.p->0->>'id'),
                   coalesce(lb.p->0->>'label', lb.p->0->>'id'),
                   (lb.p->1->>'id'),
                   coalesce(lb.p->1->>'label', lb.p->1->>'id'),
                   (lb.p->(jsonb_array_length(lb.p) - 1)->>'id'),
                   coalesce(lb.p->(jsonb_array_length(lb.p) - 1)->>'label', lb.p->(jsonb_array_length(lb.p) - 1)->>'id'),
                   lb.confidence::numeric,
                   lb.witnesses
            FROM (
                SELECT l.confidence, l.witnesses, coalesce(l.parts_json, '[]')::jsonb AS p
                FROM public.laplace_leaderboard(ARRAY[1, 2, 3, 4], greatest(1, $1), 0, 1::bigint, 160, NULL, (-1)::smallint, false) l
            ) lb
            WHERE jsonb_typeof(lb.p) = 'array'
              AND jsonb_array_length(lb.p) >= 3
            ORDER BY lb.confidence DESC, lb.witnesses DESC
            LIMIT greatest(0, $1)
            """;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new TopRelationEdgeRow(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
                r.GetString(4), r.GetString(5), r.GetDecimal(6), r.GetInt64(7)),
            p => p.AddWithValue(limit),
            ct: ct, label: "top_relations", onError: onError);
    }
}
