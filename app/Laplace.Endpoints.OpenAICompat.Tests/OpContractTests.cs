using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Laplace.Data;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed class OpContractTests : IClassFixture<GoldenFactory>
{
    private readonly HttpClient _client;

    public OpContractTests(GoldenFactory factory) => _client = factory.CreateClient();

    [Theory]
    [InlineData("ops.substrate_counts", null, LaplaceDataSource.ServingCommandTimeoutSeconds)]
    [InlineData("ops.substrate_counts", 5, 5)]
    [InlineData("ops.substrate_counts", 0, 0)]
    [InlineData("source_status", null, InstalledOpInvoker.DefaultCommandTimeoutSeconds)]
    public async Task ReadTimeoutHonorsTheOperationAndCaller(string name, int? requested, int expected)
    {
        using var response = await _client.PostAsJsonAsync("/v1/op", new
        {
            name,
            max_rows = 20,
            timeout_seconds = requested,
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(expected, json.RootElement.GetProperty("rows")[0].GetProperty("timeout_seconds").GetInt32());
    }

    [Fact]
    public async Task Op_PropagatesExactCallerTimeout()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/op")
        {
            Content = JsonContent.Create(new
            {
                name = "source_status",
                max_rows = 10,
                timeout_seconds = 300,
            }),
        };
        request.Headers.Add("X-Laplace-Tenant", "contract-test");

        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var row = json.RootElement.GetProperty("rows")[0];
        Assert.Equal(300, row.GetProperty("timeout_seconds").GetInt32());
    }

    [Fact]
    public async Task WritableOp_DefaultsToUnboundedCancellableExecution()
    {
        _client.DefaultRequestHeaders.Add(Auth.OperatorAuth.TokenHeader, GoldenFactory.OperatorToken);
        using var response = await _client.PostAsJsonAsync("/v1/op", new
        {
            name = "ops.analyze_substrate",
            max_rows = 1,
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var row = json.RootElement.GetProperty("rows")[0];
        Assert.Equal(0, row.GetProperty("timeout_seconds").GetInt32());
    }

    [Fact]
    public async Task Op_RejectsNegativeTimeoutInsteadOfRewritingIt()
    {
        using var response = await _client.PostAsJsonAsync("/v1/op", new
        {
            name = "source_status",
            timeout_seconds = -1,
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
