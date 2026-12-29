using Laplace.Chess.Service;
using Laplace.Data;
using Laplace.Endpoints.OpenAICompat.Auth;
using Laplace.Engine.Core;
using Laplace.Mcp;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Laplace.Endpoints.OpenAICompat;

internal static class AppComposition
{
    internal const string ApplicationDatabaseKey = "laplace-application";
    // OpenAPI generation runs this host during compilation; under it no hosted
    // service starts and the billing stores are in-memory.
    private static bool IsOpenApiDocumentGeneration => string.Equals(
        System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name,
        "GetDocument.Insider", StringComparison.Ordinal);

    // LAPLACE_SKIP_HOSTED_SERVICES=1 also suppresses hosted services, but unlike
    // OpenAPI generation it leaves the billing store selection unchanged.
    private static bool IsDocumentGenerationHost => IsOpenApiDocumentGeneration
        || LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_SKIP_HOSTED_SERVICES") == "1";

    private static IServiceCollection AddServerHostedService<T>(this IServiceCollection services)
        where T : class, IHostedService
    {
        if (IsDocumentGenerationHost) return services;
        return services.AddHostedService<T>();
    }

    private static IServiceCollection AddServerHostedService<T>(
        this IServiceCollection services, Func<IServiceProvider, T> factory)
        where T : class, IHostedService
    {
        if (IsDocumentGenerationHost) return services;
        return services.AddHostedService(factory);
    }

