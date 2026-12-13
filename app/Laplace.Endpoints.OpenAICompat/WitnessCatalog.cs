using Microsoft.Extensions.Logging;
using System.Text.Json;
using System.Text.Json.Serialization;
using Laplace.Api.Contracts;

using Laplace.Engine.Core;

namespace Laplace.Endpoints.OpenAICompat;

internal sealed class WitnessCatalog
{
    private static readonly string[] FeaturedRefs = ["dog", "i46531", "Self_motion", "chess"];

    private readonly WitnessManifestRoot _root;

    private WitnessCatalog(WitnessManifestRoot root) => _root = root;

    public static WitnessCatalog Load()
    {
        foreach (var path in CandidatePaths())
        {
            if (!File.Exists(path)) continue;
            try
            {
                var json = File.ReadAllText(path);
                var root = JsonSerializer.Deserialize(json, WitnessManifestJsonContext.Default.WitnessManifestRoot);
                if (root?.Cadence is { Count: > 0 })
                    return new WitnessCatalog(root);
                Laplace.Ops.LaplaceLogging.For<WitnessCatalog>().LogWarning(
                    "Witness catalog {Path} has no cadence entries; checking remaining declared sources.", path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Laplace.Ops.LaplaceLogging.For(typeof(WitnessCatalog)).LogWarning(ex, "Cannot load witness catalog {Path}; checking remaining declared sources.", path);
            }
        }

        var asm = typeof(WitnessCatalog).Assembly;
        var resource = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("witness-manifest.json", StringComparison.OrdinalIgnoreCase));
        if (resource is not null)
        {
            using var stream = asm.GetManifestResourceStream(resource)!;
            var root = JsonSerializer.Deserialize(stream, WitnessManifestJsonContext.Default.WitnessManifestRoot);
            if (root?.Cadence is { Count: > 0 })
                return new WitnessCatalog(root);
        }

        throw new InvalidOperationException("No valid witness catalog is available in the declared paths or embedded resource.");
    }

    public IReadOnlyList<string> FeaturedRefsList() => FeaturedRefs;

    /// <summary>
    /// Maps an admitted source key ("substrate/source/WordNetDecomposer/v1") to the cadence
    /// manifest's cli name ("wordnet"): the path segment ending in Decomposer (else the
    /// last non-version segment), without that suffix, lowercased.
    /// </summary>
    public static string CliForSourceKey(string key)
    {
        var seg = key.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(x => x.EndsWith("Decomposer", StringComparison.OrdinalIgnoreCase));
        seg ??= key.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault(x => !x.StartsWith('v')) ?? key;
        if (seg.EndsWith("Decomposer", StringComparison.OrdinalIgnoreCase))
            seg = seg[..^"Decomposer".Length];
        return seg.ToLowerInvariant();
    }

    public (string Stage, string? Layer, string? Role) DescribeSource(string cli, string? sourceKey = null)
    {
        foreach (var stage in _root.Cadence.OrderBy(s => s.Order))
        {
            foreach (var src in stage.Sources)
            {
                if (string.Equals(src.Cli, cli, StringComparison.OrdinalIgnoreCase))
                    return (stage.Stage ?? "admitted", src.Layer, src.Role);
            }
        }

        return ("unmapped", null, null);
    }

    public IReadOnlyList<ExploreStageRow> BuildStages(IReadOnlyDictionary<string, ExploreSourceRow> liveByKey)
    {
        var liveByCli = liveByKey.Values.ToLookup(row => CliForSourceKey(row.Key), StringComparer.OrdinalIgnoreCase);
        var matchedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var output = new List<ExploreStageRow>(_root.Cadence.Count + 1);
        foreach (var stage in _root.Cadence.OrderBy(s => s.Order))
        {
            var sources = new List<ExploreStageSourceRow>();
            foreach (var src in stage.Sources)
            {
                var cli = src.Cli ?? "";
                foreach (var live in liveByCli[cli])
                {
                    if (!matchedKeys.Add(live.IdHex ?? live.Key)) continue;
                    sources.Add(new ExploreStageSourceRow(
                        Cli: cli,
                        Layer: src.Layer ?? live.Layer,
                        Role: src.Role ?? live.Role,
                        Links: src.Links,
                        SourceKey: live.IdHex ?? live.Key,
                        Evidence: live.Evidence));
                }
            }

            if (sources.Count == 0)
                continue;

            output.Add(new ExploreStageRow(
                Stage: stage.Stage ?? "",
                Order: stage.Order,
                Law: stage.Law,
                Sources: sources));
        }

        var extraSources = liveByKey.Values
            .Where(row => !matchedKeys.Contains(row.IdHex ?? row.Key))
            .OrderBy(row => row.Key, StringComparer.Ordinal)
            .ThenBy(row => row.IdHex, StringComparer.Ordinal)
            .Select(row => new ExploreStageSourceRow(
                Cli: CliForSourceKey(row.Key),
                Layer: row.Layer,
                Role: row.Role,
                Links: null,
                SourceKey: row.IdHex ?? row.Key,
                Evidence: row.Evidence))
            .ToList();

        if (extraSources.Count > 0)
        {
            output.Add(new ExploreStageRow(
                Stage: "unmapped",
                Order: 99,
                Law: "Registrations without a matching catalogue stage.",
                Sources: extraSources));
        }

        return output;
    }

    public static string? StageForSource(WitnessManifestRoot root, string cli)
    {
        foreach (var stage in root.Cadence)
        {
            foreach (var src in stage.Sources)
            {
                if (string.Equals(src.Cli, cli, StringComparison.OrdinalIgnoreCase))
                    return stage.Stage;
            }
        }

        return null;
    }

    internal WitnessManifestRoot Root => _root;

    private static IEnumerable<string> CandidatePaths()
    {
        if (LaplaceInstall.TryRepoRoot(out var root))
            yield return Path.Combine(root, "scripts", "win", "witness-manifest.json");

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            yield return Path.Combine(dir.FullName, "scripts", "win", "witness-manifest.json");
    }
}

internal sealed class WitnessManifestRoot
{
    [JsonPropertyName("cadence")]
    public List<WitnessManifestStage> Cadence { get; set; } = [];
}

internal sealed class WitnessManifestStage
{
    [JsonPropertyName("stage")]
    public string? Stage { get; set; }

    [JsonPropertyName("order")]
    public int Order { get; set; }

    [JsonPropertyName("law")]
    public string? Law { get; set; }

    [JsonPropertyName("sources")]
    public List<WitnessManifestSource> Sources { get; set; } = [];
}

internal sealed class WitnessManifestSource
{
    [JsonPropertyName("cli")]
    public string? Cli { get; set; }

    [JsonPropertyName("layer")]
    public string? Layer { get; set; }

    [JsonPropertyName("role")]
    public string? Role { get; set; }

    [JsonPropertyName("links")]
    public string? Links { get; set; }
}

[JsonSerializable(typeof(WitnessManifestRoot))]
internal partial class WitnessManifestJsonContext : JsonSerializerContext;
