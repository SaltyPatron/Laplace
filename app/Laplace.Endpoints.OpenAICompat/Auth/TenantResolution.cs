using System.Security.Claims;
using Laplace.Data;
using Microsoft.Extensions.Options;

namespace Laplace.Endpoints.OpenAICompat.Auth;

public sealed record TenantContext(string TenantId, string AuthKind, IReadOnlyDictionary<string, string> Claims)
{
    public static readonly IReadOnlyDictionary<string, string> NoClaims = new Dictionary<string, string>();
}

public interface ITenantResolver
{
    ValueTask<TenantContext> ResolveAsync(HttpContext context, CancellationToken ct);
}

internal sealed class LaplaceAuthOptions
{
    public string Mode { get; set; } = "header";
    public string? OperatorToken { get; set; }
    /// <summary>
    /// Sandbox principal (<c>LAPLACE_AUTH_DEV_PRINCIPAL</c>): a request presenting no
    /// credential acts as this workspace with operator authority. Unset on any host
    /// that serves people other than its developer.
    /// </summary>
    public string? DevPrincipal { get; set; }
    public bool DevPrincipalActive => !string.IsNullOrWhiteSpace(DevPrincipal);
    public bool KeyMode => string.Equals(Mode, "key", StringComparison.OrdinalIgnoreCase);
    public bool IdentityMode => string.Equals(Mode, "identity", StringComparison.OrdinalIgnoreCase);
    public bool RequiresIdentity => !string.Equals(Mode, "header", StringComparison.OrdinalIgnoreCase);
}

internal sealed class HeaderTenantResolver : ITenantResolver
{
    public const string TenantHeader = "X-Laplace-Tenant";
    public const string DefaultTenant = "local-dev";
    public ValueTask<TenantContext> ResolveAsync(HttpContext context, CancellationToken ct)
    {
        var header = context.Request.Headers[TenantHeader].ToString();
        return ValueTask.FromResult(new TenantContext(string.IsNullOrWhiteSpace(header) ? DefaultTenant : header.Trim(), "header", TenantContext.NoClaims));
    }
}

internal sealed class ApiKeyTenantResolver : ITenantResolver
{
    public const string WorkspaceCookie = "__Host-laplace-workspace";
    private const string CacheKey = "laplace.tenant_context";
    private readonly IApiKeyService _apiKeys;
    private readonly HeaderTenantResolver _header = new();
    private readonly string? _devPrincipal;
    public ApiKeyTenantResolver(IApiKeyService apiKeys, IOptions<LaplaceAuthOptions>? auth = null)
    {
        _apiKeys = apiKeys;
        _devPrincipal = auth?.Value.DevPrincipalActive == true ? auth.Value.DevPrincipal!.Trim() : null;
    }

    public async ValueTask<TenantContext> ResolveAsync(HttpContext context, CancellationToken ct)
    {
        if (context.Items[WorkloadMiddleware.Identity] is TenantContext workload) return workload;
        if (context.Items.TryGetValue(CacheKey, out var cached) && cached is TenantContext hit) return hit;
        var resolved = await ResolveUncachedAsync(context, ct);
        context.Items[CacheKey] = resolved;
        return resolved;
    }

