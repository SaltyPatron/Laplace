using Laplace.Engine.Core;
using Npgsql;

namespace Laplace.Data;

/// <summary>
/// Out-of-transaction maintenance statements (e.g. VACUUM) validated against PostgreSQL catalogs.
/// </summary>
public static class NpgsqlMaintenance
{
    public static async Task<string?> ResolveSubstrateTableAsync(
        NpgsqlDataSource db, string table, CancellationToken ct = default)
    {
        const string sql = SqlCatalog.Maintenance.ResolveSubstrateTable;
        return await NpgsqlRead.ExecuteScalarAsync<string>(db, sql,
            p => p.AddWithValue(table), ct: ct, label: "resolve_substrate_table").ConfigureAwait(false);
    }

    public static async Task<string> VacuumAsync(
        NpgsqlDataSource db,
        string? qualifiedTable,
        bool full,
        bool analyze,
        int timeoutSeconds,
        CancellationToken ct = default)
    {
        await using var cmd = NpgsqlCatalog.VacuumCommand(db, qualifiedTable, full, analyze);
        cmd.CommandTimeout = InstalledOpInvoker.RequestedCommandTimeout(timeoutSeconds);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return cmd.CommandText;
    }
}
