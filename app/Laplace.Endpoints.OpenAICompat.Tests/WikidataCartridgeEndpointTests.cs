using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Laplace.Endpoints.OpenAICompat.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed class WikidataCartridgeEndpointTests
{
    private static readonly Guid AdminUser = Guid.Parse("7d2b4e8f-3a1c-4f9b-8e2d-5a6c7b8d9e02");

    private sealed class AdminStore(string? role) : IPlatformAccessStore
    {
        public Task<string?> RoleAsync(Guid user, CancellationToken ct) => Task.FromResult(role);
        public Task<IReadOnlyList<PlatformPerson>> PeopleAsync(string search, CancellationToken ct) => Task.FromResult<IReadOnlyList<PlatformPerson>>([]);
        public Task<IReadOnlyList<PlatformRoleEvent>> EventsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<PlatformRoleEvent>>([]);
        public Task SetRoleAsync(Guid user, string? role, Guid? actor, CancellationToken ct, bool onlyIfNeverAssigned = false) => Task.CompletedTask;
    }

    private sealed class TestIdentity(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(Request.Headers.ContainsKey("Test-Signed-In")
            ? AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(LaplaceClaimTypes.User, AdminUser.ToString()), new Claim(LaplaceClaimTypes.Tenant, "test-workspace")], Scheme.Name)), Scheme.Name))
            : AuthenticateResult.NoResult());
    }

    private sealed class TestResolver : ITenantResolver
    {
        public ValueTask<TenantContext> ResolveAsync(HttpContext context, CancellationToken ct)
        {
            context.Items["laplace.workspace_role"] = "owner";
            return ValueTask.FromResult(context.User.Identity?.IsAuthenticated == true
                ? new TenantContext("test-workspace", "browser", new Dictionary<string, string> { ["user_id"] = AdminUser.ToString() })
                : new TenantContext("test-workspace", "header", TenantContext.NoClaims));
        }
    }

    private sealed class Factory(string? role) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IHostedService>();
            services.RemoveAll<IPlatformAccessStore>(); services.AddSingleton<IPlatformAccessStore>(new AdminStore(role));
            services.RemoveAll<ITenantResolver>(); services.AddSingleton<ITenantResolver, TestResolver>();
            services.RemoveAll<ISubstrateClient>(); services.AddSingleton<ISubstrateClient, FakeSubstrateClient>();
            services.PostConfigure<LaplaceAuthOptions>(o => { o.Mode = "identity"; o.DevPrincipal = null; });
            services.PostConfigure<StripeBillingOptions>(TestBillingOptions.IsolateFromHostStripe);
            services.AddAuthentication(o => o.DefaultAuthenticateScheme = "wikidata-test")
                .AddScheme<AuthenticationSchemeOptions, TestIdentity>("wikidata-test", _ => { });
        });

        public HttpClient Client(bool signedIn)
        {
            var client = CreateClient(new() { BaseAddress = new Uri("https://localhost") });
            if (signedIn) client.DefaultRequestHeaders.Add("Test-Signed-In", "yes");
            client.DefaultRequestHeaders.Add("X-Laplace-Request", "1");
            return client;
        }
    }

    [Fact]
    public async Task WikidataCartridges_RequiresAuthAndListsCuratedCatalog()
    {
        using var factory = new Factory("operator");
        using var anon = factory.Client(signedIn: false);
        using var denied = await anon.GetAsync("/v1/admin/ingest/wikidata/cartridges");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        using var client = factory.Client(signedIn: true);
        using var response = await client.GetAsync("/v1/admin/ingest/wikidata/cartridges");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        Assert.Equal("list", root.GetProperty("object").GetString());
        Assert.True(root.GetProperty("extractor_available").GetBoolean());

        var ids = root.GetProperty("cartridges").EnumerateArray()
            .Select(static el => el.GetProperty("id").GetString())
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("catalog", ids);
        Assert.Contains("mathematics", ids);
        Assert.Contains("formulas", ids);
        Assert.Contains("physics", ids);
        Assert.Contains("computer-science", ids);
    }

    [Fact]
    public async Task WikidataExtract_RejectsInvalidIdsAndUnknownCartridge()
    {
        using var factory = new Factory("operator");
        using var client = factory.Client(signedIn: true);

        using var empty = await client.PostAsJsonAsync("/v1/admin/ingest/wikidata/extract", new { });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        using var badQid = await client.PostAsJsonAsync("/v1/admin/ingest/wikidata/extract", new
        {
            qids = new[] { "not-a-qid" }
        });
        Assert.Equal(HttpStatusCode.BadRequest, badQid.StatusCode);

        using var badCart = await client.PostAsJsonAsync("/v1/admin/ingest/wikidata/extract", new
        {
            cartridge = "nonexistent-cartridge"
        });
        Assert.Equal(HttpStatusCode.BadRequest, badCart.StatusCode);
    }

    [Fact]
    public async Task Firmwares_ExposesFullDirectiveSetWithoutSilentlyDropping()
    {
        using var factory = new Factory("operator");
        using var client = factory.Client(signedIn: true);

        using var response = await client.GetAsync("/v1/firmwares");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = json.RootElement.GetProperty("data").EnumerateArray().ToList();
        var program = data.First(static el => el.GetProperty("id").GetString() == "program");
        Assert.True(program.GetProperty("available_on_disk").GetBoolean());
        var directives = program.GetProperty("directives");
        Assert.True(
            directives.TryGetProperty("role_by", out _) || directives.TryGetProperty("roles", out _)
            || directives.TryGetProperty("lateral_relation", out _) || directives.TryGetProperty("lateral", out _),
            $"Expected full firmware directives, got: {directives.GetRawText()}");
    }

    [Fact]
    public async Task IngestSources_ExposesFetchableMetadataForMathAndRiemannSources()
    {
        using var factory = new Factory("operator");
        using var client = factory.Client(signedIn: true);

        using var response = await client.GetAsync("/v1/admin/ingest/sources");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var entries = json.RootElement.GetProperty("entries").EnumerateArray()
            .Where(static e => e.GetProperty("kind").GetString() == "recipe_source")
            .ToDictionary(static e => e.GetProperty("name").GetString()!, StringComparer.Ordinal);

        Assert.True(entries.TryGetValue("alpoge-rh-2026", out var alpoge), "Expected alpoge-rh-2026 in /v1/admin/ingest/sources");
        Assert.True(alpoge.GetProperty("fetchable").GetBoolean());
        Assert.Equal("Alpoge", alpoge.GetProperty("data_set").GetString());
        Assert.Equal("alpoge", alpoge.GetProperty("fetch_kind").GetString());

        Assert.True(entries.TryGetValue("openai-erh-2026", out var erh), "Expected openai-erh-2026 in /v1/admin/ingest/sources");
        Assert.True(erh.GetProperty("fetchable").GetBoolean());
        Assert.Equal("OpenAI-Math", erh.GetProperty("data_set").GetString());
        Assert.Equal("erh", erh.GetProperty("fetch_kind").GetString());

        Assert.True(entries.TryGetValue("wikidata-math", out var wdMath), "Expected wikidata-math in /v1/admin/ingest/sources");
        Assert.True(wdMath.GetProperty("fetchable").GetBoolean());
        Assert.Equal("Wikidata-Math", wdMath.GetProperty("data_set").GetString());
        Assert.Equal("wikidata-cartridge", wdMath.GetProperty("fetch_kind").GetString());

        Assert.True(entries.TryGetValue("chess-com", out var chess), "Expected chess-com in /v1/admin/ingest/sources");
        Assert.False(chess.GetProperty("fetchable").GetBoolean());
    }

    [Fact]
    public async Task IngestFetch_EnforcesAuthAndRejectsUnknownOrHeldDatasets()
    {
        using var factory = new Factory("operator");
        using var anon = factory.Client(signedIn: false);
        using var denied = await anon.PostAsJsonAsync("/v1/admin/ingest/fetch", new { source = "alpoge-rh-2026" });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        using var client = factory.Client(signedIn: true);

        using var empty = await client.PostAsJsonAsync("/v1/admin/ingest/fetch", new { source = "" });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        using var unknown = await client.PostAsJsonAsync("/v1/admin/ingest/fetch", new { source = "nonexistent-corpus-xyz" });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Contains("unknown_dataset", await unknown.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var held = await client.PostAsJsonAsync("/v1/admin/ingest/fetch", new { source = "chess-com" });
        Assert.Equal(HttpStatusCode.BadRequest, held.StatusCode);
        Assert.Contains("held_dataset", await held.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
