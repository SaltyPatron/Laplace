using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Laplace.Engine.Core;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Laplace.Endpoints.OpenAICompat.Auth;

// The issuer identifies an entity. Workspace membership and permissions come
// only from the installation's protected policy, never from the assertion.
internal sealed record WorkloadGrant(Guid Subject, Guid PrincipalId, string Workspace,
    string Owner, string Purpose, string[] Scopes, DateTimeOffset ExpiresAt, bool Enabled);

internal sealed record WorkloadSigningKey(string Kty, string Use, string Alg, string Kid, string N, string E)
{
    internal SecurityKey ToSecurityKey()
    {
        if (Kty != "RSA" || Use != "sig" || Alg != "RS256" ||
            string.IsNullOrWhiteSpace(Kid) || string.IsNullOrWhiteSpace(N) || string.IsNullOrWhiteSpace(E))
            throw new InvalidDataException("Invalid local workload signing key.");
        var rsa = new RSAParameters
        {
            Modulus = Base64UrlEncoder.DecodeBytes(N),
            Exponent = Base64UrlEncoder.DecodeBytes(E)
        };
        if (rsa.Modulus.Length < 256 || rsa.Exponent.Length == 0)
            throw new InvalidDataException("Local workload signing key must be at least 2048-bit RSA.");
        return new RsaSecurityKey(rsa) { KeyId = Kid };
    }
}

internal sealed record WorkloadPolicy(string Issuer, string Audience, string Environment,
    string Role, WorkloadGrant[] Grants, WorkloadSigningKey? SigningKey = null)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    internal void Validate()
    {
        bool validIssuer;
        if (SigningKey is not null)
        {
            _ = SigningKey.ToSecurityKey();
            validIssuer = Issuer == $"urn:laplace:local:{Environment}" ||
                (Uri.TryCreate(Issuer, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
                 uri.UserInfo == "" && uri.Query == "" && uri.Fragment == "");
        }
        else
        {
            validIssuer = Issuer == GitHubDelivery.Issuer;
        }
        if (!validIssuer ||
            !ConversationContent.IsValidIdentifier(Environment) || !ConversationContent.IsValidIdentifier(Role) ||
            Audience != $"urn:laplace:{Environment}:verification" || Role != $"laplace-{Environment}-verify" ||
            Grants is null ||
            Grants.Any(g => g is null || g.Subject == Guid.Empty || g.PrincipalId == Guid.Empty ||
                !ConversationContent.IsValidIdentifier(g.Workspace) || string.IsNullOrWhiteSpace(g.Owner) ||
                string.IsNullOrWhiteSpace(g.Purpose) || g.Scopes is not { Length: > 0 } ||
                g.Scopes.Any(s => s is not ("runtime.read" or "explore.read" or "mcp.read" or "substrate.read"))) ||
            Grants.DistinctBy(g => g.Subject).Count() != Grants.Length ||
            Grants.DistinctBy(g => g.PrincipalId).Count() != Grants.Length)
            throw new InvalidDataException("Invalid workload identity policy.");
    }
}

internal sealed class WorkloadIdentity
{
    private readonly string? _path;
    private readonly Func<string, IConfigurationManager<OpenIdConnectConfiguration>> _discovery;
    private readonly Lock _gate = new();
    private IConfigurationManager<OpenIdConnectConfiguration>? _github;
    private static readonly JsonWebTokenHandler Handler = new() { MapInboundClaims = false };

    public WorkloadIdentity() : this(LaplaceInstall.TryReadConfig("LAPLACE_WORKLOAD_POLICY_FILE")
        ?? (OperatingSystem.IsLinux() ? "/etc/laplace/workloads.json" : null),
        issuer => new ConfigurationManager<OpenIdConnectConfiguration>(
            issuer + "/.well-known/openid-configuration", new OpenIdConnectConfigurationRetriever(),
            new HttpDocumentRetriever { RequireHttps = true })) { }

    internal WorkloadIdentity(string? path, Func<string, IConfigurationManager<OpenIdConnectConfiguration>> discovery)
        => (_path, _discovery) = (path, discovery);

