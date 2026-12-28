using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Laplace.Engine.Core;
using Laplace.Mcp;
using Microsoft.AspNetCore.Builder;
using Xunit;

namespace Laplace.Endpoints.Mcp.Tests;

public sealed class HttpTransportTests
{
    private const string Token = "test-only-0123456789-abcdefghijklmnopqrstuvwxyz";

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ReadinessProvesInstalledSchemaAndPerfcacheWithoutRequiringSeeds(
        bool entities, bool consensus)
    {
        int inventoryCalls = 0, perfcacheCalls = 0;
        using var budget = new CancellationTokenSource();
        var ready = await McpHttpHost.ReadyFromProbesAsync(token =>
        {
            Assert.Equal(budget.Token, token);
            inventoryCalls++;
            return Task.FromResult((entities, consensus));
        }, token =>
        {
            Assert.Equal(budget.Token, token);
            perfcacheCalls++;
            return Task.FromResult<object?>(null);
        }, budget.Token);

        // Readiness holds with no entities or consensus, provided both probes succeed.
        Assert.True(ready);
        Assert.Equal(1, inventoryCalls);
        Assert.Equal(1, perfcacheCalls);
    }

    [Fact]
    public async Task ReadinessCannotTurnFailedOrCancelledLifecycleProbesIntoSuccess()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => McpHttpHost.ReadyFromProbesAsync(
            _ => throw new InvalidOperationException("inventory failed"),
            _ => Task.FromResult<object?>(null), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => McpHttpHost.ReadyFromProbesAsync(
            _ => Task.FromResult((false, false)),
            _ => throw new InvalidOperationException("perfcache failed"), default));
        using var budget = new CancellationTokenSource();
        budget.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => McpHttpHost.ReadyFromProbesAsync(
            _ => throw new Exception("cancelled probe must not execute"),
            _ => throw new Exception("cancelled probe must not execute"), budget.Token));
    }

    [Fact]
    public void ProductionHostRejectsUnverifiedRemoteRouteBeforeBuildingListenerOrTools()
    {
        var prior = Environment.GetEnvironmentVariable("LAPLACE_DB");
        try
        {
            Environment.SetEnvironmentVariable("LAPLACE_DB",
                "Host=unverified.example.invalid;Username=laplace;Database=laplace-mono;Password=test-only-sentinel");
            var error = Assert.Throws<InvalidOperationException>(() =>
                McpHttpHost.Build(new(Token, "https://hart-server:8443", Port: 0)));
            Assert.DoesNotContain("test-only-sentinel", error.ToString());
        }
        finally { Environment.SetEnvironmentVariable("LAPLACE_DB", prior); }
    }

    private sealed class Tools : IMcpTools
    {
        public int Calls;
        public bool Disposed;
        public Action? BeforeCall;
        public JsonArray ListTools() => [new JsonObject { ["name"] = "probe", ["inputSchema"] = new JsonObject { ["type"] = "object" } }];
        public (string Text, bool IsError) Call(string name, JsonObject? args)
        {
            BeforeCall?.Invoke();
            return ($"{{\"calls\":{++Calls}}}", false);
        }
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }

    private sealed class Host : IAsyncDisposable
    {
        public WebApplication App { get; }
        public HttpClient Client { get; private set; } = null!;
        public List<Tools> Instances { get; } = [];
        public Host(int maxSessions = 32, bool ready = true) => App = McpHttpHost.Build(
            new(Token, "https://hart-server:8443", Port: 0, MaxSessions: maxSessions),
            () => { var t = new Tools(); Instances.Add(t); return t; }, _ => Task.FromResult(ready));
        public async Task StartAsync()
        {
            await App.StartAsync();
            Client = new HttpClient { BaseAddress = new Uri(App.Urls.Single()) };
            Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            Client.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
        }
        public Task<HttpResponseMessage> Post(string json, string? session = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
            { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            if (session is not null)
            {
                request.Headers.Add("Mcp-Session-Id", session);
                request.Headers.Add("MCP-Protocol-Version", McpServer.ProtocolVersion);
            }
            return Client.SendAsync(request);
        }
        public async Task<string> Initialize()
        {
            using var reply = await Post("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""");
            Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
            Assert.Equal("application/json", reply.Content.Headers.ContentType?.MediaType);
            var body = JsonNode.Parse(await reply.Content.ReadAsStringAsync())!;
            Assert.Equal(McpServer.ProtocolVersion, (string?)body["result"]?["protocolVersion"]);
            return reply.Headers.GetValues("Mcp-Session-Id").Single();
        }
        public async ValueTask DisposeAsync()
        {
            Client?.Dispose();
            await App.StopAsync();
            await App.DisposeAsync();
        }
    }

    [Fact]
    public async Task Initialize_Notification_List_Call_Delete_UsesOneCanonicalSession()
    {
        await using var host = new Host();
        await host.StartAsync();
        var id = await host.Initialize();
        Assert.Equal(64, id.Length);
        using var notification = await host.Post("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", id);
        Assert.Equal(HttpStatusCode.Accepted, notification.StatusCode);
        Assert.Equal("", await notification.Content.ReadAsStringAsync());
        using var list = await host.Post("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", id);
        Assert.Contains("probe", await list.Content.ReadAsStringAsync());
        using var call = await host.Post("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"probe"}}""", id);
        Assert.Equal(HttpStatusCode.OK, call.StatusCode);
        Assert.Equal(1, host.Instances.Single().Calls);
        using var delete = new HttpRequestMessage(HttpMethod.Delete, "/mcp");
        delete.Headers.Add("Mcp-Session-Id", id);
        using var removed = await host.Client.SendAsync(delete);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.True(host.Instances.Single().Disposed);
        using var stale = await host.Post("""{"jsonrpc":"2.0","id":4,"method":"ping"}""", id);
        Assert.Equal(HttpStatusCode.NotFound, stale.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong")]
    public async Task MissingOrWrongBearer_CannotAllocateOrCall(string? token)
    {
        await using var host = new Host();
        await host.StartAsync();
        host.Client.DefaultRequestHeaders.Authorization = token is null ? null : new("Bearer", token);
        using var response = await host.Post("""{"jsonrpc":"2.0","id":1,"method":"initialize"}""");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(host.Instances);
        Assert.Contains("Bearer", response.Headers.WwwAuthenticate.ToString());
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("null")]
    [InlineData("https://hart-server:8443.evil.example")]
    public async Task ForeignOriginRejectedEvenWithValidBearer(string origin)
    {
        await using var host = new Host();
        await host.StartAsync();
        host.Client.DefaultRequestHeaders.Add("Origin", origin);
        using var response = await host.Post("{}");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(host.Instances);
    }

    [Fact]
    public async Task SessionsAreIsolatedAndBounded()
    {
        await using var host = new Host(maxSessions: 2);
        await host.StartAsync();
        var first = await host.Initialize();
        var second = await host.Initialize();
        Assert.NotEqual(first, second);
        using var call = await host.Post("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"probe"}}""", first);
        Assert.Equal(1, host.Instances[0].Calls);
        Assert.Equal(0, host.Instances[1].Calls);
        using var full = await host.Post("""{"jsonrpc":"2.0","id":3,"method":"initialize"}""");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, full.StatusCode);
    }

    [Fact]
    public async Task ProtocolHeadersAndMessageBoundariesAreEnforced()
    {
        await using var host = new Host();
        await host.StartAsync();
        using var missingSession = await host.Post("""{"jsonrpc":"2.0","id":1,"method":"ping"}""");
        Assert.Equal(HttpStatusCode.BadRequest, missingSession.StatusCode);
        using var batch = await host.Post("[]");
        Assert.Equal(HttpStatusCode.BadRequest, batch.StatusCode);
        using var invalid = await host.Post("{");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        host.Client.DefaultRequestHeaders.Add("MCP-Protocol-Version", "bogus");
        using var version = await host.Post("{}");
        Assert.Equal(HttpStatusCode.BadRequest, version.StatusCode);
        host.Client.DefaultRequestHeaders.Remove("MCP-Protocol-Version");
        host.Client.DefaultRequestHeaders.Accept.Clear();
        using var accept = await host.Post("{}");
        Assert.Equal(HttpStatusCode.NotAcceptable, accept.StatusCode);
    }

    [Fact]
    public async Task NoLegacySse_AndReadinessIsNotLiveness()
    {
        await using var host = new Host(ready: false);
        await host.StartAsync();
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await host.Client.GetAsync("/mcp")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("/sse")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await host.Client.GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public void InvalidSecretFailsClosedBeforeListening() =>
        Assert.Throws<InvalidOperationException>(() => McpHttpHost.Build(new("", "https://hart-server:8443")));

    [Fact]
    public void StdioDispatcher_NeverCallsAToolFromANotification()
    {
        var tools = new Tools();
        var server = new McpServer(tools);
        Assert.Null(server.Handle("""{"jsonrpc":"2.0","method":"tools/call","params":{"name":"probe"}}"""));
        Assert.Equal(0, tools.Calls);
        Assert.Contains("-32600", server.Handle("[]"));
        Assert.Contains("-32700", server.Handle("{"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OversizedBodiesAreRejectedBeforeSessionAllocation(bool chunked)
    {
        await using var host = new Host();
        await host.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        { Content = new StringContent(new string('x', McpHttpHost.BodyLimit + 1), Encoding.UTF8, "application/json") };
        request.Headers.TransferEncodingChunked = chunked;
        using var reply = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, reply.StatusCode);
        Assert.Empty(host.Instances);
    }

    [Fact]
    public async Task ASessionNeverRunsTwoCanonicalWritersConcurrently()
    {
        await using var host = new Host();
        await host.StartAsync();
        var session = await host.Initialize();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        int concurrent = 0, overlaps = 0;
        host.Instances[0].BeforeCall = () =>
        {
            if (Interlocked.Increment(ref concurrent) > 1) Interlocked.Increment(ref overlaps);
            entered.TrySetResult();
            try { Assert.True(release.Wait(TimeSpan.FromSeconds(5))); }
            finally { Interlocked.Decrement(ref concurrent); }
        };
        const string call = """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"probe"}}""";
        var first = host.Post(call, session);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = host.Post(call, session);
        try { await Task.Delay(100); }
        finally { release.Set(); }
        using var firstReply = await first;
        using var secondReply = await second;
        Assert.Equal(HttpStatusCode.OK, firstReply.StatusCode);
        Assert.Equal(HttpStatusCode.OK, secondReply.StatusCode);
        Assert.Equal(0, overlaps);
        Assert.Equal(2, host.Instances[0].Calls);
    }

    [Fact]
    public async Task SubstrateTools_AdvertisesAndExecutesEmbeddingsAndRerankInProcess()
    {
        // code_search indexes the declared source root; search the tree this test was built
        // from, not whatever checkout or install the host happens to declare.
        string repo = typeof(HttpTransportTests).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>()
            .First(a => a.Key == "LaplaceRepoRoot").Value!;
        string? priorSourceRoot = Environment.GetEnvironmentVariable("LAPLACE_SRC");
        Environment.SetEnvironmentVariable("LAPLACE_SRC", repo);
        try
        {
            await SubstrateToolsAgainstSourceRoot();
        }
        finally
        {
            Environment.SetEnvironmentVariable("LAPLACE_SRC", priorSourceRoot);
        }
    }

    [Fact]
    public void SubtrajectoryMatchesDirectedQueryWithRepeatedTargetPoints()
    {
        double[] query = [0,0,0,0, 1,0,0,0];
        double[] target = [3,0,0,0, 0,0,0,0, 0,0,0,0, 0,0,0,0, 0,0,0,0, 1,0,0,0, 3,0,0,0];
        Assert.Equal(0d, Math4d.SubTrajectoryFrechet(query, target));
        Assert.Equal(2d, Math4d.SubTrajectoryFrechet(target, query));
        var prefix = new string('a', 140);
        var left = TextDecomposer.ScalarCurve(prefix + "𐐀");
        var right = TextDecomposer.ScalarCurve(prefix + "犬");
        Assert.Equal(141 * 4, left.Length);
        Assert.True(Math4d.Frechet(left, right) > 0);
        Assert.Equal(0d, Math4d.SubTrajectoryFrechet(TextDecomposer.ScalarCurve("犬"), right));
        Assert.Throws<ArgumentException>(() => Math4d.SubTrajectoryFrechet(query, [1, 2, 3]));
    }

    private static async Task SubstrateToolsAgainstSourceRoot()
    {
        CodepointPerfcache.LoadDefault();
        await using var tools = new SubstrateTools("Host=127.0.0.1;Port=5432;Database=laplace;Username=postgres");
        var catalog = tools.ListTools();
        Assert.Contains(catalog, t => (string?)t?["name"] == "embeddings");
        Assert.Contains(catalog, t => (string?)t?["name"] == "rerank");
        var embedTool = catalog.First(t => (string?)t?["name"] == "embeddings")!;
        var rerankTool = catalog.First(t => (string?)t?["name"] == "rerank")!;
        Assert.Equal("array", (string?)embedTool["inputSchema"]?["properties"]?["inputs"]?["type"]);
        Assert.Equal("array", (string?)rerankTool["inputSchema"]?["properties"]?["documents"]?["type"]);
        Assert.Contains(catalog, t => (string?)t?["name"] == "contrast");
        Assert.True(tools.Call("contrast", new JsonObject { ["paths"] = true }).IsError);
        Assert.True(tools.Call("contrast", new JsonObject { ["witness_ids"] = "invalid", ["file"] = "state" }).IsError);
        Assert.Contains(catalog, t => (string?)t?["name"] == "code_search");
        Assert.Contains(catalog, t => (string?)t?["name"] == "reindex");

        var (reindexJson, reindexErr) = tools.Call("reindex", new JsonObject { ["force"] = false });
        Assert.False(reindexErr, reindexJson);
        var reindexNode = JsonNode.Parse(reindexJson)!;
        Assert.True((int?)reindexNode["file_count"] > 0, reindexJson);

        var (embedJson, embedErr) = tools.Call("embeddings", new JsonObject
        {
            ["input"] = "public static double Frechet(ReadOnlySpan<double> p, ReadOnlySpan<double> q)",
        });
        Assert.False(embedErr, embedJson);
        var embedNode = JsonNode.Parse(embedJson)!;
        var embedRow = embedNode["rows"]![0]!;
        Assert.Equal(32, ((string?)embedRow["id"])?.Length);
        Assert.Equal(4, embedRow["coord"]!.AsArray().Count);
        Assert.True((double)embedRow["radius"]! > 0.0);

        var (rerankJson, rerankErr) = tools.Call("rerank", new JsonObject
        {
            ["query"] = "Math4d.Frechet",
            ["documents"] = new JsonArray(
                "unrelated text about cooking pasta",
                "Math4d.Frechet",
                "double math4d_frechet(const double* p, size_t np, const double* q, size_t nq)"),
        });
        Assert.False(rerankErr, rerankJson);
        var rerankNode = JsonNode.Parse(rerankJson)!;
        var rerankRows = rerankNode["rows"]!.AsArray();
        Assert.Equal(3, rerankRows.Count);
        Assert.Equal(1, (int?)rerankRows[0]?["index"]);
        Assert.Equal(0.0, (double)rerankRows[0]!["frechet_distance"]!, precision: 5);
        Assert.True((double)rerankRows[0]!["score"]! >= 1.5, rerankJson);
        Assert.Equal(2, (int?)rerankRows[1]?["index"]);
        Assert.True((double)rerankRows[1]!["score"]! > (double)rerankRows[2]!["score"]!, rerankJson);
        Assert.Equal(0, (int?)rerankRows[2]?["index"]);

        var (searchJson, searchErr) = tools.Call("code_search", new JsonObject
        {
            ["query"] = "SubTrajectoryFrechet",
            ["source"] = "workspace",
            ["limit"] = 5,
        });
        Assert.False(searchErr, searchJson);
        var searchNode = JsonNode.Parse(searchJson)!;
        Assert.Equal("workspace", (string?)searchNode["source"]);
        Assert.True((int?)searchNode["files_indexed"] > 0, searchJson);
        var searchRows = searchNode["rows"]!.AsArray();
        Assert.NotEmpty(searchRows);
        Assert.NotNull((string?)searchRows[0]?["path"]);
        Assert.True((bool)searchRows[0]!["exact_substring"]!);
        Assert.Equal(1d, (double)searchRows[0]!["score"]!);
        Assert.Equal(0d, (double)searchRows[0]!["frechet_distance"]!);
        Assert.True(tools.Call("code_search", new JsonObject
        {
            ["query"] = string.Join(" ", Enumerable.Range(0, 65).Select(i => $"symbol{i}")),
        }).IsError);
        Assert.True(tools.Call("code_search", new JsonObject { ["query"] = "symbol", ["offset"] = -1 }).IsError);
    }

    [Fact]
    public async Task SessionOwnership_RejectsUnknownRemovedAndForeignSessions()
    {
        await using var sessions = new McpSessions(new(Token, "https://hart-server:8443", Port: 0, MaxSessions: 1), () => new Tools());
        var agent = new McpSessionOwner("one", "api_key", "a");
        var own = Assert.IsType<McpSession>(await sessions.CreateAsync(agent));
        Assert.Null(sessions.Find("unknown", agent));
        Assert.Null(sessions.Find(own.Id));
        foreach (var other in new[] { agent with { Workspace = "two" }, agent with { Subject = "b" }, agent with { Kind = "browser" } })
        {
            Assert.Null(sessions.Find(own.Id, other));
            Assert.False(await sessions.RemoveAsync(own.Id, default, other));
            Assert.Null(await sessions.CreateAsync(other));
        }
        Assert.Same(own, sessions.Find(own.Id, agent));
        Assert.True(await sessions.RemoveAsync(own.Id, default, agent));
        Assert.Null(sessions.Find(own.Id, agent));
        Assert.NotEqual(own.Id, (await sessions.CreateAsync(agent))!.Id);
    }

    [Fact]
    public async Task RerankTrajectory_SeparatesForwardOrderAndConstituentOverlap()
    {
        CodepointPerfcache.LoadDefault();
        await using var tools = new SubstrateTools("Host=127.0.0.1;Port=5432;Database=laplace;Username=postgres");
        var (rerankJson, isError) = tools.Call("rerank", new JsonObject
        {
            ["query"] = "compute trajectory frechet distance",
            ["documents"] = new JsonArray(
                "unrelated text about cooking pasta",
                "compute frechet trajectory distance curve metric",
                "trajectory frechet distance compute"),
        });
        Assert.False(isError, rerankJson);
        var rows = JsonNode.Parse(rerankJson)!["rows"]!.AsArray();
        Assert.Equal(3, rows.Count);
        Assert.NotEqual(0, (int?)rows[0]?["index"]);
        Assert.Equal(0, (int?)rows[2]?["index"]);
        Assert.True((double)rows[0]!["score"]! > (double)rows[2]!["score"]! + 0.35, rerankJson);
        Assert.True((double)rows[0]!["frechet_distance"]! < (double)rows[2]!["frechet_distance"]!, rerankJson);
    }
}
