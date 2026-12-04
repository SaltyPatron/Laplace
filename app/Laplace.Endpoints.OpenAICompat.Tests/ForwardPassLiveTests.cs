using Laplace.Engine.Core;
using Npgsql;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

[Trait("Category", "RequiresNetwork")]
[Trait("Tier", "live")]
public sealed class ForwardPassLiveTests
{
    private const string Prompt = "The opposite of hot is";
    private const string Expected = "cold";

    [SkippableFact]
    public async Task DefaultForwardPass_ReachesWitnessedAnswerThroughTraceAndTextPaths()
    {
        Skip.IfNot(CanReachSeededSubstrate(), "seeded Postgres substrate not reachable");

        using var engineRuntime = new EngineRuntimeService();
        await using var client = new SubstrateClient(null, engineRuntime);
        var productTrace = await client.ForwardTraceAsync(
            Prompt,
            steps: 24,
            maxStride: 5,
            spread: 0.0,
            topK: 10,
            hops: 8,
            fanout: 10,
            ct: CancellationToken.None);
        Assert.NotEmpty(productTrace);
        Assert.All(productTrace, row =>
        {
            Assert.False(string.IsNullOrWhiteSpace(row.RootIdHex));
            Assert.True(row.CandidateCount > 0);
            Assert.True(row.OrderedContextCount > 0);
            Assert.Contains(row.Event, new[] { "route", "emit" });
            if (row.Event == "emit")
                Assert.False(LooksLikeInternalIdentity(row.Entity));
        });
        Assert.Contains(productTrace, row => row.ExactChannelCount > 0);
        Assert.Contains(productTrace, row =>
            row.Event == "emit" && string.Equals(row.Entity.Trim(), Expected, StringComparison.OrdinalIgnoreCase));
    }

    private static bool LooksLikeInternalIdentity(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (value.Length is >= 16 and <= 36
            && value.All(static c => char.IsAsciiHexDigit(c) || c is '.' or '…'))
            return true;
        if (value.Length >= 8 && value[..^2].All(char.IsDigit)
            && value[^2] == '-' && "nvasrNVASR".Contains(value[^1]))
            return true;
        return value.Length > 1 && (value[0] is 'i' or 'I')
            && value[1..].All(char.IsDigit);
    }

    private static bool CanReachSeededSubstrate()
    {
        using var conn = new NpgsqlConnection(LaplaceInstall.PostgresConnectionString());
        conn.Open();
        using var cmd = new NpgsqlCommand("SELECT 1 FROM public.consensus LIMIT 1", conn);
        return cmd.ExecuteScalar() is not null;
    }
}
