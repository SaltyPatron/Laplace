using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed class QueryBatchTests(GoldenFactory factory) : IClassFixture<GoldenFactory>
{
    [Fact]
    public async Task ExactOrderedReferencesIncludeRepeatedContext()
    {
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/v1/query", new
        {
            shape = "complete", topic = " King ", context = new[] { "a", "a", " 片 " }, limit = 9
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var substrate = Assert.IsType<FakeSubstrateClient>(factory.Services.GetRequiredService<ISubstrateClient>());
        Assert.Equal(new[] { " King ", "a", "a", " 片 " }, substrate.LastReferences);
    }

    [Fact]
    public async Task MissingContextIsReported()
    {
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/v1/query", new
        {
            shape = "complete", topic = "whale", context = new[] { "a", "unknown-word" }
        });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("describe", 2)]
    [InlineData("path", 2)]
    [InlineData("walk", -1)]
    public async Task RejectsUnusedControlsMissingOperandsAndInvalidCounts(string shape, int depth)
    {
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/v1/query", new { shape, topic = "whale", depth });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
