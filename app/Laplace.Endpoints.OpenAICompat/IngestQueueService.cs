using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Laplace.Ops;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace Laplace.Endpoints.OpenAICompat;

/// <summary>
/// Serializes all operator-triggered ingest, category, dataset fetch, and Wikidata extraction
/// runs to at most one active process at a time, backed durably by <c>app.ingest_queue</c>
/// and <c>app.ingest_queue_control</c> in the application database. Prevents parallel
/// <c>laplace ingest</c> launches from exhausting PostgreSQL connection limits or duplicating
/// prerequisite work.
/// </summary>
internal sealed class IngestQueueService : IHostedService, IDisposable
{
    internal sealed record EnqueueItemSpec(
        string ItemKind,
        string SourceName,
        string? TargetPath = null,
        string[]? Arguments = null,
        bool ChainIngest = false,
        ProcessStartInfo? CustomStartInfo = null,
        Func<IngestProcessRunner.CompletionReceipt, IReadOnlyList<EnqueueItemSpec>>? OnSuccessChain = null);

    internal sealed record QueueItem(
        Guid QueueId,
        long Position,
        string ItemKind,
        string SourceName,
        string? TargetPath,
        string[] Arguments,
        bool ChainIngest,
        string Status,
        string? Host,
        int? Pid,
        Guid? ProcessRunId,
        string? TraceId,
        int? ExitCode,
        string? Error,
        DateTimeOffset CreatedAt,
        DateTimeOffset? StartedAt,
        DateTimeOffset? EndedAt);

    internal sealed record QueueSnapshot(
        bool Paused,
        QueueItem? Active,
        IReadOnlyList<QueueItem> Pending,
        IReadOnlyList<QueueItem> Recent);

    internal sealed record EnqueueResult(
        IReadOnlyList<QueueItem> Items,
        IReadOnlyList<QueueItem> Deduplicated,
        QueueSnapshot Snapshot);

    internal sealed record LaunchCallbacks(
        Func<EnqueueItemSpec, IngestProcessRunner.StartReceipt> Start,
        Func<Guid, CancellationToken, Task<IngestProcessRunner.CompletionReceipt>> WaitForCompletion,
        Func<int, IngestProcessRunner.StopReceipt> Stop,
        Func<bool> HasExternalActiveProcess);

    private readonly IServiceProvider _services;
    private readonly ILogger<IngestQueueService> _logger;
    private readonly LaunchCallbacks _launcher;
    private readonly Func<IReadOnlyDictionary<string, int>> _canonicalOrderResolver;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<Guid, (ProcessStartInfo? CustomStart, Func<IngestProcessRunner.CompletionReceipt, IReadOnlyList<EnqueueItemSpec>>? OnSuccess)> _ephemeralHandlers = new();
    private readonly List<QueueItem> _memoryItems = [];
    private readonly CancellationTokenSource _shutdown = new();
    private int _disposed;
    private bool _memoryPaused;
    private long _memorySeq;
    private Guid? _activeQueueId;
    private Task? _activeObserver;

    public IngestQueueService(IServiceProvider services, ILogger<IngestQueueService> logger)
        : this(services, logger, DefaultCallbacks(), () => BuildCanonicalOrderMap(services))
    {
    }

    internal IngestQueueService(
        IServiceProvider services,
        ILogger<IngestQueueService> logger,
        LaunchCallbacks launcher,
        Func<IReadOnlyDictionary<string, int>> canonicalOrderResolver)
    {
        _services = services;
        _logger = logger;
        _launcher = launcher;
        _canonicalOrderResolver = canonicalOrderResolver;
    }