    private IConfigurationManager<OpenIdConnectConfiguration> GitHubDiscovery()
    {
        lock (_gate) return _github ??= _discovery(GitHubDelivery.Issuer);
    }

    public async Task<TenantContext?> AuthenticateAsync(string assertion, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_path) || !Handler.CanReadToken(assertion)) return null;
        if (!Path.IsPathFullyQualified(_path)) throw new InvalidDataException();
        // Re-read on every authenticated request, including existing MCP sessions.
        // An atomic removal or disabled grant takes effect without a pool recycle.
        var policy = JsonSerializer.Deserialize<WorkloadPolicy>(await File.ReadAllBytesAsync(_path, ct), WorkloadPolicy.Json)
            ?? throw new InvalidDataException();
        policy.Validate();
        // Use the unverified issuer only to select a configured trust root.
        // No URL or signing key is ever taken from the incoming assertion.
        string issuer;
        try { issuer = Handler.ReadJsonWebToken(assertion).Issuer; }
        catch (Exception e) when (e is ArgumentException or SecurityTokenException or JsonException or FormatException)
        {
            return null;
        }
        GitHubDelivery? delivery = null;
        IEnumerable<SecurityKey> signingKeys;
        IConfigurationManager<OpenIdConnectConfiguration>? manager = null;
        if (issuer == GitHubDelivery.Issuer)
        {
            delivery = await GitHubDelivery.ReadAsync(_path, policy, ct);
            if (delivery is null) return null;
            manager = GitHubDiscovery();
            var metadata = await manager.GetConfigurationAsync(ct);
            if (metadata.Issuer != issuer) throw new InvalidDataException();
            signingKeys = metadata.SigningKeys;
        }
        else if (policy.SigningKey is not null && issuer == policy.Issuer)
        {
            signingKeys = [policy.SigningKey.ToSecurityKey()];
        }
        else
        {
            return null;
        }
        var result = await Handler.ValidateTokenAsync(assertion, new TokenValidationParameters
        {
            ValidIssuer = issuer, ValidateIssuer = true,
            ValidAudience = policy.Audience, ValidateAudience = true, IgnoreTrailingSlashWhenValidatingAudience = false,
            RequireSignedTokens = true, ValidateIssuerSigningKey = true, IssuerSigningKeys = signingKeys,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256], TryAllIssuerSigningKeys = false,
            RequireExpirationTime = true, ValidateLifetime = true, ClockSkew = TimeSpan.Zero,
            IncludeTokenOnFailedValidation = false
        });
        if (!result.IsValid)
        {
            if (result.Exception is SecurityTokenSignatureKeyNotFoundException) manager?.RequestRefresh();
            return null;
        }
        if (result.SecurityToken is not JsonWebToken token || token.Audiences.Count() != 1 ||
            token.IssuedAt > DateTime.UtcNow || token.ValidTo <= token.IssuedAt ||
            token.ValidTo - token.IssuedAt > TimeSpan.FromMinutes(10)) return null;
        WorkloadGrant? grant;
        if (delivery is not null)
            grant = delivery.Match(token, policy);
        else
        {
            if (!Guid.TryParseExact(token.Subject, "D", out var source) ||
                !token.TryGetPayloadValue<string>("laplace_environment", out var environment) ||
                environment != policy.Environment ||
                !token.TryGetPayloadValue<string>("laplace_role", out var role) || role != policy.Role) return null;
            grant = policy.Grants.SingleOrDefault(g => g.Subject == source);
        }
        if (grant is not { Enabled: true } || grant.ExpiresAt <= DateTimeOffset.UtcNow) return null;
        return new(grant.Workspace, "workload", new Dictionary<string, string>
        {
            ["principal_id"] = grant.PrincipalId.ToString("D"),
            ["environment"] = policy.Environment, ["scope"] = string.Join(' ', grant.Scopes),
            ["expires_at"] = (grant.ExpiresAt.UtcDateTime < token.ValidTo ? grant.ExpiresAt.UtcDateTime : token.ValidTo).ToString("O")
        });
    }
}
