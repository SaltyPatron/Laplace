using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed partial class GoldenShapeTests
{
    private async Task<string> InitializeMcpAsync(string workspace)
    {
        using var response = await PostWithTenantAsync("/mcp", new
        {
            jsonrpc = "2.0", id = 1, method = "initialize",
            @params = new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "test", version = "1" } }
        }, workspace);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.Single(response.Headers.GetValues("Mcp-Session-Id"));
    }

    private async Task<HttpResponseMessage> McpRequestAsync(string workspace, string session, string tool,
        object args, string? quote = null, string? scope = null, bool close = false, bool conflicting = false,
        string? preset = null)
    {
        using var request = new HttpRequestMessage(close ? HttpMethod.Delete : HttpMethod.Post, "/v1/mcp");
        request.Headers.Add("X-Laplace-Tenant", workspace);
        request.Headers.Add("Mcp-Session-Id", session);
        if (preset is not null) request.Headers.Add("X-Laplace-Envelope", preset);
        if (scope is not null) request.Headers.Add("X-Laplace-Authority-Scope", scope);
        if (quote is not null) request.Headers.Add("X-Laplace-Quote-Id", quote);
        if (conflicting)
        {
            request.Headers.Add("X-Laplace-Operator-Token", GoldenFactory.OperatorToken);
            request.Headers.Add("Authorization", "Bearer invalid");
        }
        if (!close) request.Content = JsonContent.Create(new
        {
            jsonrpc = "2.0", id = 2, method = "tools/call", @params = new { name = tool, arguments = args }
        });
        return await _client.SendAsync(request);
    }

    [Fact]
    public async Task Mcp_SessionCannotMoveBetweenWorkspacesOrReviveAfterClose()
    {
        const string a = "test-mcp-a";
        var session = await InitializeMcpAsync(a);
        using var other = await McpRequestAsync("test-mcp-b", session, "health", new { });
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        using var foreignDelete = await McpRequestAsync("test-mcp-b", session, "", new { }, close: true);
        Assert.Equal(HttpStatusCode.NotFound, foreignDelete.StatusCode);
        using var mixed = await McpRequestAsync(a, session, "health", new { }, conflicting: true);
        Assert.Equal(HttpStatusCode.Unauthorized, mixed.StatusCode);
        using var denied = await McpRequestAsync(a, session, "ingest", new { });
        Assert.Contains("ingestion.manage", await denied.Content.ReadAsStringAsync());
        using var closed = await McpRequestAsync(a, session, "", new { }, close: true);
        Assert.Equal(HttpStatusCode.NoContent, closed.StatusCode);
        using var retry = await McpRequestAsync(a, session, "health", new { });
        Assert.Equal(HttpStatusCode.NotFound, retry.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mcp_ChatEnforcesAuthorityAndSingleQuoteConsumption(bool explicitProfile)
    {
        string tenant = explicitProfile ? "test-mcp-profile" : "test-mcp-default";
        var session = await InitializeMcpAsync(tenant);
        var turns = Assert.IsType<RecordingConversationTurns>(_factory.Services.GetRequiredService<IConversationTurns>());
        var quote = await ApproveQuoteAsync("chat.completions", tenant, "evt_" + tenant);
        var args = new JsonObject { ["prompt"] = tenant, ["read_only"] = true };
        if (explicitProfile)
        {
            args["envelope"] = "unknown";
            using var invalid = await McpRequestAsync(tenant, session, "chat", args, quote);
            Assert.Contains("Invalid compute envelope preset", await invalid.Content.ReadAsStringAsync());
            args["envelope"] = "deep";
            using var conflict = await McpRequestAsync(tenant, session, "chat", args, quote, preset: "fast");
            Assert.Contains("conflicts with the transport envelope", await conflict.Content.ReadAsStringAsync());
            args["firmware"] = "program";
            args["seed"] = 0;
            args["temperature"] = 0;
        }
        using var refused = await McpRequestAsync(tenant, session, "chat", args, quote, "deny");
        Assert.Contains("authority_refused", await refused.Content.ReadAsStringAsync());
        Assert.DoesNotContain(turns.Requests, r => r.Prompt == tenant);
        using var allowed = await McpRequestAsync(tenant, session, "chat", args, quote);
        var body = await allowed.Content.ReadAsStringAsync();
        var result = JsonNode.Parse(body)!["result"];
        Assert.True(result?["isError"]?.GetValue<bool>() == false, body);
        var receipt = JsonNode.Parse(result!["content"]![0]!["text"]!.GetValue<string>())!;
        Assert.Equal(quote, receipt["quote_id"]!.GetValue<string>());
        Assert.False(receipt["witnessed"]!.GetValue<bool>());
        using var retry = await McpRequestAsync(tenant, session, "chat", args, quote);
        Assert.Contains("quote_already_consumed", await retry.Content.ReadAsStringAsync());
        var request = Assert.Single(turns.Requests, r => r.Prompt == tenant);
        Assert.True(request.ReadOnly);
        Assert.False(request.Authority!.AllowWrite);
        Assert.NotNull(request.Envelope);
        Assert.Equal(explicitProfile ? 2 : 1, (int)request.Envelope.Value.preset);
        Assert.Equal(explicitProfile ? 0 : -1, request.Seed);
        Assert.Equal(explicitProfile ? 0.0 : -1.0, request.Temperature);
    }
}