    private static LaunchCallbacks DefaultCallbacks() => new(
        Start: spec =>
        {
            if (spec.CustomStartInfo is not null)
                return IngestProcessRunner.Start(spec.CustomStartInfo, spec.SourceName, spec.TargetPath);
            if (string.Equals(spec.ItemKind, "category", StringComparison.Ordinal))
            {
                string slug = spec.SourceName.StartsWith("category:", StringComparison.OrdinalIgnoreCase)
                    ? spec.SourceName["category:".Length..]
                    : spec.SourceName;
                return string.Equals(slug, "foundation", StringComparison.OrdinalIgnoreCase)
                    ? IngestProcessRunner.Start("foundation")
                    : IngestProcessRunner.Start("category", null, [slug]);
            }
            return IngestProcessRunner.Start(spec.SourceName, spec.TargetPath, spec.Arguments);
        },
        WaitForCompletion: (runId, ct) => IngestProcessRunner.WaitForCompletionAsync(runId, ct),
        Stop: pid => IngestProcessRunner.Stop(pid),
        HasExternalActiveProcess: () => IngestProcessRunner.ActiveProcesses().Count > 0);

    private static IReadOnlyDictionary<string, int> BuildCanonicalOrderMap(IServiceProvider services)
    {
        var studio = services.GetService<RecipeStudioService>();
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (studio is null) return map;
        int ord = 0;
        foreach (var src in studio.GetDeclaredSources())
        {
            map.TryAdd(src.Name, ord++);
        }
        return map;
    }

