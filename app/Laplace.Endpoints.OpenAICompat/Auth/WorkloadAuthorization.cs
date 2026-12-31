using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Laplace.Api.Contracts;

namespace Laplace.Endpoints.OpenAICompat.Auth;

internal static class WorkloadAuthorization
{
    // Use the matched endpoint and method. Never infer safety from GET or a URL prefix.
    internal static bool Permits(HttpContext http, TenantContext tenant)
    {
        var headers = http.Request.Headers;
        if (headers.ContainsKey("X-Laplace-Quote-Id")) return false;
        var scopes = tenant.Claims["scope"].Split(' ');
        var path = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
        return (http.Request.Method, path) switch
        {
            ("GET", "/v1/access" or "/v1/auth/me" or "/v1/auth/config" or "/v1/capabilities"
                or "/v1/billing/catalog" or "/v1/billing/plans" or "/v1/billing/products") => true,
            ("GET", "/v1/ops/catalog") or ("POST", "/v1/op")
                => scopes.Contains("runtime.read") || scopes.Contains("substrate.read"),
            ("GET", "/chess/lichess/control") or
            ("POST", "/v1/explore/decompose" or "/v1/explore/storage-proof")
                => scopes.Contains("runtime.read"),
            ("GET", "/v1/entities/{idHex}" or "/v1/explore/entities/{idHex}" or "/v1/explore/entities/{idHex}/preview"
                or "/v1/explore/entities/{idHex}/neighbors" or "/v1/explore/entities/{idHex}/members"
                or "/v1/explore/entities/{idHex}/containers" or "/v1/explore/entities/{idHex}/record"
                or "/v1/explore/entities/{idHex}/mesh" or "/v1/explore/entities/{idHex}/taxonomy"
                or "/v1/explore/entities/{idHex}/graph" or "/v1/explore/entities/{idHex}/peers"
                or "/v1/explore/shape" or "/v1/explore/highway" or "/v1/explore/modalities"
                or "/v1/explore/matchup" or "/v1/explore/matchup/verdict" or "/v1/explore/response-field"
                or "/v1/explore/lexicon") => scopes.Contains("explore.read"),
            ("POST" or "DELETE", "/mcp" or "/v1/mcp") => scopes.Contains("mcp.read"),
            _ => false
        };
    }

    // This is a separate grant for inspecting the shared substrate. The
    // invoker additionally checks exact installed extension membership,
    // volatility, signature and database privileges on the read connection.
    private static bool CanInspect(TenantContext tenant) => tenant.Claims["scope"].Split(' ').Contains("substrate.read");
    internal static bool AllowsOperation(TenantContext tenant, string name) =>
        name is "ops.substrate_counts" or "ops.api" ? tenant.Claims["scope"].Split(' ').Contains("runtime.read")
            : CanInspect(tenant) && name.StartsWith("laplace_", StringComparison.Ordinal) && !name.Contains('.');
    private static bool AllowsTool(string? name) => name is "api" or "health" or "help" or "query"
        or "taxonomy" or "translate" or "leaders" or "walk" or "sense_audit" or "prompt_language"
        or "bubble" or "facts" or "embeddings" or "rerank";

    internal static bool AllowsRpc(TenantContext tenant, JsonObject message)
    {
        if (message["method"] is not JsonValue method || !method.TryGetValue<string>(out var value)) return false;
        if (value is "initialize" or "notifications/initialized" or "ping" or "tools/list") return true;
        if (value != "tools/call" || message["id"] is null || message["params"] is not JsonObject args ||
            args["name"] is not JsonValue tool || !tool.TryGetValue<string>(out var name)) return false;
        if (name == "code_search")
            return CanInspect(tenant) && args["arguments"] is JsonObject search &&
                (!search.ContainsKey("source") ||
                 (search["source"] is JsonValue source && source.TryGetValue<string>(out var target) && target == "substrate"));
        if (name != "op") return AllowsTool(name);
        return CanInspect(tenant) && args["arguments"] is JsonObject input &&
            input["name"] is JsonValue operation && operation.TryGetValue<string>(out var installed) &&
            AllowsOperation(tenant, installed);
    }

    internal static string RestrictTools(TenantContext tenant, string reply)
    {
        var root = JsonNode.Parse(reply)!.AsObject();
        var tools = root["result"]!["tools"]!.AsArray();
        for (int i = tools.Count - 1; i >= 0; --i)
        {
            var name = tools[i]?["name"]?.GetValue<string>();
            if (!AllowsTool(name) && !(name is "op" or "code_search" && CanInspect(tenant))) tools.RemoveAt(i);
        }
        return root.ToJsonString();
    }
}

internal sealed class WorkloadMiddleware(RequestDelegate next, ILogger<WorkloadMiddleware> logger)
{
    internal static readonly object Identity = new();

    public async Task InvokeAsync(HttpContext http, WorkloadIdentity authentication)
    {
        var headers = http.Request.Headers;
        var auth = headers.Authorization;
        var key = headers["X-Api-Key"];
        var op = headers[OperatorAuth.TokenHeader];
        if (auth.Count + key.Count + op.Count > 1)
        {
            await Reject(http, 401, "conflicting_credentials");
            return;
        }

        if (auth.Count + key.Count + op.Count > 0)
            http.User = new ClaimsPrincipal(new ClaimsIdentity());
        var value = auth.ToString();
        if (!value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
            !value.Contains('.') || value[7..].Trim().StartsWith(ApiKeyService.KeyPrefix, StringComparison.Ordinal))
        {
            await next(http);
            return;
        }

        http.Response.Headers.CacheControl = "private, no-store";
        TenantContext? tenant;
        try
        {
            tenant = await authentication.AuthenticateAsync(value[7..].Trim(), http.RequestAborted);
        }
        catch (Exception ex) when (!http.RequestAborted.IsCancellationRequested &&
            ex is IOException or InvalidOperationException or UnauthorizedAccessException or
                JsonException or HttpRequestException or InvalidDataException or OperationCanceledException)
        {
            logger.LogError("Workload trust unavailable ({Type})", ex.GetType().Name);
            await Reject(http, 503, "workload_trust_unavailable");
            return;
        }
        if (tenant is null)
        {
            await Reject(http, 401, "invalid_workload_credential");
            return;
        }

        var principal = tenant.Claims["principal_id"];
        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            ["principal_id"] = principal, ["workspace"] = tenant.TenantId, ["principal_kind"] = tenant.AuthKind
        });
        foreach (var name in new[] { HeaderTenantResolver.TenantHeader, "X-Laplace-Workspace" })
            if (headers.TryGetValue(name, out var expected) && (expected.Count != 1 || expected[0] != tenant.TenantId))
            {
                await Reject(http, 403, "workspace_mismatch");
                return;
            }
        if (!WorkloadAuthorization.Permits(http, tenant))
        {
            await Reject(http, 403, "workload_scope_required");
            return;
        }
        http.Items[Identity] = tenant;
        try { await next(http); }
        finally
        {
            logger.LogInformation("Workload {Principal} accessed {Endpoint} in {Workspace} with status {Status}",
                principal, (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText, tenant.TenantId, http.Response.StatusCode);
        }
    }

    private Task Reject(HttpContext http, int status, string code)
    {
        logger.LogWarning("Workload access refused ({Reason}) for {Endpoint}", code,
            (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText);
        http.Response.StatusCode = status;
        if (status == 401) http.Response.Headers.WWWAuthenticate = "Bearer";
        return http.Response.WriteAsJsonAsync(new ErrorResponse(new ErrorBody(
            status == 403 ? "authorization_error" : "authentication_error", code, "Workload access was not granted.")));
    }
}
