using System.Security.Cryptography;
using System.Text.Json;
using Laplace.Api.Contracts;
using Laplace.Endpoints.OpenAICompat.Auth;
using Laplace.Native;
using Microsoft.AspNetCore.DataProtection;

namespace Laplace.Endpoints.OpenAICompat;

internal static class SynthesisDownloads
{
    private sealed record Artifact(string Path, long Size, string Digest, string Scope, string[] Witnesses, string Authority);
    internal sealed record DownloadRequest(string Ticket);

    private static ITimeLimitedDataProtector? Protector(HttpContext http, TenantContext tenant)
    {
        var principal = tenant.AuthKind switch
        {
            "browser" when tenant.Claims.TryGetValue("user_id", out var id) && Guid.TryParse(id, out var user) => "user/" + user,
            "api_key" when http.Items["laplace.api_key_scope"] is string key => "key/" + key,
            _ => null
        };
        return principal == null ? null : http.RequestServices.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("Laplace.Synthesis.v1", tenant.TenantId, principal).ToTimeLimitedDataProtector();
    }

    private static string Authority(AuthorityScopePolicy.Resolution auth) => JsonSerializer.Serialize(new {
        auth.Scope.Scoped, auth.Scope.MinTrust, auth.Scope.Capabilities,
        ids = (auth.Scope.Witnesses ?? []).Select(id => id.ToHex()).Order(StringComparer.Ordinal)
    });

    internal static async Task<(string? Ticket, string? Digest)> IssueAsync(HttpRequest request, TenantContext tenant,
        SynthesisExportRequest payload, AuthorityScopePolicy.Resolution auth, FoundryExportResult export, CancellationToken ct)
    {
        var protector = Protector(request.HttpContext, tenant);
        if (protector == null || !File.Exists(export.OutputPath)) return default;
        await using var stream = File.OpenRead(export.OutputPath);
        if (stream.Length != export.Bytes || stream.Length == 0) return default;
        var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
        var scope = string.IsNullOrWhiteSpace(payload.Scope) ? request.Headers[AuthorityScopePolicy.ScopeHeader].ToString() : payload.Scope;
        var witnesses = payload.Witnesses is { Count: > 0 } ? payload.Witnesses.ToArray()
            : request.Headers[AuthorityScopePolicy.WitnessesHeader].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var artifact = new Artifact(export.OutputPath, stream.Length, digest, scope, witnesses, Authority(auth));
        return (protector.Protect(JsonSerializer.Serialize(artifact), TimeSpan.FromHours(1)), digest);
    }

    internal static async Task<IResult> RetrieveAsync(HttpContext http, DownloadRequest body, ITenantResolver tenants, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var tenant = await tenants.ResolveAsync(http, ct);
        var protector = Protector(http, tenant);
        if (protector == null || string.IsNullOrEmpty(body.Ticket)) return Results.NotFound();
        Artifact? artifact;
        try { artifact = JsonSerializer.Deserialize<Artifact>(protector.Unprotect(body.Ticket)); }
        catch (CryptographicException) { return Results.NotFound(); }
        if (artifact == null) return Results.NotFound();
        var auth = AuthorityScopePolicy.Resolve(http.Request, tenant, (uint)(LaplaceNative.LP_CAP_READ | LaplaceNative.LP_CAP_EXPORT),
            false, artifact.Scope, artifact.Witnesses.Length == 0 ? null : artifact.Witnesses);
        if (!auth.Allowed || Authority(auth) != artifact.Authority) return Results.StatusCode(403);
        FileStream stream;
        try { stream = File.OpenRead(artifact.Path); }
        catch (IOException) { return Results.NotFound(); }
        if (stream.Length != artifact.Size || Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct)) != artifact.Digest)
        {
            await stream.DisposeAsync();
            return Results.Conflict();
        }
        stream.Position = 0;
        http.Response.RegisterForDispose(stream);
        return Results.File(stream, "application/octet-stream", Path.GetFileName(artifact.Path));
    }
}
