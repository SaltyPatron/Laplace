using Laplace.Engine.Core;
using Npgsql;
using NpgsqlTypes;

namespace Laplace.Endpoints.OpenAICompat;

internal static class IngestJournalFiles
{
    // The caller owns the run and transaction. One typed set per snapshot,
    // with the same ordinal in every column, including nullable fields.
    internal static async Task MergeAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        IngestJournalService.RunState run, IngestJournalService.FileState[] files, CancellationToken ct)
    {
        int n = files.Length;
        if (n == 0) return;
        var labels = new string[n];
        var sources = new string[n];
        var ids = new string?[n];
        var statuses = new string[n];
        var started = new DateTime[n];
        var ended = new DateTime?[n];
        var bytes = new long[n];
        var records = new long[n];
        var entities = new long[n];
        var physicalities = new long[n];
        var attestations = new long[n];
        var errors = new string?[n];
        for (int i = 0; i < n; ++i)
        {
            var f = files[i];
            if (f.RunId != run.RunId) throw new InvalidOperationException("File receipt belongs to a different run.");
            labels[i] = f.FileLabel;
            sources[i] = string.IsNullOrWhiteSpace(f.SourceName) ? run.SourceName : f.SourceName;
            ids[i] = f.FileId;
            statuses[i] = f.Status;
            started[i] = f.StartedAt.UtcDateTime;
            ended[i] = f.EndedAt?.UtcDateTime;
            bytes[i] = f.Bytes;
            records[i] = f.Records;
            entities[i] = f.Entities;
            physicalities[i] = f.Physicalities;
            attestations[i] = f.Attestations;
            errors[i] = f.Error;
        }

        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = SqlCatalog.IngestJournalFiles.Merge;
        cmd.Parameters.AddWithValue(run.RunId);
        cmd.Parameters.AddWithValue(labels);
        cmd.Parameters.AddWithValue(sources);
        cmd.Parameters.AddWithValue(ids);
        cmd.Parameters.AddWithValue(statuses);
        const NpgsqlDbType times = NpgsqlDbType.Array | NpgsqlDbType.TimestampTz;
        cmd.Parameters.AddWithValue(times, started);
        cmd.Parameters.AddWithValue(times, ended);
        cmd.Parameters.AddWithValue(bytes);
        cmd.Parameters.AddWithValue(records);
        cmd.Parameters.AddWithValue(entities);
        cmd.Parameters.AddWithValue(physicalities);
        cmd.Parameters.AddWithValue(attestations);
        cmd.Parameters.AddWithValue(errors);
        if (await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != n)
            throw new InvalidOperationException("Incomplete file receipt merge. The run must be retried.");
    }
}
