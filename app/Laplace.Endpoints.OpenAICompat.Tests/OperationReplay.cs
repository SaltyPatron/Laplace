using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Laplace.Api.Contracts;
using Laplace.Data;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

// Driven by Operations/tests/workload-identity.py. Only the private fixture
// directory receives row payloads for cross-transport comparison.
internal static class OperationReplay
{
    internal static async Task CheckAsync(HttpClient client, string path)
    {
        var catalog = await client.GetFromJsonAsync<OpCatalogResponse>("/v1/ops/catalog");
        Assert.NotNull(catalog);
        Assert.Null(catalog.TruncatedAt);
        Assert.DoesNotContain(catalog.Operations, op => op.Writable || op.Name is "laplace_merge_stage" or "ops.cancel_backend");
        await VerifyMcpAsync(client);
        var operations = catalog.Operations.ToDictionary(op => (op.Name, op.Args));
        var cases = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsArray();
        Assert.NotEmpty(cases);
        await using var output = new StreamWriter(new FileStream(path + ".results", FileMode.CreateNew, FileAccess.Write));
        foreach (var query in cases)
        {
            var name = query!["name"]!.GetValue<string>();
            Assert.StartsWith("laplace_", name);
            var op = operations[(name, query["parameters"]!.GetValue<string>())];
            var input = query["args"]!.AsArray();
            Assert.Equal(op.Parameters.Count, input.Count);
            var args = op.Parameters.Select((p, i) => (p.Name, Value: input[i])).ToDictionary(p => p.Name, p => p.Value);
            using var response = await client.PostAsJsonAsync("/v1/op", new
            {
                name, args, max_rows = query["max_rows"]!.GetValue<int>(), timeout_seconds = query["seconds"]!.GetValue<int>()
            });
            var result = response.StatusCode == HttpStatusCode.OK ? await response.Content.ReadFromJsonAsync<JsonObject>() : null;
            if (result is not null) Assert.Equal(name, result["name"]!.ToString());
            await output.WriteLineAsync(JsonSerializer.Serialize(new { signature = query["signature"], status = (int)response.StatusCode, result }));
        }
        using var invalid = await client.PostAsJsonAsync("/v1/op",
            new { name = "laplace_coord", args = new Dictionary<string,string> { ["$1::integer"] = "1" } });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    private static async Task VerifyMcpAsync(HttpClient client)
    {
        using var init = await client.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "initialize",
            @params = new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "replay", version = "1" } } });
        init.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Add("Mcp-Session-Id", init.Headers.GetValues("Mcp-Session-Id").Single());
        try
        {
            foreach (var (name, input) in new[] { ("laplace_coord", "apple"), ("laplace_parts", "apple") })
            {
                var arguments = new { name, args = new Dictionary<string, string> { ["$1::text"] = input } };
                using var reply = await client.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 2, method = "tools/call",
                    @params = new { name = "op", arguments } });
                reply.EnsureSuccessStatusCode();
                var body = await reply.Content.ReadFromJsonAsync<JsonObject>();
                var text = body!["result"]!["content"]![0]!["text"]!.GetValue<string>();
                var rows = JsonNode.Parse(text)!["rows"];
                using var post = await client.PostAsJsonAsync("/v1/op", arguments);
                post.EnsureSuccessStatusCode();
                var http = await post.Content.ReadFromJsonAsync<JsonObject>();
                Assert.True(JsonNode.DeepEquals(http!["rows"], rows));
                if (name == "laplace_parts")
                {
                    var parts = rows![0]![name]!.AsArray();
                    Assert.Equal(5, parts.Count);
                    Assert.True(JsonNode.DeepEquals(parts[1], parts[2]));
                }
            }
            if (Environment.GetEnvironmentVariable("LAPLACE_TEST_CODE_QUERY") is { Length: > 0 } query)
                await VerifyRecordedCodeAsync(client, query);
        }
        finally { client.DefaultRequestHeaders.Remove("Mcp-Session-Id"); }
    }

    // Use a known identifier from the selected installation's recorded source.
    // The MCP pages must concatenate to the native order before pagination.
    private static async Task VerifyRecordedCodeAsync(HttpClient client, string query)
    {
        var term = Assert.Single(NpgsqlSubstrateReads.FileSearchKeys(query));
        using var response = await client.PostAsJsonAsync("/v1/op", new
        {
            name = "laplace_search_code",
            args = new { terms = new[] { @"\x" + term.ToHex() }, path_filter = (string?)null, lim = 4, off = 0 }
        });
        response.EnsureSuccessStatusCode();
        var expected = (await response.Content.ReadFromJsonAsync<JsonObject>())!["rows"]!.AsArray();
        Assert.True(expected.Count >= 2, "Use a recorded identifier appearing in at least two files.");
        for (int offset = 0; offset < expected.Count; offset++)
        {
            using var page = await client.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 10 + offset,
                method = "tools/call", @params = new { name = "code_search", arguments = new { query, limit = 1, offset } } });
            page.EnsureSuccessStatusCode();
            var body = await page.Content.ReadFromJsonAsync<JsonObject>();
            var result = JsonNode.Parse(body!["result"]!["content"]![0]!["text"]!.GetValue<string>())!;
            Assert.Equal("substrate", result["source"]!.GetValue<string>());
            var hit = Assert.Single(result["rows"]!.AsArray())!;
            Assert.Equal(expected[offset]!["file_path"]!.GetValue<string>(), hit["path"]!.GetValue<string>());
            Assert.Equal(1, hit["matched_key_count"]!.GetValue<int>());
            Assert.Equal(1d, hit["score"]!.GetValue<double>());
            Assert.Contains(query, hit["snippet"]!.GetValue<string>(), StringComparison.Ordinal);
            using var search = await client.PostAsJsonAsync("/v1/code/search", new { query, limit = 1, offset });
            search.EnsureSuccessStatusCode();
            var api = await search.Content.ReadFromJsonAsync<JsonObject>();
            Assert.Equal(1, api!["distinct_query_keys"]!.GetValue<int>());
            var apiHit = Assert.Single(api["rows"]!.AsArray())!;
            foreach (string field in new[] { "file_id", "unit_id", "kind", "path", "snippet", "matched_key_count", "word_overlap" })
                Assert.True(JsonNode.DeepEquals(hit[field], apiHit[field]), $"Code search differs at {offset} for {field}.");
        }
        using var empty = await client.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 21,
            method = "tools/call", @params = new { name = "code_search", arguments = new { query, path = Guid.NewGuid().ToString() } } });
        empty.EnsureSuccessStatusCode();
        var payload = await empty.Content.ReadFromJsonAsync<JsonObject>();
        var missing = JsonNode.Parse(payload!["result"]!["content"]![0]!["text"]!.GetValue<string>())!;
        Assert.Equal("substrate", missing["source"]!.GetValue<string>());
        Assert.Empty(missing["rows"]!.AsArray());
    }
}
