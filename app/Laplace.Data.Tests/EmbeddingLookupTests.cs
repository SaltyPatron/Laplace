using Laplace.Engine.Core;
using Npgsql;
using Xunit;

namespace Laplace.Data.Tests;

public sealed class EmbeddingLookupTests
{
    [SkippableFact, Trait("Tier", "live")]
    public async Task NativeFormAndWitnessedNeighborsHonorTheRequest()
    {
        var database = Environment.GetEnvironmentVariable("LAPLACE_TEST_READONLY_DB");
        Skip.If(string.IsNullOrEmpty(database), "Requires the populated read-only substrate.");
        var options = new NpgsqlConnectionStringBuilder(database)
        {
            Options = "-c default_transaction_read_only=on -c statement_timeout=30000"
        };
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync();
        Task<IReadOnlyList<NpgsqlSubstrateReads.EmbeddingLookupRow>> Lookup(
            string target, int limit, bool meaning, params string[] terms) =>
            NpgsqlSubstrateReads.EmbeddingLookupAsync(connection, target, limit, meaning, default,
                constituentTerms: terms);

        var form = Assert.Single(await Lookup("dog", 3, false));
        Assert.Equal(0, form.Kind);
        Assert.Equal(Hash128.Text("dog").ToBytes(), form.EntityId);
        Assert.NotNull(form.X);
        Assert.Equal(form.EntityId, Assert.Single(await Lookup(Convert.ToHexString(form.EntityId!), 0, true)).EntityId);

        var rows = await Lookup("dog", 2, true);
        Assert.Equal(0, rows[0].Kind);
        Assert.Equal(form.EntityId, rows[0].EntityId);
        Assert.Equal(new long[] { 1, 2 }, rows.Skip(1).Select(r => r.Ord));
        Assert.All(rows.Skip(1), r =>
        {
            Assert.Equal(1, r.Kind);
            Assert.True(r.Witnesses > 0);
            Assert.False(string.IsNullOrEmpty(r.Relation));
            Assert.False(string.IsNullOrEmpty(r.ObjectLabel));
            Assert.NotNull(r.EffMu);
        });
        Assert.True(rows[1].EffMu >= rows[2].EffMu);
        string missing = Guid.NewGuid().ToString("N");
        Assert.Empty(await Lookup(missing, 2, true));
        var term = Assert.Single(await Lookup(missing, 1, true, "dog"));
        Assert.Equal(1, term.Kind);
        Assert.True(term.Witnesses > 0);
    }
}
