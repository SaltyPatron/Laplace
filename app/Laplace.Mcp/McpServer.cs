using Microsoft.Extensions.Logging;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Laplace.Mcp;

public interface IMcpTools : IAsyncDisposable
{
    JsonArray ListTools();
    (string Text, bool IsError) Call(string name, JsonObject? args, CancellationToken ct = default);
}

public sealed class McpServer(IMcpTools tools)
{
    public const string ProtocolVersion = "2025-06-18";

    public string? Handle(string line, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var operation = Laplace.Ops.LaplaceLogging.Scope("OperationId", Guid.NewGuid().ToString("N"));
        JsonNode? msg;
        try
        {
            msg = JsonNode.Parse(line);
        }
        catch (JsonException ex)
        {
            return ErrorReply(null, -32700, $"parse error: {ex.Message}");
        }

        if (msg is not JsonObject obj || obj["jsonrpc"]?.ToJsonString() != "\"2.0\"")
            return ErrorReply(null, -32600, "expected a JSON-RPC 2.0 object");
        if (obj["id"] is JsonObject or JsonArray || obj["id"]?.ToJsonString() is "true" or "false")
            return ErrorReply(null, -32600, "invalid request id");
        if (obj["method"] is not JsonValue methodValue || !methodValue.TryGetValue<string>(out var method))
            return obj.ContainsKey("result") || obj.ContainsKey("error")
                ? null : ErrorReply(obj["id"]?.DeepClone(), -32600, "missing method");
        var id = msg?["id"]?.DeepClone();
        var isNotification = msg?["id"] is null;
        if (isNotification) return null;
        if (obj["params"] is not (null or JsonObject))
            return ErrorReply(id, -32602, "params must be an object");

        switch (method)
        {
            case "initialize":
                return Reply(id, new JsonObject
                {
                    ["protocolVersion"] = ProtocolVersion,
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject
                    {
                        ["name"] = "laplace-substrate",
                        ["version"] = "0.2.0",
                    },
                });

            case "ping":
                return Reply(id, new JsonObject());

            case "tools/list":
                return Reply(id, new JsonObject { ["tools"] = tools.ListTools() });

            case "tools/call":
            {
                var nameValue = msg?["params"]?["name"] as JsonValue;
                if (nameValue is null || !nameValue.TryGetValue<string>(out var name))
                    return ErrorReply(id, -32602, "tools/call requires params.name");
                if (msg?["params"]?["arguments"] is not (null or JsonObject))
                    return ErrorReply(id, -32602, "tool arguments must be an object");
                var args = msg?["params"]?["arguments"] as JsonObject;
                var (text, isError) = tools.Call(name, args, ct);
                if (isError) Laplace.Ops.LaplaceLogging.For<McpServer>().LogWarning("MCP tool {Tool} returned an error result.", name);
                return Reply(id, new JsonObject
                {
                    ["content"] = new JsonArray(new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = text,
                    }),
                    ["isError"] = isError,
                });
            }

            default:
                return isNotification ? null : ErrorReply(id, -32601, $"unknown method: {method}");
        }
    }

    private static string Reply(JsonNode? id, JsonNode result) =>
        new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["result"] = result,
        }.ToJsonString(JsonSerializerOptions.Default);

    public static string ErrorReply(JsonNode? id, int code, string message)
    {
        Laplace.Ops.LaplaceLogging.For<McpServer>().LogWarning("MCP protocol request failed with code {ErrorCode}.", code);
        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
        }.ToJsonString(JsonSerializerOptions.Default);
    }
}
