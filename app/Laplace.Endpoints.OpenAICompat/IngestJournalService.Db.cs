using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace Laplace.Endpoints.OpenAICompat;

internal sealed partial class IngestJournalService
{
    private NpgsqlDataSource JournalDatabase =>
        _services.GetRequiredKeyedService<NpgsqlDataSource>(AppComposition.ApplicationDatabaseKey);

    // Same identifiers as LP_SQL_INGEST_GENERATION. Re-read after each reset
    // even when the web process and the application database stay up.
    private static async Task<(string? Generation, string[] Witnesses)> CurrentGenerationAsync(
        ISubstrateClient? substrate, CancellationToken ct, bool includeWitnesses = false)
    {
        if (substrate is null) return (null, []);
        if (substrate is not SubstrateClient client)
            throw new IngestJournalUnavailableException(new InvalidOperationException("No substrate connection."));
        await using var cmd = client.DataSource.CreateCommand("""
            SELECT d.oid::text || '/' || e.oid::text || '/' || a.oid::text,
                   CASE WHEN $1 THEN ARRAY(SELECT w.witness::text FROM public.laplace_witness_trust() w) ELSE ARRAY[]::text[] END
            FROM pg_catalog.pg_database d, pg_catalog.pg_extension e
            JOIN pg_catalog.pg_class a ON a.relnamespace=e.extnamespace AND a.relname='attestation'
            WHERE d.datname=current_database() AND e.extname='laplace'
            """);
        cmd.Parameters.AddWithValue(includeWitnesses);
        try
        {
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
                throw new InvalidOperationException("Missing substrate identity.");
            return (reader.GetString(0), reader.GetFieldValue<string[]>(1));
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or TimeoutException)
        {
            throw new IngestJournalUnavailableException(ex);
        }
    }

    public async Task<Dictionary<string, string>> RegisteredRecipesAsync(string[] witnessIds, CancellationToken ct)
    {
        var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (witnessIds.Length == 0) return sources;
        var ds = _services.GetRequiredKeyedService<NpgsqlDataSource>(AppComposition.ApplicationDatabaseKey);
        await using var cmd = ds.CreateCommand("""
            SELECT source_id, min(source_name)
            FROM app.ingest_runs
            WHERE source_id = ANY($1) AND status = 'completed'
            GROUP BY source_id HAVING count(DISTINCT source_name) = 1
            """);
        cmd.Parameters.AddWithValue(witnessIds);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            sources.Add(reader.GetString(0), reader.GetString(1));
        return sources;
    }

