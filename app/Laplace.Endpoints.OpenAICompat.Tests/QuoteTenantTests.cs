using Laplace.Endpoints.OpenAICompat.Auth;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public class QuoteTenantTests
{
    [Theory]
    [InlineData("api_key", false)]
    [InlineData("browser", false)]
    [InlineData("dev", false)]
    [InlineData("header", true)]
    public void QuoteTenantRespectsWorkspace(string kind, bool hasHeader)
    {
        var actor = new TenantContext("team", kind, TenantContext.NoClaims);
        Assert.Equal("team", BillingEndpoints.QuoteTenant(actor, null, hasHeader));
        Assert.Equal("team", BillingEndpoints.QuoteTenant(actor, " team ", hasHeader));
        Assert.Null(BillingEndpoints.QuoteTenant(actor, "TEAM", hasHeader));
        Assert.Null(BillingEndpoints.QuoteTenant(actor, "other", hasHeader));
    }

    [Fact]
    public void LocalHeaderModeAcceptsExplicitTenantWithoutHeader()
    {
        var local = new TenantContext(HeaderTenantResolver.DefaultTenant, "header", TenantContext.NoClaims);
        Assert.Equal("team", BillingEndpoints.QuoteTenant(local, " team ", false));
    }
}
