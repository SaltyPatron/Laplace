using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Laplace.Data;
using Laplace.Engine.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Laplace.Endpoints.OpenAICompat;

internal sealed partial class IngestJournalService
{
    public async Task SyncDirtyToAppDbAsync(CancellationToken ct)
    {
        var appDs = _services.GetKeyedService<NpgsqlDataSource>(AppComposition.ApplicationDatabaseKey);
        if (appDs is null)
        {
            ScanDiskJournals();
            return;
        }

        try
        {
            await using var conn = await appDs.OpenConnectionAsync(ct).ConfigureAwait(false);
            // Always read database epoch/OID BEFORE scanning disk so pre-epoch ephemeral
            // files are deleted immediately and never re-inserted into a recreated database.
            await CheckDatabaseRecreationAsync(conn, ct).ConfigureAwait(false);
            ScanDiskJournals();

            List<JournalFileState> dirty;
            lock (_scanGate)
            {
                dirty = _cache.Values.Where(s => (s.Dirty || IsTerminalStatus(s.Run.Status)) && s.Run.RunId != Guid.Empty).ToList();
            }
            if (dirty.Count == 0) return;

            foreach (var state in dirty)
            {
                RunState run;
                FileState[] files;
                long revision;
                bool terminal;
                lock (_scanGate)
                {
                    if (!_cache.TryGetValue(state.Path, out var current) || current != state) continue;
                    run = CloneRun(state.Run);
                    terminal = IsTerminalStatus(run.Status);
                    revision = state.Revision;
                    files = state.Pending.Values.ToArray();
                }

                await using var transaction = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
                await using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = transaction;
                    cmd.CommandText = """
                        INSERT INTO app.ingest_runs (
                            run_id, source_name, source_id, host, pid, status, phase,
                            started_at, updated_at, ended_at,
                            files_done, files_total, bytes_done, bytes_total,
                            entities, physicalities, attestations, attestations_measured,
                            elapsed_ms, error, journal_path, substrate_generation
                        ) VALUES (
                            $1, $2, $3, $4, $5, $6, $7,
                            $8, $9, $10,
                            $11, $12, $13, $14,
                            $15, $16, $17, $18,
                            $19, $20, $21, $23
                        )
                        ON CONFLICT (run_id) DO UPDATE SET
                            source_name = EXCLUDED.source_name,
                            source_id = COALESCE(EXCLUDED.source_id, app.ingest_runs.source_id),
                            host = COALESCE(EXCLUDED.host, app.ingest_runs.host),
                            pid = COALESCE(EXCLUDED.pid, app.ingest_runs.pid),
                            status = CASE
                                WHEN app.ingest_runs.status = 'cancelled' THEN 'cancelled'
                                ELSE EXCLUDED.status
                            END,
                            phase = EXCLUDED.phase,
                            updated_at = EXCLUDED.updated_at,
                            ended_at = COALESCE(app.ingest_runs.ended_at, EXCLUDED.ended_at),
                            files_done = GREATEST(app.ingest_runs.files_done, EXCLUDED.files_done),
                            files_total = GREATEST(app.ingest_runs.files_total, EXCLUDED.files_total),
                            bytes_done = GREATEST(app.ingest_runs.bytes_done, EXCLUDED.bytes_done),
                            bytes_total = GREATEST(app.ingest_runs.bytes_total, EXCLUDED.bytes_total),
                            entities = GREATEST(app.ingest_runs.entities, EXCLUDED.entities),
                            physicalities = GREATEST(app.ingest_runs.physicalities, EXCLUDED.physicalities),
                            attestations = GREATEST(app.ingest_runs.attestations, EXCLUDED.attestations),
                            attestations_measured = app.ingest_runs.attestations_measured OR EXCLUDED.attestations_measured,
                            elapsed_ms = GREATEST(app.ingest_runs.elapsed_ms, EXCLUDED.elapsed_ms),
                            error = COALESCE(EXCLUDED.error, app.ingest_runs.error),
                            journal_path = CASE WHEN $22 THEN NULL ELSE COALESCE(EXCLUDED.journal_path, app.ingest_runs.journal_path) END
                        WHERE app.ingest_runs.substrate_generation IS NOT DISTINCT FROM EXCLUDED.substrate_generation
                          AND app.ingest_runs.source_name = EXCLUDED.source_name;
                        """;
                    cmd.Parameters.AddWithValue(run.RunId);
                    cmd.Parameters.AddWithValue(string.IsNullOrWhiteSpace(run.SourceName) ? "unknown" : run.SourceName);
                    cmd.Parameters.AddWithValue((object?)run.SourceId ?? DBNull.Value);
                    cmd.Parameters.AddWithValue((object?)run.Host ?? DBNull.Value);
                    cmd.Parameters.AddWithValue((object?)run.Pid ?? DBNull.Value);
                    cmd.Parameters.AddWithValue(run.Status);
                    cmd.Parameters.AddWithValue((object?)run.Phase ?? DBNull.Value);
                    cmd.Parameters.AddWithValue(run.StartedAt);
                    cmd.Parameters.AddWithValue(run.UpdatedAt);
                    cmd.Parameters.AddWithValue((object?)run.EndedAt ?? DBNull.Value);
                    cmd.Parameters.AddWithValue(run.FilesDone);
                    cmd.Parameters.AddWithValue(run.FilesTotal);
                    cmd.Parameters.AddWithValue(run.BytesDone);
                    cmd.Parameters.AddWithValue(run.BytesTotal);
                    cmd.Parameters.AddWithValue(run.Entities);
                    cmd.Parameters.AddWithValue(run.Physicalities);
                    cmd.Parameters.AddWithValue(run.Attestations);
                    cmd.Parameters.AddWithValue(run.AttestationsMeasured);
                    cmd.Parameters.AddWithValue(run.ElapsedMs);
                    cmd.Parameters.AddWithValue((object?)run.Error ?? DBNull.Value);
                    cmd.Parameters.AddWithValue(terminal ? DBNull.Value : (object?)run.JournalPath ?? DBNull.Value);
                    cmd.Parameters.AddWithValue(terminal);
                    cmd.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Text, (object?)run.Generation ?? DBNull.Value);
                    if (await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
                        throw new InvalidOperationException("Ingest run receipt was not stored.");
                }
                await IngestJournalFiles.MergeAsync(conn, transaction, run, files, ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);

                // A new stream frame can arrive while the batch is writing.
                // Only acknowledge the exact versions in the committed set.
                lock (_scanGate)
                {
                    if (!_cache.TryGetValue(state.Path, out var current) || current != state) continue;
                    foreach (var file in files)
                        if (state.Pending.TryGetValue(file.FileLabel, out var pending) && pending == file)
                            state.Pending.Remove(file.FileLabel);
                    state.Acknowledge(revision);
                    if (state.Dirty || state.Pending.Count != 0) continue;
                    if (terminal && new FileInfo(state.Path) is { Exists: true } stream && stream.Length == state.Offset)
                    {
                        _cache.TryRemove(state.Path, out _);
                        TryDeleteFile(state.Path);
                    }
                }
            }
        }
        catch (PostgresException ex) when (ex.SqlState == "42P01")
        {
            if (!_appTablesWarned)
            {
                _appTablesWarned = true;
                _logger.LogWarning("Application journal schema missing. Retaining pending streams until migration.");
            }
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or TimeoutException)
        {
            _logger.LogWarning(ex, "Ingest journal sync failed, retaining uncommitted receipts for retry");
        }
    }

    // Same identifiers as LP_SQL_INGEST_GENERATION. Re-read after each reset
    // even when the web process and the application database stay up.
    private static async Task<(string? Generation, string[] Witnesses)> CurrentGenerationAsync(
        ISubstrateClient? substrate, CancellationToken ct, bool includeWitnesses = false)
    {
        // Only internal raw journal inspection omits a substrate. Product
        // reads always supply a client and never widen on a resolution error.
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

    // A witness can have many receipts. Count the currently registered trunk
    // once, regardless of how often it was ingested. A shared label alone
    // cannot distinguish recipes. Refuse conflicting producer identities.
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
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) sources.Add(reader.GetString(0), reader.GetString(1));
        return sources;
    }

    public async Task<JsonArray> ListRunsAsync(int limit, ISubstrateClient? substrate, CancellationToken ct,
        string? sourceId = null, string[]? linkedRecipes = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var (generation, witnesses) = await CurrentGenerationAsync(substrate, ct, linkedRecipes is { Length: > 0 });
        var rows = new JsonArray();
        // Only the background writer consumes native progress streams. Reads
        // see a committed page with exactly the database ordering and scope.
        try
        {
            await using var cmd = JournalDatabase.CreateCommand();
            cmd.CommandText = """
                SELECT run_id::text, source_name, source_id, status, phase,
                       started_at, ended_at, files_done, files_total,
                       bytes_done, bytes_total, entities, physicalities,
                       attestations, attestations_measured, elapsed_ms, error, substrate_generation
                FROM app.ingest_runs
                WHERE ($2::text IS NULL OR substrate_generation = $2 OR
                       (substrate_generation IS NULL AND status <> 'running'
                        AND source_id = ANY($4) AND source_name = ANY($5)))
                  AND ($3::text IS NULL OR source_id = $3)
                ORDER BY (status = 'running') DESC, started_at DESC NULLS LAST, run_id
                LIMIT $1;
                """;
            cmd.Parameters.AddWithValue(limit);
            cmd.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Text, (object?)generation ?? DBNull.Value);
            cmd.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Text, (object?)sourceId ?? DBNull.Value);
            cmd.Parameters.AddWithValue(witnesses);
            cmd.Parameters.AddWithValue(linkedRecipes ?? Array.Empty<string>());
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var runId = r.GetString(0);
                var witnessId = r.IsDBNull(2) ? null : r.GetString(2);
                var row = BuildRunJson(
                    runId: runId,
                    sourceName: r.GetString(1),
                    sourceId: witnessId,
                    status: r.GetString(3),
                    phase: r.IsDBNull(4) ? null : r.GetString(4),
                    startedAt: r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5),
                    endedAt: r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6),
                    filesDone: r.GetInt64(7),
                    filesTotal: r.GetInt64(8),
                    bytesDone: r.GetInt64(9),
                    bytesTotal: r.GetInt64(10),
                    entities: r.GetInt64(11),
                    physicalities: r.GetInt64(12),
                    attestations: r.GetInt64(13),
                    attestationsMeasured: r.GetBoolean(14),
                    elapsedMs: r.GetInt64(15),
                    error: r.IsDBNull(16) ? null : r.GetString(16));
                row["substrate_generation"] = r.IsDBNull(17) ? null : r.GetString(17);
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

    private NpgsqlDataSource JournalDatabase =>
        _services.GetRequiredKeyedService<NpgsqlDataSource>(AppComposition.ApplicationDatabaseKey);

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
            cmd.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Text, (object?)generation ?? DBNull.Value);
            cmd.Parameters.AddWithValue(witnesses);
            cmd.Parameters.AddWithValue(linkedRecipes ?? Array.Empty<string>());
            cmd.Parameters.AddWithValue(failuresOnly);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var label = r.GetString(1);
                rows.Add(BuildFileJson(
                    r.GetString(0), label, r.GetString(2),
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

    public async Task<JsonObject> CloseRunAsync(Guid runId, string status, CancellationToken ct, SubstrateClient substrate)
    {
        var (generation, _) = await CurrentGenerationAsync(substrate, ct);
        status = string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase) ? "failed" : "cancelled";
        var now = DateTimeOffset.UtcNow;
        bool closed = false;

        lock (_scanGate)
        {
            var cached = _cache.Values.FirstOrDefault(s => s.Run.RunId == runId && s.Run.Generation == generation && !IsTerminalStatus(s.Run.Status));
            if (cached is not null)
            {
                cached.Run.Status = status;
                cached.Run.Phase = status;
                cached.Run.EndedAt ??= now;
                cached.Run.UpdatedAt = now;
                cached.Changed();
                closed = true;
            }
        }

        var appDs = _services.GetKeyedService<NpgsqlDataSource>(AppComposition.ApplicationDatabaseKey);
        if (appDs is not null)
        {
            try
            {
                await using var conn = await appDs.OpenConnectionAsync(ct).ConfigureAwait(false);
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
                var updated = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                if (updated > 0) closed = true;
            }
            catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or TimeoutException)
            {
                _logger.LogWarning(ex, "Unable to update app.ingest_runs while closing {RunId}", runId);
                throw new IngestJournalUnavailableException(ex);
            }
        }

        return new JsonObject
        {
            ["run_id"] = runId.ToString("D"),
            ["status"] = status,
            ["closed"] = closed,
            ["detail"] = closed ? "Ingest run journal marked closed." : "Run ID not found in active or persisted journals.",
        };
    }

    // Clear only this target. Advancing a shared app epoch here would
    // invalidate active streams and receipts belonging to other databases.
    public async Task<JsonObject> ClearHistoryAsync(CancellationToken ct, SubstrateClient? substrate = null)
    {
        var (generation, _) = await CurrentGenerationAsync(substrate, ct);
        int deletedRuns = 0, deletedFiles = 0;
        var appDs = _services.GetKeyedService<NpgsqlDataSource>(AppComposition.ApplicationDatabaseKey);
        if (appDs is not null)
        {
            if (generation is null) throw new InvalidOperationException("Clearing a database journal requires a substrate.");
            await using var cmd = appDs.CreateCommand("""
                DELETE FROM app.ingest_runs WHERE substrate_generation = $1 AND status <> 'running'
                """);
            cmd.Parameters.AddWithValue(generation);
            deletedRuns = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        lock (_scanGate)
        {
            foreach (var kv in _cache.ToArray())
            {
                var state = kv.Value;
                if (state.DirectInput || state.Run.Generation != generation || !IsTerminalStatus(state.Run.Status))
                    continue;
                if (new FileInfo(state.Path) is not { Exists: true } stream || stream.Length != state.Offset) continue;
                TryDeleteFile(state.Path);
                if (!File.Exists(state.Path) && _cache.TryRemove(kv.Key, out _)) deletedFiles++;
            }
        }

        return new JsonObject
        {
            ["cleared_runs"] = deletedRuns,
            ["cleared_files"] = deletedFiles,
            ["detail"] = $"Cleared {deletedRuns} terminal journal receipt(s) and {deletedFiles} ephemeral stream file(s).",
        };
    }

    private static JsonObject BuildRunJson(
        string runId, string sourceName, string? sourceId, string status, string? phase,
        DateTimeOffset? startedAt, DateTimeOffset? endedAt,
        long? filesDone, long? filesTotal, long? bytesDone, long? bytesTotal,
        long entities, long physicalities, long attestations, bool attestationsMeasured,
        long elapsedMs, string? error)
    {
        double? rate = null;
        long totalRows = entities + physicalities;
        if (elapsedMs > 0 && totalRows > 0)
            rate = Math.Round(totalRows / (elapsedMs / 1000.0), 1);

        return new JsonObject
        {
            ["run_id"] = runId,
            ["source_name"] = sourceName,
            ["source_id"] = sourceId,
            ["layer"] = null,
            ["status"] = status,
            ["phase"] = phase,
            ["started_at"] = startedAt?.ToString("O"),
            ["ended_at"] = endedAt?.ToString("O"),
            // Inventory and composition counts do not measure publication
            // outcomes. A failed merge, for example, need not fail any file.
            ["units_attempted"] = null,
            ["units_applied"] = null,
            ["units_failed"] = null,
            ["entities"] = entities,
            ["physicalities"] = physicalities,
            ["attestations"] = attestationsMeasured ? (long?)attestations : null,
            ["attestations_measured"] = attestationsMeasured,
            ["file_counters_measured"] = true,
            ["files_done"] = filesDone,
            ["files_total"] = filesTotal,
            ["input_units_done"] = bytesDone,
            ["input_units_total"] = bytesTotal,
            ["fold_drain_ms"] = null,
            ["writer_maintenance_ms"] = null,
            ["throughput_rows"] = totalRows > 0 ? totalRows : null,
            ["throughput_elapsed_ms"] = elapsedMs > 0 ? elapsedMs : null,
            ["throughput_rows_per_s"] = rate,
            ["throughput_baseline_rows_per_s"] = null,
            ["throughput_slowdown_ratio"] = null,
            ["throughput_compared"] = false,
            ["throughput_status"] = null,
            // This is a historical receipt. Live testimony is read via ops.source_status.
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

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Process exists in the OS table (GetProcessById did not throw ArgumentException),
            // but this service account (e.g. IIS AppPool\LaplacePool) lacks PROCESS_QUERY_INFORMATION
            // on another user's laplace.exe. Treat as alive rather than falsely marking orphaned.
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryGetString(JsonElement el, string name, out string value)
    {
        if (el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            value = prop.GetString() ?? "";
            return true;
        }
        value = "";
        return false;
    }

    private static bool TryGetInt(JsonElement el, string name, out int value)
    {
        if (el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out value))
            return true;
        value = 0;
        return false;
    }

    private static bool TryGetLong(JsonElement el, string name, out long value)
    {
        if (el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out value))
            return true;
        value = 0;
        return false;
    }

    private static DateTimeOffset? TryGetTimestamp(JsonElement el, string name)
    {
        if (TryGetString(el, name, out var raw)
            && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
            return parsed;
        return null;
    }

    private static RunState CloneRun(RunState s) => new()
    {
        RunId = s.RunId, SourceName = s.SourceName, SourceId = s.SourceId, Generation = s.Generation, Host = s.Host, Pid = s.Pid,
        Status = s.Status, Phase = s.Phase, StartedAt = s.StartedAt, UpdatedAt = s.UpdatedAt, EndedAt = s.EndedAt,
        FilesDone = s.FilesDone, FilesTotal = s.FilesTotal, BytesDone = s.BytesDone, BytesTotal = s.BytesTotal,
        Entities = s.Entities, Physicalities = s.Physicalities, Attestations = s.Attestations,
        AttestationsMeasured = s.AttestationsMeasured, ElapsedMs = s.ElapsedMs, Error = s.Error, JournalPath = s.JournalPath,
    };

    private static FileState CloneFile(FileState s) => new()
    {
        RunId = s.RunId, FileLabel = s.FileLabel, SourceName = s.SourceName, FileId = s.FileId, Status = s.Status,
        StartedAt = s.StartedAt, EndedAt = s.EndedAt, Bytes = s.Bytes, Records = s.Records,
        Entities = s.Entities, Physicalities = s.Physicalities, Attestations = s.Attestations, Error = s.Error,
    };
}

internal sealed class IngestJournalSyncService : BackgroundService
{
    private readonly IngestJournalService _journal;

    public IngestJournalSyncService(IngestJournalService journal) => _journal = journal;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        await _journal.SyncDirtyToAppDbAsync(stoppingToken).ConfigureAwait(false);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            await _journal.SyncDirtyToAppDbAsync(stoppingToken).ConfigureAwait(false);
        }
    }
}
