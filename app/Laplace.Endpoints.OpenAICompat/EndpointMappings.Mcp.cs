using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Laplace.Endpoints.OpenAICompat.Auth;
using Laplace.Engine.Core;
using Laplace.Mcp;
using Microsoft.Extensions.Options;

namespace Laplace.Endpoints.OpenAICompat;

internal static partial class McpEndpoints
{
    public static void MapMcpEndpoints(this WebApplication app)
    {
        app.MapMethods("/mcp", ["POST", "DELETE", "GET", "OPTIONS"], HandleAsync)
            .ExcludeFromDescription();
        app.MapMethods("/v1/mcp", ["POST", "DELETE", "GET", "OPTIONS"], HandleAsync)
            .ExcludeFromDescription();
    }

    private static readonly HashSet<string> SupportedProtocolVersions = new(StringComparer.Ordinal)
    {
        McpServer.ProtocolVersion,
        "2025-11-25",
        "2025-03-26",
        "2024-11-05",
    };

    private static async Task HandleAsync(
        HttpContext context,
        McpSessions sessions,
        ITenantResolver tenantResolver,
        IOptions<LaplaceAuthOptions> authOptions)
    {
        var request = context.Request;
        var ct = context.RequestAborted;
        context.Response.Headers.CacheControl = "no-store";

        var allowedOrigin = LaplaceInstall.TryReadConfig("LAPLACE_MCP_ORIGIN") ?? LaplaceInstall.EndpointBaseUrl;
        var currentOrigin = $"{request.Scheme}://{request.Host}";
        if (request.Headers.TryGetValue("Origin", out var origins))
        {
            if (origins.Count != 1
                || (!string.Equals(origins[0], allowedOrigin, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(origins[0], currentOrigin, StringComparison.OrdinalIgnoreCase)))
            {
                context.Response.StatusCode = 403;
                return;
            }
        }

        if (request.Method is "GET" or "OPTIONS")
        {
            context.Response.Headers.Allow = "POST, DELETE";
            context.Response.StatusCode = 405;
            return;
        }

        try
        {
            var owner = await AuthenticateAsync(context, tenantResolver, authOptions.Value, ct);
            if (owner is null)
            {
                context.Response.Headers.WWWAuthenticate = "Bearer realm=\"laplace-mcp\"";
                context.Response.StatusCode = 401;
                return;
            }

            if (request.Headers.TryGetValue("X-Laplace-Workspace", out var expected)
                && (expected.Count != 1 || !string.Equals(expected[0], owner.Workspace, StringComparison.Ordinal)))
            {
                await WriteJsonRpcErrorAsync(context, 409, "workspace_changed");
                return;
            }

            if (request.Headers.TryGetValue("MCP-Protocol-Version", out var versions)
                && (versions.Count != 1 || !SupportedProtocolVersions.Contains(versions[0] ?? "")))
            {
                await WriteJsonRpcErrorAsync(context, 400, "unsupported MCP protocol version");
                return;
            }

            var sessionId = request.Headers["Mcp-Session-Id"].ToString();
            if (request.Method == "DELETE")
            {
                context.Response.StatusCode = string.IsNullOrEmpty(sessionId) ? 400
                    : await sessions.RemoveAsync(sessionId, ct, owner) ? 204 : 404;
                return;
            }

            var accepted = request.GetTypedHeaders().Accept;
            if (accepted is { Count: > 0 }
                && !accepted.Any(a =>
                    a.Quality != 0
                    && (a.MediaType == "*/*"
                        || a.MediaType == "application/*"
                        || a.MediaType == "application/json"
                        || a.MediaType == "text/event-stream")))
            {
                await WriteJsonRpcErrorAsync(context, 406, "Accept must allow application/json or text/event-stream");
                return;
            }

            if (!request.HasJsonContentType())
            {
                await WriteJsonRpcErrorAsync(context, 415, "Content-Type must be application/json");
                return;
            }

            JsonObject? message;
            try
            {
                message = await JsonNode.ParseAsync(request.Body, cancellationToken: ct) as JsonObject;
            }
            catch (JsonException)
            {
                await WriteJsonRpcErrorAsync(context, 400, "invalid JSON", -32700);
                return;
            }

            if (message is null || message["jsonrpc"]?.ToJsonString() != "\"2.0\"")
            {
                await WriteJsonRpcErrorAsync(context, 400, "expected one JSON-RPC 2.0 message");
                return;
            }

            var workload = context.Items[WorkloadMiddleware.Identity] as TenantContext;
            if (workload is not null && !WorkloadAuthorization.AllowsRpc(workload, message))
            {
                await WriteJsonRpcErrorAsync(context, 403, "workload_scope_required");
                return;
            }
            var initialize = message["method"]?.ToJsonString() == "\"initialize\"" && message["id"] is not null;
            McpSession? session;
            if (initialize)
            {
                session = await sessions.CreateAsync(owner, ct);
                if (session is null)
                {
                    context.Response.StatusCode = 503;
                    return;
                }
                context.Response.Headers["Mcp-Session-Id"] = session.Id;
            }
            else if (string.IsNullOrEmpty(sessionId))
            {
                await WriteJsonRpcErrorAsync(context, 400, "Mcp-Session-Id header is required after initialize");
                return;
            }
            else if ((session = sessions.Find(sessionId, owner)) is null)
            {
                context.Response.StatusCode = 404;
                return;
            }

            await session.Gate.WaitAsync(ct);
            try
            {
                if (session.Closed)
                {
                    context.Response.StatusCode = 404;
                    return;
                }
                session.Touch();
                string? reply;
                string? method = message["method"] is JsonValue mv && mv.TryGetValue<string>(out var m) ? m : null;
                try
                {
                    var (handled, directReply) = await TryHandleToolCallAsync(context, session, owner, message, method, ct);
                    if (handled)
                    {
                        reply = directReply;
                    }
                    else
                    {
                        reply = await Task.Run(() => session.Server.Handle(message.ToJsonString(), ct), ct);
                        if (string.Equals(method, "tools/list", StringComparison.Ordinal) && reply is not null)
                            reply = workload is not null ? WorkloadAuthorization.RestrictTools(workload, reply) : EnrichToolsListReply(reply);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("mcp")
                        .LogError("MCP handler failed: {ErrorType}", ex.GetType().Name);
                    reply = McpServer.ErrorReply(message["id"]?.DeepClone(), -32603, "tool dispatch failed");
                }
                if (reply is null)
                {
                    context.Response.StatusCode = 202;
                    return;
                }
                context.Response.StatusCode = 200;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(reply, ct);
            }
            finally
            {
                session.Touch();
                session.Gate.Release();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Client disconnected or aborted in-flight request.
        }
    }

    private static async Task<McpSessionOwner?> AuthenticateAsync(
        HttpContext context,
        ITenantResolver tenantResolver,
        LaplaceAuthOptions authOptions,
        CancellationToken ct)
    {
        var headers = context.Request.Headers;
        bool auth = headers.ContainsKey("Authorization");
        bool api = headers.ContainsKey("X-Api-Key");
        bool op = headers.ContainsKey("X-Laplace-Operator-Token");
        if (headers.Authorization.Count > 1 || headers["X-Api-Key"].Count > 1 ||
            headers["X-Laplace-Operator-Token"].Count > 1 || (auth && api) || (op && (auth || api)))
            return null;

        if (context.Items[WorkloadMiddleware.Identity] is TenantContext workload)
            return new(workload.TenantId, workload.AuthKind, workload.Claims["principal_id"]);
        var bearer = ExtractBearer(headers.Authorization.ToString());
        var workspace = headers[HeaderTenantResolver.TenantHeader].ToString().Trim();
        if (workspace.Length == 0) workspace = HeaderTenantResolver.DefaultTenant;
        if (!ConversationContent.IsValidIdentifier(workspace)) return null;
        var mcpToken = LaplaceInstall.TryReadConfig("LAPLACE_MCP_TOKEN");
        if (!string.IsNullOrWhiteSpace(mcpToken) && bearer is not null && FixedTimeEquals(bearer, mcpToken.Trim()))
            return new(workspace, "mcp", "installation");
        var operatorValue = op ? headers["X-Laplace-Operator-Token"].ToString().Trim() : bearer;
        if (!string.IsNullOrWhiteSpace(authOptions.OperatorToken) && operatorValue is not null
            && FixedTimeEquals(operatorValue, authOptions.OperatorToken.Trim()))
            return new(workspace, "operator", "installation");
        if (op) return null;

        var tenant = await tenantResolver.ResolveAsync(context, ct);
        if (!ConversationContent.IsValidIdentifier(tenant.TenantId)) return null;
        if (tenant.AuthKind == "api_key")
        {
            // Existing keys have no principal ID yet. Bind to the entire validated
            // credential, never a display prefix or a caller-supplied tool argument.
            var key = ApiKeyTenantResolver.PresentedKey(context.Request);
            return key is null ? null : new(tenant.TenantId, tenant.AuthKind,
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))));
        }
        if (auth || api) return null;
        if (tenant.AuthKind == "browser" && tenant.Claims.TryGetValue("user_id", out var user)
            && !string.IsNullOrWhiteSpace(user))
            return new(tenant.TenantId, tenant.AuthKind, user);
        if (tenant.AuthKind == "dev" || (!authOptions.RequiresIdentity && tenant.AuthKind == "header"))
            return new(tenant.TenantId, tenant.AuthKind, tenant.TenantId);
        return null;
    }

