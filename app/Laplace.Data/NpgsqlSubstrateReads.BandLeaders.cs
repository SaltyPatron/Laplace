using Laplace.Engine.Core;
using Npgsql;
using NpgsqlTypes;

namespace Laplace.Data;

public static partial class NpgsqlSubstrateReads
{
    public readonly record struct NamedClaimLeaderRow(
        int Band, string BandName, string? ClaimId, string? Parts,
        double? Confidence, long? Witnesses, string? Trajectory);

    public static Task<IReadOnlyList<NamedClaimLeaderRow>> ClaimLeadersNamedAsync(
        NpgsqlDataSource dataSource, int[] bands, int perBand, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null) =>
        ClaimLeadersNamedAsync(dataSource, bands, perBand, null, ct, onError);

    public static Task<IReadOnlyList<NamedClaimLeaderRow>> ClaimLeadersNamedAsync(
        NpgsqlDataSource dataSource, int[] bands, int perBand, string? preferredLang, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        if (bands is null || bands.Length == 0)
            throw new ArgumentException("At least one band (0..5) must be requested.", nameof(bands));
        foreach (var b in bands)
        {
            if (b is < 0 or > 5)
                throw new ArgumentException($"Unknown relation band {b}. Valid bands are 0..5.", nameof(bands));
        }
        if (perBand <= 0)
            throw new ArgumentOutOfRangeException(nameof(perBand), "perBand must be positive.");

        return NpgsqlRead.ReadRowsAsync(dataSource, SqlCatalog.Get("leaders.native_named"),
            static r => new NamedClaimLeaderRow(
                r.GetInt32(0), r.GetString(1),
                r.IsDBNull(2) ? null : r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.IsDBNull(4) ? null : r.GetDouble(4),
                r.IsDBNull(5) ? null : r.GetInt64(5),
                r.IsDBNull(6) ? null : r.GetString(6)),
            p =>
            {
                p.Add("bands", NpgsqlDbType.Array | NpgsqlDbType.Integer).Value = bands;
                p.Add("per", NpgsqlDbType.Integer).Value = perBand;
                p.Add("lang", NpgsqlDbType.Text).Value = string.IsNullOrWhiteSpace(preferredLang) ? DBNull.Value : preferredLang.Trim();
            }, ct: ct, onError: onError);
    }
}
