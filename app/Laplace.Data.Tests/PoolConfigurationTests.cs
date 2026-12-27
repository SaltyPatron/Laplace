using Laplace.Engine.Core;
using Npgsql;
using Xunit;

namespace Laplace.Data.Tests;

[CollectionDefinition(nameof(PoolConfigurationTests), DisableParallelization = true)]
public sealed class PoolConfigurationCollection { }

[Collection(nameof(PoolConfigurationTests))]
public sealed class PoolConfigurationTests : IDisposable
{
    private const string Setting = "LAPLACE_DB_POOL_SIZE";
    private const string Basis = "Host=localhost;Database=laplace";
    private readonly string? _original = Environment.GetEnvironmentVariable(Setting);
    private readonly string _file = Path.GetTempFileName();

    public void Dispose()
    {
        LaplaceConfiguration.SelectExplicitConfig(null);
        Environment.SetEnvironmentVariable(Setting, _original);
        File.Delete(_file);
    }

    private void Select(string database)
    {
        File.WriteAllText(_file, $$"""{"schema":"laplace.config/v1","database":{{database}}}""");
        LaplaceConfiguration.SelectExplicitConfig(_file);
    }

    [Theory]
    [InlineData(SubstrateAccess.Serving)]
    [InlineData(SubstrateAccess.Ingest)]
    public void ConnectionThenSelectedProfileThenEnvironment(SubstrateAccess access)
    {
        Environment.SetEnvironmentVariable(Setting, "49");
        Select("{}");
        using var fromEnvironment = LaplaceDataSource.Create(access, Basis);
        Assert.Equal(49, new NpgsqlConnectionStringBuilder(fromEnvironment.ConnectionString).MaxPoolSize);
        Select("""{"pool_size":37}""");
        using var fromProfile = LaplaceDataSource.Create(access, Basis);
        Assert.Equal(37, new NpgsqlConnectionStringBuilder(fromProfile.ConnectionString).MaxPoolSize);
        using var fromConnection = LaplaceDataSource.Create(access, Basis + ";Maximum Pool Size=21");
        Assert.Equal(21, new NpgsqlConnectionStringBuilder(fromConnection.ConnectionString).MaxPoolSize);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("2147483648")]
    [InlineData("3.5")]
    [InlineData("\"3\"")]
    public void InvalidLimitsAreNotAutomatic(string invalid)
    {
        Environment.SetEnvironmentVariable(Setting, invalid);
        Select("{}");
        Assert.Throws<InvalidDataException>(() =>
            LaplaceDataSource.ConnectionStringFor(SubstrateAccess.Serving, Basis));
        Assert.Throws<InvalidDataException>(() => Select("{\"pool_size\":" + invalid + "}"));
    }

    [SkippableFact, Trait("Tier", "live"), Trait("Category", "RequiresNetwork")]
    public async Task ServingPoolLeasesDistinctBackendsThroughConfiguredWidth()
    {
        var connection = Environment.GetEnvironmentVariable("LAPLACE_TEST_CONNINFO");
        Skip.If(string.IsNullOrWhiteSpace(connection), "Supply the live Npgsql test connection.");
        var basis = new NpgsqlConnectionStringBuilder(connection);
        basis.Remove("Maximum Pool Size");
        basis.Remove("Minimum Pool Size");
        Select("""{"pool_size":20}""");
        await using var pool = LaplaceDataSource.CreateReadOnly(basis.ConnectionString);
        const int width = 20;
        Assert.Equal(width, new NpgsqlConnectionStringBuilder(pool.ConnectionString).MaxPoolSize);
        var leases = new List<NpgsqlConnection>();
        try
        {
            for (var i = 0; i < width; i++)
                leases.Add(await pool.OpenConnectionAsync());
            Assert.Equal(width, leases.Select(c => c.ProcessID).Distinct().Count());
            var released = leases[^1];
            var pid = released.ProcessID;
            await released.DisposeAsync();
            leases.RemoveAt(width - 1);
            await using var reused = await pool.OpenConnectionAsync();
            Assert.Equal(pid, reused.ProcessID);
        }
        finally
        {
            foreach (var lease in leases)
                await lease.DisposeAsync();
        }
    }
}