    private async ValueTask<TenantContext> ResolveUncachedAsync(HttpContext context, CancellationToken ct)
    {
        var presented = PresentedKey(context.Request);
        if (presented is null)
        {
            if (context.Request.Headers.ContainsKey("Authorization") || context.Request.Headers.ContainsKey("X-Api-Key"))
                return new TenantContext("", "invalid_key", TenantContext.NoClaims);
            var principal = context.User;
            var tenant = principal.FindFirstValue(LaplaceClaimTypes.Tenant);
            var user = principal.FindFirstValue(LaplaceClaimTypes.User);
            if (principal.Identity?.IsAuthenticated == true && !string.IsNullOrWhiteSpace(tenant)
                && Guid.TryParse(user, out var userId))
            {
                // The selection cookie grants nothing. Authorize it against the
                // current membership; never retag the immutable login ticket.
                if (context.Request.Cookies.TryGetValue(WorkspaceCookie, out var selected)
                    && !string.IsNullOrWhiteSpace(selected) && selected.Length <= 160)
                {
                    var application = context.RequestServices.GetRequiredKeyedService<Npgsql.NpgsqlDataSource>(AppComposition.ApplicationDatabaseKey);
                    await using var command = NpgsqlCatalog.Command(application,
                        "account.membership_role", selected, userId);
                    if (await command.ExecuteScalarAsync(ct) is string role)
                    {
                        tenant = selected;
                        context.Items["laplace.workspace_role"] = role;
                        var scopedPrincipal = new ClaimsPrincipal(principal.Identities.Select(i => i.Clone()));
                        foreach (var identity in scopedPrincipal.Identities)
                            foreach (var claim in identity.FindAll(LaplaceClaimTypes.Tenant).ToArray()) identity.RemoveClaim(claim);
                        ((ClaimsIdentity)scopedPrincipal.Identity!).AddClaim(new Claim(LaplaceClaimTypes.Tenant, tenant));
                        context.User = scopedPrincipal;
                    }
                    else
                    {
                        context.Response.Cookies.Delete(WorkspaceCookie, WorkspaceCookieOptions());
                    }
                }
                return new TenantContext(tenant, "browser", new Dictionary<string, string>
                {
                    ["user_id"] = user!,
                    ["provider"] = principal.FindFirstValue(LaplaceClaimTypes.Provider) ?? "oidc"
                });
            }
            if (_devPrincipal is not null && !context.Request.Headers.ContainsKey(OperatorAuth.TokenHeader))
                return new TenantContext(_devPrincipal, "dev", TenantContext.NoClaims);
            return await _header.ResolveAsync(context, ct);
        }
        var record = await _apiKeys.ValidateAsync(presented, ct);
        if (record != null)
            context.Items["laplace.api_key_scope"] = Convert.ToHexStringLower(
                System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("admissions/" + record.KeyHash)));
        return record is null ? new TenantContext("", "invalid_key", TenantContext.NoClaims)
            : new TenantContext(record.Tenant, "api_key", new Dictionary<string, string> { ["key_prefix"] = record.KeyPrefix });
    }

    public static CookieOptions WorkspaceCookieOptions() => new()
    {
        HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = "/", IsEssential = true
    };

    public static string? PresentedKey(HttpRequest request)
    {
        var auth = request.Headers.Authorization.ToString();
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var token = auth["Bearer ".Length..].Trim();
            if (token.StartsWith(ApiKeyService.KeyPrefix, StringComparison.Ordinal)) return token;
        }
        var headerKey = request.Headers["X-Api-Key"].ToString().Trim();
        return headerKey.StartsWith(ApiKeyService.KeyPrefix, StringComparison.Ordinal) ? headerKey : null;
    }
}

