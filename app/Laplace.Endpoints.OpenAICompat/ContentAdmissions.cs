using System.Security.Cryptography;
using System.Text.Json;
using Laplace.Data;
using Laplace.Endpoints.OpenAICompat.Auth;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;

namespace Laplace.Endpoints.OpenAICompat;

// The receipt records what one authorized admission produced. Readback must
// independently resolve the same source and file in the current substrate.
internal sealed class ContentAdmissions(HttpContext http, TenantContext tenant, string participant)
{
    internal const string Version = "native-metadata-content-v1";
    private readonly Guid? user = tenant.Claims.TryGetValue("user_id", out var value) && Guid.TryParse(value, out var id) ? id : null;
    private string Principal => tenant.AuthKind switch
    {
        "api_key" when http.Items["laplace.api_key_scope"] is string scope => "key/" + scope + "/" + participant,
        "api_key" => throw new InvalidOperationException("Missing API principal scope."),
        _ when user.HasValue => "user/" + user.Value.ToString("D"),
        _ => tenant.AuthKind + "/" + participant
    };
    private NpgsqlDataSource Application => http.RequestServices.GetRequiredKeyedService<NpgsqlDataSource>(AppComposition.ApplicationDatabaseKey);
    private IDataProtector Protector(string file) => http.RequestServices.GetRequiredService<IDataProtectionProvider>()
        .CreateProtector("Laplace.ContentReceipt.v1", tenant.TenantId, Principal, file);

    internal async Task RecordAsync(UserContentWriteResponse receipt, CancellationToken ct)
    {
        var envelope = Protector(receipt.FileId).Protect(JsonSerializer.SerializeToUtf8Bytes(receipt));
        await using var command = NpgsqlCatalog.Command(Application, "identity.admit_content",
            tenant.TenantId, Principal, user, receipt.FileId, envelope);
        await command.ExecuteNonQueryAsync(ct);
    }

    internal async Task<List<UserContentWriteResponse>> ReceiptsAsync(string file, int limit, CancellationToken ct)
    {
        await using var command = NpgsqlCatalog.Command(Application, "identity.content_receipts",
            tenant.TenantId, Principal, file, limit);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var receipts = new List<UserContentWriteResponse>();
        while (await reader.ReadAsync(ct))
        {
            var fileId = reader.GetString(0);
            var receipt = JsonSerializer.Deserialize<UserContentWriteResponse>(
                Protector(fileId).Unprotect(reader.GetFieldValue<byte[]>(1)));
            if (receipt is null || receipt.FileId != fileId || receipt.Source != participant || receipt.FileDecomposition != Version)
                throw new CryptographicException("The file receipt does not match this admission.");
            receipts.Add(receipt);
        }
        return receipts;
    }

    internal static (string File, string Source) Publication(IEnumerable<string> lines, long length)
    {
        string? file = null, source = null, run = null;
        static string Field(JsonElement row, string key) =>
            row.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String
                ? field.GetString()! : throw new InvalidOperationException("Incomplete witness progress.");
        static string Identity(JsonElement row, string key)
        {
            var hex = Field(row, key);
            return hex.Length == 32 && hex.All(Uri.IsHexDigit) ? hex.ToLowerInvariant()
                : throw new InvalidOperationException("Invalid witness identity.");
        }
        foreach (var line in lines)
        {
            using var document = JsonDocument.Parse(line);
            var row = document.RootElement;
            var runId = Field(row, "run_id");
            run ??= runId;
            if (run != runId || run.Length == 0 || source != null)
                throw new InvalidOperationException("Ambiguous witness publication.");
            switch (Field(row, "event"))
            {
                case "file-composed":
                case "file-known":
                    if (file != null || !row.TryGetProperty("file_bytes", out var size) || size.GetInt64() != length)
                        throw new InvalidOperationException("Unexpected file count or length.");
                    file = Identity(row, "file_id");
                    break;
                case "failed": throw new InvalidOperationException("Witness publication failed.");
                case "complete": source = Identity(row, "source_id"); break;
            }
        }
        return file != null && source != null ? (file, source)
            : throw new InvalidOperationException("No complete file and source publication was reported.");
    }

    internal static async Task<(string Metadata,string Content)?> PartsAsync(
        NpgsqlDataSource data, string source, string file, CancellationToken ct)
    {
        // A single-file witness publishes [participant, file] and file
        // [metadata, content]. Resolve both paths in one native batch.
        var rows = await NpgsqlSubstrateReads.ConstituentsPairAsync(
            data, Convert.FromHexString(source), Convert.FromHexString(file), ct).ConfigureAwait(false);
        var files = new List<string>();
        var sources = new List<string>();
        foreach (var row in rows)
        {
            var target = row.EntityHex == file ? files : sources;
            if (row.Ordinal != target.Count + 1 || row.RunLength != 1 ||
                (target.Count == 0 && ((row.Flags >> 30) & 7) != 4)) return null;
            target.Add(row.ChildHex);
        }
        if (sources.Count != 2 || sources[1] != file || files.Count != 2) return null;
        return (files[0], files[1]);
    }
}
