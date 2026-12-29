using Laplace.Engine.Core;
using Npgsql;
using NpgsqlTypes;

namespace Laplace.Data;

/// <summary>
/// Indexed highway division queries.
/// </summary>
public static class NpgsqlBrowseReads
{
    public readonly record struct HighwayDivisionRow(
        string Division,
        string Description,
        string? BankName,
        long SlotCount,
        string? EntityIdHex,
        string? EntityLabel,
        bool Present,
        long ClaimCount);


    public static Task<IReadOnlyList<HighwayDivisionRow>> HighwayDivisionsAsync(
        NpgsqlDataSource dataSource, string? division, int limit, int offset,
        CancellationToken ct, NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = SqlCatalog.BrowseReads.HighwayDivisions;

        return NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new HighwayDivisionRow(
                Division: r.GetString(0),
                Description: r.GetString(1),
                BankName: r.IsDBNull(2) ? null : r.GetString(2),
                SlotCount: r.GetInt64(3),
                EntityIdHex: r.IsDBNull(4) ? null : r.GetString(4),
                EntityLabel: r.IsDBNull(5) ? null : r.GetString(5),
                Present: r.GetBoolean(6),
                ClaimCount: r.GetInt64(7)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = string.IsNullOrWhiteSpace(division) ? DBNull.Value : division.Trim() });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = limit });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = Math.Max(0, offset) });
            }, ct: ct, label: "highway_divisions", onError: onError);
    }

}
