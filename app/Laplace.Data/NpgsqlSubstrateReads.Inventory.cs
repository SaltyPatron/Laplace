using Laplace.Engine.Core;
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
        const string sql = SqlCatalog.Inventory.SubstratePulse;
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
            SqlCatalog.Inventory.PerfcacheReceiptHex,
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
        const string sql = SqlCatalog.Inventory.SourceRoster;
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

    private const string SubstrateCountsSql = SqlCatalog.Inventory.SubstrateCounts;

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
        const string sql = SqlCatalog.Inventory.ConsensusStatsExact;
        var rows = await NpgsqlRead.ReadRowsAsync(conn, sql,
            MapConsensusStats, timeoutSeconds: timeoutSeconds, ct: ct,
            label: "consensus_stats", onError: onError).ConfigureAwait(false);
        return rows.Count == 0 ? null : rows[0];
    }

    public static async Task<ConsensusStatsRow?> ConsensusStatsApproxAsync(
        NpgsqlConnection conn, CancellationToken ct,
        int timeoutSeconds = 0, NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = SqlCatalog.Inventory.ConsensusStatsApprox;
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
        const string sql = SqlCatalog.Inventory.WitnessInventory;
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
        const string sql = SqlCatalog.Inventory.SourceCountsApprox;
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
        const string sql = SqlCatalog.Inventory.MultiMatchClaimCount;
        return NpgsqlRead.ExecuteScalarAsync<long?>(conn, sql,
            timeoutSeconds: timeoutSeconds, ct: ct, label: "multi_match_claim_count", onError: onError);
    }

    public static async Task<(bool EntitiesExist, bool ConsensusExist)> EntitiesAndConsensusExistAsync(
        NpgsqlConnection conn, CancellationToken ct, NpgsqlRead.ErrorTranslator? onError = null)
    {
        var rows = await NpgsqlRead.ReadRowsAsync(conn,
            SqlCatalog.Inventory.EntitiesAndConsensusExist,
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
        const string sql = SqlCatalog.Inventory.ReadinessInventory;
        var rows = await NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new ReadinessInventory(
                r.GetInt64(0), r.GetInt64(1), r.GetBoolean(2), r.GetBoolean(3),
                r.GetFieldValue<string[]>(4), r.GetFieldValue<string[]>(5)),
            timeoutSeconds: 30, ct: ct, label: "readiness_inventory").ConfigureAwait(false);
        return rows[0];
    }

    public static Task<object?> PerfCacheProbeAsync(NpgsqlConnection conn, CancellationToken ct) =>
        NpgsqlRead.ExecuteScalarAsync<object>(conn,
            SqlCatalog.Inventory.PerfCacheProbe,
            ct: ct, label: "perfcache_probe");

    public readonly record struct ApiCatalogRow(string Name, string? Args, string? Returns, string? Kind);

    private static ApiCatalogRow ReadApiCatalogRow(NpgsqlDataReader r) => new(
        r.GetString(0),
        r.IsDBNull(1) ? null : r.GetString(1),
        r.IsDBNull(2) ? null : r.GetString(2),
        r.IsDBNull(3) ? null : r.GetString(3));

    private const string ApiCatalogSql = SqlCatalog.Inventory.ApiCatalog;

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
        const string sql = SqlCatalog.Inventory.SourceStatus;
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
        const string sql = SqlCatalog.Inventory.SubstrateHealth;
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
        const string sql = SqlCatalog.Inventory.HighwayPopulation;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new HighwayPopulationRow(r.GetBoolean(0), r.GetBoolean(1)),
            ct: ct, label: "highway_population", onError: onError);
    }
}