internal sealed class ApiKeyEnforcementMiddleware
{
    private readonly RequestDelegate _next;
    private readonly LaplaceAuthOptions _options;
    public ApiKeyEnforcementMiddleware(RequestDelegate next, IOptions<LaplaceAuthOptions> options)
    {
        _next = next; _options = options.Value;
    }
    private static bool IsUnder(string path, string segment) => path.Equals(segment, StringComparison.OrdinalIgnoreCase)
        || (path.StartsWith(segment, StringComparison.OrdinalIgnoreCase) && path.Length > segment.Length && path[segment.Length] == '/');
    private static bool PublicRead(HttpRequest request, string path) =>
        (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
        && (path.Equals("/v1/models", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/v1/firmwares", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/v1/capabilities", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/v1/billing/catalog", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/v1/billing/products", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/v1/billing/plans", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/v1/auth/config", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/v1/auth/me", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/v1/access", StringComparison.OrdinalIgnoreCase)
            || IsUnder(path, "/v1/auth/login"));

    public async Task InvokeAsync(HttpContext context, ITenantResolver resolver)
    {
        var request = context.Request;
        var path = request.Path.Value ?? "";
        if (IsUnder(path, "/v1/mcp") || IsUnder(path, "/mcp")) { await _next(context); return; }
        if (!IsUnder(path, "/v1") && !IsUnder(path, "/chess")) { await _next(context); return; }
        // /chess is both an engine operation prefix and a web route; a request no
        // chess operation matched is a page navigation served by the web fallback.
        if (!IsUnder(path, "/v1") && !ChessOperation(context)) { await _next(context); return; }
        if ((path.Equals("/v1/billing/webhooks/stripe", StringComparison.OrdinalIgnoreCase)
             || path.Equals("/v1/billing/webhooks/patreon", StringComparison.OrdinalIgnoreCase))
            && HttpMethods.IsPost(request.Method))
        {
            await _next(context); return;
        }
        if (IsUnder(path, "/v1/admin") || IsUnder(path, "/v1/billing/operator")
            || path.Equals("/v1/billing/catalog/sync", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.Headers.CacheControl = "private, no-store";
            if (PlatformPolicy.UserId(context) is not null && !HttpMethods.IsGet(request.Method)
                && !HttpMethods.IsHead(request.Method) && !HttpMethods.IsOptions(request.Method) && !SameOrigin(request))
            {
                await Reject(context, "same_origin_required", "Browser administration changes must originate from this Laplace host.", 403);
                return;
            }
            var authorization = context.RequestServices.GetRequiredService<PlatformAuthorization>();
            if (!await authorization.AllowsAsync(context, PlatformPolicy.ForRoute(request), context.RequestAborted))
            {
                await Reject(context, "platform_permission_required", "Your account does not have permission for this platform action. Ask a platform administrator to review your access.", 403);
                return;
            }
            context.Items["laplace.platform_authorized"] = true;
            await _next(context); return;
        }

        var tenant = await resolver.ResolveAsync(context, context.RequestAborted);
        if (tenant.AuthKind == "invalid_key")
        {
            await Reject(context, "invalid_api_key", "The provided API key is unknown, malformed, or revoked."); return;
        }
        if (_options.RequiresIdentity && tenant.AuthKind is not ("api_key" or "browser" or "dev" or "workload") && !PublicRead(request, path)
            && !CompetitionEndpoints.IsPublic(request, path)
            && !(IsUnder(path, "/v1/authority/packages") && OperatorAuth.HasCredential(request, _options))
            && !(IsUnder(path, "/chess/lichess") && OperatorAuth.HasCredential(request, _options))
            && !((path.Equals("/v1/op", StringComparison.OrdinalIgnoreCase) ||
                  path.Equals("/v1/ops/catalog", StringComparison.OrdinalIgnoreCase)) && OperatorAuth.HasCredential(request, _options)))
        {
            await Reject(context, "authentication_required", "Sign in or provide a Laplace API key for this workspace."); return;
        }
        if (tenant.AuthKind == "browser")
        {
            if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method)
                && !HttpMethods.IsOptions(request.Method) && !SameOrigin(request))
            {
                await Reject(context, "same_origin_required", "Browser account changes must originate from this Laplace host.", 403); return;
            }
            if (!IsUnder(path, "/v1/auth"))
            {
                context.Items.TryGetValue("laplace.workspace_role", out var selectedRole);
                var role = selectedRole as string;
                if (role is null)
                {
                    var application = context.RequestServices.GetRequiredKeyedService<Npgsql.NpgsqlDataSource>(AppComposition.ApplicationDatabaseKey);
                    await using var command = NpgsqlCatalog.Command(application,
                        "account.membership_role", tenant.TenantId, Guid.Parse(tenant.Claims["user_id"]));
                    role = await command.ExecuteScalarAsync(context.RequestAborted) as string;
                }
                // Discover and select memberships even after access to the currently
                // selected workspace is removed. These endpoints authorize the target.
                var accountDiscovery = (HttpMethods.IsGet(request.Method) && path.Equals("/v1/account", StringComparison.OrdinalIgnoreCase))
                    || (HttpMethods.IsPost(request.Method) && context.GetEndpoint() is RouteEndpoint accountEndpoint
                        && accountEndpoint.RoutePattern.RawText is "/v1/account/workspaces" or "/v1/account/workspaces/{tenantId}/select"
                            or "/v1/account/invitations/preview" or "/v1/account/invitations/accept");
                if (role is null && !path.Equals("/v1/access", StringComparison.OrdinalIgnoreCase) && !accountDiscovery)
                {
                    await Reject(context, "workspace_membership_required", "This account no longer belongs to the selected workspace.", 403); return;
                }
                context.Items["laplace.workspace_role"] = role;
                var managesBilling = IsUnder(path, "/v1/billing/keys") || IsUnder(path, "/v1/billing/checkout")
                    || IsUnder(path, "/v1/billing/portal") || (IsUnder(path, "/v1/billing/plans") && HttpMethods.IsPost(request.Method));
                if (managesBilling && role is not ("owner" or "admin"))
                {
                    await Reject(context, "workspace_admin_required", "A workspace owner or administrator must manage subscriptions and API keys.", 403); return;
                }
            }
        }
        await _next(context);
    }

