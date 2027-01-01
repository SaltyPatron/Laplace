using Laplace.Engine.Core;
using Npgsql;
using NpgsqlTypes;

namespace Laplace.Data;

public static partial class NpgsqlSubstrateReads
{
    public static Task<long?> EvidenceCountAsync(
        NpgsqlConnection conn, byte[] id, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = SqlCatalog.Evidence.EvidenceCount;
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
        const string sql = SqlCatalog.Evidence.EvidenceSeriesReceipt;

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

        const string sql = SqlCatalog.Evidence.ClaimSpidersByClaims;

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
        const string sql = SqlCatalog.Evidence.EvidenceCountsBatch;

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
        const string sql = SqlCatalog.Evidence.AttestationsOutBatch;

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
        NpgsqlRead.ErrorTranslator? onError = null, int offset = 0)
    {
        const string sql = SqlCatalog.Evidence.EvidenceForTarget;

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
                p.AddWithValue(Math.Max(0, limit));
                p.AddWithValue(Math.Max(0, offset));
            }, ct: ct, label: "evidence_for_target", onError: onError);
    }
}
