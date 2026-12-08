using Npgsql;
using NpgsqlTypes;

namespace Laplace.Data;

public static partial class NpgsqlSubstrateReads
{
    public readonly record struct ForwardTraceRow(
        int Step,
        string EntityIdHex,
        string EntityLabel,
        int StrideUsed,
        string RootIdHex,
        int CandidateCount,
        int OrderedContextCount,
        int ProposalChannelCount,
        int ExactChannelCount,
        long SequenceOccurrences,
        int CoveredOccurrences,
        int RelationFamilies,
        int OpposedOccurrences,
        string? SupportAnchorIdHex,
        string? SupportAnchorLabel,
        string? SupportRelationIdHex,
        string? SupportRelationLabel,
        bool? SupportOutbound,
        long? SupportRating,
        long? SupportRd,
        long? SupportWitnesses,
        int SupportSources,
        int SupportContexts,
        bool DeclaredResult,
        string Event,
        int RoutingRound);

    public static Task<IReadOnlyList<ForwardTraceRow>> ForwardTraceStepsAsync(
        NpgsqlDataSource dataSource,
        string prompt,
        int steps,
        int maxStride,
        double spread,
        int topK,
        int hops,
        int fanout,
        CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT step,
                   entity_id_hex,
                   entity_label,
                   stride_used,
                   root_id_hex,
                   candidate_count,
                   ordered_context_count,
                   proposal_channel_count,
                   exact_channel_count,
                   sequence_occurrences,
                   covered_occurrences,
                   relation_families,
                   opposed_occurrences,
                   support_anchor_id_hex,
                   support_anchor_label,
                   support_relation_id_hex,
                   support_relation_label,
                   support_outbound,
                   support_rating,
                   support_rd,
                   support_witnesses,
                   support_sources,
                   support_contexts,
                   declared_result,
                   event,
                   routing_round
            FROM public.laplace_forward_trace($1::text, $2::int4, $3::int4, $4::float8, $5::int4, $6::int4, $7::int4)
            """;

        return NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new ForwardTraceRow(
                Step: r.GetInt32(0),
                EntityIdHex: r.GetString(1),
                EntityLabel: r.IsDBNull(2) ? "" : r.GetString(2),
                StrideUsed: r.GetInt32(3),
                RootIdHex: r.GetString(4),
                CandidateCount: r.GetInt32(5),
                OrderedContextCount: r.GetInt32(6),
                ProposalChannelCount: r.GetInt32(7),
                ExactChannelCount: r.GetInt32(8),
                SequenceOccurrences: r.GetInt64(9),
                CoveredOccurrences: r.GetInt32(10),
                RelationFamilies: r.GetInt32(11),
                OpposedOccurrences: r.GetInt32(12),
                SupportAnchorIdHex: r.IsDBNull(13) ? null : r.GetString(13),
                SupportAnchorLabel: r.IsDBNull(14) ? null : r.GetString(14),
                SupportRelationIdHex: r.IsDBNull(15) ? null : r.GetString(15),
                SupportRelationLabel: r.IsDBNull(16) ? null : r.GetString(16),
                SupportOutbound: r.IsDBNull(17) ? null : r.GetBoolean(17),
                SupportRating: r.IsDBNull(18) ? null : r.GetInt64(18),
                SupportRd: r.IsDBNull(19) ? null : r.GetInt64(19),
                SupportWitnesses: r.IsDBNull(20) ? null : r.GetInt64(20),
                SupportSources: r.GetInt32(21),
                SupportContexts: r.GetInt32(22),
                DeclaredResult: r.GetBoolean(23),
                Event: r.GetString(24),
                RoutingRound: r.GetInt32(25)),
            p =>
            {
                p.AddWithValue(NpgsqlDbType.Text, prompt);
                p.AddWithValue(steps);
                p.AddWithValue(maxStride);
                p.AddWithValue(spread);
                p.AddWithValue(topK);
                p.AddWithValue(hops);
                p.AddWithValue(fanout);
            },
            timeoutSeconds: 60,
            ct: ct,
            label: "forward_trace",
            onError: onError);
    }
}