    private static bool ChessOperation(HttpContext context) =>
        context.GetEndpoint() is RouteEndpoint endpoint
        && endpoint.RoutePattern.RawText?.StartsWith("/chess/", StringComparison.OrdinalIgnoreCase) == true;

    internal static bool SameOrigin(HttpRequest request)
    {
        var origin = request.Headers.Origin.ToString();
        if (!string.IsNullOrWhiteSpace(origin))
            return Uri.TryCreate(origin, UriKind.Absolute, out var source)
                && Uri.TryCreate($"{request.Scheme}://{request.Host}", UriKind.Absolute, out var target)
                && source.Scheme.Equals(target.Scheme, StringComparison.OrdinalIgnoreCase)
                && source.Authority.Equals(target.Authority, StringComparison.OrdinalIgnoreCase);
        return request.Headers["Sec-Fetch-Site"].ToString() == "same-origin" || request.Headers["X-Laplace-Request"].ToString() == "1";
    }
    private static Task Reject(HttpContext context, string code, string message, int status = 401)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(new Laplace.Api.Contracts.ErrorResponse(
            new Laplace.Api.Contracts.ErrorBody("authentication_error", code, message)));
    }
}

internal static class OperatorAuth
{
    public const string TokenHeader = "X-Laplace-Operator-Token";
    public static bool IsAuthorized(HttpRequest request, LaplaceAuthOptions options)
        => request.HttpContext.Items.TryGetValue("laplace.platform_authorized", out var authorized) && authorized is true
            || HasCredential(request, options);

    public static bool HasCredential(HttpRequest request, LaplaceAuthOptions options)
    {
        if (request.HttpContext.Items.ContainsKey(WorkloadMiddleware.Identity)) return false;
        if (options.DevPrincipalActive && !request.Headers.ContainsKey("Authorization")
            && !request.Headers.ContainsKey("X-Api-Key") && !request.Headers.ContainsKey(TokenHeader)) return true;
        if (string.IsNullOrWhiteSpace(options.OperatorToken)) return false;
        var presented = request.Headers[TokenHeader].ToString();
        if (string.IsNullOrWhiteSpace(presented)) return false;
        var a = System.Text.Encoding.UTF8.GetBytes(presented);
        var b = System.Text.Encoding.UTF8.GetBytes(options.OperatorToken);
        return a.Length == b.Length && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(a, b);
    }
}
