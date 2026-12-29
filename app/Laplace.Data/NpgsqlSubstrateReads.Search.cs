using Laplace.Engine.Core;
using Npgsql;
using NpgsqlTypes;

namespace Laplace.Data;

public static partial class NpgsqlSubstrateReads
{

    // laplace_search_code returns a bigint mask for its distinct keys.
    public const int MaxFileSearchKeys = sizeof(long) * 8;

    public static Hash128[] FileSearchKeys(string query) =>
        TextDecomposer.CodeSearchKeys(System.Text.Encoding.UTF8.GetBytes(query))
            .Select(static word => word.Id).Where(static id => id != default).Distinct().ToArray();

    public static double FileSearchCoverage(int matched, int requested) =>
        requested > 0 && matched >= 0 && matched <= requested
            ? (double)matched / requested
            : throw new InvalidOperationException("File match mask disagrees with query keys.");

    public static async Task<IReadOnlyDictionary<Hash128, double>> ComputeSalienceAsync(
        NpgsqlDataSource? dataSource,
        IReadOnlyList<Hash128> wordIds,
        CancellationToken ct = default,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        ct.ThrowIfCancellationRequested();
        var result = new Dictionary<Hash128, double>();
        if (dataSource is null || wordIds.Count == 0)
            return result;

        var unique = new List<byte[]>(wordIds.Count);
        var seen = new HashSet<Hash128>();
        foreach (var id in wordIds)
        {
            if (id != default && seen.Add(id))
                unique.Add(id.ToBytes());
        }
        if (unique.Count == 0)
            return result;

        const string sql = SqlCatalog.Search.ComputeSalience;

        var rows = await NpgsqlRead.ReadRowsAsync(
            dataSource,
            sql,
            static r => (
                Id: r.GetFieldValue<byte[]>(0),
                InfoBits: r.GetDouble(1),
                Salience: r.GetDouble(2)),
            p => p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = unique.ToArray() }),
            timeoutSeconds: 30,
            ct: ct,
            label: "compute_salience",
            onError: onError).ConfigureAwait(false);

        foreach (var row in rows)
        {
            if (row.Id is { Length: 16 })
            {
                double weight = row.InfoBits > 0.0 ? row.InfoBits : Math.Max(0.0, row.Salience);
                result[Hash128.FromBytes(row.Id)] = weight;
            }
        }
        return result;
    }

}
