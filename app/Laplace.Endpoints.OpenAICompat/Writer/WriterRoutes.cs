using Npgsql;
using Laplace.Data.Writer;

namespace Laplace.Writer;

internal static class WriterRoutes
{
    public sealed record Passage(string Text, string[]? Names = null);
    public sealed record Recall(string Question, string[] Topics);
    public sealed record Search(string Term, string Mode);
    public sealed record Triple(string Subject, string Predicate, string Target, string? Speaker, string Verb);
    private static bool Valid(string? text) => !string.IsNullOrWhiteSpace(text) && text.Length <= 512 && !text.Contains('\0');

    internal static void AddWriterOperations(this IServiceCollection services)
    {
        services.AddScoped<StoryResearch>();
        services.AddScoped<ManuscriptTree>();
        services.AddScoped<EditionStore>();
        services.AddScoped<WriterCatalog>();
    }

    internal static void MapWriterOperations(this RouteGroupBuilder group)
    {
        group.AddEndpointFilter(async (ctx, next) =>
        {
            try { return await next(ctx); }
            catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
            {
                ctx.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("Writer").LogWarning(ex, "Laplace research unavailable");
                return Results.Json(new { message = "Laplace is unavailable. Your draft is still editable." }, statusCode: 503);
            }
        });
        group.MapGet("/choices/{list}", async (string list, string q, WriterCatalog catalog, CancellationToken ct) =>
        {
            if (q.Length > 512 || q.Contains('\0')) return Results.BadRequest();
            try { return Results.Ok(await catalog.OptionsAsync(list, q, ct)); }
            catch (ArgumentException) { return Results.BadRequest(); }
            catch (IOException) { return Results.Json(new { message = "The installed Laplace catalog is unavailable." }, statusCode: 503); }
        });
        group.MapPost("/languages", async (string[] names, EditionStore store, CancellationToken ct) =>
        {
            if (names is not { Length: > 0 and <= 256 } || !names.All(Valid)) return Results.BadRequest();
            return Results.Ok(await store.LanguagesAsync(names, ct));
        });
        group.MapGet("/library", async (HttpContext http, EditionStore store, CancellationToken ct) =>
        {
            if (!http.Items.ContainsKey(typeof(EditionStore))) return Results.StatusCode(403);
            return Results.Ok(await store.LibraryAsync(ct));
        });
        group.MapGet("/library/{project:guid}/{witness}", async (Guid project, string witness, HttpContext http, EditionStore store, CancellationToken ct) =>
        {
            if (!http.Items.ContainsKey(typeof(EditionStore))) return Results.StatusCode(403);
            try { return Results.Ok(await store.RestoreAsync(project, witness, ct)); }
            catch (ArgumentException) { return Results.NotFound(); }
            catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException)
            {
                return Results.Conflict(new { message = "This edition has no readable editor projection." });
            }
        });
        group.MapGet("/perceptions/{project:guid}/{witness}", async (Guid project, string witness, HttpContext http, EditionStore store, CancellationToken ct) =>
        {
            if (!http.Items.ContainsKey(typeof(EditionStore))) return Results.StatusCode(403);
            try { return Results.Ok(await store.PerceptionsAsync(project, witness, ct)); }
            catch (ArgumentException) { return Results.NotFound(); }
            catch (InvalidOperationException ex) { return Results.Conflict(new { message = ex.Message }); }
        });
        group.MapGet("/readings/{project:guid}/{witness}", async (Guid project, string witness, HttpContext http, EditionStore store, CancellationToken ct) =>
        {
            if (!http.Items.ContainsKey(typeof(EditionStore))) return Results.StatusCode(403);
            try { return Results.Ok(await store.ReadingsAsync(project, witness, ct)); }
            catch (ArgumentException) { return Results.NotFound(); }
            catch (InvalidOperationException ex) { return Results.Conflict(new { message = ex.Message }); }
        });
        group.MapGet("/conversations/{project:guid}/{witness}", async (Guid project, string witness, HttpContext http, EditionStore store, CancellationToken ct) =>
        {
            if (!http.Items.ContainsKey(typeof(EditionStore)))
                return Results.StatusCode(403);
            try { return Results.Ok(await store.ConversationsAsync(project, witness, ct)); }
            catch (ArgumentException) { return Results.NotFound(); }
            catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or InvalidOperationException)
            {
                return Results.Conflict(new { message = "Laplace could not verify this edition's dialogue and witness." });
            }
        });
        group.MapPost("/editions/{action}", async (string action, EditionInput input, HttpContext http, EditionStore store, CancellationToken ct) =>
        {
            if (!http.Items.ContainsKey(typeof(EditionStore))) return Results.StatusCode(403);
            if (action is not ("inspect" or "record" or "forget")) return Results.BadRequest();
            try { return Results.Ok(await store.ExecuteAsync(input, action, http.Request.Query["witness"], ct)); }
            catch (Exception ex) when (ex is ArgumentException or System.Xml.XmlException)
            {
                return Results.BadRequest(new { message = "The edition contains an invalid reference, character or size." });
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(new { message = ex.Message });
            }
            catch (IOException)
            {
                return Results.Problem("Could not open the manuscript or its installed recipe.");
            }
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8_000_000));
        group.MapPost("/predications", async (Passage req, StoryResearch research, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Text) || req.Text.Contains('\0') ||
                System.Text.Encoding.UTF8.GetByteCount(req.Text) > 65536)
                return Results.BadRequest(new { message = "Select a passage of 1 to 65,536 UTF-8 bytes." });
            if (req.Names is { } names && (names.Length > 2048 || !names.All(Valid)))
                return Results.BadRequest(new { message = "Use up to 2,048 nonempty names of at most 512 characters." });
            var readings = await research.ReadPassageAsync(req.Text, req.Names ?? [], ct);
            if (readings.Count == 0)
                return Results.Json(new { message = "No Universal Dependencies reading is available." }, statusCode: 503);
            return Results.Ok(readings);
        });
        group.MapPost("/recall", async (Recall req, StoryResearch research, CancellationToken ct) =>
        {
            if (!Valid(req.Question) || req.Topics is not { Length: > 0 and <= 2048 } || !req.Topics.All(Valid)) return Results.BadRequest();
            return Results.Ok(await research.RecallAsync(req.Question, req.Topics, ct));
        });
        group.MapPost("/research", async (Search req, StoryResearch research, ILogger<StoryResearch> log, CancellationToken ct) =>
        {
            if (!Valid(req.Term) || req.Mode is not ("event" or "word")) return Results.BadRequest();
            try { return Results.Ok(await research.QueryAsync(req.Term, req.Mode == "event", ct)); }
            catch (IOException ex)
            {
                log.LogWarning(ex, "Native research reader unavailable");
                return Results.Problem(statusCode: 503, title: "The research reader is unavailable.");
            }
        });
        group.MapPost("/tree", async (System.Text.Json.JsonElement tree, ManuscriptTree service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.ComposeAsync(tree, ct)); }
            catch (ArgumentException) { return Results.BadRequest(new { message = "A manuscript requires non-empty parts under 24,000 nodes and 750,000 characters." }); }
        });
        group.MapPost("/proof", async (Triple req, StoryResearch research, CancellationToken ct) =>
        {
            if (!Valid(req.Subject) || !Valid(req.Predicate) || !Valid(req.Target) || !Valid(req.Verb) ||
                (req.Speaker is not null && !Valid(req.Speaker))) return Results.BadRequest();
            return Results.Ok(await research.ComposeAsync(req.Subject, req.Predicate, req.Target, req.Speaker, req.Verb, ct));
        });
    }
}
