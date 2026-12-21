using Laplace.Engine.Core;
using Npgsql;
using NpgsqlTypes;

namespace Laplace.Data;

public static partial class NpgsqlSubstrateReads
{
    public readonly record struct HeldCodeFileRow(
        string FileIdHex,
        string FilePath,
        string UnitIdHex,
        short UnitTier,
        long MatchedKeys,
        string Snippet)
    {
        public int MatchedKeyCount => System.Numerics.BitOperations.PopCount(unchecked((ulong)MatchedKeys));
    }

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

        const string sql = """
            SELECT public.blake3_send(s.id),
                   coalesce(s.info_bits, 0.0::double precision),
                   coalesce(s.salience, 0.0::double precision)
            FROM public.laplace_salience(
                ARRAY(SELECT public.blake3_from_bytea(x) FROM unnest($1::bytea[]) AS x)
            ) s
            WHERE s.id IS NOT NULL
            """;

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

    public static async Task<IReadOnlyList<HeldCodeFileRow>> SearchCodeFilesAsync(
        NpgsqlDataSource dataSource,
        byte[][] termIds,
        string? pathFilter,
        int limit,
        int offset,
        CancellationToken ct = default,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (termIds.Length == 0 || limit == 0)
            return [];
        if (termIds.Length > MaxFileSearchKeys && termIds.Select(static id => Hash128.FromBytes(id)).Distinct().Count() > MaxFileSearchKeys)
            throw new ArgumentException($"File search supports up to {MaxFileSearchKeys} distinct keys.", nameof(termIds));

        string? trimmedFilter = string.IsNullOrWhiteSpace(pathFilter) ? null : pathFilter.Trim();

        const string sql = """
            SELECT encode(s.file, 'hex'),
                   s.file_path,
                   encode(s.unit, 'hex'),
                   s.unit_tier,
                   s.matched_keys,
                   s.snippet
            FROM public.laplace_search_code($1::bytea[], $2::text, $3::int4, $4::int4) s
            """;

        return await NpgsqlRead.ReadRowsAsync(
            dataSource,
            sql,
            static r => new HeldCodeFileRow(
                FileIdHex: r.GetString(0),
                FilePath: r.GetString(1),
                UnitIdHex: r.GetString(2),
                UnitTier: r.GetInt16(3),
                MatchedKeys: r.GetInt64(4),
                Snippet: r.IsDBNull(5) ? string.Empty : r.GetString(5)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = termIds });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)trimmedFilter ?? DBNull.Value });
                p.AddWithValue(limit);
                p.AddWithValue(offset);
            },
            timeoutSeconds: 30,
            ct: ct,
            label: "search_code_files",
            onError: onError).ConfigureAwait(false);
    }
}
