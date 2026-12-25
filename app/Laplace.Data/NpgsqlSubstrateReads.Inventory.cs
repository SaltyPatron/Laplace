using Npgsql;
using NpgsqlTypes;

namespace Laplace.Data;

public static partial class NpgsqlSubstrateReads
{
    public static async Task<(long? Entities, long? Attestations, long? Consensus, long? Physicalities)?> SubstratePulseAsync(
        NpgsqlDataSource dataSource, CancellationToken ct, NpgsqlRead.ErrorTranslator? onError = null)
    {
        static long? Estimate(NpgsqlDataReader r, int i) =>
            r.IsDBNull(i) || r.GetInt64(i) < 0 ? null : r.GetInt64(i);
        const string sql = """
            SELECT coalesce((est.j->>'entities')::bigint, (SELECT reltuples::bigint FROM pg_catalog.pg_class WHERE oid='public.entity'::regclass))::bigint,
                   coalesce((est.j->>'attestations')::bigint, (SELECT reltuples::bigint FROM pg_catalog.pg_class WHERE oid='public.attestation'::regclass))::bigint,
                   coalesce((est.j->>'consensus')::bigint, (SELECT reltuples::bigint FROM pg_catalog.pg_class WHERE oid='public.consensus'::regclass))::bigint,
                   coalesce((est.j->>'physicalities')::bigint, (SELECT reltuples::bigint FROM pg_catalog.pg_class WHERE oid='public.physicality'::regclass))::bigint
            FROM (SELECT public.laplace_estate_summary(false) AS j) est
            """;
        var rows = await NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => (Estimate(r, 0), Estimate(r, 1), Estimate(r, 2), Estimate(r, 3)),
            ct: ct, label: "substrate_pulse", onError: onError).ConfigureAwait(false);
        return rows.Count == 0 ? null : rows[0];
    }

    public static async Task<string?> PerfcacheReceiptHexAsync(
        NpgsqlDataSource dataSource, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        var rows = await NpgsqlRead.ReadRowsAsync(dataSource,
            "SELECT public.laplace_fingerprint()",
            static r => r.IsDBNull(0) ? null : r.GetString(0),
            ct: ct, label: "perfcache_receipt", onError: onError).ConfigureAwait(false);
        return rows.Count == 0 ? null : rows[0];
    }

    public readonly record struct SourceRosterRow(
        string SubjectIdHex, string Subject, string Relation,
        string ObjectIdHex, string Object, long Observations);

    public static Task<IReadOnlyList<SourceRosterRow>> SourceRosterAsync(
        NpgsqlDataSource dataSource, byte[] sourceId, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT encode(subject_id, 'hex'),
                   coalesce(subject_label, ''),
                   relation_label,
                   encode(object_id, 'hex'),
                   coalesce(object_label, ''),
                   observations
            FROM public.laplace_source_roster($1::bytea, greatest(0, $2))
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new SourceRosterRow(
                r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1), r.GetString(2),
                r.GetString(3), r.IsDBNull(4) ? "" : r.GetString(4), r.GetInt64(5)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = sourceId });
                p.AddWithValue(limit);
            }, timeoutSeconds: 30, ct: ct, label: "source_roster", onError: onError);
    }

    public readonly record struct MetricCountRow(string Metric, long? Value);

    private const string SubstrateCountsSql = """
        SELECT kv.key, (kv.value::text)::bigint
        FROM (SELECT public.laplace_estate_summary(false) AS j) est,
             jsonb_each(est.j) AS kv(key, value)
        WHERE jsonb_typeof(kv.value) = 'number'
        ORDER BY kv.key
        """;

    public static Task<IReadOnlyList<MetricCountRow>> SubstrateCountsAsync(
        NpgsqlConnection conn, CancellationToken ct,
        int timeoutSeconds = 0, NpgsqlRead.ErrorTranslator? onError = null) =>
        NpgsqlRead.ReadRowsAsync(conn, SubstrateCountsSql,
            static r => new MetricCountRow(r.GetString(0), r.IsDBNull(1) ? null : r.GetInt64(1)),
            timeoutSeconds: timeoutSeconds, ct: ct, label: "substrate_counts", onError: onError);

    public static Task<IReadOnlyList<MetricCountRow>> SubstrateCountsAsync(
        NpgsqlDataSource dataSource, CancellationToken ct,
        int timeoutSeconds = 0, NpgsqlRead.ErrorTranslator? onError = null) =>
        NpgsqlRead.ReadRowsAsync(dataSource, SubstrateCountsSql,
            static r => new MetricCountRow(r.GetString(0), r.IsDBNull(1) ? null : r.GetInt64(1)),
            timeoutSeconds: timeoutSeconds, ct: ct, label: "substrate_counts", onError: onError);

    public readonly record struct ConsensusStatsRow(
        long? EvidenceRows, long ConsensusRows, decimal? DedupRatio,
        decimal? AvgWitnesses, long? MaxWitnesses);

    private static ConsensusStatsRow MapConsensusStats(NpgsqlDataReader r) => new(
        r.IsDBNull(0) ? null : r.GetInt64(0), r.GetInt64(1),
        r.IsDBNull(2) ? null : r.GetDecimal(2),
        r.IsDBNull(3) ? null : r.GetDecimal(3),
        r.IsDBNull(4) ? null : r.GetInt64(4));

    public static async Task<ConsensusStatsRow?> ConsensusStatsExactAsync(
        NpgsqlConnection conn, CancellationToken ct,
        int timeoutSeconds = 0, NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT attestations,
                   consensus,
                   CASE WHEN dedup_ratio IS NOT NULL THEN round(dedup_ratio::numeric, 2) ELSE NULL END,
                   avg_matches::numeric,
                   max_matches
            FROM public.laplace_consensus_stats()
            """;
        var rows = await NpgsqlRead.ReadRowsAsync(conn, sql,
            MapConsensusStats, timeoutSeconds: timeoutSeconds, ct: ct,
            label: "consensus_stats", onError: onError).ConfigureAwait(false);
        return rows.Count == 0 ? null : rows[0];
    }

    public static async Task<ConsensusStatsRow?> ConsensusStatsApproxAsync(
        NpgsqlConnection conn, CancellationToken ct,
        int timeoutSeconds = 0, NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT (est.j->>'attestations')::bigint AS ev,
                   coalesce((est.j->>'consensus')::bigint, 0)::bigint AS con,
                   CASE WHEN coalesce((est.j->>'consensus')::bigint, 0) > 0 AND (est.j->>'attestations') IS NOT NULL
                        THEN round(((est.j->>'attestations')::bigint)::numeric / ((est.j->>'consensus')::bigint), 2)
                        ELSE NULL END,
                   NULL::numeric,
                   NULL::bigint
            FROM (SELECT public.laplace_estate_summary(false) AS j) est
            """;
        var rows = await NpgsqlRead.ReadRowsAsync(conn, sql,
            MapConsensusStats, timeoutSeconds: timeoutSeconds, ct: ct,
            label: "consensus_stats_approx", onError: onError).ConfigureAwait(false);
        return rows.Count == 0 ? null : rows[0];
    }

    public readonly record struct SourceCountRow(string Source, long? Registrations, long? TrunkParts, string? IdHex, string? RecordIdHex, double? Trust);

    public readonly record struct WitnessInventoryRow(
        string WitnessHex,
        double Trust,
        string? LineageHex,
        string? RecordIdHex,
        string? ParentWitnessHex,
        string Name,
        long ContentParts,
        long Readings,
        long TestimonyApprox);

    public static Task<IReadOnlyList<WitnessInventoryRow>> WitnessInventoryAsync(
        NpgsqlConnection conn, CancellationToken ct,
        string? source = null,
        int timeoutSeconds = 0, NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT encode(public.blake3_send(witness), 'hex'),
                   trust,
                   CASE WHEN lineage IS NULL THEN NULL ELSE encode(public.blake3_send(lineage), 'hex') END,
                   CASE WHEN record_id IS NULL THEN NULL ELSE encode(public.blake3_send(record_id), 'hex') END,
                   CASE WHEN parent_witness IS NULL THEN NULL ELSE encode(public.blake3_send(parent_witness), 'hex') END,
                   coalesce(nullif(name, ''), encode(public.blake3_send(witness), 'hex')),
                   content_parts,
                   readings,
                   testimony_approx
            FROM public.laplace_witness_inventory($1::text)
            ORDER BY testimony_approx DESC, name, 1
            """;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new WitnessInventoryRow(
                r.GetString(0),
                r.GetDouble(1),
                r.IsDBNull(2) ? null : r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4),
                r.GetString(5),
                r.GetInt64(6),
                r.GetInt64(7),
                r.GetInt64(8)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)source ?? DBNull.Value }),
            timeoutSeconds: timeoutSeconds, ct: ct, label: "witness_inventory", onError: onError);
    }

    public static Task<IReadOnlyList<SourceCountRow>> SourceCountsApproxAsync(
        NpgsqlConnection conn, CancellationToken ct,
        int timeoutSeconds = 0, NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT coalesce(nullif(name, ''), encode(public.blake3_send(witness), 'hex')),
                   readings,
                   parts,
                   encode(public.blake3_send(witness), 'hex'),
                   encode(public.blake3_send(record_id), 'hex'), trust
            FROM public.laplace_witnesses_named()
            ORDER BY 1, 4
            """;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new SourceCountRow(
                r.GetString(0), r.IsDBNull(1) ? null : r.GetInt64(1),
                r.IsDBNull(2) ? null : r.GetInt64(2), r.IsDBNull(3) ? null : r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetDouble(5)),
            timeoutSeconds: timeoutSeconds, ct: ct, label: "source_counts_approx", onError: onError);
    }

    public static Task<long?> MultiMatchClaimCountAsync(
        NpgsqlConnection conn, CancellationToken ct,
        int timeoutSeconds = 0, NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT multi_match_claims
            FROM public.laplace_consensus_stats()
            """;
        return NpgsqlRead.ExecuteScalarAsync<long?>(conn, sql,
            timeoutSeconds: timeoutSeconds, ct: ct, label: "multi_match_claim_count", onError: onError);
    }

    public static async Task<(bool EntitiesExist, bool ConsensusExist)> EntitiesAndConsensusExistAsync(
        NpgsqlConnection conn, CancellationToken ct, NpgsqlRead.ErrorTranslator? onError = null)
    {
        var rows = await NpgsqlRead.ReadRowsAsync(conn,
            "SELECT has_entities, has_standings FROM public.laplace_nonempty()",
            static r => (r.GetBoolean(0), r.GetBoolean(1)),
            timeoutSeconds: 30, ct: ct, label: "substrate_presence", onError: onError).ConfigureAwait(false);
        return rows[0];
    }

    public readonly record struct ReadinessInventory(
        long EstimatedEntities, long EstimatedConsensus, bool HasEntities, bool HasConsensus,
        string[] MissingNativeApi, string[] MissingNativeIndexes);

    public static async Task<ReadinessInventory> ReadinessInventoryAsync(
        NpgsqlConnection conn, CancellationToken ct)
    {
        const string sql = """
            SELECT coalesce((e.j->>'entities')::bigint, 0),
                   coalesce((e.j->>'consensus')::bigint, 0),
                   ne.has_entities,
                   ne.has_standings,
                   coalesce(ra.missing_api, ARRAY[]::text[]),
                   coalesce(bi.missing_idx, ARRAY[]::text[])
            FROM (SELECT has_entities, has_standings FROM public.laplace_nonempty()) ne,
                 (SELECT public.laplace_estate_summary(false) AS j) e,
                 (
                     SELECT array_agg(fn) FILTER (
                         WHERE NOT EXISTS (
                             SELECT 1 FROM pg_catalog.pg_proc p
                             JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
                             WHERE n.nspname = 'public' AND p.proname = fn
                         )
                     ) AS missing_api
                     FROM unnest(ARRAY['laplace_couple', 'laplace_salience', 'laplace_pull', 'laplace_standings', 'laplace_labels']) AS fn
                 ) ra,
                 (
                     SELECT array_agg(n.nspname || '.' || ic.relname) FILTER (WHERE NOT i.indisvalid OR NOT i.indisready) AS missing_idx
                     FROM pg_catalog.pg_index i
                     JOIN pg_catalog.pg_class ic ON ic.oid = i.indexrelid
                     JOIN pg_catalog.pg_class tc ON tc.oid = i.indrelid
                     JOIN pg_catalog.pg_namespace n ON n.oid = tc.relnamespace
                     WHERE n.nspname = 'public' AND tc.relname IN ('entity', 'physicality', 'attestation', 'consensus')
                 ) bi
            """;
        var rows = await NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new ReadinessInventory(
                r.GetInt64(0), r.GetInt64(1), r.GetBoolean(2), r.GetBoolean(3),
                r.GetFieldValue<string[]>(4), r.GetFieldValue<string[]>(5)),
            timeoutSeconds: 30, ct: ct, label: "readiness_inventory").ConfigureAwait(false);
        return rows[0];
    }

    public static Task<object?> PerfCacheProbeAsync(NpgsqlConnection conn, CancellationToken ct) =>
        NpgsqlRead.ExecuteScalarAsync<object>(conn,
            "SELECT public.blake3_send(public.laplace_text_id('the'))",
            ct: ct, label: "perfcache_probe");

    public readonly record struct ApiCatalogRow(string Name, string? Args, string? Returns, string? Kind);

    private static ApiCatalogRow ReadApiCatalogRow(NpgsqlDataReader r) => new(
        r.GetString(0),
        r.IsDBNull(1) ? null : r.GetString(1),
        r.IsDBNull(2) ? null : r.GetString(2),
        r.IsDBNull(3) ? null : r.GetString(3));

    private const string ApiCatalogSql = """
        SELECT CASE WHEN n.nspname = 'public' THEN p.proname ELSE n.nspname || '.' || p.proname END AS name,
               pg_catalog.pg_get_function_arguments(p.oid) AS args,
               pg_catalog.pg_get_function_result(p.oid) AS returns,
               CASE p.prokind WHEN 'p' THEN 'procedure' ELSE 'function' END AS kind
        FROM pg_catalog.pg_proc p
        JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
        WHERE (n.nspname = 'ops' OR
               (n.nspname = 'public' AND (left(p.proname,8) = 'laplace_' OR p.proname LIKE 'blake3%')
                AND p.prokind = 'f' AND p.provolatile IN ('s','i') AND NOT p.prosecdef
                AND EXISTS (SELECT FROM pg_catalog.pg_depend d
                    JOIN pg_catalog.pg_extension e ON e.oid = d.refobjid
                    WHERE d.classid = 'pg_catalog.pg_proc'::regclass AND d.objid = p.oid
                      AND d.refclassid = 'pg_catalog.pg_extension'::regclass AND d.deptype = 'e'
                      AND e.extname = 'laplace' AND e.extnamespace = n.oid)
                AND NOT EXISTS (SELECT FROM unnest(p.proargtypes) a(id) JOIN pg_catalog.pg_type t ON t.oid = a.id
                    WHERE t.typname NOT IN ('bool','text','int2','int4','int8','float8','bytea','blake3','geometry',
                        '_bool','_text','_int2','_int4','_int8','_float8','_bytea','_blake3','_geometry'))))
          AND pg_catalog.has_schema_privilege(n.oid,'USAGE') AND pg_catalog.has_function_privilege(p.oid,'EXECUTE')
          AND ($1 = '' OR position(lower($1) IN lower(n.nspname || '.' || p.proname)) > 0)
        ORDER BY name, args
        """;

    public static Task<IReadOnlyList<ApiCatalogRow>> ApiCatalogAsync(
        NpgsqlDataSource dataSource, string query, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null) =>
        NpgsqlRead.ReadRowsAsync(dataSource, ApiCatalogSql, ReadApiCatalogRow,
            p => p.AddWithValue(query), ct: ct, label: "api_catalog", onError: onError);

    public static Task<IReadOnlyList<ApiCatalogRow>> ApiCatalogAsync(
        NpgsqlConnection connection, string query, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null) =>
        NpgsqlRead.ReadRowsAsync(connection, ApiCatalogSql, ReadApiCatalogRow,
            p => p.AddWithValue(query), ct: ct, label: "api_catalog", onError: onError);

    public readonly record struct HealthMetricRow(string Metric, string? Value);

    public readonly record struct SourceStatusRow(
        string Source, byte[] SourceId, bool Known, bool Ingested,
        long? EvidenceApprox, bool HasEntities, string? LastRunStatus, DateTime? LastRunAt,
        string? ThroughputStatus, bool ThroughputCompared, double? ThroughputRowsPerS,
        double? ThroughputBaselineRowsPerS, double? ThroughputSlowdownRatio);

    public static Task<IReadOnlyList<SourceStatusRow>> SourceStatusAsync(
        NpgsqlDataSource dataSource, string? source, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT source, decode(source_id, 'hex'), known, ingested, evidence_approx,
                   has_entities, last_run_status, last_run_at, throughput_status, throughput_compared,
                   throughput_rows_per_s, throughput_baseline_rows_per_s, throughput_slowdown_ratio
            FROM ops.source_status($1::text)
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new SourceStatusRow(
                r.GetString(0), (byte[])r[1], r.GetBoolean(2), r.GetBoolean(3),
                r.IsDBNull(4) ? null : r.GetInt64(4), r.GetBoolean(5),
                r.IsDBNull(6) ? null : r.GetString(6),
                r.IsDBNull(7) ? null : r.GetDateTime(7),
                r.IsDBNull(8) ? null : r.GetString(8),
                r.GetBoolean(9),
                r.IsDBNull(10) ? null : r.GetDouble(10),
                r.IsDBNull(11) ? null : r.GetDouble(11),
                r.IsDBNull(12) ? null : r.GetDouble(12)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)source ?? DBNull.Value }),
            ct: ct, label: "source_status", onError: onError);
    }

    public static Task<IReadOnlyList<HealthMetricRow>> SubstrateHealthAsync(
        NpgsqlDataSource dataSource, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT 'fingerprint', public.laplace_fingerprint()
            UNION ALL
            SELECT v.metric, v.val
            FROM public.laplace_nonempty() n
            CROSS JOIN LATERAL (VALUES
                ('has_entities', n.has_entities::text),
                ('has_standings', n.has_standings::text)
            ) AS v(metric, val)
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new HealthMetricRow(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1)),
            ct: ct, label: "substrate_health", onError: onError);
    }

    public readonly record struct HighwayPopulationRow(
        bool RegistryReady,
        bool HasMatchingMask);

    public static Task<IReadOnlyList<HighwayPopulationRow>> HighwayPopulationAsync(
        NpgsqlDataSource dataSource, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT registry_ready, has_matching_mask
            FROM public.laplace_highway_ready()
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new HighwayPopulationRow(r.GetBoolean(0), r.GetBoolean(1)),
            ct: ct, label: "highway_population", onError: onError);
    }
}
