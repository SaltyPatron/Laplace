using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Laplace.Endpoints.OpenAICompat.Auth;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed class WorkloadIdentityTests : IDisposable
{
    private readonly string _file = Path.GetTempFileName();
    private readonly RSA _rsa = RSA.Create(2048);
    private readonly WorkloadGrant _grant = new(Guid.NewGuid(), Guid.NewGuid(), "fixture", "tests",
        "verification", ["runtime.read", "mcp.read"], DateTimeOffset.UtcNow.AddHours(1), true);
    private const string Issuer = "https://issuer.invalid/v1/identity/oidc";
    private const string Audience = "urn:laplace:test:verification";
    private RsaSecurityKey Key => new(_rsa) { KeyId = "current" };

    public void Dispose()
    {
        File.Delete(_file);
        File.Delete(Path.ChangeExtension(_file, "github.json"));
        _rsa.Dispose();
    }

    private WorkloadIdentity Service(WorkloadGrant grant)
    {
        File.WriteAllText(_file, JsonSerializer.Serialize(new WorkloadPolicy(Issuer, Audience, "test",
            "laplace-test-verify", [grant]), WorkloadPolicy.Json));
        return new WorkloadIdentity(_file, issuer =>
        {
            var metadata = new OpenIdConnectConfiguration { Issuer = issuer };
            metadata.SigningKeys.Add(Key);
            return new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
        });
    }

    private string Token(string issuer = Issuer, string audience = Audience, Guid? subject = null,
        int minutes = 5, string environment = "test", SecurityKey? key = null)
    {
        var now = DateTime.UtcNow;
        var start = minutes < 0 ? now.AddMinutes(-5) : now;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer, Audience = audience, Expires = now.AddMinutes(minutes), IssuedAt = start, NotBefore = start,
            SigningCredentials = new SigningCredentials(key ?? Key, SecurityAlgorithms.RsaSha256),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = (subject ?? _grant.Subject).ToString(), ["laplace_environment"] = environment,
                ["laplace_role"] = "laplace-test-verify", ["jti"] = Guid.NewGuid().ToString(),
                ["tenant"] = "untrusted", ["role"] = "administrator"
            }
        });
    }

    [Fact]
    public async Task GitHubDeliveryRequiresTheEnrolledMainWorkflowAndLiveReadOnlyGrant()
    {
        const string repo = "org/product", site = "staging", audience = "urn:laplace:staging:verification";
        var grant = _grant with { Workspace = "deployment-verification", Owner = "Laplace-Operations",
            Purpose = "deployment verification", Scopes = ["runtime.read"] };
        void Write(WorkloadGrant g) => File.WriteAllText(_file, JsonSerializer.Serialize(
            new WorkloadPolicy(Issuer, audience, site, "laplace-staging-verify", [g]), WorkloadPolicy.Json));
        Write(grant);
        var service = new WorkloadIdentity(_file, issuer =>
        {
            Assert.Equal(GitHubDelivery.Issuer, issuer);
            var metadata = new OpenIdConnectConfiguration { Issuer = issuer };
            metadata.SigningKeys.Add(Key);
            return new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
        });
        string Job(string claim = "event_name", string value = "push", SecurityKey? key = null)
        {
            var now = DateTime.UtcNow;
            var claims = new Dictionary<string, object> {
                ["sub"] = $"repo:{repo}:environment:{site}", ["environment"] = site,
                ["repository"] = repo, ["repository_id"] = "123", ["repository_owner_id"] = "42",
                ["runner_environment"] = "self-hosted", ["event_name"] = "workflow_dispatch",
                ["ref"] = "refs/heads/main", ["workflow_ref"] = $"{repo}/.github/workflows/laplace.yml@refs/heads/main"
            };
            claims[claim] = value;
            return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor {
                Issuer = GitHubDelivery.Issuer, Audience = audience, IssuedAt = now, NotBefore = now,
                Expires = now.AddMinutes(5), Claims = claims,
                SigningCredentials = new SigningCredentials(key ?? Key, SecurityAlgorithms.RsaSha256)
            });
        }
        var token = Job();
        Assert.Null(await service.AuthenticateAsync(token, default));
        var path = Path.ChangeExtension(_file, "github.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new GitHubDelivery(site, grant.PrincipalId, repo, "123", "42"),
            WorkloadPolicy.Json));
        await AssertHttp(service, token, grant);
        Assert.NotNull(await service.AuthenticateAsync(Job("sub", "repo:org@42/product@123:environment:staging"), default));
        using var wrong = RSA.Create(2048);
        foreach (var invalid in new[] { Job("sub", "repo:org/product:environment:production"),
            Job("environment", "production"), Job("repository", "org/fork"), Job("repository_id", "124"),
            Job("repository_owner_id", "43"), Job("runner_environment", "github-hosted"),
            Job("event_name", "pull_request"), Job("ref", "refs/heads/dev"),
            Job("workflow_ref", $"{repo}/.github/workflows/other.yml@refs/heads/main"),
            Job(key: new RsaSecurityKey(wrong) { KeyId = "current" }) })
            Assert.Null(await service.AuthenticateAsync(invalid, default));
        foreach (var invalid in new[] { grant with { Enabled = false }, grant with { PrincipalId = Guid.NewGuid() },
            grant with { ExpiresAt = DateTimeOffset.UtcNow.AddHours(-1) }, grant with { Workspace = "other" },
            grant with { Scopes = ["runtime.read", "substrate.read"] } })
        {
            Write(invalid);
            Assert.Null(await service.AuthenticateAsync(token, default));
        }
        Write(grant);
        File.Delete(path);
        Assert.Null(await service.AuthenticateAsync(token, default));
    }

    [Fact]
    public async Task SignedAssertionsRequireBoundTrustAndAnActiveGrant()
    {
        var service = Service(_grant);
        var token = Token();
        var tenant = await service.AuthenticateAsync(token, default);
        Assert.Equal("fixture", tenant?.TenantId);
        Assert.Equal(_grant.PrincipalId.ToString(), tenant!.Claims["principal_id"]);
        using var wrong = RSA.Create(2048);
        foreach (var invalid in new[] { Token("https://wrong.invalid"), Token(audience: Audience + "/"),
            Token(subject: Guid.NewGuid()), Token(minutes: -1), Token(minutes: 11), Token(environment: "production"),
            Token(key: new RsaSecurityKey(wrong) { KeyId = "current" }), "bad.assertion.here" })
            Assert.Null(await service.AuthenticateAsync(invalid, default));
        Service(_grant with { Enabled = false });
        Assert.Null(await service.AuthenticateAsync(token, default));
        Service(_grant with { ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) });
        Assert.Null(await service.AuthenticateAsync(token, default));
    }

    [SkippableFact]
    public async Task OpenBaoAssertionThroughHttp()
    {
        var file = Environment.GetEnvironmentVariable("LAPLACE_TEST_POLICY");
        Skip.If(string.IsNullOrEmpty(file), "Run Laplace-Operations/tests/workload-identity.py --api");
        var keys = Environment.GetEnvironmentVariable("LAPLACE_TEST_JWKS")!;
        var service = new WorkloadIdentity(file, issuer =>
        {
            var metadata = new OpenIdConnectConfiguration { Issuer = issuer };
            foreach (var key in new JsonWebKeySet(keys).GetSigningKeys()) metadata.SigningKeys.Add(key);
            return new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
        });
        var token = Environment.GetEnvironmentVariable("LAPLACE_TEST_ASSERTION")!;
        var grant = JsonSerializer.Deserialize<WorkloadPolicy>(File.ReadAllText(file!), WorkloadPolicy.Json)!.Grants.Single();
        await AssertHttp(service, token, grant);
        if (Environment.GetEnvironmentVariable("LAPLACE_TEST_READONLY_DB") is { Length: > 0 } dsn)
            await AssertPopulatedRead(service, token, dsn);
    }

    private static async Task AssertPopulatedRead(WorkloadIdentity service, string token, string dsn)
    {
        var connection = new Npgsql.NpgsqlConnectionStringBuilder(dsn)
        {
            Options = "-c default_transaction_read_only=on -c statement_timeout=30000"
        };
        using var factory = new GoldenFactory();
        using var app = factory.WithWebHostBuilder(host => host.ConfigureTestServices(services =>
        {
            services.AddSingleton(service);
            services.AddSingleton(_ => new SubstrateClient(connection.ConnectionString));
            services.AddSingleton<ISubstrateClient>(sp => sp.GetRequiredService<SubstrateClient>());
            services.PostConfigure<LaplaceAuthOptions>(options => { options.Mode = "identity"; options.DevPrincipal = null; });
        }));
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var op = await client.PostAsJsonAsync("/v1/op", new { name = "ops.substrate_counts", max_rows = 20 });
        op.EnsureSuccessStatusCode();
        var counts = await op.Content.ReadFromJsonAsync<JsonObject>();
        var rows = counts!["rows"]!.AsArray();
        Assert.Contains(rows, r => r!["metric"]!.ToString().StartsWith("entities", StringComparison.Ordinal)
            && long.Parse(r["value"]!.ToString()) > 0);
        var payload = new { text = "Laplace deployment validation." };
        using var proof = await client.PostAsJsonAsync("/v1/explore/storage-proof", payload);
        proof.EnsureSuccessStatusCode();
        var data = await proof.Content.ReadFromJsonAsync<JsonObject>();
        Assert.True(data!["perfcache_aligned"]!.GetValue<bool>());
        Assert.NotEmpty(data["invariants"]!.AsArray());
        Assert.All(data["invariants"]!.AsArray(), row => Assert.True(row!["passed"]!.GetValue<bool>()));
        using var decomposition = await client.PostAsJsonAsync("/v1/explore/decompose", payload);
        decomposition.EnsureSuccessStatusCode();
        var root = await decomposition.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal(data["root_id_hex"]!.ToString(), root!["root_id_hex"]!.ToString());
        if (Environment.GetEnvironmentVariable("LAPLACE_TEST_OPERATION_CASES") is { Length: > 0 } cases)
            await OperationReplay.CheckAsync(client, cases);
    }

    private static async Task AssertHttp(WorkloadIdentity service, string token, WorkloadGrant grant)
    {
        using var factory = new GoldenFactory();
        using var app = factory.WithWebHostBuilder(host => host.ConfigureTestServices(services =>
        {
            services.AddSingleton(service);
            services.PostConfigure<LaplaceAuthOptions>(options => { options.Mode = "identity"; options.DevPrincipal = "sandbox"; });
        }));
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var me = await client.GetFromJsonAsync<JsonObject>("/v1/auth/me");
        Assert.Equal("workload", me!["principal"]!["kind"]!.GetValue<string>());
        var access = await client.GetFromJsonAsync<JsonObject>("/v1/access");
        Assert.Equal(grant.PrincipalId.ToString(), access!["workload"]!["principal_id"]!.GetValue<string>());
        Assert.Null(access["platform"]!["role"]);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/v1/admin/ingest/runs")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/v1/billing/operator/keys", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/v1/op", new { name = "write" })).StatusCode);
        client.DefaultRequestHeaders.Add("X-Laplace-Tenant", "other");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/v1/access")).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Laplace-Tenant");
        client.DefaultRequestHeaders.Add("X-Laplace-Operator-Token", GoldenFactory.OperatorToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/v1/access")).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Laplace-Operator-Token");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "broken.assertion.here");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/v1/access")).StatusCode);
    }

    [Fact]
    public async Task HttpAndMcpRecheckScopeAndPrincipalOnEachRequest()
    {
        var service = Service(_grant);
        await AssertHttp(service, Token(), _grant);
        using var factory = new GoldenFactory();
        using var app = factory.WithWebHostBuilder(host => host.ConfigureTestServices(services => services.AddSingleton(service)));
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token());
        using var init = await client.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "initialize",
            @params = new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "test", version = "1" } } });
        init.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Add("Mcp-Session-Id", init.Headers.GetValues("Mcp-Session-Id").Single());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token());
        var list = new { jsonrpc = "2.0", id = 2, method = "tools/list" };
        using var response = await client.PostAsJsonAsync("/v1/mcp", list);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonObject>();
        var names = body!["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()).ToArray();
        Assert.Contains("health", names);
        Assert.DoesNotContain("witness", names);
        Assert.DoesNotContain("op", names);
        Assert.DoesNotContain("code_search", names);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/v1/op", new { name = "laplace_coord" })).StatusCode);
        foreach (var name in new[] { "op", "witness", "feedback", "chat", "reindex", "ingest" })
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/mcp", new
            { jsonrpc = "2.0", id = 3, method = "tools/call", @params = new { name, arguments = new { } } })).StatusCode);
        Service(_grant with { Scopes = ["mcp.read", "substrate.read"] });
        var expanded = await (await client.PostAsJsonAsync("/mcp", list)).Content.ReadFromJsonAsync<JsonObject>();
        Assert.Contains(expanded!["result"]!["tools"]!.AsArray(), tool => tool!["name"]!.ToString() == "op");
        Assert.Contains(expanded!["result"]!["tools"]!.AsArray(), tool => tool!["name"]!.ToString() == "code_search");
        var localSearch = new { jsonrpc = "2.0", id = 5, method = "tools/call",
            @params = new { name = "code_search", arguments = new { query = "test", source = "workspace" } } };
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/mcp", localSearch)).StatusCode);
        var maintenance = new { jsonrpc = "2.0", id = 4, method = "tools/call",
            @params = new { name = "op", arguments = new { name = "ops.cancel_backend" } } };
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/mcp", maintenance)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/v1/op", new { name = "ops.cancel_backend" })).StatusCode);
        Service(_grant with { Scopes = ["runtime.read"] });
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/v1/mcp", list)).StatusCode);
        Service(_grant with { Enabled = false });
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/mcp", list)).StatusCode);
    }
}
