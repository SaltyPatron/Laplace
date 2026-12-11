using Microsoft.Extensions.Logging;
using Laplace.Endpoints.OpenAICompat.Auth;
using Laplace.Ops;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed class GoldenFactory : WebApplicationFactory<Program>
{
    public const string OperatorToken = "laplace-golden-local-operator";
    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ISubstrateClient>();
            services.AddSingleton<ISubstrateClient, FakeSubstrateClient>();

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
