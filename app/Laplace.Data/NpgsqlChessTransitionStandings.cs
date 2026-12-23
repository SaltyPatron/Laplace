using Laplace.Engine.Core;
using Npgsql;
using NpgsqlTypes;

namespace Laplace.Data;

/// <summary>
/// Standing of chess continuations from game-altitude trajectories via <c>public.laplace_chess_continuations</c>
/// with fallback support for direct transition claim standings via <c>public.laplace_standings</c>.
/// </summary>
public static class NpgsqlChessTransitionStandings
{
    public readonly record struct Row(double Confidence, double Deviation, long Matches);

    public static Dictionary<Hash128, Row> Read(NpgsqlDataSource dataSource, IReadOnlyCollection<Hash128> claims)
    {
        var map = new Dictionary<Hash128, Row>(claims.Count);
        if (claims.Count == 0) return map;
        using var conn = dataSource.OpenConnection();
        using var cmd = NpgsqlCatalog.Command(conn, null, SqlCatalog.Get("chess.transition_standings"),
            parameters => AddIds(parameters, claims));
        cmd.Prepare();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            map[Hash128.FromBytes((byte[])reader[0])] = new Row(reader.GetDouble(1), reader.GetDouble(2), reader.GetInt64(3));
        return map;
    }

    public static Dictionary<Hash128, Row> Read(
        NpgsqlDataSource dataSource,
        Hash128 parentPos,
        IReadOnlyList<Hash128> childPositions,
        IReadOnlyList<Hash128> claims,
        bool whiteToMove)
    {
        var map = new Dictionary<Hash128, Row>(claims.Count);
        if (childPositions.Count != claims.Count)
            throw new ArgumentException("Each move must have a child position and claim.", nameof(childPositions));
        if (claims.Count == 0) return map;
        using var conn = dataSource.OpenConnection();

        if (parentPos != Hash128.Zero)
        {
            var rawChildren = new byte[childPositions.Count][];
            for (int i = 0; i < childPositions.Count; i++)
                rawChildren[i] = childPositions[i].ToBytes();

            using var contCmd = NpgsqlCatalog.Command(conn, null, SqlCatalog.Get("chess.continuations"), parameters =>
            {
                parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = parentPos.ToBytes() });
                parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = rawChildren });
                // Request every rated trajectory. No posting prefix defines a standing.
                parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = DBNull.Value });
            });
            using var contReader = contCmd.ExecuteReader();
            var byChild = new Dictionary<Hash128, Row>(childPositions.Count);
            while (contReader.Read())
            {
                var childId = Hash128.FromBytes((byte[])contReader[0]);
                double whiteRating = contReader.GetDouble(1);
                double deviation = contReader.GetDouble(2);
                long games = contReader.GetInt64(3);
                double sideRating = whiteToMove ? whiteRating : 3000.0 - whiteRating;
                byChild[childId] = new Row(sideRating - 2.0 * deviation, deviation, games);
            }
            for (int i = 0; i < childPositions.Count; i++)
            {
                if (claims[i] != Hash128.Zero && byChild.TryGetValue(childPositions[i], out var row))
                    map[claims[i]] = row;
            }
        }

        var missing = new List<Hash128>();
        foreach (var c in claims)
        {
            if (c != Hash128.Zero && !map.ContainsKey(c))
                missing.Add(c);
        }
        if (missing.Count > 0)
        {
            using var cmd = NpgsqlCatalog.Command(conn, null, SqlCatalog.Get("chess.transition_standings"),
                parameters => AddIds(parameters, missing));
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                map[Hash128.FromBytes((byte[])reader[0])] = new Row(reader.GetDouble(1), reader.GetDouble(2), reader.GetInt64(3));
        }

        return map;
    }

    public static async Task<Dictionary<Hash128, Row>> ReadAsync(
        NpgsqlDataSource dataSource, IReadOnlyCollection<Hash128> claims, CancellationToken ct = default)
    {
        var map = new Dictionary<Hash128, Row>(claims.Count);
        if (claims.Count == 0) return map;
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = NpgsqlCatalog.Command(conn, null, SqlCatalog.Get("chess.transition_standings"),
            parameters => AddIds(parameters, claims));
        await cmd.PrepareAsync(ct).ConfigureAwait(false);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            map[Hash128.FromBytes((byte[])reader[0])] = new Row(reader.GetDouble(1), reader.GetDouble(2), reader.GetInt64(3));
        return map;
    }

    public static async Task<Dictionary<Hash128, Row>> ReadAsync(
        NpgsqlDataSource dataSource,
        Hash128 parentPos,
        IReadOnlyList<Hash128> childPositions,
        IReadOnlyList<Hash128> claims,
        bool whiteToMove,
        CancellationToken ct = default)
    {
        var map = new Dictionary<Hash128, Row>(claims.Count);
        if (claims.Count == 0 || childPositions.Count != claims.Count) return map;
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);

        if (parentPos != Hash128.Zero)
        {
            var rawChildren = new byte[childPositions.Count][];
            for (int i = 0; i < childPositions.Count; i++)
                rawChildren[i] = childPositions[i].ToBytes();

            await using (var contCmd = NpgsqlCatalog.Command(conn, null, SqlCatalog.Get("chess.continuations"), parameters =>
            {
                parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = parentPos.ToBytes() });
                parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = rawChildren });
                // Request every rated trajectory. No posting prefix defines a standing.
                parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = DBNull.Value });
            }))
            {
                await using var contReader = await contCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                var byChild = new Dictionary<Hash128, Row>(childPositions.Count);
                while (await contReader.ReadAsync(ct).ConfigureAwait(false))
                {
                    var childId = Hash128.FromBytes((byte[])contReader[0]);
                    double whiteRating = contReader.GetDouble(1);
                    double deviation = contReader.GetDouble(2);
                    long games = contReader.GetInt64(3);
                    double sideRating = whiteToMove ? whiteRating : 3000.0 - whiteRating;
                    byChild[childId] = new Row(sideRating - 2.0 * deviation, deviation, games);
                }
                for (int i = 0; i < childPositions.Count; i++)
                {
                    if (claims[i] != Hash128.Zero && byChild.TryGetValue(childPositions[i], out var row))
                        map[claims[i]] = row;
                }
            }
        }

        var missing = new List<Hash128>();
        foreach (var c in claims)
        {
            if (c != Hash128.Zero && !map.ContainsKey(c))
                missing.Add(c);
        }
        if (missing.Count > 0)
        {
            await using var cmd = NpgsqlCatalog.Command(conn, null, SqlCatalog.Get("chess.transition_standings"),
                parameters => AddIds(parameters, missing));
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                map[Hash128.FromBytes((byte[])reader[0])] = new Row(reader.GetDouble(1), reader.GetDouble(2), reader.GetInt64(3));
        }

        return map;
    }

    private static void AddIds(NpgsqlParameterCollection parameters, IReadOnlyCollection<Hash128> claims)
    {
        var raw = new byte[claims.Count][];
        int i = 0;
        foreach (var id in claims) raw[i++] = id.ToBytes();
        parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = raw });
    }
}
