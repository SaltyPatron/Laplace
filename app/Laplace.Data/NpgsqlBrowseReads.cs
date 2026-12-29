using System.Diagnostics;
using Npgsql;
using NpgsqlTypes;

namespace Laplace.Data;

/// <summary>
/// Indexed highway divisions and consensus leaderboard queries.
/// </summary>
public static class NpgsqlBrowseReads
{
    public readonly record struct LeaderboardEntryRow(
        string IdHex,
        string Label,
        short Tier,
        double Confidence,
        double Rating,
        double Deviation,
        long Matches,
        string PartsJson);

    public readonly record struct LeaderboardPage(
        IReadOnlyList<LeaderboardEntryRow> Rows,
        int Offset,
        int Limit,
        string Sort,
        short? Tier,
        long ElapsedUs);

    public readonly record struct HighwayDivisionRow(
        string Division,
        string Description,
        string? BankName,
        long SlotCount,
        string? EntityIdHex,
        string? EntityLabel,
        bool Present,
        long ClaimCount);

    public static Task<LeaderboardPage> LeaderboardAsync(
        NpgsqlConnection conn, int offset, int limit, string sort, short? tier,
        CancellationToken ct, NpgsqlRead.ErrorTranslator? onError = null) =>
        LeaderboardAsync(conn, offset, limit, sort, tier, preferredLang: null, ct, onError);

    public static async Task<LeaderboardPage> LeaderboardAsync(
        NpgsqlConnection conn, int offset, int limit, string sort, short? tier,
        string? preferredLang, CancellationToken ct, NpgsqlRead.ErrorTranslator? onError = null)
    {
        if (tier is < 0)
            throw new ArgumentOutOfRangeException(nameof(tier), tier, "Physicality tier must be >= 0 or null.");
        offset = Math.Max(0, offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        string normalizedSort = sort?.Trim().ToLowerInvariant() switch
        {
            "witnesses" or "matches" => "witnesses",
            _ => "confidence"
        };
        bool sortByMatches = normalizedSort == "witnesses";

        var clock = Stopwatch.StartNew();
        const string sql = """
            SELECT encode(id, 'hex'),
                   coalesce(label, encode(id, 'hex')),
                   tier,
                   confidence,
                   rating,
                   deviation,
                   matches,
                   coalesce(parts_json, '[]')
            FROM public.laplace_leaderboard(NULL::int4[], $2::int4, $1::int4, 1::bigint, 160, $3::text, $4::smallint, $5::boolean)
            """;

        var rows = await NpgsqlRead.ReadRowsAsync(conn, sql, MapLeaderboardRow, p =>
        {
            p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = offset });
            p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = limit });
            p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = string.IsNullOrWhiteSpace(preferredLang) ? DBNull.Value : preferredLang.Trim() });
            p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Smallint, Value = tier.HasValue ? tier.Value : DBNull.Value });
            p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Boolean, Value = sortByMatches });
        }, ct: ct, label: "leaderboard_standing", onError: onError).ConfigureAwait(false);

        clock.Stop();
        return new LeaderboardPage(rows, offset, limit, normalizedSort, tier,
            Math.Max(0, clock.ElapsedTicks * 1_000_000L / Stopwatch.Frequency));
    }

    public static Task<IReadOnlyList<HighwayDivisionRow>> HighwayDivisionsAsync(
        NpgsqlDataSource dataSource, string? division, int limit, int offset,
        CancellationToken ct, NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT division,
                   description,
                   bank_name,
                   slot_count,
                   CASE WHEN entity_id IS NULL THEN NULL ELSE encode(entity_id, 'hex') END,
                   entity_label,
                   present,
                   claim_count
            FROM public.laplace_highway_divisions($1::text, $2::int4, $3::int4, 160)
            """;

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

    private static LeaderboardEntryRow MapLeaderboardRow(NpgsqlDataReader r) =>
        new(
            IdHex: r.GetString(0),
            Label: r.GetString(1),
            Tier: r.GetInt16(2),
            Confidence: r.GetDouble(3),
            Rating: r.GetDouble(4),
            Deviation: r.GetDouble(5),
            Matches: r.GetInt64(6),
            PartsJson: r.GetString(7));
}
