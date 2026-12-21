using System.Text.RegularExpressions;

namespace Laplace.Endpoints.OpenAICompat;

internal static partial class PublishedAssets
{
    [GeneratedRegex(@"\A[A-Za-z0-9_.-]+-[A-Za-z0-9_-]{8}\.(js|css)\z", RegexOptions.CultureInvariant)]
    private static partial Regex HashedAsset();

    public static void UsePublishedAssets(this WebApplication app)
    {
        var prior = Environment.GetEnvironmentVariable("LAPLACE_IIS_ASSET_RELEASES");
        if (string.IsNullOrEmpty(prior)) return;
        var root = new DirectoryInfo(app.Environment.ContentRootPath);
        if (root.Parent is not { Name: "releases" } releases)
            throw new InvalidOperationException("Missing IIS releases directory.");

        // Resolve only installed, public chunks at startup. A URL never supplies
        // a disk path, a release selector, a source map or a previous HTML shell.
        var assets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var revision in prior.Split(','))
        {
            if (revision.Length is < 7 or > 64 || !revision.All(char.IsAsciiHexDigit))
                throw new InvalidOperationException("Invalid IIS asset revision.");
            var directory = Path.Combine(releases.FullName, revision, "wwwroot", "assets");
            if (!Directory.Exists(directory)) continue;
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                var name = Path.GetFileName(file);
                if (!HashedAsset().IsMatch(name) || assets.ContainsKey("/assets/" + name)) continue;
                if (!File.Exists(Path.Combine(app.Environment.WebRootPath, "assets", name)))
                    assets.Add("/assets/" + name, file);
            }
        }
        if (assets.Count == 0) return;
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            if ((HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
                && assets.TryGetValue(request.Path.Value ?? "", out var file) && File.Exists(file))
            {
                var type = file.EndsWith(".js", StringComparison.Ordinal) ? "text/javascript" : "text/css";
                await Results.File(file, type).ExecuteAsync(context);
                return;
            }
            await next(context);
        });
    }
}