    private NpgsqlDataSource? TryDurableAppDb()
    {
        if (_services.GetService<ISubstrateClient>() is not SubstrateClient)
            return null;
        return _services.GetKeyedService<NpgsqlDataSource>(AppComposition.ApplicationDatabaseKey);
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var ds = TryDurableAppDb();
            if (ds is not null)
            {
                try
                {
                    await using var cmd = ds.CreateCommand("""
                        UPDATE app.ingest_queue
                        SET status = 'failed',
                            ended_at = COALESCE(ended_at, now()),
                            error = COALESCE(NULLIF(error, ''), 'Server restarted before queued job completed')
                        WHERE status = 'running';
                        """);
                    await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or TimeoutException)
                {
                    _logger.LogWarning(ex, "Could not reconcile app.ingest_queue on startup");
                }
            }
            await TryDispatchNextLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            try { _shutdown.Cancel(); } catch (ObjectDisposedException) { }
        }
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _shutdown.Cancel(); } catch (ObjectDisposedException) { }
        _shutdown.Dispose();
        _gate.Dispose();
    }

    public async Task<QueueSnapshot> GetSnapshotAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await ReadSnapshotLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<EnqueueResult> EnqueueAsync(
        IReadOnlyList<EnqueueItemSpec> rawItems,
        bool canonicalOrder = false,
        bool allowDuplicate = false,
        bool insertAtFront = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rawItems);
        if (rawItems.Count == 0)
            throw new ArgumentException("At least one ingest item is required.", nameof(rawItems));

        var normalized = new List<EnqueueItemSpec>(rawItems.Count);
        foreach (var item in rawItems)
        {
            string kind = string.IsNullOrWhiteSpace(item.ItemKind) ? "source" : item.ItemKind.Trim().ToLowerInvariant();
            if (kind is not ("source" or "category" or "fetch" or "wikidata_extract"))
                throw new ArgumentException($"Unsupported queue item kind '{kind}'.", nameof(rawItems));
            string src = (item.SourceName ?? string.Empty).Trim();
            if (src.Length == 0 || src.Any(char.IsControl))
                throw new ArgumentException("Source name is required and cannot contain control characters.", nameof(rawItems));
            string? targetPath = string.IsNullOrWhiteSpace(item.TargetPath) ? null : item.TargetPath.Trim();
            if (kind == "source" && targetPath is not null && !File.Exists(targetPath) && !Directory.Exists(targetPath))
                throw new FileNotFoundException($"Ingest path not found: {targetPath}", targetPath);
            string[] args = (item.Arguments ?? [])
                .Where(static a => !string.IsNullOrWhiteSpace(a))
                .Select(static a => a.Trim())
                .ToArray();
            if (args.Any(static a => a.Any(char.IsControl)))
                throw new ArgumentException("Queue item arguments cannot contain control characters.", nameof(rawItems));
            normalized.Add(item with { ItemKind = kind, SourceName = src, TargetPath = targetPath, Arguments = args });
        }

        if (canonicalOrder && normalized.Count > 1)
        {
            var orderMap = _canonicalOrderResolver();
            normalized = normalized
                .Select((item, idx) => (
                    Item: item,
                    OriginalIndex: idx,
                    Order: item.ItemKind == "source" && orderMap.TryGetValue(item.SourceName, out var ord)
                        ? ord : int.MaxValue))
                .OrderBy(static x => x.Order)
                .ThenBy(static x => x.OriginalIndex)
                .Select(static x => x.Item)
                .ToList();
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var snapshotBefore = await ReadSnapshotLockedAsync(ct).ConfigureAwait(false);
            var existingPending = snapshotBefore.Pending.ToList();
            var inserted = new List<QueueItem>();
            var deduped = new List<QueueItem>();
            string? traceId = Activity.Current?.TraceId.ToHexString();
            long? frontBasePosition = null;
            if (insertAtFront && existingPending.Count > 0)
                frontBasePosition = existingPending.Min(static x => x.Position) - normalized.Count - 1;

            int frontOffset = 0;
            foreach (var spec in normalized)
            {
                if (!allowDuplicate)
                {
                    var match = existingPending.FirstOrDefault(p => MatchesSpec(p, spec))
                        ?? inserted.FirstOrDefault(p => MatchesSpec(p, spec));
                    if (match is not null)
                    {
                        deduped.Add(match);
                        continue;
                    }
                }

                long? explicitPos = frontBasePosition.HasValue ? frontBasePosition.Value + frontOffset++ : null;
                var created = await InsertQueuedRowLockedAsync(spec, traceId, explicitPos, ct).ConfigureAwait(false);
                if (spec.CustomStartInfo is not null || spec.OnSuccessChain is not null)
                    _ephemeralHandlers[created.QueueId] = (spec.CustomStartInfo, spec.OnSuccessChain);
                inserted.Add(created);
                existingPending.Add(created);
            }

            // Launch immediately if the runner is idle and the queue is not paused so a single
            // enqueue on an idle server returns status="started" with real PID immediately.
            var launched = await TryDispatchNextLockedAsync(ct).ConfigureAwait(false);
            if (launched is not null)
            {
                for (int i = 0; i < inserted.Count; i++)
                {
                    if (inserted[i].QueueId == launched.QueueId)
                        inserted[i] = launched;
                }
            }

            var snapshotAfter = await ReadSnapshotLockedAsync(ct).ConfigureAwait(false);
            return new EnqueueResult(inserted, deduped, snapshotAfter);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<QueueSnapshot> SetPausedAsync(bool paused, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var ds = TryDurableAppDb();
            if (ds is not null)
            {
                await using var cmd = ds.CreateCommand("""
                    INSERT INTO app.ingest_queue_control (singleton, paused, updated_at)
                    VALUES (true, $1, now())
                    ON CONFLICT (singleton) DO UPDATE SET paused = EXCLUDED.paused, updated_at = now();
                    """);
                cmd.Parameters.AddWithValue(paused);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            else
            {
                _memoryPaused = paused;
            }
            if (!paused)
                await TryDispatchNextLockedAsync(ct).ConfigureAwait(false);
            return await ReadSnapshotLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<QueueSnapshot> MoveAsync(Guid queueId, string direction, CancellationToken ct = default)
    {
        string dir = (direction ?? string.Empty).Trim().ToLowerInvariant();
        if (dir is not ("up" or "down" or "top" or "bottom"))
            throw new ArgumentException("direction must be one of: up, down, top, bottom.", nameof(direction));

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var snap = await ReadSnapshotLockedAsync(ct).ConfigureAwait(false);
            var pending = snap.Pending.ToList();
            int idx = pending.FindIndex(x => x.QueueId == queueId);
            if (idx < 0)
                throw new KeyNotFoundException($"Queued item {queueId} is not pending.");

            int targetIdx = dir switch
            {
                "up" => Math.Max(0, idx - 1),
                "down" => Math.Min(pending.Count - 1, idx + 1),
                "top" => 0,
                "bottom" => pending.Count - 1,
                _ => idx,
            };
            if (targetIdx != idx)
            {
                var moved = pending[idx];
                pending.RemoveAt(idx);
                pending.Insert(targetIdx, moved);
                var positions = snap.Pending.Select(static x => x.Position).OrderBy(static p => p).ToArray();
                await UpdatePositionsLockedAsync(pending, positions, ct).ConfigureAwait(false);
            }
            return await ReadSnapshotLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(QueueItem? Cancelled, QueueSnapshot Snapshot)> CancelItemAsync(Guid queueId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var snap = await ReadSnapshotLockedAsync(ct).ConfigureAwait(false);
            if (snap.Active is { } active && active.QueueId == queueId)
            {
                if (active.Pid is > 0)
                {
                    try { _launcher.Stop(active.Pid.Value); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Stop failed for active queue item {QueueId}", queueId); }
                }
                var updated = await UpdateItemStatusLockedAsync(
                    queueId, "cancelled", active.ExitCode, "Cancelled by operator", DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
                return (updated, await ReadSnapshotLockedAsync(ct).ConfigureAwait(false));
            }
            var pending = snap.Pending.FirstOrDefault(x => x.QueueId == queueId);
            if (pending is null)
                return (null, snap);
            _ephemeralHandlers.TryRemove(queueId, out _);
            var cancelled = await UpdateItemStatusLockedAsync(
                queueId, "cancelled", null, "Removed from queue", DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
            return (cancelled, await ReadSnapshotLockedAsync(ct).ConfigureAwait(false));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(int Affected, QueueSnapshot Snapshot)> ClearAsync(string scope, CancellationToken ct = default)
    {
        string mode = string.IsNullOrWhiteSpace(scope) ? "finished" : scope.Trim().ToLowerInvariant();
        if (mode is not ("pending" or "finished" or "all"))
            throw new ArgumentException("scope must be one of: pending, finished, all.", nameof(scope));

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            int affected = 0;
            var ds = TryDurableAppDb();
            if (ds is not null)
            {
                if (mode is "pending" or "all")
                {
                    await using var cmd = ds.CreateCommand("""
                        UPDATE app.ingest_queue
                        SET status = 'cancelled', ended_at = now(), error = 'Cleared from queue'
                        WHERE status = 'queued';
                        """);
                    affected += await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
                if (mode is "finished" or "all")
                {
                    await using var cmd = ds.CreateCommand("""
                        DELETE FROM app.ingest_queue
                        WHERE status IN ('completed', 'failed', 'cancelled');
                        """);
                    affected += await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }
            else
            {
                if (mode is "pending" or "all")
                {
                    for (int i = 0; i < _memoryItems.Count; i++)
                    {
                        if (_memoryItems[i].Status == "queued")
                        {
                            _ephemeralHandlers.TryRemove(_memoryItems[i].QueueId, out _);
                            _memoryItems[i] = _memoryItems[i] with { Status = "cancelled", EndedAt = DateTimeOffset.UtcNow, Error = "Cleared from queue" };
                            affected++;
                        }
                    }
                }
                if (mode is "finished" or "all")
                {
                    affected += _memoryItems.RemoveAll(static x => x.Status is "completed" or "failed" or "cancelled");
                }
            }
            return (affected, await ReadSnapshotLockedAsync(ct).ConfigureAwait(false));
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<QueueItem?> TryDispatchNextLockedAsync(CancellationToken ct)
    {
        if (_activeQueueId.HasValue || _launcher.HasExternalActiveProcess())
            return null;
        var snap = await ReadSnapshotLockedAsync(ct).ConfigureAwait(false);
        if (snap.Paused || snap.Active is not null || snap.Pending.Count == 0)
            return null;

        var next = snap.Pending[0];
        _ephemeralHandlers.TryGetValue(next.QueueId, out var handler);
        var spec = new EnqueueItemSpec(
            next.ItemKind, next.SourceName, next.TargetPath, next.Arguments,
            next.ChainIngest, handler.CustomStart, handler.OnSuccess);

        IngestProcessRunner.StartReceipt started;
        try
        {
            started = _launcher.Start(spec);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Queued ingest launch failed for {QueueId} ({Source})", next.QueueId, next.SourceName);
            _ephemeralHandlers.TryRemove(next.QueueId, out _);
            await UpdateItemStatusLockedAsync(next.QueueId, "failed", null, ex.Message, DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
            // Continue draining subsequent queued items rather than stalling forever on one bad entry.
            return await TryDispatchNextLockedAsync(ct).ConfigureAwait(false);
        }

        var running = await MarkItemRunningLockedAsync(next.QueueId, started, ct).ConfigureAwait(false);
        _activeQueueId = next.QueueId;
        _activeObserver = Task.Run(() => ObserveActiveAsync(running, handler.OnSuccess), CancellationToken.None);
        return running;
    }

    private async Task ObserveActiveAsync(
        QueueItem running,
        Func<IngestProcessRunner.CompletionReceipt, IReadOnlyList<EnqueueItemSpec>>? onSuccessChain)
    {
        IngestProcessRunner.CompletionReceipt? completed = null;
        string finalStatus = "failed";
        int? exitCode = null;
        string? error = null;
        try
        {
            completed = await _launcher.WaitForCompletion(running.ProcessRunId!.Value, _shutdown.Token).ConfigureAwait(false);
            exitCode = completed.ExitCode;
            finalStatus = completed.Status switch
            {
                "completed" => "completed",
                "stopped" => "cancelled",
                _ => "failed",
            };
            if (finalStatus == "failed")
                error = ExtractFailureSummary(completed.Stderr, completed.ExitCode);
            else if (finalStatus == "cancelled")
                error = "Stopped by operator";
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Queue observer failed for {QueueId} ({Source})", running.QueueId, running.SourceName);
            finalStatus = "failed";
            error = ex.Message;
        }

        _ephemeralHandlers.TryRemove(running.QueueId, out _);
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await UpdateItemStatusLockedAsync(running.QueueId, finalStatus, exitCode, error, DateTimeOffset.UtcNow, CancellationToken.None).ConfigureAwait(false);
            if (_activeQueueId == running.QueueId)
                _activeQueueId = null;

            if (finalStatus == "completed" && completed is not null && onSuccessChain is not null)
            {
                try
                {
                    var followUps = onSuccessChain(completed);
                    if (followUps.Count > 0)
                    {
                        var snap = await ReadSnapshotLockedAsync(CancellationToken.None).ConfigureAwait(false);
                        long basePos = snap.Pending.Count > 0
                            ? snap.Pending.Min(static x => x.Position) - followUps.Count - 1
                            : 0;
                        int offset = 0;
                        foreach (var f in followUps)
                        {
                            long? pos = snap.Pending.Count > 0 ? basePos + offset++ : null;
                            var row = await InsertQueuedRowLockedAsync(f, running.TraceId, pos, CancellationToken.None).ConfigureAwait(false);
                            if (f.CustomStartInfo is not null || f.OnSuccessChain is not null)
                                _ephemeralHandlers[row.QueueId] = (f.CustomStartInfo, f.OnSuccessChain);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Follow-up chain enqueue failed after {QueueId} ({Source})", running.QueueId, running.SourceName);
                }
            }

            await TryDispatchNextLockedAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string ExtractFailureSummary(string? stderr, int? exitCode)
    {
        if (!string.IsNullOrWhiteSpace(stderr))
        {
            var lines = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var hit = lines.LastOrDefault(l =>
                l.Contains("FATAL:", StringComparison.OrdinalIgnoreCase)
                || l.Contains("ERROR:", StringComparison.OrdinalIgnoreCase)
                || l.Contains("failed", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(hit))
                return hit.Length > 240 ? hit[..240] : hit;
            if (lines.Length > 0)
            {
                var tail = lines[^1];
                return tail.Length > 240 ? tail[..240] : tail;
            }
        }
        return exitCode.HasValue ? $"Exited with code {exitCode.Value}" : "Ingest process failed";
    }

    private static bool MatchesSpec(QueueItem item, EnqueueItemSpec spec) =>
        string.Equals(item.ItemKind, spec.ItemKind, StringComparison.Ordinal)
        && string.Equals(item.SourceName, spec.SourceName, StringComparison.OrdinalIgnoreCase)
        && string.Equals(item.TargetPath ?? "", spec.TargetPath ?? "", StringComparison.Ordinal)
        && item.Arguments.SequenceEqual(spec.Arguments ?? [], StringComparer.Ordinal);

    private async Task<QueueItem> InsertQueuedRowLockedAsync(EnqueueItemSpec spec, string? traceId, long? explicitPosition, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var args = spec.Arguments ?? [];
        var ds = TryDurableAppDb();
        if (ds is not null)
        {
            await using var cmd = ds.CreateCommand(explicitPosition.HasValue
                ? """
                  INSERT INTO app.ingest_queue
                      (queue_id, position, item_kind, source_name, target_path, arguments, chain_ingest, status, host, trace_id, created_at)
                  VALUES ($1, $2, $3, $4, $5, $6::jsonb, $7, 'queued', $8, $9, $10)
                  RETURNING position;
                  """
                : """
                  INSERT INTO app.ingest_queue
                      (queue_id, item_kind, source_name, target_path, arguments, chain_ingest, status, host, trace_id, created_at)
                  VALUES ($1, $2, $3, $4, $5::jsonb, $6, 'queued', $7, $8, $9)
                  RETURNING position;
                  """);
            cmd.Parameters.AddWithValue(id);
            if (explicitPosition.HasValue) cmd.Parameters.AddWithValue(explicitPosition.Value);
            cmd.Parameters.AddWithValue(spec.ItemKind);
            cmd.Parameters.AddWithValue(spec.SourceName);
            cmd.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)spec.TargetPath ?? DBNull.Value);
            cmd.Parameters.AddWithValue(JsonSerializer.Serialize(args));
            cmd.Parameters.AddWithValue(spec.ChainIngest);
            cmd.Parameters.AddWithValue(Environment.MachineName);
            cmd.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)traceId ?? DBNull.Value);
            cmd.Parameters.AddWithValue(now);
            long pos = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
            return new QueueItem(id, pos, spec.ItemKind, spec.SourceName, spec.TargetPath, args, spec.ChainIngest,
                "queued", Environment.MachineName, null, null, traceId, null, null, now, null, null);
        }

        long memPos = explicitPosition ?? ++_memorySeq;
        if (memPos > _memorySeq) _memorySeq = memPos;
        var memItem = new QueueItem(id, memPos, spec.ItemKind, spec.SourceName, spec.TargetPath, args, spec.ChainIngest,
            "queued", Environment.MachineName, null, null, traceId, null, null, now, null, null);
        _memoryItems.Add(memItem);
        return memItem;
    }

    private async Task<QueueItem> MarkItemRunningLockedAsync(Guid queueId, IngestProcessRunner.StartReceipt started, CancellationToken ct)
    {
        var ds = TryDurableAppDb();
        if (ds is not null)
        {
            await using var cmd = ds.CreateCommand("""
                UPDATE app.ingest_queue
                SET status = 'running',
                    pid = $2,
                    process_run_id = $3,
                    trace_id = COALESCE(trace_id, $4),
                    started_at = $5,
                    ended_at = NULL,
                    error = NULL
                WHERE queue_id = $1
                RETURNING queue_id, position, item_kind, source_name, target_path, arguments::text, chain_ingest,
                          status, host, pid, process_run_id, trace_id, exit_code, error, created_at, started_at, ended_at;
                """);
            cmd.Parameters.AddWithValue(queueId);
            cmd.Parameters.AddWithValue(started.ProcessId);
            cmd.Parameters.AddWithValue(started.ProcessRunId);
            cmd.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)started.TraceId ?? DBNull.Value);
            cmd.Parameters.AddWithValue(started.StartedAt);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await r.ReadAsync(ct).ConfigureAwait(false))
                return ReadQueueItem(r);
            throw new InvalidOperationException($"Queued item {queueId} disappeared before launch.");
        }

        int idx = _memoryItems.FindIndex(x => x.QueueId == queueId);
        var updated = _memoryItems[idx] with
        {
            Status = "running",
            Pid = started.ProcessId,
            ProcessRunId = started.ProcessRunId,
            TraceId = _memoryItems[idx].TraceId ?? started.TraceId,
            StartedAt = started.StartedAt,
            EndedAt = null,
            Error = null,
        };
        _memoryItems[idx] = updated;
        return updated;
    }

    private async Task<QueueItem?> UpdateItemStatusLockedAsync(
        Guid queueId, string status, int? exitCode, string? error, DateTimeOffset endedAt, CancellationToken ct)
    {
        var ds = TryDurableAppDb();
        if (ds is not null)
        {
            await using var cmd = ds.CreateCommand("""
                UPDATE app.ingest_queue
                SET status = $2,
                    exit_code = COALESCE($3, exit_code),
                    error = COALESCE($4, error),
                    ended_at = COALESCE(ended_at, $5)
                WHERE queue_id = $1
                RETURNING queue_id, position, item_kind, source_name, target_path, arguments::text, chain_ingest,
                          status, host, pid, process_run_id, trace_id, exit_code, error, created_at, started_at, ended_at;
                """);
            cmd.Parameters.AddWithValue(queueId);
            cmd.Parameters.AddWithValue(status);
            cmd.Parameters.AddWithValue(NpgsqlDbType.Integer, (object?)exitCode ?? DBNull.Value);
            cmd.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)error ?? DBNull.Value);
            cmd.Parameters.AddWithValue(endedAt);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadQueueItem(r) : null;
        }

        int idx = _memoryItems.FindIndex(x => x.QueueId == queueId);
        if (idx < 0) return null;
        var updated = _memoryItems[idx] with
        {
            Status = status,
            ExitCode = exitCode ?? _memoryItems[idx].ExitCode,
            Error = error ?? _memoryItems[idx].Error,
            EndedAt = _memoryItems[idx].EndedAt ?? endedAt,
        };
        _memoryItems[idx] = updated;
        return updated;
    }

    private async Task UpdatePositionsLockedAsync(IReadOnlyList<QueueItem> ordered, long[] positions, CancellationToken ct)
    {
        var ds = TryDurableAppDb();
        if (ds is not null)
        {
            await using var conn = await ds.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
            for (int i = 0; i < ordered.Count; i++)
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE app.ingest_queue SET position = $2 WHERE queue_id = $1 AND status = 'queued';";
                cmd.Parameters.AddWithValue(ordered[i].QueueId);
                cmd.Parameters.AddWithValue(positions[i]);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return;
        }

        for (int i = 0; i < ordered.Count; i++)
        {
            int idx = _memoryItems.FindIndex(x => x.QueueId == ordered[i].QueueId);
            if (idx >= 0) _memoryItems[idx] = _memoryItems[idx] with { Position = positions[i] };
        }
    }

    private async Task<QueueSnapshot> ReadSnapshotLockedAsync(CancellationToken ct)
    {
        var ds = TryDurableAppDb();
        if (ds is not null)
        {
            bool paused = false;
            await using (var pcmd = ds.CreateCommand("SELECT paused FROM app.ingest_queue_control WHERE singleton = true;"))
            {
                var val = await pcmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                if (val is bool b) paused = b;
            }
            QueueItem? active = null;
            var pending = new List<QueueItem>();
            var recent = new List<QueueItem>();
            await using (var cmd = ds.CreateCommand("""
                (SELECT queue_id, position, item_kind, source_name, target_path, arguments::text, chain_ingest,
                        status, host, pid, process_run_id, trace_id, exit_code, error, created_at, started_at, ended_at
                 FROM app.ingest_queue
                 WHERE status IN ('running', 'queued')
                 ORDER BY (status = 'running') DESC, position ASC, created_at ASC)
                UNION ALL
                (SELECT queue_id, position, item_kind, source_name, target_path, arguments::text, chain_ingest,
                        status, host, pid, process_run_id, trace_id, exit_code, error, created_at, started_at, ended_at
                 FROM app.ingest_queue
                 WHERE status IN ('completed', 'failed', 'cancelled')
                 ORDER BY ended_at DESC NULLS LAST, created_at DESC
                 LIMIT 25);
                """))
            await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            {
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                {
                    var item = ReadQueueItem(r);
                    if (item.Status == "running" && active is null) active = item;
                    else if (item.Status == "queued") pending.Add(item);
                    else recent.Add(item);
                }
            }
            return new QueueSnapshot(paused, active, pending, recent);
        }

        var memActive = _memoryItems.FirstOrDefault(static x => x.Status == "running");
        var memPending = _memoryItems.Where(static x => x.Status == "queued").OrderBy(static x => x.Position).ThenBy(static x => x.CreatedAt).ToArray();
        var memRecent = _memoryItems.Where(static x => x.Status is "completed" or "failed" or "cancelled").OrderByDescending(static x => x.EndedAt ?? x.CreatedAt).Take(25).ToArray();
        return new QueueSnapshot(_memoryPaused, memActive, memPending, memRecent);
    }

    private static QueueItem ReadQueueItem(NpgsqlDataReader r)
    {
        string[] args = [];
        if (!r.IsDBNull(5))
        {
            try { args = JsonSerializer.Deserialize<string[]>(r.GetString(5)) ?? []; }
            catch (JsonException) { args = []; }
        }
        return new QueueItem(
            QueueId: r.GetGuid(0),
            Position: r.GetInt64(1),
            ItemKind: r.GetString(2),
            SourceName: r.GetString(3),
            TargetPath: r.IsDBNull(4) ? null : r.GetString(4),
            Arguments: args,
            ChainIngest: r.GetBoolean(6),
            Status: r.GetString(7),
            Host: r.IsDBNull(8) ? null : r.GetString(8),
            Pid: r.IsDBNull(9) ? null : r.GetInt32(9),
            ProcessRunId: r.IsDBNull(10) ? null : r.GetGuid(10),
            TraceId: r.IsDBNull(11) ? null : r.GetString(11),
            ExitCode: r.IsDBNull(12) ? null : r.GetInt32(12),
            Error: r.IsDBNull(13) ? null : r.GetString(13),
            CreatedAt: r.GetFieldValue<DateTimeOffset>(14),
            StartedAt: r.IsDBNull(15) ? null : r.GetFieldValue<DateTimeOffset>(15),
            EndedAt: r.IsDBNull(16) ? null : r.GetFieldValue<DateTimeOffset>(16));
    }

    internal static JsonObject ToJson(QueueItem item, int? queuePosition = null) => new()
    {
        ["queue_id"] = item.QueueId.ToString("D"),
        ["position"] = item.Position,
        ["queue_position"] = queuePosition,
        ["item_kind"] = item.ItemKind,
        ["source"] = item.SourceName,
        ["path"] = item.TargetPath,
        ["arguments"] = new JsonArray(item.Arguments.Select(static a => (JsonNode)JsonValue.Create(a)!).ToArray()),
        ["chain_ingest"] = item.ChainIngest,
        ["status"] = item.Status,
        ["host"] = item.Host,
        ["pid"] = item.Pid,
        ["process_run_id"] = item.ProcessRunId?.ToString("D"),
        ["trace_id"] = item.TraceId,
        ["exit_code"] = item.ExitCode,
        ["error"] = item.Error,
        ["created_at"] = item.CreatedAt.ToString("O"),
        ["started_at"] = item.StartedAt?.ToString("O"),
        ["ended_at"] = item.EndedAt?.ToString("O"),
    };

    internal static JsonObject ToJson(QueueSnapshot snap) => new()
    {
        ["object"] = "ingest.queue",
        ["paused"] = snap.Paused,
        ["active"] = snap.Active is null ? null : ToJson(snap.Active, 0),
        ["pending"] = new JsonArray(snap.Pending.Select((item, idx) => (JsonNode)ToJson(item, idx + 1)).ToArray()),
        ["recent"] = new JsonArray(snap.Recent.Select(item => (JsonNode)ToJson(item)).ToArray()),
    };
}
