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

internal sealed class IngestJournalUnavailableException(Exception inner)
    : Exception("The application ingest journal could not be read.", inner);

/// <summary>
/// Persists structured ingest progress from active <c>laplace ingest</c> processes into
/// <c>app.ingest_runs</c> and <c>app.ingest_run_files</c>. Ephemeral JSONL progress pipes are
/// deleted as soon as a run reaches a terminal state and commits to PostgreSQL, and any
/// pre-epoch file predating <c>app.ingest_journal_meta.epoch_utc</c> (e.g. after database
/// drop/recreate or history clear) is purged immediately and never resurrected.
/// </summary>
internal sealed partial class IngestJournalService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<IngestJournalService> _logger;
    private readonly ConcurrentDictionary<string, JournalFileState> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _scanGate = new();
    private bool _appTablesWarned;
    private uint? _observedAppDbOid;
    private DateTime? _recreateCutoffUtc;

    private sealed class JournalFileState
    {
        public string Path { get; init; } = "";
        public long Offset { get; set; }
        public DateTime LastWriteUtc { get; set; }
        public long Revision { get; private set; }
        public bool Dirty { get; private set; }
        public bool DirectInput { get; set; }
        public void Changed() { ++Revision; Dirty = true; }
        public void Acknowledge(long revision) { if (revision == Revision) Dirty = false; }
        public Dictionary<string, FileState> Pending { get; } = new(StringComparer.Ordinal);
        public RunState Run { get; } = new();
    }

    internal sealed class RunState
    {
        public Guid RunId { get; set; }
        public string SourceName { get; set; } = "";
        public string? SourceId { get; set; }
        public string? Generation { get; set; }
        public string? Host { get; set; }
        public int? Pid { get; set; }
        public string Status { get; set; } = "running";
        public string? Phase { get; set; }
        public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
        public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
        public DateTimeOffset? EndedAt { get; set; }
        public long FilesDone { get; set; }
        public long FilesTotal { get; set; }
        public long BytesDone { get; set; }
        public long BytesTotal { get; set; }
        public long Entities { get; set; }
        public long Physicalities { get; set; }
        public long Attestations { get; set; }
        public bool AttestationsMeasured { get; set; }
        public long ElapsedMs { get; set; }
        public string? Error { get; set; }
        public string? JournalPath { get; set; }
    }

    internal sealed class FileState
    {
        public Guid RunId { get; set; }
        public string FileLabel { get; set; } = "";
        public string SourceName { get; set; } = "";
        public string? FileId { get; set; }
        public string Status { get; set; } = "running";
        public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
        public DateTimeOffset? EndedAt { get; set; }
        public long Bytes { get; set; }
        public long Records { get; set; }
        public long Entities { get; set; }
        public long Physicalities { get; set; }
        public long Attestations { get; set; }
        public string? Error { get; set; }
    }

    public IngestJournalService(IServiceProvider services, ILogger<IngestJournalService> logger)
    {
        _services = services;
        _logger = logger;
    }

    public static IReadOnlyList<string> ResolveRunsDirectories()
    {
        var dirs = new List<string>();
        var explicitDir = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_INGEST_RUNS")
            ?? LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_INGEST_RUNS_DIR");
        if (!string.IsNullOrWhiteSpace(explicitDir))
            dirs.Add(explicitDir.Trim());

        var work = LaplaceInstall.TryResolveWorkDir();
        if (!string.IsNullOrWhiteSpace(work))
            dirs.Add(Path.Combine(work.Trim(), "logs", "ingest", "runs"));

        return dirs.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool IsTerminalStatus(string? status) =>
        string.Equals(status, "completed", StringComparison.OrdinalIgnoreCase)
        || string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase)
        || string.Equals(status, "cancelled", StringComparison.OrdinalIgnoreCase);

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private async Task CheckDatabaseRecreationAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        // PostgreSQL binds every relation during parse, including ones in
        // unselected CASE arms. Older app schemas lack the optional epoch.
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT oid, to_regclass('app.ingest_journal_meta') IS NOT NULL
            FROM pg_database WHERE datname = current_database();
            """;
        uint oid;
        bool hasEpoch;
        await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await r.ReadAsync(ct).ConfigureAwait(false))
                throw new InvalidOperationException("Current database has no catalog row.");
            oid = r.GetFieldValue<uint>(0);
            hasEpoch = r.GetBoolean(1);
        }
        DateTime? epochUtc = null;
        if (hasEpoch)
        {
            cmd.CommandText = "SELECT epoch_utc FROM app.ingest_journal_meta WHERE singleton";
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await r.ReadAsync(ct).ConfigureAwait(false) && !r.IsDBNull(0))
                epochUtc = r.GetFieldValue<DateTimeOffset>(0).UtcDateTime;
        }
        ApplyDatabaseEpoch(oid, epochUtc);
    }

    internal void ApplyDatabaseEpoch(uint? oid, DateTime? epochUtc)
    {
        lock (_scanGate)
        {
            bool oidChanged = oid.HasValue && _observedAppDbOid is { } prev && prev != oid.Value;
            bool epochAdvanced = epochUtc.HasValue && (_recreateCutoffUtc is null || epochUtc.Value > _recreateCutoffUtc.Value);
            if (oidChanged || epochAdvanced)
                _cache.Clear();
            if (oid.HasValue)
                _observedAppDbOid = oid.Value;
            if (epochUtc.HasValue)
                _recreateCutoffUtc = epochUtc.Value;
            else if (oidChanged)
                _recreateCutoffUtc = DateTime.UtcNow.AddSeconds(-2);
        }
    }

    internal Guid[] PendingRunIds()
    {
        lock (_scanGate)
            return _cache.Values.Where(s => s.Dirty && !s.DirectInput && s.Run.RunId != Guid.Empty)
                .Select(s => s.Run.RunId).ToArray();
    }

    public void ScanDiskJournals()
    {
        var runsDirs = ResolveRunsDirectories();
        if (runsDirs.Count == 0) return;

        lock (_scanGate)
        {
            var cutoffUtc = _recreateCutoffUtc;
            var files = new List<string>();
            var activePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var runsDir in runsDirs)
            {
                if (!Directory.Exists(runsDir)) continue;
                try
                {
                    foreach (var path in Directory.GetFiles(runsDir, "*.jsonl", SearchOption.TopDirectoryOnly))
                    {
                        if (cutoffUtc is { } ep)
                        {
                            try
                            {
                                // Purge pre-epoch ephemeral stream files immediately so a recreated or
                                // cleared database never resurrects stale runs from disk.
                                if (File.GetLastWriteTimeUtc(path) < ep)
                                {
                                    TryDeleteFile(path);
                                    continue;
                                }
                            }
                            catch (IOException) { continue; }
                        }
                        files.Add(path);
                        activePaths.Add(path);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            // Evict cached runs whose backing journal file was cleared (e.g. after DB recreate).
            foreach (var cachedKey in _cache.Keys)
            {
                if (!activePaths.Contains(cachedKey))
                    _cache.TryRemove(cachedKey, out _);
            }

            var hostName = Environment.MachineName;
            foreach (var filePath in files)
            {
                try
                {
                    var fi = new FileInfo(filePath);
                    if (!fi.Exists || fi.Length == 0) continue;

                    var state = _cache.GetOrAdd(filePath, p => new JournalFileState { Path = p });
                    if (fi.Length < state.Offset)
                    {
                        // File was truncated or replaced; re-read from start.
                        state = new JournalFileState { Path = filePath };
                        _cache[filePath] = state;
                    }

                    if (fi.Length > state.Offset)
                    {
                        ReadIncremental(state, fi);
                        state.LastWriteUtc = fi.LastWriteTimeUtc;
                        state.Changed();
                    }

                    // Detect orphaned local runs whose process died without emitting a terminal frame.
                    if (state.Run.RunId != Guid.Empty
                        && string.Equals(state.Run.Status, "running", StringComparison.OrdinalIgnoreCase)
                        && state.Run.Pid is > 0
                        && string.Equals(state.Run.Host, hostName, StringComparison.OrdinalIgnoreCase)
                        && (DateTime.UtcNow - state.LastWriteUtc) > TimeSpan.FromSeconds(15)
                        && !IsProcessAlive(state.Run.Pid.Value))
                    {
                        state.Run.Status = "failed";
                        state.Run.Phase = "orphaned";
                        state.Run.EndedAt = DateTimeOffset.UtcNow;
                        state.Run.UpdatedAt = DateTimeOffset.UtcNow;
                        state.Run.Error ??= $"Process {state.Run.Pid.Value} exited without writing a completion frame.";
                        state.Changed();
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    _logger.LogDebug(ex, "Skipping unreadable ingest journal {Path}", filePath);
                }
            }
        }
    }

    private static void ReadIncremental(JournalFileState state, FileInfo fi)
    {
        using var stream = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Seek(state.Offset, SeekOrigin.Begin);

        // Stream in 64 KiB chunks so large journals (e.g. 175k-file corpora ~190 MB) never allocate
        // a giant contiguous MemoryStream, while still tracking exact byte offsets at '\n' boundaries.
        byte[] chunk = new byte[65536];
        using var lineBuf = new MemoryStream(4096);
        long lastGoodOffset = state.Offset;
        long consumedBeforeLine = state.Offset;
        int read;

        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            int segStart = 0;
            for (int i = 0; i < read; i++)
            {
                if (chunk[i] != (byte)'\n') continue;
                int segLen = i - segStart;
                if (segLen > 0)
                    lineBuf.Write(chunk, segStart, segLen);
                long lineByteEnd = consumedBeforeLine + lineBuf.Length + 1;
                var raw = lineBuf.GetBuffer();
                int lineLen = (int)lineBuf.Length;
                if (lineLen > 0 && raw[lineLen - 1] == (byte)'\r')
                    lineLen--;
                if (lineLen > 0)
                {
                    var line = Encoding.UTF8.GetString(raw, 0, lineLen);
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        try
                        {
                            using var doc = JsonDocument.Parse(line);
                            ApplyFrame(state, doc.RootElement, fi.FullName, fi.CreationTimeUtc);
                        }
                        catch (JsonException)
                        {
                            // Malformed or torn line; stop here and retry on the next poll.
                            state.Offset = lastGoodOffset;
                            return;
                        }
                    }
                }
                lineBuf.SetLength(0);
                lastGoodOffset = lineByteEnd;
                consumedBeforeLine = lineByteEnd;
                segStart = i + 1;
            }
            if (segStart < read)
                lineBuf.Write(chunk, segStart, read - segStart);
        }
        state.Offset = lastGoodOffset;
    }

    private static void ApplyFrame(JournalFileState state, JsonElement root, string filePath, DateTime createdUtc)
    {
        if (state.DirectInput) return;
        var run = state.Run;
        if (TryGetString(root, "scope", out var scope))
        {
            if (scope != "recipe") { state.DirectInput = true; return; }
            if (!TryGetString(root, "substrate_generation", out var generation) ||
                string.IsNullOrWhiteSpace(generation) || !TryGetString(root, "source", out var recipe) ||
                string.IsNullOrWhiteSpace(recipe))
                throw new JsonException("Recipe journal is missing its target or source.");
            run.Generation = generation;
        }
        run.JournalPath = filePath;

        if (run.RunId == Guid.Empty)
        {
            if (TryGetString(root, "run_id", out var rid) && Guid.TryParse(rid, out var parsedId))
                run.RunId = parsedId;
            else if (Guid.TryParse(Path.GetFileNameWithoutExtension(filePath), out var fileId))
                run.RunId = fileId;
            else
                return;
        }

        var ts = TryGetTimestamp(root, "ts") ?? new DateTimeOffset(DateTime.SpecifyKind(createdUtc, DateTimeKind.Utc));
        if (run.SourceName.Length == 0)
            run.StartedAt = ts;
        run.UpdatedAt = ts;

        if (TryGetString(root, "source", out var src) && !string.IsNullOrWhiteSpace(src))
            run.SourceName = src;
        if (TryGetString(root, "source_id", out var sid) && !string.IsNullOrWhiteSpace(sid))
            run.SourceId = sid;
        if (TryGetString(root, "host", out var host) && !string.IsNullOrWhiteSpace(host))
            run.Host = host;
        if (TryGetInt(root, "pid", out var pid))
            run.Pid = pid;
        if (TryGetLong(root, "files_total", out var ft)) run.FilesTotal = ft;
        if (TryGetLong(root, "files_done", out var fd)) run.FilesDone = fd;
        if (TryGetLong(root, "bytes_done", out var bd)) run.BytesDone = bd;
        if (TryGetLong(root, "bytes_total", out var bt)) run.BytesTotal = bt;
        if (TryGetLong(root, "entities", out var ent)) run.Entities = ent;
        if (TryGetLong(root, "physicalities", out var phy)) run.Physicalities = phy;
        if (TryGetLong(root, "attestations", out var att)) run.Attestations = att;
        if (root.TryGetProperty("attestations_measured", out var am) && am.ValueKind is JsonValueKind.True or JsonValueKind.False)
            run.AttestationsMeasured = am.GetBoolean();
        if (TryGetLong(root, "elapsed_ms", out var ems)) run.ElapsedMs = ems;
        if (TryGetString(root, "error", out var err) && !string.IsNullOrWhiteSpace(err))
            run.Error = err;

        var ev = TryGetString(root, "event", out var evStr) ? evStr : "";
        switch (ev)
        {
            case "inventory":
                run.Status = "running";
                run.Phase = "inventory";
                run.StartedAt = ts;
                break;
            case "file-start":
                run.Status = "running";
                run.Phase = "decomposing";
                UpsertFile(state, root, "running", ts, ended: false);
                break;
            case "file-composed":
                run.Status = "running";
                run.Phase = "loading";
                UpsertFile(state, root, "composed", ts, ended: true);
                break;
            case "file-known":
                run.Phase ??= "deduplicating";
                UpsertFile(state, root, "known", ts, ended: true);
                break;
            case "file-failed":
                UpsertFile(state, root, "failed", ts, ended: true);
                break;
            case "progress":
                run.Status = "running";
                run.Phase = "streaming";
                UpsertFile(state, root, "running", ts, ended: false);
                break;
            case "source-trunk":
            case "source-publication":
            case "retiring-prior-witness":
                run.Status = "running";
                run.Phase = ev;
                break;
            case "run-complete":
            case "complete":
                run.Status = "completed";
                run.Phase = "complete";
                run.EndedAt = ts;
                break;
            case "run-failed":
            case "failed":
                run.Status = "failed";
                run.EndedAt = ts;
                break;
            case "cancelled":
                run.Status = "cancelled";
                run.EndedAt = ts;
                break;
        }
    }

    private static void UpsertFile(JournalFileState state, JsonElement root, string status, DateTimeOffset ts, bool ended)
    {
        if (!TryGetString(root, "file", out var label) || string.IsNullOrWhiteSpace(label)) return;
        // Keep in-flight versions immutable until their transaction commits.
        var fs = state.Pending.TryGetValue(label, out var prior) ? CloneFile(prior) : new FileState
        {
            RunId = state.Run.RunId,
            FileLabel = label,
            SourceName = state.Run.SourceName,
            StartedAt = ts,
        };
        // A subsequent byte update is not a new start of a completed file.
        if (ended || fs.EndedAt is null) fs.Status = status;
        if (ended) fs.EndedAt = ts;
        if (TryGetString(root, "file_id", out var fid) && !string.IsNullOrWhiteSpace(fid)) fs.FileId = fid;
        if (TryGetLong(root, "file_bytes", out var fb)) fs.Bytes = fb;
        if (TryGetLong(root, "records", out var rec)) fs.Records = rec;
        if (TryGetString(root, "error", out var err) && !string.IsNullOrWhiteSpace(err)) fs.Error = err;
        state.Pending[label] = fs;
    }

}
