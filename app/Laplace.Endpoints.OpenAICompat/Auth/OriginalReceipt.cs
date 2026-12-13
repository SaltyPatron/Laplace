using System.Security.Cryptography;
using System.Text.Json;
using Laplace.Api.Contracts;
using Microsoft.AspNetCore.DataProtection;

namespace Laplace.Endpoints.OpenAICompat.Auth;

internal sealed record OriginalReceipt(string Response, ForwardPassProof Proof)
{
    internal static bool ValidId(string? value) => value is { Length: 32 } && value.All(char.IsAsciiHexDigit);

    private static IDataProtector Protector(HttpContext context, string tenant, Guid user, string session, string turn, string response) =>
        context.RequestServices.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("Laplace.ChatReceipt.v1", tenant, user.ToString("D"), session, turn, response);

    internal static async Task RecordAsync(HttpContext context, IIdentityStore store,
        InferenceEndpoints.TurnScope scope, string text, ForwardPassProof proof, CancellationToken ct)
    {
        if (scope.UserId is not Guid user || !proof.Witnessed || proof.Session != scope.SessionKey ||
            proof.TurnId is not string turn || proof.ResponseId is not string response ||
            !ValidId(turn) || !ValidId(response)) return;
        try
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(new OriginalReceipt(text, proof), JsonSerializerOptions.Web);
            var envelope = Protector(context, scope.Tenant, user, scope.SessionKey, turn, response).Protect(payload);
            await store.StoreReceiptAsync(scope.Tenant, user, scope.SessionKey, turn, response, envelope, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The turn already ran. Never turn an archive failure into a request to execute it again.
            Laplace.Ops.LaplaceLogging.CreateLogger("Laplace.Inference").LogWarning(
                "Could not retain the completed receipt ({ErrorType}).", ex.GetType().Name);
        }
    }

    internal static async Task<IResult> ReadAsync(HttpContext context, IIdentityStore store,
        string tenant, Guid user, string session, string turn, string response, CancellationToken ct)
    {
        if (!ConversationContent.IsValidIdentifier(session) || !ValidId(turn) || !ValidId(response))
            return Results.NotFound();
        var envelope = await store.ReadReceiptAsync(tenant, user, session, turn, response, ct);
        if (envelope is null) return Results.NotFound();
        try
        {
            var payload = Protector(context, tenant, user, session, turn, response).Unprotect(envelope);
            var record = JsonSerializer.Deserialize<OriginalReceipt>(payload, JsonSerializerOptions.Web);
            if (record?.Proof is not { Witnessed: true } proof || proof.Session != session ||
                proof.TurnId != turn || proof.ResponseId != response) return Results.NotFound();
            return Results.Bytes(payload, "application/json");
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            return Results.NotFound();
        }
    }
}
