using System.Text.Json;
using System.Text.Json.Nodes;
using Laplace.Api.Contracts;
using Laplace.Data;
using Laplace.Endpoints.OpenAICompat.Auth;

namespace Laplace.Endpoints.OpenAICompat;

internal static class OpEndpoints
{
    public static void MapOpEndpoints(this WebApplication app)
    {
        app.MapGet("/v1/ops/catalog", async (string? like, int? max_rows, HttpContext http, ISubstrateClient substrate, CancellationToken ct) =>
        {
            var limit = max_rows ?? 2000;
            if (limit < 1)
                return EndpointJson.BadRequest("invalid_request_error", "max_rows must be a positive integer.");
            try
            {
                var catalog = await substrate.OperationCatalogAsync(like ?? "", ct);
                if (http.Items[WorkloadMiddleware.Identity] is TenantContext workload)
                    catalog = catalog.Where(row => WorkloadAuthorization.AllowsOperation(workload, row.Name)).ToArray();
                var operations = catalog.Take(limit).Select(OpCatalogProjection.Describe).ToArray();
                return Results.Json(new OpCatalogResponse("op.catalog", operations, catalog.Count > limit ? limit : null));
            }
            catch (SubstrateUnavailableException ex)
            {
                return EndpointJson.ServiceUnavailable("substrate_unavailable", ex.Message);
            }
            catch (InvalidDataException ex)
            {
                return EndpointJson.ServiceUnavailable("invalid_operation_catalog", ex.Message);
            }
        })
        .WithTags("op")
        .Produces<OpCatalogResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        app.MapPost("/v1/op", async (OpRequest payload, HttpContext http, PlatformAuthorization authorization, ISubstrateClient substrate, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(payload.Name))
                return EndpointJson.BadRequest("invalid_request_error", "Field 'name' is required.");
            if (payload.MaxRows is <= 0)
                return EndpointJson.BadRequest("invalid_request_error", "max_rows must be a positive integer.");

            var name = payload.Name.Trim();
            if (http.Items[WorkloadMiddleware.Identity] is TenantContext workload && !WorkloadAuthorization.AllowsOperation(workload, name))
                return Results.Json(new ErrorResponse(new ErrorBody("authorization_error", "workload_scope_required",
                    "This workload cannot invoke that operation.")), statusCode: 403);
            if (PlatformPolicy.ForOperation(name) is { } permission && !await authorization.AllowsAsync(http, permission, ct))
                return Results.Json(new ErrorResponse(new ErrorBody("authorization_error", "platform_permission_required",
                    "Your account does not have permission for this platform operation. Ask a platform administrator to review your access.")), statusCode: 403);
            var timeout = payload.TimeoutSeconds
                ?? (InstalledOpInvoker.IsWritable(name)
                    ? 0
                    : InstalledOpInvoker.DefaultCommandTimeoutSeconds);
            if (timeout < 0)
                return EndpointJson.BadRequest(
                    "invalid_request_error",
                    "timeout_seconds must be zero (unbounded) or a positive number of seconds.");

            Dictionary<string, JsonNode?>? args = null;
            if (payload.Args is { Count: > 0 })
            {
                args = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
                foreach (var (k, el) in payload.Args)
                    args[k] = JsonNode.Parse(el.GetRawText());
            }

            try
            {
                var result = await substrate.InvokeOpAsync(
                    name, args,
                    payload.MaxRows ?? InstalledOpInvoker.DefaultRowCap,
                    timeout,
                    ct);
                if (result.Error is not null)
                    return EndpointJson.BadRequest("invalid_request_error", result.Error);

                var rows = result.Rows
                    .Select(r => r.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal))
                    .ToList();
                return Results.Json(new OpResponse("op.result", name, rows, result.TruncatedAt));
            }
            catch (SubstrateUnavailableException ex)
            {
                return EndpointJson.ServiceUnavailable("substrate_unavailable", ex.Message);
            }
        })
        .WithTags("op")
        .Produces<OpResponse>()
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);
    }
}