    public static IServiceCollection AddOpenAiCompatServices(this IServiceCollection services)
    {
        services.AddRefactorProxy();
        var browserAuth = BuildBrowserAuthSettings();
        var ownerPolicy = PlatformOwnerPolicy.Load();
        var authMode = ResolveAuthMode(browserAuth);
        services.AddSingleton(browserAuth);
        services.AddSingleton(ownerPolicy);
        services.AddBrowserDataProtection(
            IdentityConfig("LAPLACE_DATA_PROTECTION_KEYS"), IsOpenApiDocumentGeneration);
        services.AddSingleton<IIdentityStore>(sp =>
            new PostgresIdentityStore(sp.GetRequiredKeyedService<Npgsql.NpgsqlDataSource>(ApplicationDatabaseKey),
                sp.GetRequiredService<PlatformOwnerReconciler>()));
        services.AddSingleton(sp => new PlatformOwnerReconciler(
            sp.GetRequiredKeyedService<Npgsql.NpgsqlDataSource>(ApplicationDatabaseKey), ownerPolicy));
        services.AddSingleton<BrowserTicketStore>();
        services.AddSingleton<IPlatformAccessStore>(sp =>
            new PostgresPlatformAccessStore(sp.GetRequiredKeyedService<Npgsql.NpgsqlDataSource>(ApplicationDatabaseKey),
                sp.GetRequiredService<PlatformOwnerReconciler>()));
        services.AddSingleton<PlatformAuthorization>();
        if (ownerPolicy.Owners.Count > 0)
            services.AddServerHostedService<PlatformOwnerBootstrapService>();

        var authentication = services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = BrowserAuthSettings.CookieScheme;
            options.DefaultSignInScheme = BrowserAuthSettings.CookieScheme;
        }).AddCookie(BrowserAuthSettings.CookieScheme, options =>
        {
            options.Cookie.Name = "__Host-laplace-session";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.Path = "/";
            options.ExpireTimeSpan = TimeSpan.FromDays(14);
            options.SlidingExpiration = true;
            options.LoginPath = "/login";
            options.AccessDeniedPath = "/login";
        });
        foreach (var provider in browserAuth.Providers)
        {
            authentication.AddOpenIdConnect(provider.Scheme, provider.DisplayName,
                options => BrowserAuthentication.Configure(options, provider));
        }
        services.AddOptions<CookieAuthenticationOptions>(BrowserAuthSettings.CookieScheme)
            .Configure<BrowserTicketStore>((options, tickets) => options.SessionStore = tickets);

        services.AddSingleton<WorkloadIdentity>();
        services.AddSingleton<ITenantResolver, ApiKeyTenantResolver>();
        services.AddSingleton(sp => new SubstrateClient(
            baseConnectionString: null,
            engineRuntime: sp.GetRequiredService<EngineRuntimeService>()));
        services.AddSingleton<ISubstrateClient>(sp => sp.GetRequiredService<SubstrateClient>());
        services.AddSingleton(sp =>
        {
            var sc = sp.GetRequiredService<SubstrateClient>();
            var options = McpHttpOptions.FromEnvironment();
            var engine = sp.GetRequiredService<EngineRuntimeService>();
            return new McpSessions(options, owner =>
                new SubstrateTools(sc.DataSource, sc.ChessReadOnlyDataSource, owner,
                    sp.GetRequiredService<NativeChessReaderService>().ActiveReaders,
                    () => engine.Runtime as LaplaceEngineRuntime
                        ?? throw new InvalidOperationException(engine.Unavailable ?? "MCP requires the native Engine.")));
        });
        services.AddSingleton<EngineRuntimeService>();
        services.AddSingleton<MachineCostWitnessService>();
        services.AddSingleton<ExploreDecomposeService>();
        services.AddSingleton<WitnessCatalog>(_ => WitnessCatalog.Load());
        services.AddSingleton<IConversationTurns, EngineConversationTurns>();
        services.AddSingleton<CodePlayerService>();
        services.AddSingleton<IngestJournalService>();
        services.AddServerHostedService<CatalogPrewarmService>();
        if (browserAuth.Providers.Count > 0)
            services.AddServerHostedService<IdentityClientBootstrapService>();

        const double chessWeight = 0.5d;
        services.AddSingleton(sp => new ChessRuntimeService(
            sp.GetRequiredService<ILogger<ChessRuntimeService>>(), chessWeight));
        services.AddServerHostedService(sp => sp.GetRequiredService<ChessRuntimeService>());
        services.AddSingleton(sp => new ChessEngineService(
            chessWeight,
            sp.GetRequiredService<SubstrateClient>().ChessReadOnlyDataSource,
            sp.GetRequiredService<ChessRuntimeService>().GetAsync,
            sp.GetService<ILoggerFactory>()?.CreateLogger("chess"),
            nativeRuntime: () => sp.GetRequiredService<EngineRuntimeService>().Runtime));
        services.AddSingleton(sp => new ChessLabService(
            sp.GetRequiredService<ChessRuntimeService>().GetAsync,
            sp.GetService<ILoggerFactory>()?.CreateLogger("chess-lab"),
            nativeRuntime: () => sp.GetRequiredService<EngineRuntimeService>().Runtime));
        services.AddHttpClient<ILichessStatusClient, LichessStatusClient>(client =>
        {
            // the managed service's loopback status port (LichessServiceHost, LAPLACE_LICHESS_PORT)
            var port = int.TryParse(LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_LICHESS_PORT"), out var p) && p is > 0 and < 65536 ? p : 5189;
            client.BaseAddress = new Uri($"http://127.0.0.1:{port}");
            client.Timeout = TimeSpan.FromSeconds(5);
        });
        services.AddSingleton<LichessStatusMemory>();
        services.AddTransient<LichessStatusReader>();
        services.AddSingleton<NativeChessReaderService>();
        services.AddHttpClient("lichess-control", client => client.Timeout = TimeSpan.FromSeconds(10));
        services.AddTransient<LichessControlClient>();
        if (OperatingSystem.IsWindows()) services.AddSingleton<IServiceControl, WindowsServiceControl>();
        else services.AddSingleton<IServiceControl, ServiceControl>();
        services.AddSingleton<IRecipeCompileService, RecipeCompileService>();
        services.AddSingleton<IFoundryExportService, NativeFoundryExportService>();
        services.AddSingleton<ArenaService>();
        services.AddSingleton(sp => new RecipeStudioService(
            sp.GetService<ILoggerFactory>()?.CreateLogger("recipe-studio")));
        services.AddSingleton<IngestQueueService>();
        services.AddServerHostedService(sp => sp.GetRequiredService<IngestQueueService>());
        services.AddOptions<PatreonOptions>().Configure(options =>
        {
            var env = PatreonOptions.LoadFromEnvironment();
            options.ClientId = env.ClientId;
            options.ClientSecret = env.ClientSecret;
            options.WebhookSecret = env.WebhookSecret;
            options.CampaignId = env.CampaignId;
            options.RedirectUri = env.RedirectUri;
        });
        services.AddSingleton<IPatreonEntitlementService>(sp => new PatreonEntitlementService(
            sp,
            sp.GetRequiredService<IBillingCatalog>(),
            sp.GetRequiredService<IBillingEntitlementStore>(),
            sp.GetRequiredService<IBillingWebhookEventStore>(),
            sp.GetRequiredService<IKnowledgePackageStore>(),
            sp.GetService<Microsoft.Extensions.Options.IOptions<PatreonOptions>>()));

        services.AddSingleton<IBillingCatalog, StaticBillingCatalog>();
        services.AddSingleton<IStripeCatalogSync, StripeCatalogSync>();
        services.AddSingleton<ISynthesisQuoteCalculator, SynthesisQuoteCalculator>();
        services.AddSingleton<ITraceQuoteCalculator, TraceQuoteCalculator>();
        services.AddSingleton<IReportQuoteCalculator, ReportQuoteCalculator>();
        services.AddSingleton<IStripeSubscriptionGateway, StripeSubscriptionGateway>();
        services.AddSingleton<IBillingWebhookHandler, BillingWebhookHandler>();
        services.AddSingleton<IStripeCheckoutGateway, StripeCheckoutGateway>();
        services.AddSingleton<IBillingOrchestrator, BillingOrchestrator>();
        AddBillingStores(services, requireDurable: authMode != "header");
        services.AddSingleton<IWebhookSecretProvider, WebhookSecretProvider>();
        services.AddSingleton<IStripeWebhookProvisioner, StripeWebhookProvisioner>();
        services.AddSingleton<IBillingBootstrap, BillingBootstrap>();
        services.AddServerHostedService<BillingBootstrapService>();
        services.AddServerHostedService<Competitions.CompetitionRetentionService>();
        services.AddSingleton<IApiKeyService, ApiKeyService>();

        services.AddOptions<LaplaceAuthOptions>().Configure(options =>
        {
            options.Mode = authMode;
            options.OperatorToken = FirstConfig(
                "LAPLACE_OPERATOR_TOKEN", "LAPLACE_OPERATOR_SECRET", secretFile: "stripe.env");
            options.DevPrincipal = FirstConfig("LAPLACE_AUTH_DEV_PRINCIPAL");
        });
        services.AddOptions<StripeBillingOptions>().Configure(options =>
        {
            options.ApiKey = FirstConfig(
                "STRIPE_API_SECRET", "LAPLACE_STRIPE_API_KEY", secretFile: "stripe.env");
            options.WebhookSecret = FirstConfig(
                "STRIPE_WEBHOOK_SECRET", "LAPLACE_STRIPE_WEBHOOK_SECRET", secretFile: "stripe.env");
            options.PublicBaseUrl = FirstConfig("LAPLACE_PUBLIC_BASE_URL");
            var externalBase = options.PublicBaseUrl?.TrimEnd('/') ?? LaplaceInstall.EndpointBaseUrl;
            options.Currency = FirstConfig("LAPLACE_BILLING_CURRENCY") ?? "usd";
            // The return page reads the signed-in workspace's provider session;
            // arriving at that page never grants an entitlement by itself.
            options.SuccessUrl = FirstConfig("LAPLACE_STRIPE_SUCCESS_URL")
                ?? $"{externalBase}/billing/success?session_id={{CHECKOUT_SESSION_ID}}";
            options.CancelUrl = FirstConfig("LAPLACE_STRIPE_CANCEL_URL")
                ?? $"{externalBase}/billing/cancel";
            options.Bypass = FirstConfig("LAPLACE_BILLING_BYPASS")?.ToLowerInvariant() switch
            {
                // Unset means bypass: Stripe credentials enable the catalog,
                // checkout, webhook, and portal integrations, but enforcement
                // requires LAPLACE_BILLING_BYPASS=false.
                null => true,
                "true" or "1" => true,
                "false" or "0" => false,
                _ => throw new InvalidOperationException("LAPLACE_BILLING_BYPASS must be true, false, 1, or 0.")
            };
            options.CommercialCatalogApproved = FirstConfig("LAPLACE_COMMERCIAL_CATALOG_APPROVED")?.ToLowerInvariant() switch
            {
                null or "true" or "1" => true,
                "false" or "0" => false,
                _ => throw new InvalidOperationException("LAPLACE_COMMERCIAL_CATALOG_APPROVED must be true, false, 1, or 0.")
            };
        });
        return services;
    }

    private static string ResolveAuthMode(BrowserAuthSettings browserAuth)
    {
        var configured = FirstConfig("LAPLACE_AUTH_MODE")?.ToLowerInvariant();
        if (configured is not null)
            return configured is "header" or "key" or "identity" ? configured
                : throw new InvalidOperationException("LAPLACE_AUTH_MODE must be identity, key, or the explicit development mode header.");
        var published = browserAuth.Providers.Count > 0
            || !string.IsNullOrWhiteSpace(FirstConfig("LAPLACE_PUBLIC_BASE_URL"))
            || !string.IsNullOrWhiteSpace(FirstConfig("STRIPE_API_SECRET", "LAPLACE_STRIPE_API_KEY", secretFile: "stripe.env"));
        return published ? "identity" : "header";
    }

    private static BrowserAuthSettings BuildBrowserAuthSettings()
    {
        var providers = new List<ExternalOidcProvider>();
        AddProvider(providers, "microsoft", "Microsoft",
            IdentityConfig("LAPLACE_AUTH_MICROSOFT_CLIENT_ID", "MICROSOFT_CLIENT_ID"),
            IdentityConfig("LAPLACE_AUTH_MICROSOFT_CLIENT_SECRET", "MICROSOFT_CLIENT_SECRET"),
            IdentityConfig("LAPLACE_AUTH_MICROSOFT_AUTHORITY") ?? "https://login.microsoftonline.com/common/v2.0",
            "/signin-microsoft");
        AddProvider(providers, "google", "Google",
            IdentityConfig("LAPLACE_AUTH_GOOGLE_CLIENT_ID", "GOOGLE_CLIENT_ID"),
            IdentityConfig("LAPLACE_AUTH_GOOGLE_CLIENT_SECRET", "GOOGLE_CLIENT_SECRET"),
            "https://accounts.google.com", "/signin-google");
        return new BrowserAuthSettings(providers, PublicOrigin());
    }

    private static Uri? PublicOrigin()
    {
        var configured = FirstConfig("LAPLACE_PUBLIC_BASE_URL")?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(configured)) return null;
        if (!Uri.TryCreate(configured, UriKind.Absolute, out var origin)
            || (origin.Scheme != Uri.UriSchemeHttps
                && (origin.Scheme != Uri.UriSchemeHttp || !origin.IsLoopback))
            || origin.AbsolutePath != "/"
            || !string.IsNullOrEmpty(origin.Query)
            || !string.IsNullOrEmpty(origin.Fragment)
            || !string.IsNullOrEmpty(origin.UserInfo))
            throw new InvalidOperationException(
                "LAPLACE_PUBLIC_BASE_URL must be an HTTPS origin, or an HTTP loopback origin, without credentials, path, query, or fragment.");
        return origin;
    }

    private static void AddProvider(ICollection<ExternalOidcProvider> providers,
        string scheme, string displayName, string? clientId, string? clientSecret,
        string authority, string callbackPath)
    {
        if (string.IsNullOrWhiteSpace(clientId) && string.IsNullOrWhiteSpace(clientSecret)) return;
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
            throw new InvalidOperationException($"{displayName} sign-in requires both its OAuth client id and client secret.");
        providers.Add(new ExternalOidcProvider(scheme, displayName, clientId, clientSecret, authority.TrimEnd('/'), callbackPath));
    }

    private static string? IdentityConfig(params string[] keys)
    {
        foreach (var key in keys)
        {
            var value = LaplaceInstall.TryReadConfig(key, "identity.env");
            if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
        }
        return null;
    }

    // With requireDurable (or LAPLACE_BILLING_STORE=postgres) a database error fails
    // startup; only "auto" without requireDurable degrades to in-memory stores.
    private static void AddBillingStores(IServiceCollection services, bool requireDurable)
    {
        var requested = FirstConfig("LAPLACE_BILLING_STORE")?.ToLowerInvariant();
        if (requested is not (null or "auto" or "postgres" or "memory"))
            throw new InvalidOperationException("LAPLACE_BILLING_STORE must be postgres, memory, or auto.");
        string mode;
        string? detail = null;
        Npgsql.NpgsqlDataSource? dataSource = null;
        if (IsOpenApiDocumentGeneration)
        {
            mode = "memory";
            detail = "document_generation";
        }
        else if (requested is "memory")
        {
            if (requireDurable)
                throw new InvalidOperationException("Authenticated company deployments require LAPLACE_BILLING_STORE=postgres; memory is only for explicit header-mode development.");
            mode = "memory";
            detail = "explicit";
        }
        else
        {
            try
            {
                // accounts, keys and billing live in the application database (LAPLACE_APP_DB), not with the content
                dataSource = LaplaceDataSource.Create(SubstrateAccess.Serving, dsb =>
                {
                    if (!dsb.ConnectionStringBuilder.ShouldSerialize("Minimum Pool Size"))
                        dsb.ConnectionStringBuilder.MinPoolSize =
                            Math.Min(2, dsb.ConnectionStringBuilder.MaxPoolSize);
                }, baseConnectionString: LaplaceInstall.AppConnectionString());
                BillingPostgres.BillingSchemaProbe.EnsureQuotesTableReachable(dataSource);
                mode = "postgres";
            }
            catch (Exception ex)
            {
                dataSource?.Dispose();
                dataSource = null;
                if (requireDurable || requested == "postgres") throw;
                mode = "memory";
                detail = $"auto_fallback:{ex.GetType().Name}";
            }
        }
        services.AddSingleton(new BillingStoreMode(mode, detail));
        // Identity, sessions, API keys and billing share the application database
        // pool. Content selection must never move these records with it.
        services.AddKeyedSingleton<Npgsql.NpgsqlDataSource>(ApplicationDatabaseKey, (_, _) =>
            dataSource ?? LaplaceDataSource.Create(SubstrateAccess.Serving, dsb =>
            {
                if (!dsb.ConnectionStringBuilder.ShouldSerialize("Minimum Pool Size"))
                    dsb.ConnectionStringBuilder.MinPoolSize =
                        Math.Min(2, dsb.ConnectionStringBuilder.MaxPoolSize);
            }, baseConnectionString: LaplaceInstall.AppConnectionString()));
        if (dataSource is not null)
        {
            var ds = dataSource;
            services.AddSingleton<IStripePriceMap>(new BillingPostgres.PostgresStripePriceMap(ds));
            services.AddSingleton<IBillingEntitlementStore>(new BillingPostgres.PostgresBillingEntitlementStore(ds));
            services.AddSingleton<IBillingWebhookEventStore>(new BillingPostgres.PostgresBillingWebhookEventStore(ds));
            services.AddSingleton<IBillingLedger>(new BillingPostgres.PostgresBillingLedger(ds));
            services.AddSingleton<IBillingQuoteStore>(new BillingPostgres.PostgresBillingQuoteStore(ds));
            services.AddSingleton<IBillingConfigStore>(new PostgresBillingConfigStore(ds));
            services.AddSingleton<IApiKeyStore>(new PostgresApiKeyStore(ds));
            services.AddSingleton<IKnowledgePackageStore>(new KnowledgePackageService(ds));
            services.AddSingleton<IWitnessPayeeStore>(new WitnessPayeeService(ds));
        }
        else
        {
            services.AddSingleton<IStripePriceMap, InMemoryStripePriceMap>();
            services.AddSingleton<IBillingEntitlementStore, InMemoryBillingEntitlementStore>();
            services.AddSingleton<IBillingWebhookEventStore, InMemoryBillingWebhookEventStore>();
            services.AddSingleton<IBillingLedger, InMemoryBillingLedger>();
            services.AddSingleton<IBillingQuoteStore, InMemoryBillingQuoteStore>();
            services.AddSingleton<IBillingConfigStore, InMemoryBillingConfigStore>();
            services.AddSingleton<IApiKeyStore, InMemoryApiKeyStore>();
            services.AddSingleton<IKnowledgePackageStore>(_ => new KnowledgePackageService());
            services.AddSingleton<IWitnessPayeeStore>(_ => new WitnessPayeeService());
        }
    }

    public static string? ResolveQuoteId(HttpRequest request)
    {
        var header = request.Headers["X-Laplace-Quote-Id"].ToString();
        return string.IsNullOrWhiteSpace(header) ? null : header.Trim();
    }

    private static string? FirstConfig(params string[] keys) => FirstConfig(keys, secretFile: null);
    private static string? FirstConfig(string key1, string key2, string? secretFile)
        => FirstConfig(new[] { key1, key2 }, secretFile);
    private static string? FirstConfig(string[] keys, string? secretFile)
    {
        foreach (var key in keys)
        {
            var value = LaplaceInstall.TryReadConfig(key, secretFile);
            if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
        }
        return null;
    }
}

internal sealed class PlatformOwnerBootstrapService(PlatformOwnerReconciler owners) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await owners.ReconcileAsync(cancellationToken);
        await owners.VerifyAsync(cancellationToken);
    }
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
