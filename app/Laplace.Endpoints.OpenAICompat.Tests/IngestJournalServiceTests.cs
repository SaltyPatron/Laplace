using Laplace.Endpoints.OpenAICompat;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

[CollectionDefinition("IngestJournalEnv", DisableParallelization = true)]
public sealed class IngestJournalEnvCollection;

[Collection("IngestJournalEnv")]
public sealed class IngestJournalServiceTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string? _prevRunsDir;
    private readonly string? _prevRunsDirAlt;
    private readonly string? _prevWork;
    private readonly string? _prevOpsLog;

    public IngestJournalServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"laplace-journal-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);

        _prevRunsDir = Environment.GetEnvironmentVariable("LAPLACE_INGEST_RUNS");
        _prevRunsDirAlt = Environment.GetEnvironmentVariable("LAPLACE_INGEST_RUNS_DIR");
        _prevWork = Environment.GetEnvironmentVariable("LAPLACE_WORK");
        _prevOpsLog = Environment.GetEnvironmentVariable("LAPLACE_OPS_LOG_DIR");
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("LAPLACE_INGEST_RUNS", _prevRunsDir);
        Environment.SetEnvironmentVariable("LAPLACE_INGEST_RUNS_DIR", _prevRunsDirAlt);
        Environment.SetEnvironmentVariable("LAPLACE_WORK", _prevWork);
        Environment.SetEnvironmentVariable("LAPLACE_OPS_LOG_DIR", _prevOpsLog);
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    [SkippableFact]
    [Trait("Tier", "live")]
    [Trait("Category", "RequiresNetwork")]
    public async Task LiveJournal_PreservesEveryRunAndTheLargestFileListing()
    {
        var connection = Environment.GetEnvironmentVariable("LAPLACE_JOURNAL_READ_CONNINFO");
        Skip.If(string.IsNullOrWhiteSpace(connection), "Select a populated app journal for readback.");
        // The live database is the only source of rows. Isolate ephemeral
        // stream cleanup from other processes running on the same host.
        Environment.SetEnvironmentVariable("LAPLACE_INGEST_RUNS", _tempRoot);
        Environment.SetEnvironmentVariable("LAPLACE_WORK", _tempRoot);
        await using var ds = NpgsqlDataSource.Create(connection!);
        await using var provider = new ServiceCollection()
            .AddKeyedSingleton(AppComposition.ApplicationDatabaseKey, ds).BuildServiceProvider();
        var reader = new IngestJournalService(provider, NullLogger<IngestJournalService>.Instance);
        using var snapshot = new System.Transactions.TransactionScope(System.Transactions.TransactionScopeOption.RequiresNew,
            new System.Transactions.TransactionOptions { IsolationLevel = System.Transactions.IsolationLevel.RepeatableRead },
            System.Transactions.TransactionScopeAsyncFlowOption.Enabled);
        var runs = await reader.ListRunsAsync(int.MaxValue, null, CancellationToken.None);
        Assert.NotEmpty(runs);
        await using (var cmd = ds.CreateCommand("""
            SELECT run_id::text, source_name, status, attestations_measured, attestations
            FROM app.ingest_runs ORDER BY (status='running') DESC, started_at DESC, run_id
            """))
        await using (var reference = await cmd.ExecuteReaderAsync())
        {
            foreach (var row in runs)
            {
                Assert.True(await reference.ReadAsync());
                Assert.Equal(reference.GetString(0), row!["run_id"]!.GetValue<string>());
                Assert.Equal(reference.GetString(1), row["source_name"]!.GetValue<string>());
                Assert.Equal(reference.GetString(2), row["status"]!.GetValue<string>());
                long? n = reference.GetBoolean(3) ? reference.GetInt64(4) : null;
                Assert.Equal(n, row["attestations"]?.GetValue<long>());
                Assert.Equal(reference.GetBoolean(3), row["attestations_measured"]!.GetValue<bool>());
                Assert.Null(row["evidence_persisted"]);
                Assert.Null(row["units_failed"]);
            }
            Assert.False(await reference.ReadAsync());
        }
        await using var largest = ds.CreateCommand("""
            SELECT run_id FROM app.ingest_run_files GROUP BY run_id ORDER BY count(*) DESC, run_id FETCH FIRST ROW ONLY
            """);
        var id = Assert.IsType<Guid>(await largest.ExecuteScalarAsync());
        var files = await reader.ListFilesAsync(id.ToString("D"), int.MaxValue, null, CancellationToken.None);
        Assert.NotEmpty(files);
        await using var check = ds.CreateCommand("""
            SELECT file_label, file_id, status, records, attestations FROM app.ingest_run_files
            WHERE run_id=$1 ORDER BY (status IN ('failed','running')) DESC, started_at DESC, file_label COLLATE "C"
            """);
        check.Parameters.AddWithValue(id);
        await using var expected = await check.ExecuteReaderAsync();
        foreach (var file in files)
        {
            Assert.True(await expected.ReadAsync());
            Assert.Equal(expected.GetString(0), file!["file_label"]!.GetValue<string>());
            Assert.Equal(expected.IsDBNull(1) ? null : expected.GetString(1), file["file_id"]?.GetValue<string>());
            Assert.Equal(expected.GetString(2), file["status"]!.GetValue<string>());
            Assert.Equal(expected.GetInt64(3), file["records"]!.GetValue<long>());
            Assert.Equal(expected.GetInt64(4), file["attestations"]!.GetValue<long>());
        }
        Assert.False(await expected.ReadAsync());
    }

    [Fact]
    public void ResolveRunsDirectories_DoesNotCrawlRandomClientOrAgentSubdirectories()
    {
        var workDir = Path.Combine(_tempRoot, "work");
        var opsDir = Path.Combine(_tempRoot, "ops-logs");
        Directory.CreateDirectory(Path.Combine(workDir, "clients", "stale", "logs", "ingest", "runs"));
        Directory.CreateDirectory(Path.Combine(workDir, "agents", "bot", "logs", "ingest", "runs"));
        Directory.CreateDirectory(Path.Combine(opsDir, "ingest", "runs"));

        Environment.SetEnvironmentVariable("LAPLACE_INGEST_RUNS", null);
        Environment.SetEnvironmentVariable("LAPLACE_INGEST_RUNS_DIR", null);
        Environment.SetEnvironmentVariable("LAPLACE_WORK", workDir);
        Environment.SetEnvironmentVariable("LAPLACE_OPS_LOG_DIR", opsDir);

        var dirs = IngestJournalService.ResolveRunsDirectories();

        Assert.Single(dirs);
        Assert.Equal(Path.Combine(workDir, "logs", "ingest", "runs"), dirs[0], ignoreCase: true);
    }

    [Fact]
    public async Task ScanDiskJournals_PurgesPreEpochFilesAndNeverResurrectsThem()
    {
        var runsDir = Path.Combine(_tempRoot, "runs");
        Directory.CreateDirectory(runsDir);
        Environment.SetEnvironmentVariable("LAPLACE_INGEST_RUNS", runsDir);
        Environment.SetEnvironmentVariable("LAPLACE_INGEST_RUNS_DIR", null);
        Environment.SetEnvironmentVariable("LAPLACE_WORK", _tempRoot);

        var staleRunId = Guid.NewGuid();
        var freshRunId = Guid.NewGuid();
        var stalePath = Path.Combine(runsDir, $"{staleRunId:D}.jsonl");
        var freshPath = Path.Combine(runsDir, $"{freshRunId:D}.jsonl");

        var now = DateTime.UtcNow;
        var epoch = now.AddMinutes(-1);

        await File.WriteAllTextAsync(
            stalePath,
            $$"""{"event":"run-complete","run_id":"{{staleRunId:D}}","source":"witness","ts":"{{now.AddMinutes(-10):O}}","entities":10,"physicalities":20,"attestations":5}""" + "\n");
        File.SetLastWriteTimeUtc(stalePath, now.AddMinutes(-10));

        await File.WriteAllTextAsync(
            freshPath,
            $$"""{"event":"inventory","run_id":"{{freshRunId:D}}","source":"wordnet","ts":"{{now:O}}","files_total":1,"bytes_total":100}""" + "\n");
        File.SetLastWriteTimeUtc(freshPath, now);

        using var provider = new ServiceCollection().BuildServiceProvider();
        var svc = new IngestJournalService(provider, NullLogger<IngestJournalService>.Instance);

        svc.ApplyDatabaseEpoch(oid: 42, epochUtc: epoch);
        svc.ScanDiskJournals();

        // Pre-epoch file must be deleted from disk immediately and excluded from runs.
        Assert.False(File.Exists(stalePath));
        Assert.True(File.Exists(freshPath));

        var ids = svc.PendingRunIds();
        Assert.DoesNotContain(staleRunId, ids);
        Assert.Contains(freshRunId, ids);
        // A pending frame cannot stand in for a committed receipt.
        await Assert.ThrowsAsync<IngestJournalUnavailableException>(
            () => svc.ListRunsAsync(50, substrate: null, CancellationToken.None));
        await Assert.ThrowsAsync<IngestJournalUnavailableException>(
            () => svc.ListFilesAsync(freshRunId.ToString("D"), 50, null, CancellationToken.None));
    }

    [Fact]
    public async Task ClearHistoryAsync_RemovesTerminalEphemeralFilesAndEmptiesCache()
    {
        var runsDir = Path.Combine(_tempRoot, "runs-clear");
        Directory.CreateDirectory(runsDir);
        Environment.SetEnvironmentVariable("LAPLACE_INGEST_RUNS", runsDir);
        Environment.SetEnvironmentVariable("LAPLACE_INGEST_RUNS_DIR", null);
        Environment.SetEnvironmentVariable("LAPLACE_WORK", _tempRoot);

        var completedId = Guid.NewGuid();
        var path = Path.Combine(runsDir, $"{completedId:D}.jsonl");
        await File.WriteAllTextAsync(
            path,
            $$"""{"event":"run-complete","run_id":"{{completedId:D}}","source":"fide-links","ts":"{{DateTime.UtcNow:O}}","entities":3,"physicalities":3,"attestations":1}""" + "\n");

        using var provider = new ServiceCollection().BuildServiceProvider();
        var svc = new IngestJournalService(provider, NullLogger<IngestJournalService>.Instance);

        svc.ScanDiskJournals();
        Assert.Equal(completedId, Assert.Single(svc.PendingRunIds()));

        var receipt = await svc.ClearHistoryAsync(CancellationToken.None);
        Assert.True((receipt["cleared_files"]?.GetValue<int>() ?? 0) >= 1);
        Assert.False(File.Exists(path));

        Assert.Empty(svc.PendingRunIds());
    }
}