    public async Task<Dictionary<string, LatestSourceRun>> LatestRunsBySourceAsync(
        ISubstrateClient substrate, CancellationToken ct)
    {
        var result = new Dictionary<string, LatestSourceRun>(StringComparer.Ordinal);
        var (generation, _) = await CurrentGenerationAsync(substrate, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(generation)) return result;
        var appDs = _services.GetKeyedService<NpgsqlDataSource>(AppComposition.ApplicationDatabaseKey);
        if (appDs is null) return result;
        await using var cmd = appDs.CreateCommand("""
            SELECT DISTINCT ON (source_name)
                   source_name, run_id::text, status, phase, started_at, ended_at
            FROM app.ingest_runs
            WHERE substrate_generation = $1 AND run_kind = 'recipe'
            ORDER BY source_name, started_at DESC NULLS LAST, run_id DESC
            """);
        cmd.Parameters.AddWithValue(generation);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            var name = r.GetString(0);
            result[name] = new LatestSourceRun(
                name,
                r.GetString(1),
                r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4),
                r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5));
        }
        return result;
    }

    public async Task<JsonArray> ListRunsAsync(int limit, ISubstrateClient? substrate, CancellationToken ct,
        string? sourceId = null, string[]? linkedRecipes = null,
        string? kind = null, Guid? parentRunId = null, string[]? allowedRecipes = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var (generation, witnesses) = await CurrentGenerationAsync(substrate, ct, linkedRecipes is { Length: > 0 });
        var rows = new JsonArray();
        try
        {
            await using var cmd = JournalDatabase.CreateCommand();
            cmd.CommandText = """
                SELECT run_id::text, parent_run_id::text, run_kind, target_label, trace_id,
                       source_name, source_id, host, pid, status, phase,
                       started_at, ended_at, files_done, files_total,
                       bytes_done, bytes_total, entities, physicalities,
                       attestations, attestations_measured,
                       records_done, claims_staged, compositions_total, compositions_reused,
                       presence_rounds, presence_calls, presence_ids, cached_roots,
                       decompose_ms, verify_ms, dedup_ms, copy_ms, publish_ms, gin_ms,
                       elapsed_ms, error, substrate_generation
                FROM app.ingest_runs
                WHERE ($2::text IS NULL OR substrate_generation = $2 OR
                       (substrate_generation IS NULL AND status <> 'running'
                        AND source_id = ANY($4) AND source_name = ANY($5)))
                  AND ($3::text IS NULL OR source_id = $3)
                  AND ($6::text IS NULL OR $6 = 'all'
                       OR ($6 = 'recipe' AND run_kind IN ('recipe', 'campaign'))
                       OR ($6 = 'direct' AND run_kind IN ('direct', 'witness'))
                       OR run_kind = $6)
                  AND ($7::uuid IS NULL OR parent_run_id = $7)
                  AND ($8::text[] IS NULL OR run_kind = 'campaign' OR source_name = ANY($8))
                ORDER BY (status = 'running') DESC, started_at DESC NULLS LAST, run_id
                LIMIT $1;
                """;
            cmd.Parameters.AddWithValue(limit);
            cmd.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)generation ?? DBNull.Value);
            cmd.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)sourceId ?? DBNull.Value);
            cmd.Parameters.AddWithValue(witnesses);
            cmd.Parameters.AddWithValue(linkedRecipes ?? Array.Empty<string>());
            cmd.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)kind ?? DBNull.Value);
            cmd.Parameters.AddWithValue(NpgsqlDbType.Uuid, (object?)parentRunId ?? DBNull.Value);
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = (object?)allowedRecipes ?? DBNull.Value });
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var row = BuildRunJson(
                    runId: r.GetString(0),
                    parentRunId: r.IsDBNull(1) ? null : r.GetString(1),
                    runKind: r.IsDBNull(2) ? "recipe" : r.GetString(2),
                    targetLabel: r.IsDBNull(3) ? null : r.GetString(3),
                    traceId: r.IsDBNull(4) ? null : r.GetString(4),
                    sourceName: r.GetString(5),
                    sourceId: r.IsDBNull(6) ? null : r.GetString(6),
                    host: r.IsDBNull(7) ? null : r.GetString(7),
                    pid: r.IsDBNull(8) ? null : r.GetInt32(8),
                    status: r.GetString(9),
                    phase: r.IsDBNull(10) ? null : r.GetString(10),
                    startedAt: r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11),
                    endedAt: r.IsDBNull(12) ? null : r.GetFieldValue<DateTimeOffset>(12),
                    filesDone: r.GetInt64(13),
                    filesTotal: r.GetInt64(14),
                    bytesDone: r.GetInt64(15),
                    bytesTotal: r.GetInt64(16),
                    entities: r.GetInt64(17),
                    physicalities: r.GetInt64(18),
                    attestations: r.GetInt64(19),
                    attestationsMeasured: r.GetBoolean(20),
                    recordsDone: r.GetInt64(21),
                    claimsStaged: r.GetInt64(22),
                    compositionsTotal: r.GetInt64(23),
                    compositionsReused: r.GetInt64(24),
                    presenceRounds: r.GetInt64(25),
                    presenceCalls: r.GetInt64(26),
                    presenceIds: r.GetInt64(27),
                    cachedRoots: r.GetInt64(28),
                    decomposeMs: r.IsDBNull(29) ? null : r.GetInt64(29),
                    verifyMs: r.IsDBNull(30) ? null : r.GetInt64(30),
                    dedupMs: r.IsDBNull(31) ? null : r.GetInt64(31),
                    copyMs: r.IsDBNull(32) ? null : r.GetInt64(32),
                    publishMs: r.IsDBNull(33) ? null : r.GetInt64(33),
                    ginMs: r.IsDBNull(34) ? null : r.GetInt64(34),
                    elapsedMs: r.GetInt64(35),
                    error: r.IsDBNull(36) ? null : r.GetString(36));
                row["substrate_generation"] = r.IsDBNull(37) ? null : r.GetString(37);
                rows.Add(row);
            }
            return rows;
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or TimeoutException)
        {
            _logger.LogWarning(ex, "Could not read app.ingest_runs");
            throw new IngestJournalUnavailableException(ex);
        }
    }

    public async Task<JsonArray> ListFilesAsync(string runId, int limit, ISubstrateClient? substrate,
        CancellationToken ct, string[]? linkedRecipes = null, bool failuresOnly = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var (generation, witnesses) = await CurrentGenerationAsync(substrate, ct, linkedRecipes is { Length: > 0 });
        var rows = new JsonArray();
        if (!Guid.TryParse(runId, out var guid)) return rows;
        try
        {
            await using var cmd = JournalDatabase.CreateCommand();
            cmd.CommandText = """
                SELECT run_id::text, file_label, source_name, file_id, status,
                       started_at, ended_at, bytes, records, entities, physicalities, attestations, error
                FROM app.ingest_run_files
                WHERE run_id = $1
                  AND (NOT $6::boolean OR status = 'failed' OR nullif(error, '') IS NOT NULL)
                  AND ($3::text IS NULL OR EXISTS (SELECT FROM app.ingest_runs r
                       WHERE r.run_id = $1 AND (r.substrate_generation = $3 OR
                         (r.substrate_generation IS NULL AND r.status <> 'running'
                          AND r.source_id = ANY($4) AND r.source_name = ANY($5)))))
                ORDER BY (status IN ('running', 'failed')) DESC, started_at DESC NULLS LAST, file_label COLLATE "C"
                LIMIT $2;
                """;
            cmd.Parameters.AddWithValue(guid);
            cmd.Parameters.AddWithValue(limit);
            cmd.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)generation ?? DBNull.Value);
            cmd.Parameters.AddWithValue(witnesses);
            cmd.Parameters.AddWithValue(linkedRecipes ?? Array.Empty<string>());
            cmd.Parameters.AddWithValue(failuresOnly);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                rows.Add(BuildFileJson(
                    r.GetString(0), r.GetString(1), r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetString(3),
                    r.GetString(4),
                    r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5),
                    r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6),
                    r.GetInt64(7), r.GetInt64(8), r.GetInt64(9), r.GetInt64(10), r.GetInt64(11),
                    r.IsDBNull(12) ? null : r.GetString(12)));
            }
            return rows;
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or TimeoutException)
        {
            _logger.LogWarning(ex, "Could not read app.ingest_run_files");
            throw new IngestJournalUnavailableException(ex);
        }
    }

    public async Task<JsonArray> ListEventsAsync(Guid runId, int limit, ISubstrateClient? substrate,
        CancellationToken ct, string? level = null, long? after = null, long? before = null, bool latest = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var (generation, _) = await CurrentGenerationAsync(substrate, ct).ConfigureAwait(false);
        var rows = new JsonArray();
        try
        {
            await using var cmd = JournalDatabase.CreateCommand();
            // Seek by the immutable journal key within the same run, level and generation.
            bool reverse = latest || before.HasValue;
            string boundary = after.HasValue ? "AND e.event_id > $5" : before.HasValue ? "AND e.event_id < $5" : "";
            cmd.CommandText = $"""
                SELECT e.event_id, e.run_id::text, e.occurred_at, e.level, e.phase,
                       e.event_kind, e.source_name, e.file_label, e.message, e.details::text
                FROM app.ingest_run_events e
                WHERE e.run_id = $1
                  AND ($3::text IS NULL OR e.level = $3)
                  AND ($4::text IS NULL OR EXISTS (SELECT FROM app.ingest_runs r
                       WHERE r.run_id = $1 AND r.substrate_generation = $4))
                {boundary}
                ORDER BY e.event_id {(reverse ? "DESC" : "ASC")}
                LIMIT $2;
                """;
            cmd.Parameters.AddWithValue(runId);
            cmd.Parameters.AddWithValue((long)limit + 1);
            cmd.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)level ?? DBNull.Value);
            cmd.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)generation ?? DBNull.Value);
            if ((after ?? before) is long cursor) cmd.Parameters.AddWithValue(cursor);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                JsonNode? details = null;
                if (!r.IsDBNull(9))
                {
                    try { details = JsonNode.Parse(r.GetString(9)); }
                    catch { details = JsonValue.Create(r.GetString(9)); }
                }
                rows.Add(new JsonObject
                {
                    ["event_id"] = r.GetInt64(0),
                    ["event_id_text"] = r.GetInt64(0).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["run_id"] = r.GetString(1),
                    ["occurred_at"] = r.GetFieldValue<DateTimeOffset>(2).ToString("O"),
                    ["level"] = r.GetString(3),
                    ["phase"] = r.IsDBNull(4) ? null : r.GetString(4),
                    ["event_kind"] = r.GetString(5),
                    ["source_name"] = r.IsDBNull(6) ? null : r.GetString(6),
                    ["file_label"] = r.IsDBNull(7) ? null : r.GetString(7),
                    ["message"] = r.GetString(8),
                    ["details"] = details,
                });
            }
            return rows;
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or TimeoutException)
        {
            _logger.LogWarning(ex, "Could not read app.ingest_run_events");
            throw new IngestJournalUnavailableException(ex);
        }
    }

    public async Task<JsonObject> CloseRunAsync(Guid runId, string status, CancellationToken ct, SubstrateClient substrate)
    {
        var (generation, _) = await CurrentGenerationAsync(substrate, ct).ConfigureAwait(false);
        status = string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase) ? "failed" : "cancelled";
        bool closed = false;

        try
        {
            await using var conn = await JournalDatabase.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE app.ingest_runs
                SET status = $2,
                    phase = $2,
                    ended_at = COALESCE(ended_at, now()),
                    updated_at = now()
                WHERE run_id = $1 AND substrate_generation = $3 AND status = 'running';
                """;
            cmd.Parameters.AddWithValue(runId);
            cmd.Parameters.AddWithValue(status);
            cmd.Parameters.AddWithValue(generation!);
            closed = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or TimeoutException)
        {
            _logger.LogWarning(ex, "Unable to update app.ingest_runs while closing {RunId}", runId);
            throw new IngestJournalUnavailableException(ex);
        }

        return new JsonObject
        {
            ["run_id"] = runId.ToString("D"),
            ["status"] = status,
            ["closed"] = closed,
            ["detail"] = closed ? "Ingest run journal marked closed." : "Run ID not found in active journals.",
        };
    }

    public async Task<JsonObject> ClearHistoryAsync(CancellationToken ct, SubstrateClient? substrate = null, string[]? preserveRecipes = null)
    {
        var (generation, _) = await CurrentGenerationAsync(substrate, ct).ConfigureAwait(false);
        if (generation is null) throw new InvalidOperationException("Clearing a database journal requires a substrate.");
        int deletedRuns;
        if (preserveRecipes is not null)
        {
            await using var cmd = JournalDatabase.CreateCommand("""
                DELETE FROM app.ingest_runs
                WHERE (substrate_generation = $1 AND status <> 'running' AND run_kind <> 'campaign' AND NOT (source_name = ANY($2)))
                   OR (substrate_generation IS DISTINCT FROM $1 AND status = 'running')
                """);
            cmd.Parameters.AddWithValue(generation);
            cmd.Parameters.AddWithValue(preserveRecipes);
            deletedRuns = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        else
        {
            await using var cmd = JournalDatabase.CreateCommand("""
                DELETE FROM app.ingest_runs WHERE substrate_generation = $1 AND status <> 'running'
                """);
            cmd.Parameters.AddWithValue(generation);
            deletedRuns = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        return new JsonObject
        {
            ["cleared_runs"] = deletedRuns,
            ["cleared_files"] = 0,
            ["detail"] = preserveRecipes is not null
                ? $"Pruned {deletedRuns} non-catalog or orphaned ingest journal receipt(s)."
                : $"Cleared {deletedRuns} terminal journal receipt(s).",
        };
    }

    internal static JsonObject BuildRunJson(
        string runId, string? parentRunId, string runKind, string? targetLabel, string? traceId,
        string sourceName, string? sourceId, string? host, int? pid, string status, string? phase,
        DateTimeOffset? startedAt, DateTimeOffset? endedAt,
        long filesDone, long filesTotal, long bytesDone, long bytesTotal,
        long entities, long physicalities, long attestations, bool attestationsMeasured,
        long recordsDone, long claimsStaged, long compositionsTotal, long compositionsReused,
        long presenceRounds, long presenceCalls, long presenceIds, long cachedRoots,
        long? decomposeMs, long? verifyMs, long? dedupMs, long? copyMs, long? publishMs, long? ginMs,
        long elapsedMs, string? error)
    {
        double? rate = null;
        long totalRows = entities + physicalities;
        if (elapsedMs > 0 && totalRows > 0)
            rate = Math.Round(totalRows / (elapsedMs / 1000.0), 1);
        var (decomposeMbPerS, loadRowsPerS) = ComputePhaseRates(bytesDone, entities, physicalities, decomposeMs, copyMs);

        return new JsonObject
        {
            ["run_id"] = runId,
            ["parent_run_id"] = parentRunId,
            ["run_kind"] = runKind,
            ["target_label"] = targetLabel,
            ["trace_id"] = traceId,
            ["source_name"] = sourceName,
            ["source_id"] = sourceId,
            ["host"] = host,
            ["pid"] = pid,
            ["layer"] = null,
            ["status"] = status,
            ["phase"] = phase,
            ["started_at"] = startedAt?.ToString("O"),
            ["ended_at"] = endedAt?.ToString("O"),
            ["units_attempted"] = null,
            ["units_applied"] = null,
            ["units_failed"] = null,
            ["entities"] = entities,
            ["physicalities"] = physicalities,
            ["attestations"] = attestationsMeasured ? (long?)attestations : null,
            ["attestations_measured"] = attestationsMeasured,
            ["records_done"] = recordsDone,
            ["claims_staged"] = claimsStaged,
            ["compositions_total"] = compositionsTotal,
            ["compositions_reused"] = compositionsReused,
            ["presence_rounds"] = presenceRounds,
            ["presence_calls"] = presenceCalls,
            ["presence_ids"] = presenceIds,
            ["cached_roots"] = cachedRoots,
            ["decompose_ms"] = decomposeMs,
            ["verify_ms"] = verifyMs,
            ["dedup_ms"] = dedupMs,
            ["copy_ms"] = copyMs,
            ["publish_ms"] = publishMs,
            ["gin_ms"] = ginMs,
            ["decompose_mb_per_s"] = decomposeMbPerS,
            ["load_rows_per_s"] = loadRowsPerS,
            ["file_counters_measured"] = true,
            ["files_done"] = filesDone,
            ["files_total"] = filesTotal,
            ["input_units_done"] = bytesDone,
            ["input_units_total"] = bytesTotal,
            ["fold_drain_ms"] = null,
            ["writer_maintenance_ms"] = ginMs,
            ["throughput_rows"] = totalRows > 0 ? totalRows : null,
            ["throughput_elapsed_ms"] = elapsedMs > 0 ? elapsedMs : null,
            ["throughput_rows_per_s"] = loadRowsPerS ?? rate,
            ["throughput_baseline_rows_per_s"] = null,
            ["throughput_slowdown_ratio"] = null,
            ["throughput_compared"] = false,
            ["throughput_status"] = null,
            ["evidence_persisted"] = null,
            ["error"] = error,
        };
    }

    private static JsonObject BuildFileJson(
        string runId, string fileLabel, string sourceName, string? fileId, string status,
        DateTimeOffset? startedAt, DateTimeOffset? endedAt,
        long? bytes, long? records, long? entities, long? physicalities, long? attestations, string? error) => new()
    {
        ["run_id"] = runId,
        ["file_label"] = fileLabel,
        ["source_name"] = sourceName,
        ["file_id"] = fileId,
        ["status"] = status,
        ["started_at"] = startedAt?.ToString("O"),
        ["ended_at"] = endedAt?.ToString("O"),
        ["bytes"] = bytes,
        ["records"] = records,
        ["entities"] = entities,
        ["physicalities"] = physicalities,
        ["attestations"] = attestations,
        ["error"] = error,
    };
}
