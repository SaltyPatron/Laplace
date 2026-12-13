using Laplace.Endpoints.OpenAICompat.Auth;
using Laplace.Native;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed class SynthesisDownloadTests
{
    private sealed class Resolver(TenantContext tenant) : ITenantResolver
    {
        public ValueTask<TenantContext> ResolveAsync(HttpContext context, CancellationToken ct) => ValueTask.FromResult(tenant);
    }

    [Fact]
    public async Task TicketBindsPrincipalWorkspaceAndOriginalFile()
    {
        using var services = new ServiceCollection().AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider()).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        var tenant = new TenantContext("local", "browser", new Dictionary<string,string> { ["user_id"]=Guid.NewGuid().ToString() });
        var auth = AuthorityScopePolicy.Resolve(http.Request,tenant,(uint)(LaplaceNative.LP_CAP_READ | LaplaceNative.LP_CAP_EXPORT),false);
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(file,[1,2,3]);
            var receipt = await SynthesisDownloads.IssueAsync(http.Request,tenant,new("{}"),auth,new(file,3,"gguf"),default);
            Assert.NotNull(receipt.Ticket);
            var body = new SynthesisDownloads.DownloadRequest(receipt.Ticket);
            Task<IResult> Read(TenantContext actor) => SynthesisDownloads.RetrieveAsync(http,body,new Resolver(actor),default);
            Assert.IsType<NotFound>(await Read(tenant with {TenantId="other"}));
            Assert.IsType<NotFound>(await Read(tenant with {Claims=new Dictionary<string,string>{{"user_id",Guid.NewGuid().ToString()}}}));
            var result = Assert.IsType<FileStreamHttpResult>(await Read(tenant));
            await result.FileStream.DisposeAsync();
            await File.WriteAllBytesAsync(file,[3,2,1]);
            Assert.IsType<Conflict>(await Read(tenant));
        }
        finally { File.Delete(file); }
    }
}
