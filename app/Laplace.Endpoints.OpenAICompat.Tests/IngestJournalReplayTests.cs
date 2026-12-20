using System.Data;
using Laplace.Endpoints.OpenAICompat;
using Npgsql;
using Xunit;
using static Laplace.Endpoints.OpenAICompat.IngestJournalService;

namespace Laplace.Endpoints.OpenAICompat.Tests;

[Trait("Tier", "live")]
[Trait("Category", "RequiresNetwork")]
public sealed class IngestJournalReplayTests
{
    [SkippableFact]
    public async Task ReplayEveryStoredFileReceiptAndRetryWithoutChangingAnyField()
    {
        var source = Environment.GetEnvironmentVariable("LAPLACE_JOURNAL_READ_CONNINFO");
        var target = Environment.GetEnvironmentVariable("LAPLACE_JOURNAL_REPLAY_CONNINFO");
        var schema = Environment.GetEnvironmentVariable("LAPLACE_JOURNAL_SCHEMA");
        Skip.If(string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target) ||
                string.IsNullOrWhiteSpace(schema), "Select the app journal, a separate database without app, and 30_app.sql.");

        await using var input = new NpgsqlConnection(source);
        await using var output = new NpgsqlConnection(target);
        await input.OpenAsync();
        await output.OpenAsync();
        Assert.NotEqual(input.Database, output.Database);
        await using var snapshot = await input.BeginTransactionAsync(IsolationLevel.RepeatableRead);
        await using var tx = await output.BeginTransactionAsync();
        await new NpgsqlCommand("SET TRANSACTION READ ONLY", input, snapshot).ExecuteNonQueryAsync();

        // Creating the schema must fail if app already exists. All target DDL
        // and data are rolled back, including on a failed comparison.
        var ddl = await File.ReadAllTextAsync(schema!);
        int start = ddl.IndexOf("CREATE TABLE IF NOT EXISTS app.ingest_runs (", StringComparison.Ordinal);
        int last = ddl.IndexOf("ON app.ingest_run_files (run_id, status);", StringComparison.Ordinal);
        Assert.True(start >= 0 && last > start);
        var tables = ddl[start..(ddl.IndexOf(';', last) + 1)];
        await using (var create = new NpgsqlCommand("CREATE SCHEMA app; " + tables, output, tx))
            await create.ExecuteNonQueryAsync();

        // Retain real run keys, states and timestamps for the foreign key.
        await using (var parent = new NpgsqlCommand("""
            SELECT array_agg(run_id ORDER BY run_id), array_agg(source_name ORDER BY run_id),
                   array_agg(status ORDER BY run_id), array_agg(started_at ORDER BY run_id)
            FROM app.ingest_runs
            """, input, snapshot))
        await using (var runs = await parent.ExecuteReaderAsync())
        await using (var admit = new NpgsqlCommand("""
            INSERT INTO app.ingest_runs(run_id,source_name,status,started_at)
            SELECT * FROM unnest($1::uuid[],$2::text[],$3::text[],$4::timestamptz[])
            """, output, tx))
        {
            Assert.True(await runs.ReadAsync());
            var ids = runs.GetFieldValue<Guid[]>(0);
            admit.Parameters.AddWithValue(ids);
            admit.Parameters.AddWithValue(runs.GetFieldValue<string[]>(1));
            admit.Parameters.AddWithValue(runs.GetFieldValue<string[]>(2));
            admit.Parameters.AddWithValue(runs.GetFieldValue<DateTime[]>(3));
            Assert.Equal(ids.Length, await admit.ExecuteNonQueryAsync());
        }

        const string read = """
            SELECT run_id, file_label, source_name, file_id, status, started_at, ended_at, bytes,
                   records, entities, physicalities, attestations, error
            FROM app.ingest_run_files ORDER BY run_id, file_label COLLATE "C"
            """;
        await using (var command = new NpgsqlCommand(read, input, snapshot))
        await using (var r = await command.ExecuteReaderAsync())
        {
            var batch = new List<FileState>();
            Assert.True(r.HasRows);
            while (await r.ReadAsync())
            {
                var id = r.GetGuid(0);
                if (batch.Count != 0 && batch[0].RunId != id) await FlushAsync();
                batch.Add(new FileState
                {
                    RunId = id, FileLabel = r.GetString(1), SourceName = r.GetString(2),
                    FileId = r.IsDBNull(3) ? null : r.GetString(3), Status = r.GetString(4),
                    StartedAt = r.GetFieldValue<DateTimeOffset>(5),
                    EndedAt = r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6),
                    Bytes = r.GetInt64(7), Records = r.GetInt64(8), Entities = r.GetInt64(9),
                    Physicalities = r.GetInt64(10), Attestations = r.GetInt64(11),
                    Error = r.IsDBNull(12) ? null : r.GetString(12)
                });
            }
            if (batch.Count != 0) await FlushAsync();

            async Task FlushAsync()
            {
                var run = new RunState { RunId = batch[0].RunId, SourceName = batch[0].SourceName };
                var files = batch.ToArray();
                await IngestJournalFiles.MergeAsync(output, tx, run, files, CancellationToken.None);
                await IngestJournalFiles.MergeAsync(output, tx, run, files, CancellationToken.None);
                batch.Clear();
            }
        }
        await using (var original = new NpgsqlCommand(read, input, snapshot))
        await using (var replay = new NpgsqlCommand(read, output, tx))
        await using (var a = await original.ExecuteReaderAsync())
        await using (var b = await replay.ExecuteReaderAsync())
        {
            while (await a.ReadAsync())
            {
                Assert.True(await b.ReadAsync());
                for (int i = 0; i < a.FieldCount; ++i)
                    Assert.Equal(a.GetValue(i), b.GetValue(i));
            }
            Assert.False(await b.ReadAsync());
        }
        await tx.RollbackAsync();
    }
}
