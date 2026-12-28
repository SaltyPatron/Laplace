using System.Data;
using Npgsql;
using Xunit;

namespace Laplace.Data.Tests;

[Trait("Tier", "live"), Trait("Category", "RequiresNetwork")]
public sealed class LiveExploreCoverageTests
{
    [SkippableFact]
    public async Task LinkPrefixesAgreeWithIndependentClaimAndContainerEnumeration()
    {
        var connection = Environment.GetEnvironmentVariable("LAPLACE_TEST_CONNINFO");
        Skip.If(string.IsNullOrWhiteSpace(connection), "Supply the live Npgsql test connection.");
        await using var conn = new NpgsqlConnection(connection);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead);
        await using (var readOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY", conn))
            await readOnly.ExecuteNonQueryAsync();

        const string sql = """
            WITH t AS (SELECT laplace_resolve_ref($1) AS id),
            parts AS (SELECT blake3_from_bytea(t.id) AS ref,
                 (SELECT min(tier) FROM physicality WHERE entity=blake3_from_bytea(t.id)) AS floor FROM t)
            SELECT CASE WHEN a.subject_id=t.id THEN a.object_id ELSE a.subject_id END, 0
            FROM t, LATERAL laplace_entity_claims(ARRAY[t.id],0::smallint,-1,false,false,0) a
            WHERE a.subject_id<>a.object_id AND t.id IN (a.subject_id,a.object_id)
            UNION ALL
            SELECT blake3_send(h.entity), 1
            FROM parts, LATERAL laplace_holders(ARRAY[ref],'{}'::blake3[],true,parts.floor,-1::bigint,2::smallint) h
            WHERE NOT h.hub
            """;
        foreach (var subject in new[] { "dog", "king" })
        {
            await using var resolve = new NpgsqlCommand("SELECT laplace_resolve_ref($1)", conn);
            resolve.Parameters.AddWithValue(subject);
            var id = Assert.IsType<byte[]>(await resolve.ExecuteScalarAsync());
            await using var expected = new NpgsqlCommand(sql, conn);
            expected.Parameters.AddWithValue(subject);
            var routes = new List<(int Route, string Id)>();
            await using (var reader = await expected.ExecuteReaderAsync())
                while (await reader.ReadAsync())
                    routes.Add((reader.GetInt32(1), Convert.ToHexStringLower(reader.GetFieldValue<byte[]>(0))));

            var peers = await NpgsqlSubstrateReads.ConceptPeersAsync(conn, id, -1, default);
            var members = await NpgsqlSubstrateReads.ConceptMembersAsync(conn, id, -1, default);
            Assert.True(members.Count > 100 && peers.Count > 100);
            Assert.Equal(routes.Order(), peers.Select(r => ((int)r.Route, r.PeerIdHex)).Order());
            Assert.Contains(peers, r => r.Route == 1 && r.Strength is null);
            Assert.Contains(peers, r => r.Route == 0 && r.Strength is not null);
            foreach (int limit in new[] { 0, 100, 101 })
            {
                Assert.Equal(members.Take(limit), await NpgsqlSubstrateReads.ConceptMembersAsync(conn, id, limit, default));
                Assert.Equal(peers.Take(limit), await NpgsqlSubstrateReads.ConceptPeersAsync(conn, id, limit, default));
            }
        }
        await tx.RollbackAsync();
    }
}
