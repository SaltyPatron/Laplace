using Laplace.Data.Writer;
using Laplace.Endpoints.OpenAICompat.Auth;
using Laplace.Engine.Core;
using Laplace.Writer;
using System.Security.Cryptography;
using System.Text;

namespace Laplace.Endpoints.OpenAICompat;

internal static class WriterWorkspace
{
    internal static void AddWriterWorkspace(this IServiceCollection services)
    {
        services.AddWriterOperations();
        services.AddScoped(sp =>
        {
            var engine = LaplaceInstall.TryResolveNativeEngineExecutable();
            string? Asset(string key, string name)
            {
                var configured = LaplaceInstall.TryGetProcessOrMachineSetting(key);
                if (!string.IsNullOrWhiteSpace(configured)) return configured;
                if (engine == null) return null;
                var folder = Path.GetDirectoryName(engine)!;
                foreach (var root in new[] { folder, Path.GetFullPath(Path.Combine(folder, "..")) })
                {
                    var path = Path.Combine(root, "share", "laplace", name);
                    if (Directory.Exists(path)) return path;
                    path = Path.Combine(root, "share", name);
                    if (Directory.Exists(path)) return path;
                }
                return null;
            }
            var data = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_DATA");
            string? isoNames = data is null ? null : Path.Combine(data, "ISO639", "iso-639-3_Name_Index.tab");
            if (isoNames is null || !File.Exists(isoNames))
            {
                var bundledIso = Asset("LAPLACE_ISO639", "ISO639");
                if (bundledIso is not null)
                {
                    var candidate = Path.Combine(bundledIso, "iso-639-3_Name_Index.tab");
                    if (File.Exists(candidate)) isoNames = candidate;
                }
            }
            var db = sp.GetRequiredService<SubstrateClient>().DataSource;
            return new WriterRuntime(db.OpenConnectionAsync, engine, Asset("LAPLACE_RECIPES", "recipes"),
                Asset("LAPLACE_MANIFEST", "manifest"), isoNames,
                LaplaceEngineRuntime.ResolveLibpqConnInfo())
            {
                Editions = () => sp.GetRequiredService<EngineRuntimeService>().Runtime as IEditionReader
                    ?? throw new IOException("The native edition reader is unavailable."),
                Subjects = () => sp.GetRequiredService<EngineRuntimeService>().Runtime as IClaimSubjectReader
                    ?? throw new IOException("The native subject reader is unavailable.")
            };
        });
    }

    internal static string? Scope(TenantContext tenant, HttpContext http)
    {
        var actor = tenant.AuthKind switch
        {
            "browser" when tenant.Claims.TryGetValue("user_id", out var user) && Guid.TryParse(user, out var id) => id.ToString("N"),
            "api_key" when http.Items["laplace.api_key_scope"] is string key => key,
            "dev" => tenant.TenantId,
            _ => null
        };
        if (string.IsNullOrWhiteSpace(actor) || string.IsNullOrWhiteSpace(tenant.TenantId)) return null;
        // An opaque authorization label. Manuscript handles are computed by Laplace.
        return "ScriptWriter/" + System.Buffers.Text.Base64Url.EncodeToString(SHA256.HashData(
            Encoding.UTF8.GetBytes($"{tenant.TenantId.Length}/{tenant.TenantId}/{tenant.AuthKind}/{actor}")));
    }

    internal static void MapWriterWorkspace(this WebApplication app)
    {
        var group = app.MapGroup("/v1/writer").WithTags("Writer");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var resolver = http.RequestServices.GetRequiredService<ITenantResolver>();
            var tenant = await resolver.ResolveAsync(http, http.RequestAborted);
            var scope = Scope(tenant, http);
            if (scope is null) return Results.Unauthorized();
            if (http.Request.Headers["Sec-Fetch-Site"] == "cross-site") return Results.StatusCode(403);
            var runtime = http.RequestServices.GetRequiredService<WriterRuntime>();
            runtime.Scope = scope;
            http.Items[typeof(EditionStore)] = true;
            return await next(context);
        });
        group.MapWriterOperations();
    }
}
