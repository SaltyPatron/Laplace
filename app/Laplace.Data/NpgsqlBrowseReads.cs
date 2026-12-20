using System.Diagnostics;
using Npgsql;
using NpgsqlTypes;

namespace Laplace.Data;

/// <summary>
/// Indexed entity, case-variant, holder, highway division, and consensus leaderboard queries over
/// <c>public.laplace_browse_entities</c>, <c>public.laplace_named_entities</c>,
/// <c>public.laplace_leaderboard</c>, and <c>public.laplace_highway_divisions</c>.
/// </summary>
public static class NpgsqlBrowseReads
{
    public readonly record struct BrowseEntityRow(
        string IdHex,
        string Label,
        short Tier,
        string Type,
        long Mask,
        string MatchKind,
        double? Rating,
        double? Deviation,
        double? Confidence,
        long Matches,
        long TotalCount);

    public readonly record struct NamedEntityRow(
        string IdHex,
        string Label,
        short Tier,
        string Type,
        string MatchedNameIdHex,
        string MatchKind,
        decimal? Rating,
        decimal? Rd,
        decimal? EffMu,
        long Witnesses,
        long CandidateNames,
        bool CandidateTruncated,
        long MatchedEntities);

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

    public static Task<IReadOnlyList<BrowseEntityRow>> BrowseEntitiesAsync(
        NpgsqlConnection conn,
        short[]? tiers,
        int[]? maskBits,
        string? prefix,
        int limit,
        int offset,
        int maxText = 160,
        CancellationToken ct = default,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        if (limit < 0)
            throw new ArgumentOutOfRangeException(nameof(limit), "limit must be non-negative.");
        if (offset < 0)
            throw new ArgumentOutOfRangeException(nameof(offset), "offset must be non-negative.");
        if (maxText < 0)
            throw new ArgumentOutOfRangeException(nameof(maxText), "maxText must be non-negative.");

        const string sql = """
            SELECT encode(id, 'hex'),
                   coalesce(label, encode(id, 'hex')),
                   tier,
                   mask,
                   match_kind,
                   rating,
                   deviation,
                   confidence,
                   matches,
                   total_count
            FROM public.laplace_browse_entities($1::smallint[], $2::int4[], $3::text, $4::int4, $5::int4, $6::int4)
            """;

        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r =>
            {
                short tier = r.GetInt16(2);
                string kind = tier switch { 0 => "unicode", 1 => "word", _ => "composition" };
                return new BrowseEntityRow(
                    IdHex: r.GetString(0),
                    Label: r.GetString(1),
                    Tier: tier,
                    Type: kind,
                    Mask: r.GetInt64(3),
                    MatchKind: r.GetString(4),
                    Rating: r.IsDBNull(5) ? null : r.GetDouble(5),
                    Deviation: r.IsDBNull(6) ? null : r.GetDouble(6),
                    Confidence: r.IsDBNull(7) ? null : r.GetDouble(7),
                    Matches: r.GetInt64(8),
                    TotalCount: r.GetInt64(9));
            },
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Smallint, Value = (object?)tiers ?? DBNull.Value });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Integer, Value = (object?)maskBits ?? DBNull.Value });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = string.IsNullOrEmpty(prefix) ? DBNull.Value : prefix });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = limit });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = offset });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = maxText });
            }, ct: ct, label: "browse_entities", onError: onError);
    }

    public static Task<IReadOnlyList<NamedEntityRow>> NamedEntitiesAsync(
        NpgsqlConnection conn, byte[][] memberIds, byte[] exactRootId,
        int offset, int limit, int candidateCapacity, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null) =>
        NamedEntitiesAsync(conn, memberIds, exactRootId, [], discover: true, offset, limit, candidateCapacity, ct, onError);

    public static Task<IReadOnlyList<NamedEntityRow>> NamedEntitiesAsync(
        NpgsqlConnection conn, byte[][] memberIds, byte[] exactRootId, byte[][] variantRootIds,
        bool discover, int offset, int limit, int candidateCapacity, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(candidateCapacity);
        const string sql = """
            SELECT encode(id, 'hex'),
                   coalesce(label, encode(id, 'hex')),
                   tier,
                   coalesce(category, CASE WHEN tier = 0 THEN 'unicode' WHEN tier = 1 THEN 'word' ELSE 'composition' END),
                   encode(matched_id, 'hex'),
                   match_kind,
                   rating::numeric,
                   deviation::numeric,
                   confidence::numeric,
                   matches,
                   total_count,
                   truncated,
                   total_count
            FROM public.laplace_named_entities($1::bytea[], $2::bytea, $3::bytea[], $7::boolean, $4::int4, $5::int4, $6::int4, 160)
            """;

        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new NamedEntityRow(
                IdHex: r.GetString(0),
                Label: r.GetString(1),
                Tier: r.GetInt16(2),
                Type: r.GetString(3),
                MatchedNameIdHex: r.GetString(4),
                MatchKind: r.GetString(5),
                Rating: r.IsDBNull(6) ? null : r.GetDecimal(6),
                Rd: r.IsDBNull(7) ? null : r.GetDecimal(7),
                EffMu: r.IsDBNull(8) ? null : r.GetDecimal(8),
                Witnesses: r.GetInt64(9),
                CandidateNames: r.GetInt64(10),
                CandidateTruncated: r.GetBoolean(11),
                MatchedEntities: r.GetInt64(12)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = memberIds });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = exactRootId });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = variantRootIds });
                p.AddWithValue(offset);
                p.AddWithValue(limit);
                p.AddWithValue(candidateCapacity);
                p.AddWithValue(discover);
            }, ct: ct, label: "named_entities_search", onError: onError);
    }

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
