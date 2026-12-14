using System.Security.Claims;
using Laplace.Api.Contracts;
using Laplace.Endpoints.OpenAICompat.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Laplace.Endpoints.OpenAICompat;

internal static class IdentityEndpoints
{
    public static void MapIdentityEndpoints(this WebApplication app)
    {
        app.MapGet("/v1/auth/config", (BrowserAuthSettings settings) =>
            Results.Json(new AuthConfigResponse(
                settings.Providers.Select(ProviderView).ToArray())))
            .WithTags("identity")
            .Produces<AuthConfigResponse>();

        app.MapGet("/v1/auth/me", async (HttpContext context, BrowserAuthSettings settings, IOptions<LaplaceAuthOptions> auth,
            ITenantResolver resolver, CancellationToken ct) =>
        {
            var principal = context.User;
            var devPrincipal = auth.Value.DevPrincipalActive ? auth.Value.DevPrincipal!.Trim() : null;
            var providers = settings.Providers.Select(ProviderView).ToArray();
            if (!TryIdentity(principal, out var userId, out var tenantId))
            {
                // Service principals (workload API keys, the installation operator credential)
                // are real identities: report them so clients and tests are not shown as signed out.
                var resolved = await resolver.ResolveAsync(context, ct);
                var operatorCredential = OperatorAuth.HasCredential(context.Request, auth.Value) && !auth.Value.DevPrincipalActive;
                AuthPrincipalView? service = resolved.AuthKind == "api_key"
                    ? new AuthPrincipalView("api_key", resolved.TenantId, resolved.Claims.GetValueOrDefault("key_prefix"))
                    : resolved.AuthKind == "workload"
                        ? new AuthPrincipalView("workload", resolved.TenantId, resolved.Claims["principal_id"])
                    : operatorCredential ? new AuthPrincipalView("operator", resolved.TenantId, null) : null;
                return Results.Json(new AuthMeResponse(service is not null, null, providers, devPrincipal, service));
            }

            return Results.Json(new AuthMeResponse(
                true,
                new AuthUserView(
                    userId,
                    tenantId,
                    principal.FindFirstValue(ClaimTypes.Name),
                    principal.FindFirstValue(ClaimTypes.Email),
                    principal.FindFirstValue(LaplaceClaimTypes.Provider)),
                providers, devPrincipal, new AuthPrincipalView("browser", tenantId, null)));
        })
        .WithTags("identity")
        .Produces<AuthMeResponse>();

        app.MapGet("/v1/auth/login/{provider}", (
            string provider, string? returnUrl, HttpRequest request,
            BrowserAuthSettings settings) =>
        {
            if (!settings.TryGetProvider(provider, out var configured))
                return Results.Json(new ErrorResponse(new ErrorBody(
                    "authentication_error", "provider_not_configured",
                    $"Identity provider '{provider}' is not configured on this Laplace host.")),
                    statusCode: StatusCodes.Status404NotFound);

            var destination = LocalReturnUrl(returnUrl);
            if (settings.PublicOrigin is not null
                && !IsPublicOrigin(request, settings.PublicOrigin))
            {
                var login = new UriBuilder(settings.PublicOrigin)
                {
                    Path = $"/v1/auth/login/{Uri.EscapeDataString(configured.Scheme)}",
                    Query = $"returnUrl={Uri.EscapeDataString(destination)}"
                };
                return Results.Redirect(login.Uri.AbsoluteUri);
            }
            return Results.Challenge(
                new AuthenticationProperties { RedirectUri = destination },
                [configured.Scheme]);
        })
        .WithTags("identity")
        .Produces(StatusCodes.Status302Found)
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound);

        app.MapPost("/v1/auth/logout", async (HttpContext context) =>
        {
            await context.SignOutAsync(BrowserAuthSettings.CookieScheme);
            return Results.NoContent();
        })
        .WithTags("identity")
        .Produces(StatusCodes.Status204NoContent);

