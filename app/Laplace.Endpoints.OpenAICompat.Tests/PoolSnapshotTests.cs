using Npgsql;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed class PoolSnapshotTests
{
    [Fact]
    public void PoolSnapshotReadsIdleCapacityWithoutConnecting()
    {
        using var pool = NpgsqlDataSource.Create("Host=localhost;Username=pool_test;Maximum Pool Size=47;Password=never_return_this");
        var snapshot = PoolSnapshot.Read();
        Assert.Contains(snapshot, row => row.Maximum == 47 && row.Used == 0 && row.Idle == 0);
        Assert.DoesNotContain("never_return_this", System.Text.Json.JsonSerializer.Serialize(snapshot));
    }
}
