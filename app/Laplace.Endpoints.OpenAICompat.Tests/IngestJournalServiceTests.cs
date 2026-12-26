using Laplace.Endpoints.OpenAICompat;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

[CollectionDefinition("IngestJournalEnv", DisableParallelization = true)]
public sealed class IngestJournalEnvCollection;

[Collection("IngestJournalEnv")]
public sealed class IngestJournalServiceTests
{
    [SkippableFact]
    [Trait("Tier", "live")]
    [Trait("Category", "RequiresNetwork")]
    public async Task LiveJournal_PreservesEveryRunAndTheLargestFileListing()
    {
        var connection = Environment.GetEnvironmentVariable("LAPLACE_JOURNAL_READ_CONNINFO");
        Skip.If(string.IsNullOrWhiteSpace(connection), "Select a populated app journal for readback.");
        await using var ds = NpgsqlDataSource.Create(connection!);
        await using var provider = new ServiceCollection()
            .AddKeyedSingleton(AppComposition.ApplicationDatabaseKey, ds).BuildServiceProvider();
        var reader = new IngestJournalService(provider, NullLogger<IngestJournalService>.Instance);
        using var snapshot = new System.Transactions.TransactionScope(System.Transactions.TransactionScopeOption.RequiresNew,
            new System.Transactions.TransactionOptions { IsolationLevel = System.Transactions.IsolationLevel.RepeatableRead },
            System.Transactions.TransactionScopeAsyncFlowOption.Enabled);
        var runs = await reader.ListRunsAsync(int.MaxValue, null, CancellationToken.None, kind: "all");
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
    public void ComputePhaseRates_ReportsDecomposeAndLoadSeparately()
    {
        var (decMbPerS, loadRowsPerS) = IngestJournalService.ComputePhaseRates(
            bytesDone: 50_000_000,
            entities: 100_000,
            physicalities: 100_000,
            decomposeMs: 2_000,
            copyMs: 4_000);

        Assert.Equal(25.0, decMbPerS);
        Assert.Equal(50_000.0, loadRowsPerS);
    }

    [Fact]
    public void BuildRunJson_EmitsStructuredPhasesCampaignAndTraceFields()
    {
        var runId = Guid.NewGuid().ToString("D");
        var parentId = Guid.NewGuid().ToString("D");
        var now = DateTimeOffset.UtcNow;
        var row = IngestJournalService.BuildRunJson(
            runId: runId,
            parentRunId: parentId,
            runKind: "recipe",
            targetLabel: null,
            traceId: "4bf92f3577b34da6a3ce929d0e0e4736",
            sourceName: "open-english-wordnet",
            sourceId: "0123456789abcdef0123456789abcdef",
            host: "hart-desktop",
            pid: 1234,
            status: "completed",
            phase: "complete",
            startedAt: now.AddSeconds(-10),
            endedAt: now,
            filesDone: 1,
            filesTotal: 1,
            bytesDone: 10_000_000,
            bytesTotal: 10_000_000,
            entities: 50_000,
            physicalities: 50_000,
            attestations: 25_000,
            attestationsMeasured: true,
            recordsDone: 12_000,
            claimsStaged: 25_000,
            compositionsTotal: 80_000,
            compositionsReused: 30_000,
            presenceRounds: 4,
            presenceCalls: 8,
            presenceIds: 80_000,
            cachedRoots: 10_000,
            decomposeMs: 1_000,
            verifyMs: 250,
            dedupMs: 500,
            copyMs: 2_000,
            publishMs: 1_500,
            ginMs: 300,
            elapsedMs: 5_550,
            error: null);

        Assert.Equal(parentId, row["parent_run_id"]?.GetValue<string>());
        Assert.Equal("recipe", row["run_kind"]?.GetValue<string>());
        Assert.Equal("4bf92f3577b34da6a3ce929d0e0e4736", row["trace_id"]?.GetValue<string>());
        Assert.Equal(10.0, row["decompose_mb_per_s"]?.GetValue<double>());
        Assert.Equal(50_000.0, row["load_rows_per_s"]?.GetValue<double>());
        Assert.Equal(300L, row["gin_ms"]?.GetValue<long>());
    }

    [Fact]
    public async Task ListRunsAsync_FailsLoudWhenAppJournalDataSourceMissing()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        var svc = new IngestJournalService(provider, NullLogger<IngestJournalService>.Instance);

        await Assert.ThrowsAsync<IngestJournalUnavailableException>(
            () => svc.ListRunsAsync(25, substrate: null, CancellationToken.None));
    }

    [Fact]
    public void TryResolveJournalLibpqConnInfo_ConvertsAppDbToLibpqAndRespectsExplicitOverride()
    {
        string? prevJournal = Environment.GetEnvironmentVariable("LAPLACE_JOURNAL_CONNINFO");
        string? prevApp = Environment.GetEnvironmentVariable("LAPLACE_APP_DB");
        string? prevRuntime = Environment.GetEnvironmentVariable("LAPLACE_APP_RUNTIME_DB");
        try
        {
            Environment.SetEnvironmentVariable("LAPLACE_JOURNAL_CONNINFO", null);
            Environment.SetEnvironmentVariable("LAPLACE_APP_DB",
                "Host=127.0.0.1;Port=5432;Database=laplace-app;Username=laplace_staging_app;SSL Mode=VerifyFull;Root Certificate=/etc/laplace/postgres-runtime.crt");
            Environment.SetEnvironmentVariable("LAPLACE_APP_RUNTIME_DB", null);

            var libpq = Laplace.Engine.Core.LaplaceEngineRuntime.TryResolveJournalLibpqConnInfo();
            Assert.NotNull(libpq);
            Assert.Contains("host=127.0.0.1", libpq);
            Assert.Contains("dbname=laplace-app", libpq);
            Assert.Contains("user=laplace_staging_app", libpq);
            Assert.Contains("sslmode=verify-full", libpq);
            Assert.Contains("sslrootcert=/etc/laplace/postgres-runtime.crt", libpq);

            Environment.SetEnvironmentVariable("LAPLACE_APP_DB", null);
            Environment.SetEnvironmentVariable("LAPLACE_APP_RUNTIME_DB",
                "Host=127.0.0.1;Port=5432;Database=laplace-app;Username=laplace_runtime_app;SSL Mode=Require");
            var fromRuntime = Laplace.Engine.Core.LaplaceEngineRuntime.TryResolveJournalLibpqConnInfo();
            Assert.NotNull(fromRuntime);
            Assert.Contains("user=laplace_runtime_app", fromRuntime);
            Assert.Contains("sslmode=require", fromRuntime);

            Environment.SetEnvironmentVariable("LAPLACE_JOURNAL_CONNINFO", "host=/tmp dbname=custom-journal user=custom");
            Assert.Equal("host=/tmp dbname=custom-journal user=custom",
                Laplace.Engine.Core.LaplaceEngineRuntime.TryResolveJournalLibpqConnInfo());
        }
        finally
        {
            Environment.SetEnvironmentVariable("LAPLACE_JOURNAL_CONNINFO", prevJournal);
            Environment.SetEnvironmentVariable("LAPLACE_APP_DB", prevApp);
            Environment.SetEnvironmentVariable("LAPLACE_APP_RUNTIME_DB", prevRuntime);
        }
    }
}
