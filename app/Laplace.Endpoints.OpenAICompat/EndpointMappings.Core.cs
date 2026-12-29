using Laplace.Api.Contracts;

namespace Laplace.Endpoints.OpenAICompat;

internal static class CoreEndpoints
{
    // Only the installed IIS layout has a release manifest. Read once per
    // worker from the loaded assembly's directory, never the active pointer.
    private static readonly Lazy<(string Release, string Engine)?> InstalledRuntime = new(() =>
    {
        if (!OperatingSystem.IsWindows()) return null;
        var directory = Path.GetDirectoryName(typeof(CoreEndpoints).Assembly.Location);
        if (string.IsNullOrEmpty(directory) || !File.Exists(Path.Combine(directory, "iis-package.json"))) return null;
        var release = Path.GetFileName(directory);
        if (release.Length is < 7 or > 64 || !release.All(char.IsAsciiHexDigit)) return null;
        return (release, Laplace.Engine.Core.LaplaceEngineAbi.LoadedWindowsImageSha256());
    });

    public static void MapCoreEndpoints(this WebApplication app)
    {

        app.MapGet("/health", () => Results.Json(new HealthResponse("ok", "laplace")))
            .WithTags("core").Produces<HealthResponse>();

        app.MapGet("/health/live", () => Results.Json(new HealthResponse("ok", "laplace")))
            .WithTags("core").Produces<HealthResponse>();



        app.MapGet("/health/ready", async (ISubstrateClient substrate, HttpResponse response, CancellationToken ct) =>
        {
            response.Headers.CacheControl = "no-store";
            if (InstalledRuntime.Value is { } runtime)
            {
                response.Headers["X-Laplace-Release"] = runtime.Release;
                response.Headers["X-Laplace-Engine-Sha256"] = runtime.Engine;
            }
            var report = await substrate.ReadinessAsync(ct);
            return Results.Json(report, statusCode: report.Ready
                ? StatusCodes.Status200OK
                : StatusCodes.Status503ServiceUnavailable);
        }).WithTags("core")
          .Produces<ReadinessResponse>()
          .Produces<ReadinessResponse>(StatusCodes.Status503ServiceUnavailable);

        // The same readiness document as /health/ready, always with 200; /health/ready
        // answers 503 when not ready.
        app.MapGet("/health/status", async (ISubstrateClient substrate, CancellationToken ct) =>
            Results.Json(await substrate.ReadinessAsync(ct)))
          .WithTags("core")
          .Produces<ReadinessResponse>();

        app.MapGet("/v1/models", () => Results.Json(new ModelList("list", ModelCatalog.All)))
            .WithTags("core").Produces<ModelList>();

        app.MapGet("/v1/firmwares", (EngineRuntimeService engine, CancellationToken ct) =>
            Results.Json(new FirmwareListResponse("list", FirmwareCatalog.List(path => engine.Native.FirmwareInfo(path, ct)))))
            .WithTags("core").Produces<FirmwareListResponse>();

        app.MapGet("/v1/pulse", async (ISubstrateClient substrate, CancellationToken ct) =>
        {
            var pulse = await substrate.PulseAsync(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ct);
            return Results.Json(pulse);
        }).WithTags("core").Produces<PulseResponse>()
          .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/explore/modalities", async (ISubstrateClient substrate, CancellationToken ct) =>
            Results.Json(await substrate.ModalitiesAsync(ct)))
          .WithTags("explore").Produces<ModalitiesResponse>()
          .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/v1/capabilities", () =>
        {
            var endpoints = new CapabilityEndpoints(
                // Chat and text completion both run the one forward program (Engine laplace turn).
                ChatCompletions: new CapabilityStatus("live", Backend: "laplace turn: the forward program, the turn witnessed by the Engine", Billing: "preflight_quote_required"),
                Completions: new CapabilityStatus("live", Backend: "laplace turn: the forward program, each step streamed, the turn witnessed by the Engine", Billing: "preflight_quote_required"),
                Embeddings: new CapabilityStatus("live", Backend: "public.laplace_entity_facets (form) + public.laplace_response_field (meaning)", Billing: "embeddings"),
                AuditReports: new CapabilityStatus("live", Backend: "ops.substrate_counts + consensus.stats + consensus.top_relations", Billing: "audit.deep_report"),
                Visualizations: new CapabilityStatus("live", Backend: "consensus.top_relations + public.laplace_entities", Billing: "visualization.deep_export"),
                ExplainabilityReports: new CapabilityStatus("live", Backend: "public.laplace_pull + ops.attestations_out", Billing: "explain.trace"),
                Billing: new CapabilityStatus("live", Provider: "stripe_or_manual"),
                Models: new CapabilityStatus("live"),
                Feedback: new CapabilityStatus("live", Backend: "laplace witness: the caller's statement at UserPromptContent, its standing folded by the Engine"),
                RecipeCompile: new CapabilityStatus("live", Backend: "laplace.recipe validation + RecipeDescriptor", Billing: "recipe.compile"),
                SynthesisExport: new CapabilityStatus("live", Backend: "foundry CLI export (writes GGUF; never loaded on chat path)", Billing: "synthesis"),
                Op: new CapabilityStatus("live", Backend: "ops.api catalog allow-list; named function call; no SQL text"));
            return Results.Json(new CapabilitiesResponse("laplace", endpoints));
        })
        .WithTags("core").Produces<CapabilitiesResponse>();
    }
}
