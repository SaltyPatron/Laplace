using Laplace.Endpoints.OpenAICompat.Auth;
using Laplace.Ops;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed class GoldenFactory : WebApplicationFactory<Program>
{
    public const string OperatorToken = "laplace-golden-local-operator";
    private static readonly string SharedGoldenLogDir =
        Path.Combine(Path.GetTempPath(), "laplace-golden-logs-" + Environment.ProcessId);

    static GoldenFactory()
    {
        Directory.CreateDirectory(SharedGoldenLogDir);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ISubstrateClient>();
            services.AddSingleton<ISubstrateClient, FakeSubstrateClient>();

            var health = new PersistentLogHealth();
            using var initLogger = new LoggerConfiguration()
                .WriteTo.File(Path.Combine(SharedGoldenLogDir, "init-" + Guid.NewGuid().ToString("N") + ".log"))
                .ApplyLaplaceSinks("golden-" + Guid.NewGuid().ToString("N"), console: false, health: health)
                .CreateLogger();
            services.RemoveAll<PersistentLogHealth>();
            services.AddSingleton(health);

            TestStripeSubscriptions.Configure(services);
            services.PostConfigure<LaplaceAuthOptions>(o => o.OperatorToken = OperatorToken);

            services.RemoveAll<BrowserAuthSettings>();
            services.AddSingleton(new BrowserAuthSettings([]));

            services.RemoveAll<IHostedService>();
            services.RemoveAll<IConversationTurns>();
            services.AddSingleton<IConversationTurns, RecordingConversationTurns>();

            services.PostConfigure<StripeBillingOptions>(o =>
            {
                TestBillingOptions.IsolateFromHostStripe(o);
                o.Bypass = false;
                o.WebhookSecret = SignedWebhookFactory.WebhookSecret;
                o.SkipSignatureVerification = false;
            });
        });
}
