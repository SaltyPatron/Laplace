using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Laplace.Endpoints.OpenAICompat.Auth;
using Laplace.Engine.Core;

namespace Laplace.Endpoints.OpenAICompat;

internal sealed record LichessControlClientConfiguration(string Url, string TokenFile);
internal sealed record LichessProfileSelectionRequest(string? Profile, long ExpectedRevision,
    string? ReadSource = null, string? RecordingTarget = null);

internal sealed class LichessControlClient(IHttpClientFactory clients, PlatformAuthorization authorization, ILogger<LichessControlClient> log)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly HttpClient SharedProbeHttp = new() { Timeout = TimeSpan.FromSeconds(5) };

    internal static LichessControlClientConfiguration? Configuration()
    {
        var path = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_LICHESS_CONTROL_CLIENT");
        if (string.IsNullOrWhiteSpace(path)) return null;
        var c = JsonSerializer.Deserialize<LichessControlClientConfiguration>(File.ReadAllText(path), Json)
            ?? throw new InvalidDataException("Empty Lichess control client configuration.");
        var uri = new Uri(c.Url);
        bool tailnet = IPAddress.TryParse(uri.Host, out var address) && address.GetAddressBytes() is [100, >= 64 and <= 127, _, _];
        if (uri.Scheme != "https" && !(uri.Scheme == "http" && (uri.IsLoopback || tailnet)))
            throw new InvalidDataException("Lichess control requires HTTPS, loopback or an explicit Tailscale address.");
        if (!string.IsNullOrEmpty(uri.UserInfo) || !Path.IsPathFullyQualified(c.TokenFile))
            throw new InvalidDataException("Invalid Lichess control client credential declaration.");
        return c;
    }

    internal static async Task<ServiceControlResult?> TryProbeServiceControlAsync(CancellationToken ct)
    {
        try
        {
            var c = Configuration();
            if (c is null) return null;
            var token = (await File.ReadAllTextAsync(c.TokenFile, ct)).Trim();
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(c.Url.TrimEnd('/') + "/"), "status"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await SharedProbeHttp.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return null;
            var control = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
            var host = control.TryGetProperty("controller", out var h) && h.ValueKind == JsonValueKind.String
                ? h.GetString() ?? "remote" : "remote";
            var phase = control.TryGetProperty("phase", out var p) && p.ValueKind == JsonValueKind.String
                ? p.GetString() ?? "unknown" : "unknown";
            var error = control.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String
                ? e.GetString() : null;
            bool connected = control.TryGetProperty("bot", out var b) && b.ValueKind == JsonValueKind.Object
                && b.TryGetProperty("connected", out var conn) && conn.ValueKind == JsonValueKind.True;
            var (active, sub, res, stopped) = phase switch
            {
                "running" when connected => ("active", "running", "success", false),
                "running" => ("activating", "connecting", "success", false),
                "verifying" => ("activating", "verifying", "success", false),
                "draining" => ("deactivating", "draining", "success", false),
                "off" => ("inactive", "off", "success", true),
                "failed" => ("failed", "failed", error ?? "failed", false),
                _ => ("active", phase, "success", false),
            };
            return new("lichess", $"laplace-mono-lichess.service ({host})", "status", false,
                "loaded", active, sub, res, 0, "enabled", stopped);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException
            or JsonException or UriFormatException or InvalidDataException
            || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            Laplace.Ops.LaplaceLogging.For<LichessControlClient>().LogWarning(ex,
                "Shared Lichess service-control probe failed; service state is unknown.");
            return null;
        }
    }

    private static Guid? User(ClaimsPrincipal principal) => principal.Identity?.IsAuthenticated == true
        && Guid.TryParse(principal.FindFirstValue(LaplaceClaimTypes.User), out var user) ? user : null;

    public async Task<IResult> StatusAsync(HttpContext context, CancellationToken ct)
        => await GuardAsync(() => ReadStatusAsync(context, ct), ct);

    private async Task<IResult> ReadStatusAsync(HttpContext context, CancellationToken ct)
    {
        var c = Configuration();
        if (c is null) return Results.Json(new { available = false, canControl = false, error = "The shared Lichess controller has not been installed for this environment." });
        using var response = await SendAsync(c, HttpMethod.Get, "status", null, ct);
        if (!response.IsSuccessStatusCode) return Failure(response.StatusCode);
        var control = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        var canControl = await authorization.AllowsAsync(context, PlatformPolicy.Services, ct);
        return Results.Json(new { available = true, canControl, controlRefusal = canControl ? null : Refusal(context), control });
    }

    public async Task<IResult> SelectAsync(HttpContext context, LichessProfileSelectionRequest request, CancellationToken ct)
        => await GuardAsync(() => ApplySelectionAsync(context, request, ct), ct);

    private async Task<IResult> ApplySelectionAsync(HttpContext context, LichessProfileSelectionRequest request, CancellationToken ct)
    {
        var c = Configuration();
        if (c is null) return Results.Json(new { error = "Lichess controller is not configured." }, statusCode: 503);
        // The shared bot is a platform service: the same services.manage permission that starts and
        // stops services (Operations manager, Platform administrator, the installation credential).
        if (!await authorization.AllowsAsync(context, PlatformPolicy.Services, ct))
            return Results.Json(new { error = Refusal(context) }, statusCode: 403);
        var actor = User(context.User) is { } user ? user.ToString("D") : "installation-credential";
        using var response = await SendAsync(c, HttpMethod.Post, "selection",
            new { request.Profile, request.ExpectedRevision, request.ReadSource, request.RecordingTarget,
                actor = $"{Environment.MachineName}/{actor}" }, ct);
        if (!response.IsSuccessStatusCode && response.StatusCode is not (HttpStatusCode.Conflict or HttpStatusCode.BadRequest))
            return Failure(response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        return Results.Json(result, statusCode: (int)response.StatusCode);
    }

    private async Task<HttpResponseMessage> SendAsync(LichessControlClientConfiguration c, HttpMethod method,
        string path, object? body, CancellationToken ct)
    {
        var token = (await File.ReadAllTextAsync(c.TokenFile, ct)).Trim();
        using var request = new HttpRequestMessage(method, new Uri(new Uri(c.Url.TrimEnd('/') + "/"), path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await clients.CreateClient("lichess-control").SendAsync(request, ct);
    }

    /// <summary>Why this caller may view but not change routing, in words the page can show as is.</summary>
    private static string Refusal(HttpContext context) => User(context.User) is null
        ? "This session uses a service credential. Sign in as an Operations manager or Platform administrator to change the bot destination."
        : "Changing the bot destination needs the Operations manager or Platform administrator role. A platform administrator can assign it under Admin → People & roles.";

    private static IResult Failure(HttpStatusCode status) => Results.Json(new
    { error = "The installed Lichess controller rejected the request.", upstreamStatus = (int)status }, statusCode: 503);

    private async Task<IResult> GuardAsync(Func<Task<IResult>> action, CancellationToken ct)
    {
        try { return await action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException
            or JsonException or UriFormatException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            log.LogError(ex, "The configured Lichess controller could not be reached or its installation could not be read");
            return Results.Json(new { error = "The configured Lichess controller is unavailable. Check the chess credential service and controller journal on the declared host." }, statusCode: 503);
        }
    }
}
