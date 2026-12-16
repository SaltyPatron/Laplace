using Laplace.Endpoints.OpenAICompat.Auth;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed class WriterWorkspaceTests
{
    [Fact]
    public void BrowserScopesFollowBothMembershipAndAuthor()
    {
        var http = new DefaultHttpContext();
        var author = Guid.NewGuid();
        string? Scope(string workspace, Guid id) => WriterWorkspace.Scope(
            new(workspace, "browser", new Dictionary<string, string> { ["user_id"] = id.ToString() }), http);
        var first = Scope("team", author);
        Assert.NotNull(first);
        Assert.Equal(first, Scope("team", author));
        Assert.NotEqual(first, Scope("other", author));
        Assert.NotEqual(first, Scope("team", Guid.NewGuid()));
        Assert.True($"{first}/{Guid.NewGuid():N}/{new string('a', 32)}".Length < 128);
    }

    [Fact]
    public void HeaderAndUnresolvedCredentialsCannotSelectADesk()
    {
        var http = new DefaultHttpContext();
        http.Request.Headers["X-ScriptWriter"] = "desk";
        http.Request.Headers["X-Laplace-Tenant"] = "someone-else";
        string? Resolve(string kind) => WriterWorkspace.Scope(new("team", kind, TenantContext.NoClaims), http);
        Assert.Null(Resolve("header"));
        Assert.Null(Resolve("api_key"));
        Assert.Null(Resolve("browser"));
        http.Items["laplace.api_key_scope"] = "first";
        var first = Resolve("api_key");
        Assert.NotNull(first);
        http.Items["laplace.api_key_scope"] = "second";
        Assert.NotEqual(first, Resolve("api_key"));
    }
}
