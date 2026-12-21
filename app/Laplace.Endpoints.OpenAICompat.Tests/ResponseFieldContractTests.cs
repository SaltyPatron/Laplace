using System.Net;
using System.Net.Http.Json;
using Laplace.Api.Contracts;
using Laplace.Endpoints.OpenAICompat.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed class ResponseFieldContractTests
{
    private sealed class Factory(bool authenticated = true) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IHostedService>();
            services.RemoveAll<ISubstrateClient>();
            services.AddSingleton<ISubstrateClient, FakeSubstrateClient>();
            services.PostConfigure<LaplaceAuthOptions>(options =>
            {
                options.Mode = "key";
                options.DevPrincipal = authenticated ? "response-field-test" : null;
            });
            services.PostConfigure<StripeBillingOptions>(options =>
            {
                TestBillingOptions.IsolateFromHostStripe(options);
                options.Bypass = true;
            });
        });
    }

    [Theory]
    [InlineData("&fanout=64&nearest=8",64,8)]
    [InlineData("&fanout=4097",4097,0)]
    [InlineData("&nearest=257",0,257)]
    [InlineData("",0,0)]
    public async Task ReturnsTheSelectedNativeReadBounds(string options,int expectedFanout,int expectedNearest)
    {
        await using var factory = new Factory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/v1/explore/response-field?x=love&y=hate" + options);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var field = await response.Content.ReadFromJsonAsync<ResponseFieldResponse>();
        Assert.NotNull(field);
        Assert.Equal("response.field", field.Object);
        Assert.Equal(2, field.Rounds); Assert.Equal(expectedFanout, field.Fanout); Assert.Equal(expectedNearest, field.Nearest);
    }

    [Theory]
    [InlineData("x=love")]
    [InlineData("x=love&y=hate&fanout=0")]
    [InlineData("x=love&y=hate&fanout=-1")]
    [InlineData("x=love&y=hate&fanout=2147483648")]
    [InlineData("x=love&y=hate&nearest=-1")]
    [InlineData("x=love&y=hate&nearest=2147483648")]
    public async Task RejectsMissingOperandsAndInvalidBounds(string query)
    {
        await using var factory = new Factory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/v1/explore/response-field?" + query);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task RequiresAnAuthenticatedWorkspace()
    {
        await using var factory = new Factory(false);
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/v1/explore/response-field?x=love&y=hate");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task EntityLexiconRequiresOnlyOneReference()
    {
        await using var factory = new Factory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/v1/explore/lexicon?x=sediment");
        Assert.Equal(HttpStatusCode.OK,response.StatusCode);
        var field = await response.Content.ReadFromJsonAsync<ResponseFieldResponse>();
        Assert.NotNull(field);
        Assert.Equal("lexicon",field.Object);
        Assert.Equal(2,field.Rounds);
    }

    [Fact]
    public async Task LexiconReadHasItsOwnAuthenticatedEndpoint()
    {
        await using var factory = new Factory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/v1/explore/lexicon?x=light&y=dark");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var field = await response.Content.ReadFromJsonAsync<ResponseFieldResponse>();
        Assert.NotNull(field);
        Assert.Equal("lexicon", field.Object);
        Assert.Equal(0, field.Nearest);
        await using var anonymous = new Factory(false);
        using var unauthenticated = anonymous.CreateClient();
        using var refused = await unauthenticated.GetAsync("/v1/explore/lexicon?x=light&y=dark");
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }
}