        app.MapGet("/v1/auth/sessions", async (
            HttpContext context, IIdentityStore store, CancellationToken ct) =>
        {
            if (!TryIdentity(context.User, out var userId, out _)) return Unauthorized();
            var current = context.User.FindFirstValue(LaplaceClaimTypes.WebSession);
            var sessions = await store.ListWebSessionsAsync(userId, ct);
            return Results.Json(new WebSessionsResponse(sessions.Select(session =>
                new WebSessionView(
                    session.SessionId,
                    session.CreatedAt,
                    session.LastSeenAt,
                    session.ExpiresAt,
                    string.Equals(session.SessionId, current, StringComparison.Ordinal))).ToArray()));
        })
        .WithTags("identity")
        .Produces<WebSessionsResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized);

        app.MapDelete("/v1/auth/sessions/{sessionId}", async (
            string sessionId, HttpContext context, IIdentityStore store, CancellationToken ct) =>
        {
            if (!TryIdentity(context.User, out var userId, out _)) return Unauthorized();
            await store.RevokeWebSessionAsync(sessionId, userId, ct);
            if (string.Equals(
                    sessionId,
                    context.User.FindFirstValue(LaplaceClaimTypes.WebSession),
                    StringComparison.Ordinal))
                await context.SignOutAsync(BrowserAuthSettings.CookieScheme);
            return Results.NoContent();
        })
        .WithTags("identity")
        .Produces(StatusCodes.Status204NoContent)
        .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized);

        app.MapGet("/v1/auth/conversations/receipts", async (
            string session, HttpContext context, IIdentityStore store, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            if (!TryIdentity(context.User, out var userId, out var tenantId)) return Unauthorized();
            if (!ConversationContent.IsValidIdentifier(session)) return Results.NotFound();
            return Results.Json(await store.RecentReceiptsAsync(tenantId, userId, session, ct));
        }).WithTags("identity").Produces<ReceiptReference[]>();

        app.MapGet("/v1/auth/conversations/receipts/{turn}/{response}", async (
            string session, string turn, string response, HttpContext context, IIdentityStore store, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            if (!TryIdentity(context.User, out var userId, out var tenantId)) return Unauthorized();
            return await OriginalReceipt.ReadAsync(context, store, tenantId, userId, session, turn, response, ct);
        }).WithTags("identity").Produces<OriginalReceipt>().Produces(StatusCodes.Status404NotFound);

        app.MapGet("/v1/auth/conversations", async (
            HttpContext context, IIdentityStore store, CancellationToken ct) =>
        {
            if (!TryIdentity(context.User, out var userId, out var tenantId)) return Unauthorized();
            var conversations = await store.ListConversationsAsync(userId, tenantId, ct);
            return Results.Json(new ConversationSessionsResponse(conversations));
        })
        .WithTags("identity")
        .Produces<ConversationSessionsResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized);
    }

    private static AuthProviderView ProviderView(ExternalOidcProvider provider) =>
        new(provider.Scheme, provider.DisplayName, $"/v1/auth/login/{provider.Scheme}");

    private static string LocalReturnUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !value.StartsWith("/", StringComparison.Ordinal)
            || value.StartsWith("//", StringComparison.Ordinal)
            || value.Contains('\\')
            || value.Length > 2048)
            return "/";
        return value;
    }

    private static bool IsPublicOrigin(HttpRequest request, Uri origin)
    {
        var forwardedProto = request.Headers["X-Forwarded-Proto"].FirstOrDefault();
        var scheme = !string.IsNullOrWhiteSpace(forwardedProto)
            ? forwardedProto.Split(',', 2)[0].Trim()
            : request.Scheme;

        var forwardedHost = request.Headers["X-Forwarded-Host"].FirstOrDefault();
        var host = !string.IsNullOrWhiteSpace(forwardedHost)
            ? HostString.FromUriComponent(forwardedHost.Split(',', 2)[0].Trim())
            : request.Host;

        static int? EffectivePort(string s, int? port) =>
            (string.Equals(s, "https", StringComparison.OrdinalIgnoreCase) && port == 443)
            || (string.Equals(s, "http", StringComparison.OrdinalIgnoreCase) && port == 80)
                ? null
                : port;

        var expectedPort = origin.IsDefaultPort ? (int?)null : origin.Port;
        return string.Equals(scheme, origin.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(host.Host, origin.Host, StringComparison.OrdinalIgnoreCase)
            && EffectivePort(scheme, host.Port) == expectedPort;
    }

    private static bool TryIdentity(
        ClaimsPrincipal principal, out Guid userId, out string tenantId)
    {
        userId = default;
        tenantId = principal.FindFirstValue(LaplaceClaimTypes.Tenant) ?? "";
        return principal.Identity?.IsAuthenticated == true
            && Guid.TryParse(principal.FindFirstValue(LaplaceClaimTypes.User), out userId)
            && !string.IsNullOrWhiteSpace(tenantId);
    }

    private static IResult Unauthorized() => Results.Json(
        new ErrorResponse(new ErrorBody(
            "authentication_error", "authentication_required", "Sign in to access this identity resource.")),
        statusCode: StatusCodes.Status401Unauthorized);

    internal sealed record AuthProviderView(string Id, string DisplayName, string LoginUrl);
    internal sealed record AuthConfigResponse(IReadOnlyList<AuthProviderView> Providers);
    internal sealed record AuthUserView(
        Guid Id, string TenantId, string? DisplayName, string? Email, string? Provider);
    /// <param name="DevPrincipal">The sandbox workspace an uncredentialed request acts as, when configured.</param>
    /// <param name="Kind">browser | api_key | operator.</param>
    /// <param name="Label">Key prefix for an API key; null otherwise. Never the secret.</param>
    internal sealed record AuthPrincipalView(string Kind, string TenantId, string? Label);
    internal sealed record AuthMeResponse(
        bool Authenticated, AuthUserView? User, IReadOnlyList<AuthProviderView> Providers, string? DevPrincipal = null,
        AuthPrincipalView? Principal = null);
    internal sealed record WebSessionsResponse(IReadOnlyList<WebSessionView> Sessions);
    internal sealed record ConversationSessionsResponse(IReadOnlyList<ConversationSessionView> Conversations);
}
