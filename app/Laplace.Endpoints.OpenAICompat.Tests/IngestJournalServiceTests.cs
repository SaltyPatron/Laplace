using Laplace.Endpoints.OpenAICompat;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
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

        var runs = await svc.ListRunsAsync(50, substrate: null, CancellationToken.None);
        var ids = runs.Select(static node => node?["run_id"]?.GetValue<string>()).ToArray();
        Assert.DoesNotContain(staleRunId.ToString("D"), ids);
        Assert.Contains(freshRunId.ToString("D"), ids);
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
        var before = await svc.ListRunsAsync(50, substrate: null, CancellationToken.None);
        Assert.Single(before);

        var receipt = await svc.ClearHistoryAsync(CancellationToken.None);
        Assert.True((receipt["cleared_files"]?.GetValue<int>() ?? 0) >= 1);
        Assert.False(File.Exists(path));

        var after = await svc.ListRunsAsync(50, substrate: null, CancellationToken.None);
        Assert.Empty(after);
    }
}