    private static string? ExtractBearer(string? authorization)
    {
        if (string.IsNullOrWhiteSpace(authorization)) return null;
        const string prefix = "Bearer ";
        return authorization.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? authorization[prefix.Length..].Trim()
            : null;
    }

    private static bool FixedTimeEquals(string a, string b)
        => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private static async Task WriteJsonRpcErrorAsync(HttpContext context, int status, string message, int code = -32600)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(McpServer.ErrorReply(null, code, message), context.RequestAborted);
    }

    private static string EnrichToolsListReply(string reply)
    {
        try
        {
            if (JsonNode.Parse(reply) is not JsonObject root
                || root["result"]?["tools"] is not JsonArray tools)
                return reply;

            bool updated = false;
            string valid = ValidFirmwareList();
            foreach (var item in tools)
            {
                if (item is not JsonObject tool)
                    continue;
                var name = tool["name"] is JsonValue nv && nv.TryGetValue<string>(out var n) ? n : null;
                if (name != "chat")
                    continue;
                if (tool["inputSchema"] is not JsonObject schema)
                    continue;
                if (schema["properties"] is not JsonObject props)
                {
                    props = new JsonObject();
                    schema["properties"] = props;
                }
                props.Remove("user"); // Authenticated by the transport.
                props["seed"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0 };
                props["temperature"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 2 };
                props["envelope"] = new JsonObject
                {
                    ["type"] = "string",
                    ["description"] = "Compute preset for this turn (fast, standard, deep, unlimited). Must agree with X-Laplace-Envelope when set."
                };
                props["firmware"] = new JsonObject
                {
                    ["type"] = "string",
                    ["description"] = $"Optional detached firmware profile ({valid})."
                };
                updated = true;
            }

            return updated ? root.ToJsonString(JsonSerializerOptions.Default) : reply;
        }
        catch (JsonException)
        {
            return reply;
        }
    }

    private static string ToolResultReply(JsonNode? id, string text, bool isError) =>
        new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id?.DeepClone(),
            ["result"] = new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = text,
                }),
                ["isError"] = isError,
            },
        }.ToJsonString(JsonSerializerOptions.Default);

    private static string? ReadOptionalString(JsonObject obj, string key) =>
        obj[key] is JsonValue val && val.TryGetValue<string>(out var s) ? s : null;

    private static string ValidFirmwareList() =>
        string.Join(", ", FirmwareCatalog.List().Select(static f => f.Id));
}
