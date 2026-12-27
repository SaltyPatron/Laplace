using Npgsql;
using NpgsqlTypes;

namespace Laplace.Data;

public static partial class NpgsqlSubstrateReads
{
    public static Task<long?> EvidenceCountAsync(
        NpgsqlConnection conn, byte[] id, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT count(*)::bigint
            FROM public.laplace_claim_testimony_labeled(ARRAY[$1::bytea], 0::smallint, -1, false, 0)
            """;
        return NpgsqlRead.ExecuteScalarAsync<long?>(conn, sql,
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id }),
            ct: ct, label: "evidence_count", onError: onError);
    }

    public readonly record struct EvidenceSeriesRow(
        string ClaimId, string? TypeId, string ObjectId, string TypeLabel, string ObjectLabel,
        decimal EffMu, string SourceId, string SourceLabel, double Games, double Tokens,
        double Score, double Trust, string? DependenceRoot, int? Position);

    public static Task<IReadOnlyList<EvidenceSeriesRow>> EvidenceSeriesReceiptAsync(
        NpgsqlConnection conn, byte[] id, int limit, bool inbound, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null) =>
        EvidenceSeriesReceiptAsync(conn, id, limit, inbound ? (short)2 : (short)1, ct, onError);

    public static Task<IReadOnlyList<EvidenceSeriesRow>> EvidenceSeriesReceiptAsync(
        NpgsqlConnection conn, byte[] id, int limit, short direction, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT encode(claim_id, 'hex'),
                   CASE WHEN relation_id IS NULL THEN NULL ELSE encode(relation_id, 'hex') END,
                   encode(peer_id, 'hex'),
                   coalesce(relation_label, 'related'),
                   coalesce(peer_label, encode(peer_id, 'hex')),
                   confidence::numeric,
                   encode(source_id, 'hex'),
                   coalesce(source_label, encode(source_id, 'hex')),
                   games,
                   tokens,
                   score,
                   trust,
                   CASE WHEN dependence_root IS NULL THEN NULL ELSE encode(dependence_root, 'hex') END,
                   position_val
            FROM public.laplace_claim_testimony_labeled(
                ARRAY[$1::bytea],
                $3::smallint,
                $2,
                false,
                160)
            """;

        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new EvidenceSeriesRow(
                r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2),
                r.GetString(3), r.GetString(4), r.GetDecimal(5), r.GetString(6), r.GetString(7),
                r.GetDouble(8), r.GetDouble(9), r.GetDouble(10), r.GetDouble(11),
                r.IsDBNull(12) ? null : r.GetString(12), r.IsDBNull(13) ? null : r.GetInt32(13)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.AddWithValue(limit);
                p.AddWithValue(direction);
            }, ct: ct, label: "evidence_series_receipt", onError: onError);
    }

    public readonly record struct ClaimSpiderRow(
        string ClaimIdHex,
        string WitnessIdHex,
        string WitnessLabel,
        double Trust,
        double Games,
        double Score,
        string? LineageIdHex,
        int? Position);

    public static Task<IReadOnlyList<ClaimSpiderRow>> ClaimSpidersByClaimsAsync(
        NpgsqlConnection conn, byte[][] claimIds, int perClaimLimit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        if (claimIds.Length == 0)
            return Task.FromResult<IReadOnlyList<ClaimSpiderRow>>(Array.Empty<ClaimSpiderRow>());

        const string sql = """
            SELECT encode(claim_id, 'hex'),
                   encode(source_id, 'hex'),
                   coalesce(source_label, encode(source_id, 'hex')),
                   trust,
                   games,
                   score,
                   CASE WHEN dependence_root IS NULL THEN NULL ELSE encode(dependence_root, 'hex') END,
                   position_val
            FROM public.laplace_claim_testimony_labeled($1::bytea[], 0::smallint, $2, true, 0)
            """;

        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new ClaimSpiderRow(
                r.GetString(0),
                r.GetString(1),
                r.GetString(2),
                r.GetDouble(3),
                r.GetDouble(4),
                r.GetDouble(5),
                r.IsDBNull(6) ? null : r.GetString(6),
                r.IsDBNull(7) ? null : r.GetInt32(7)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = claimIds });
                // A negative limit requests every witness. Zero requests none.
                p.AddWithValue(perClaimLimit);
            }, ct: ct, label: "claim_spiders_by_claims", onError: onError);
    }

    public readonly record struct OrdinalCountRow(long Ordinal, long? Count);

    public static Task<IReadOnlyList<OrdinalCountRow>> EvidenceCountsBatchAsync(
        NpgsqlConnection conn, byte[][] ids, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT u.ord::bigint, coalesce(t.cnt, 0)::bigint
            FROM unnest($1::bytea[]) WITH ORDINALITY AS u(raw_id, ord)
            LEFT JOIN (
                SELECT ordinal, count(*)::bigint AS cnt
                FROM public.laplace_claim_testimony_labeled($1::bytea[], 0::smallint, -1, false, 0)
                GROUP BY ordinal
            ) t ON t.ordinal = u.ord
            ORDER BY u.ord
            """;

        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new OrdinalCountRow(r.GetInt64(0), r.IsDBNull(1) ? null : r.GetInt64(1)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = ids }),
            ct: ct, label: "evidence_counts_batch", onError: onError);
    }

    public readonly record struct OrdinalAttestationRow(
        long Ordinal, string TypeIdHex, string ObjectIdHex, string SourceIdHex, string? ContextIdHex,
        short Outcome, long ObservationCount);

    public static Task<IReadOnlyList<OrdinalAttestationRow>> AttestationsOutBatchAsync(
        NpgsqlConnection conn, byte[][] ids, int perId, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT ordinal,
                   coalesce(encode(relation_id, 'hex'), repeat('0', 32)),
                   encode(peer_id, 'hex'),
                   encode(source_id, 'hex'),
                   CASE WHEN dependence_root IS NULL THEN NULL ELSE encode(dependence_root, 'hex') END,
                   outcome,
                   round(games)::bigint
            FROM public.laplace_claim_testimony_labeled($1::bytea[], 1::smallint, greatest(1, $2), false, 0)
            ORDER BY ordinal, games DESC NULLS LAST
            """;

        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new OrdinalAttestationRow(
                r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4), r.GetInt16(5), r.GetInt64(6)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = ids });
                p.AddWithValue(perId);
            }, ct: ct, label: "attestations_out_batch", onError: onError);
    }

    public readonly record struct TargetEvidenceRow(
        byte[]? EntityId, string? EntityLabel, string? TypeIdHex, string? TypeLabel,
        string? ObjectIdHex, string? ObjectLabel, string? SourceLabels, long? WitnessCount, decimal? EffMu, string? ClaimIdHex);

    public static Task<IReadOnlyList<TargetEvidenceRow>> EvidenceForTargetAsync(
        NpgsqlConnection conn, string target, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT f.id,
                   coalesce(f.label, encode(f.id, 'hex')),
                   CASE WHEN c.relation_id IS NULL THEN NULL ELSE encode(c.relation_id, 'hex') END,
                   c.relation_label,
                   CASE WHEN c.object_id IS NULL THEN NULL ELSE encode(c.object_id, 'hex') END,
                   c.object_label,
                   c.sources_csv,
                   c.witnesses,
                   c.confidence::numeric,
                   encode(c.claim_id, 'hex')
            FROM public.laplace_entity_facets(ARRAY[coalesce(public.laplace_resolve_ref($2), $1)], 160) f
            LEFT JOIN LATERAL public.laplace_entity_claims(ARRAY[f.id], 1::smallint, greatest(1, $3), false, true, 160) c ON true
            WHERE f.present
            ORDER BY coalesce(c.confidence, -1e9) DESC NULLS LAST, c.claim_id
            LIMIT greatest(1, $3)
            """;

        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new TargetEvidenceRow(
                r.IsDBNull(0) ? null : (byte[])r[0],
                r.IsDBNull(1) ? null : r.GetString(1),
                r.IsDBNull(2) ? null : r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5),
                r.IsDBNull(6) ? null : r.GetString(6),
                r.IsDBNull(7) ? null : r.GetInt64(7),
                r.IsDBNull(8) ? null : r.GetDecimal(8),
                r.IsDBNull(9) ? null : r.GetString(9)),
            p =>
            {
                BindCanonicalReference(p, target);
                p.AddWithValue(limit);
            }, ct: ct, label: "evidence_for_target", onError: onError);
    }
}
