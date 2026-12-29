using Laplace.Data;
using Npgsql;

namespace Laplace.Endpoints.OpenAICompat.BillingPostgres;

internal sealed class PostgresStripePriceMap : IStripePriceMap
{
    private readonly NpgsqlDataSource _dataSource;

    public PostgresStripePriceMap(NpgsqlDataSource dataSource) => _dataSource = dataSource;

    public async Task<string?> TryGetAsync(string lookupKey, CancellationToken ct)
    {
        await using var cmd = NpgsqlCatalog.Command(_dataSource, "billing.get_stripe_price", lookupKey);
        return (string?)await cmd.ExecuteScalarAsync(ct);
    }

    public async Task<IReadOnlyDictionary<string, string>> ListAsync(CancellationToken ct)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var cmd = NpgsqlCatalog.Command(_dataSource, "billing.list_stripe_prices");
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (!reader.IsDBNull(0) && !reader.IsDBNull(1))
                map[reader.GetString(0)] = reader.GetString(1);
        }
        return map;
    }

    public async Task SetAsync(string lookupKey, string stripePriceId, CancellationToken ct)
    {
        await using var cmd = NpgsqlCatalog.Command(_dataSource, "billing.set_stripe_price", lookupKey, stripePriceId);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
