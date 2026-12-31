using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed partial class GoldenShapeTests
{
    [Fact]
    public async Task Arena_BothReadOnlyTurnsAndResultPreserveThePrompt()
    {
        const string prompt = "\t  片  King \r\n";
        var turns = Assert.IsType<RecordingConversationTurns>(_factory.Services.GetRequiredService<IConversationTurns>());
        int before = turns.Requests.Count;
        using var response = await _client.PostAsJsonAsync("/v1/arena/blind-matchup",
            new { prompt, firmware_a = "deductive", firmware_b = "constructive" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var requests = turns.Requests.Skip(before).ToArray();
        Assert.Equal(2, requests.Length);
        Assert.All(requests, r => { Assert.True(r.ReadOnly); Assert.Equal(prompt, r.Prompt); });
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(prompt, json.RootElement.GetProperty("prompt").GetString());
    }

    [Fact]
    public async Task Explain_PreservesPromptAtTheSubstrateBoundaryAndInTheReport()
    {
        const string prompt = "\t  片  e\u0301\r\n\u00a0";
        var quote = await ApproveQuoteAsync("explain.trace", "trace-identity", "evt_trace_identity");
        using var response = await PostWithQuoteAsync("/v1/explain/report", new { prompt, depth = 2, beam = 4 }, quote);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var substrate = Assert.IsType<FakeSubstrateClient>(_factory.Services.GetRequiredService<ISubstrateClient>());
        Assert.Equal(prompt, substrate.LastForwardPrompt);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(prompt, json.RootElement.GetProperty("prompt").GetString());
    }

    [Fact]
    public async Task Embeddings_SingleInputPreservesTrailingNewline()
    {
        const string input = "  King\r\n";
        var quote = await ApproveQuoteAsync("embeddings", "embed-single-identity", "evt_embed_single_identity");
        using var response = await PostWithQuoteAsync("/v1/embeddings", new { model = "laplace-embed-form-001", input }, quote);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(input, json.RootElement.GetProperty("data")[0].GetProperty("laplace").GetProperty("input").GetString());
    }

    [Fact]
    public async Task Explore_PreservesLiteralReferencesAcrossSingleAndPairLookups()
    {
        const string x = " 片 ";
        const string y = "片";
        var substrate = Assert.IsType<FakeSubstrateClient>(_factory.Services.GetRequiredService<ISubstrateClient>());
        using var resolve = await _client.GetAsync("/v1/explore/resolve?reference=" + Uri.EscapeDataString(x));
        Assert.Equal(HttpStatusCode.OK, resolve.StatusCode);
        Assert.Equal(x, substrate.LastResolveReference);
        using var shape = await _client.GetAsync("/v1/explore/shape?x=" + Uri.EscapeDataString(x) + "&y=" + Uri.EscapeDataString(y));
        Assert.Equal(HttpStatusCode.OK, shape.StatusCode);
        using var json = JsonDocument.Parse(await shape.Content.ReadAsStringAsync());
        Assert.Equal(x, json.RootElement.GetProperty("x").GetProperty("reference").GetString());
        Assert.Equal(y, json.RootElement.GetProperty("y").GetProperty("reference").GetString());
    }

    [Fact]
    public async Task Evidence_UsesTheExactRouteTarget()
    {
        const string target = " 片 ";
        using var response = await _client.GetAsync("/v1/evidence/" + Uri.EscapeDataString(target));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var substrate = Assert.IsType<FakeSubstrateClient>(_factory.Services.GetRequiredService<ISubstrateClient>());
        Assert.Equal(target, substrate.LastEvidenceTarget);
    }

    [Fact]
    public async Task Embeddings_PreserveSeparatorsRepetitionAndPosition()
    {
        string[] input = ["\t片 ", "片", " 片\r\n", "\t片 "];
        var quote = await ApproveQuoteAsync("embeddings", "embed-identity", "evt_embed_identity");
        using var response = await PostWithQuoteAsync("/v1/embeddings", new { model = "laplace-embed-form-001", input }, quote);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = json.RootElement.GetProperty("data");
        Assert.Equal(input.Length, data.GetArrayLength());
        for (int i = 0; i < input.Length; ++i)
        {
            Assert.Equal(i, data[i].GetProperty("index").GetInt32());
            Assert.Equal(input[i], data[i].GetProperty("laplace").GetProperty("input").GetString());
        }
    }

    [Theory]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("\"  \\t\"")]
    public async Task Embeddings_RejectInvalidMembersBeforeBilling(string invalid)
    {
        using var doc = JsonDocument.Parse("[\"first\"," + invalid + ",\"third\"]");
        using var response = await _client.PostAsJsonAsync("/v1/embeddings",
            new { model = "laplace-embed-form-001", input = doc.RootElement });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("input[1]", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"text\":\"  \"}")]
    public async Task Rerank_RejectInvalidMembersBeforeBilling(string invalid)
    {
        using var doc = JsonDocument.Parse("[\"first\"," + invalid + ",{\"text\":\"third\"}]");
        using var response = await _client.PostAsJsonAsync("/v1/rerank", new { query = "first", documents = doc.RootElement });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("documents[1]", await response.Content.ReadAsStringAsync());
    }
}
