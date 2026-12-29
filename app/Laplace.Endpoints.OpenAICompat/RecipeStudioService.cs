using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Laplace.Engine.Core;
using Microsoft.Extensions.Logging;

namespace Laplace.Endpoints.OpenAICompat;

/// <summary>
/// Discovers the corpus estate (<c>recipes/order</c>, <c>source</c>, <c>*.recipe</c>, grammars,
/// and <c>LAPLACE_DATA</c> staging), runs safe native CLI <c>--plan</c> / <c>forget</c> / <c>sweep</c>,
/// enforces Recording Law lint checks, drafts <c>.recipe</c> configurations from sample files, and
/// executes isolated offline <c>laplace ingest --claims --no-load</c> inspections.
/// </summary>
internal sealed partial class RecipeStudioService
{
    private readonly ILogger? _logger;

    public RecipeStudioService(ILogger? logger = null)
    {
        _logger = logger;
    }

    private static readonly string[] NativeGrammarNames =
        ["text", "layout", "pgn", "fen", "git", "image", "audio", "video"];

    private static readonly string[] DefaultTrustClasses =
    [
        "SubstrateMandate",
        "StandardsDerived",
        "AcademicCurated",
        "AcademicCuratedWithUserInput",
        "StructuredCorpus",
        "UserCuratedResource",
        "AIModelProbe",
        "AppDerived",
        "UserPromptContent",
        "ResponseContent",
        "AdversarialUntrusted",
        "DerivedCalculation",
        "AgentTranscript",
        "ToolResultContent",
        "ToolchainVerification",
        "InternalMonologue",
    ];

    private static readonly Regex SafeSourceRegex = new("^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant);

    // Progress polling needs only the declared identities. It must not scan
    // staged corpora, parse every recipe, or recompute display-label hashes.
    private static IEnumerable<(string Directory, ParsedSource Source)> SourceDefinitions(string recipesDir)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var discovered = Directory.EnumerateDirectories(recipesDir)
            .Select(dir => Path.GetFileName(dir)).Order(StringComparer.Ordinal);
        foreach (var name in ReadOrderFile(recipesDir).Concat(discovered))
        {
            if (!seen.Add(name)) continue;
            var dir = Path.Combine(recipesDir, name);
            var definition = Path.Combine(dir, "source");
            if (File.Exists(definition)) yield return (dir, ParseSourceFile(definition, name));
        }
    }

    internal static string[] RecipeNames() => ResolveRecipesDir() is { } dir
        ? SourceDefinitions(dir).Select(entry => entry.Source.Name).ToArray() : [];

    internal readonly record struct DeclaredRecipeSource(
        string Name, string? WitnessId, string Category, bool Foundation, string TrustClass);

    public IReadOnlyList<DeclaredRecipeSource> GetDeclaredSources()
    {
        string? recipesDir = ResolveRecipesDir();
        if (recipesDir is null) return [];
        var list = new List<DeclaredRecipeSource>();
        foreach (var (_, parsed) in SourceDefinitions(recipesDir))
        {
            string witnessLabel = ResolveWitnessLabel(parsed);
            list.Add(new DeclaredRecipeSource(
                parsed.Name,
                TryComputeWitnessId(witnessLabel),
                parsed.Category,
                parsed.Foundation,
                parsed.TrustClass));
        }
        return list;
    }

    public EstateReport GetEstate()
    {
        string? recipesDir = ResolveRecipesDir();
        string? grammarsDir = ResolveGrammarsDir();
        string? dataDir = ResolveDataDir();
        string? cliPath = ResolveNativeCliPath();
        var compiledGrammars = EnumerateCompiledGrammars(grammarsDir);
        var entries = new List<EstateSourceEntry>();
        var dataManifest = LoadDataManifest();

        if (recipesDir is not null)
        {
            int ordinal = 0;
            foreach (var (sourceDir, parsed) in SourceDefinitions(recipesDir))
            {
                ordinal++;
                var recipes = EnumerateRecipesIn(sourceDir, recipesDir);
                string witnessLabel = ResolveWitnessLabel(parsed);
                string? witnessId = TryComputeWitnessId(witnessLabel);
                var (staged, status, matchedPath) = EvaluateStaging(parsed, dataDir);
                var (dataSet, fetchable, fetchKind) = MatchDataManifest(parsed, dataManifest);

                entries.Add(new EstateSourceEntry(
                    Order: ordinal,
                    Name: parsed.Name,
                    Aliases: parsed.Aliases,
                    Witness: parsed.Witness,
                    Called: parsed.Called,
                    WitnessId: witnessId,
                    Lineage: parsed.Lineage,
                    TrustClass: parsed.TrustClass,
                    Held: parsed.Held,
                    Roots: parsed.Roots,
                    Files: parsed.Files,
                    After: parsed.After,
                    Reads: parsed.Reads,
                    Room: parsed.Room,
                    StagedOnDisk: staged,
                    StageStatus: status,
                    MatchedPath: matchedPath,
                    Recipes: recipes,
                    DataSet: dataSet,
                    Fetchable: fetchable,
                    FetchKind: fetchKind,
                    Category: parsed.Category,
                    Foundation: parsed.Foundation,
                    OptIn: parsed.OptIn));
            }
        }

        return new EstateReport(
            Object: "ingest.estate",
            Host: Environment.MachineName,
            CliAvailable: cliPath is not null,
            CliPath: cliPath,
            RecipesDir: recipesDir,
            GrammarsDir: grammarsDir,
            DataDir: dataDir,
            CompiledGrammars: compiledGrammars,
            NativeGrammars: NativeGrammarNames,
            Sources: entries);
    }

    public RecipeStudioCatalog GetCatalog()
    {
        string? recipesDir = ResolveRecipesDir();
        string? grammarsDir = ResolveGrammarsDir();
        string? cliPath = ResolveNativeCliPath();
        var compiledGrammars = EnumerateCompiledGrammars(grammarsDir);
        var formats = new List<string>();
        var items = new List<StudioRecipeCatalogItem>();

        if (recipesDir is not null)
        {
            var formatsDir = Path.Combine(recipesDir, "formats");
            if (Directory.Exists(formatsDir))
            {
                formats.AddRange(Directory.EnumerateFiles(formatsDir, "*.format")
                    .Select(p => Path.GetFileNameWithoutExtension(p))
                    .OrderBy(static n => n, StringComparer.OrdinalIgnoreCase));
            }

            foreach (var file in Directory.EnumerateFiles(recipesDir, "*.recipe")
                         .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                items.Add(ReadCatalogItem(file, recipesDir, sourceName: null));
            }

            foreach (var dir in Directory.EnumerateDirectories(recipesDir)
                         .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                var srcName = Path.GetFileName(dir);
                if (!File.Exists(Path.Combine(dir, "source"))) continue;
                foreach (var file in Directory.EnumerateFiles(dir, "*.recipe")
                             .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    items.Add(ReadCatalogItem(file, recipesDir, srcName));
                }
            }
        }

        return new RecipeStudioCatalog(
            Object: "recipe_studio.catalog",
            CliAvailable: cliPath is not null,
            RecipesDir: recipesDir,
            GrammarsDir: grammarsDir,
            CompiledGrammars: compiledGrammars,
            NativeGrammars: NativeGrammarNames,
            Formats: formats,
            TrustClasses: LoadTrustClasses(),
            Recipes: items);
    }

    public static string? ResolveNativeCliPath()
    {
        string exeName = OperatingSystem.IsWindows() ? "laplace.exe" : "laplace";

        foreach (var envKey in new[] { "LAPLACE_ENGINE", "LAPLACE_ENGINE_EXE", "LAPLACE_ENGINE_BIN" })
        {
            var explicitExe = LaplaceInstall.TryGetProcessOrMachineSetting(envKey);
            if (!string.IsNullOrWhiteSpace(explicitExe))
            {
                var trimmed = explicitExe.Trim();
                if (File.Exists(trimmed)) return Path.GetFullPath(trimmed);
                if (Directory.Exists(trimmed))
                {
                    var inside = Path.Combine(trimmed, exeName);
                    if (File.Exists(inside)) return Path.GetFullPath(inside);
                }
            }
        }

        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "cli", exeName),
            Path.Combine(AppContext.BaseDirectory, exeName),
            Path.Combine(AppContext.BaseDirectory, "bin", exeName),
            Path.Combine(AppContext.BaseDirectory, "native", "recipe-engine", "bin", exeName),
        };

        var prefix = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_INSTALL_PREFIX");
        if (!string.IsNullOrWhiteSpace(prefix))
        {
            candidates.Add(Path.Combine(prefix.Trim(), "bin", exeName));
            candidates.Add(Path.Combine(prefix.Trim(), "cli", exeName));
        }

        var pkg = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_ENGINE_PACKAGE");
        if (!string.IsNullOrWhiteSpace(pkg))
            candidates.Add(Path.Combine(pkg.Trim(), "bin", exeName));

        var declaredBuild = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_BUILD");
        if (!string.IsNullOrWhiteSpace(declaredBuild))
        {
            foreach (var sub in new[]
            {
                Path.Combine("Laplace-Engine", "icx-release", exeName),
                Path.Combine("Laplace-Engine", "icx-release", "src", exeName),
                Path.Combine("Laplace-Engine", "release", exeName),
                Path.Combine("Laplace-Engine", "build", exeName),
            })
            {
                candidates.Add(Path.Combine(declaredBuild.Trim(), sub));
            }
        }

        if (LaplaceInstall.TryDefaultBuildRoot(out var buildRoot))
        {
            candidates.Add(Path.Combine(buildRoot, "icx-release", exeName));
            candidates.Add(Path.Combine(buildRoot, "build-win", exeName));
            candidates.Add(Path.Combine(buildRoot, "engine", exeName));
        }

        return candidates.Select(Path.GetFullPath).FirstOrDefault(File.Exists)
            ?? LaplaceInstall.TryResolveNativeEngineExecutable();
    }

    public static string? ResolveRecipesDir()
    {
        var configured = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_RECIPES");
        if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured.Trim()))
            return Path.GetFullPath(configured.Trim());

        var candidates = new List<string>();
        var prefix = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_INSTALL_PREFIX");
        if (!string.IsNullOrWhiteSpace(prefix))
            candidates.Add(Path.Combine(prefix.Trim(), "share", "laplace", "recipes"));

        candidates.Add(Path.Combine(AppContext.BaseDirectory, "share", "laplace", "recipes"));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "native", "recipe-engine", "share", "laplace", "recipes"));

        var pkg = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_ENGINE_PACKAGE");
        if (!string.IsNullOrWhiteSpace(pkg))
            candidates.Add(Path.Combine(pkg.Trim(), "share", "laplace", "recipes"));

        var src = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_SRC");
        if (!string.IsNullOrWhiteSpace(src))
            candidates.Add(Path.Combine(src.Trim(), "Laplace-Engine", "recipes"));

        if (LaplaceInstall.TryRepoRoot(out var repoRoot))
        {
            var parent = Path.GetDirectoryName(repoRoot);
            if (parent is not null)
                candidates.Add(Path.Combine(parent, "Laplace-Engine", "recipes"));
        }

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            candidates.Add(Path.Combine(dir.FullName, "Laplace-Engine", "recipes"));

        candidates.Add(Path.Combine(AppContext.BaseDirectory, "recipes"));

        return candidates.Select(Path.GetFullPath).FirstOrDefault(d => File.Exists(Path.Combine(d, "order")))
            ?? candidates.Select(Path.GetFullPath).FirstOrDefault(Directory.Exists);
    }

    public static string? ResolveGrammarsDir()
    {
        var configured = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_GRAMMARS");
        if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured.Trim()))
            return Path.GetFullPath(configured.Trim());

        var candidates = new List<string>();
        var prefix = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_INSTALL_PREFIX");
        if (!string.IsNullOrWhiteSpace(prefix))
        {
            candidates.Add(Path.Combine(prefix.Trim(), "lib", "grammars"));
            candidates.Add(Path.Combine(prefix.Trim(), "grammars"));
        }

        candidates.Add(Path.Combine(AppContext.BaseDirectory, "cli", "grammars"));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "grammars"));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "lib", "grammars"));

        var pkg = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_ENGINE_PACKAGE");
        if (!string.IsNullOrWhiteSpace(pkg))
        {
            candidates.Add(Path.Combine(pkg.Trim(), "lib", "grammars"));
            candidates.Add(Path.Combine(pkg.Trim(), "grammars"));
        }

        var declaredBuild = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_BUILD");
        if (!string.IsNullOrWhiteSpace(declaredBuild))
        {
            candidates.Add(Path.Combine(declaredBuild.Trim(), "Laplace-Engine", "icx-release", "grammars"));
            candidates.Add(Path.Combine(declaredBuild.Trim(), "grammars"));
        }

        var cliPath = ResolveNativeCliPath();
        if (cliPath is not null)
        {
            var cliDir = Path.GetDirectoryName(cliPath)!;
            candidates.Add(Path.Combine(cliDir, "grammars"));
            candidates.Add(Path.Combine(cliDir, "..", "lib", "grammars"));
        }

        return candidates.Select(Path.GetFullPath).FirstOrDefault(Directory.Exists);
    }

    public static string? ResolveDataDir()
    {
        var configured = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_DATA");
        return string.IsNullOrWhiteSpace(configured) ? null : Path.GetFullPath(configured.Trim());
    }

    public static string? ResolveOperationsDir()
    {
        var candidates = new List<string>();
        var ops = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_OPERATIONS");
        if (!string.IsNullOrWhiteSpace(ops)) candidates.Add(ops.Trim());
        var src = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_SRC");
        if (!string.IsNullOrWhiteSpace(src)) candidates.Add(Path.Combine(src.Trim(), "Laplace-Operations"));
        if (LaplaceInstall.TryRepoRoot(out var repoRoot))
        {
            var parent = Path.GetDirectoryName(repoRoot);
            if (!string.IsNullOrWhiteSpace(parent))
                candidates.Add(Path.Combine(parent, "Laplace-Operations"));
        }
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
            candidates.Add(Path.Combine(dir.FullName, "Laplace-Operations"));
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            candidates.Add(Path.Combine(dir.FullName, "Laplace-Operations"));
        return candidates
            .Select(Path.GetFullPath)
            .FirstOrDefault(d => File.Exists(Path.Combine(d, "data.tsv")));
    }

    internal sealed record DataManifestRow(string Set, string Kind, string Origin, string Into);

    internal static IReadOnlyList<DataManifestRow> LoadDataManifest()
    {
        var opsDir = ResolveOperationsDir();
        if (opsDir is null) return [];
        var path = Path.Combine(opsDir, "data.tsv");
        if (!File.Exists(path)) return [];
        var rows = new List<DataManifestRow>();
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var cols = line.Split('\t');
            if (cols.Length < 4) continue;
            rows.Add(new DataManifestRow(cols[0].Trim(), cols[1].Trim(), cols[2].Trim(), cols[3].Trim()));
        }
        return rows;
    }

    private static (string? DataSet, bool Fetchable, string? FetchKind) MatchDataManifest(
        ParsedSource src,
        IReadOnlyList<DataManifestRow> rows)
    {
        if (rows.Count == 0) return (null, false, null);
        const string prefix = "$LAPLACE_DATA/";
        var relPaths = src.Roots.Concat(src.Files)
            .Where(p => p.StartsWith(prefix, StringComparison.Ordinal))
            .Select(p => p[prefix.Length..].Trim('/'))
            .Where(p => p.Length > 0)
            .ToArray();
        if (relPaths.Length == 0) return (null, false, null);

        var matched = new List<DataManifestRow>();
        foreach (var row in rows)
        {
            string baseSet = row.Set.EndsWith("-{edition}", StringComparison.Ordinal)
                ? row.Set[..^"-{edition}".Length]
                : row.Set;
            if (string.Equals(row.Kind, "wikidata-cartridge", StringComparison.Ordinal))
            {
                string expectedRel = ("Wikidata/" + row.Into.Trim('/')).TrimEnd('/');
                if (relPaths.Any(r => r.Equals(expectedRel, StringComparison.OrdinalIgnoreCase)
                                   || r.StartsWith(expectedRel + "/", StringComparison.OrdinalIgnoreCase)))
                {
                    matched.Add(row);
                }
                continue;
            }
            string setPattern = row.Set.Replace("{edition}", "*", StringComparison.Ordinal);
            var setRegex = GlobSegmentToRegex(setPattern);
            foreach (var rel in relPaths)
            {
                string firstSeg = rel.Split('/', 2)[0];
                if (rel.Equals(row.Set, StringComparison.OrdinalIgnoreCase)
                    || rel.StartsWith(row.Set + "/", StringComparison.OrdinalIgnoreCase)
                    || firstSeg.Equals(baseSet, StringComparison.OrdinalIgnoreCase)
                    || setRegex.IsMatch(firstSeg)
                    || (firstSeg.Contains('*', StringComparison.Ordinal) && GlobSegmentToRegex(firstSeg).IsMatch(baseSet + "-1")))
                {
                    matched.Add(row);
                    break;
                }
            }
        }
        if (matched.Count == 0) return (null, false, null);
        var distinctSets = matched.Select(r => r.Set).Distinct(StringComparer.Ordinal).ToArray();
        string chosenSet = distinctSets[0];
        var setRows = rows.Where(r => string.Equals(r.Set, chosenSet, StringComparison.Ordinal)).ToArray();
        var fetchRow = setRows.FirstOrDefault(r => !string.Equals(r.Kind, "held", StringComparison.Ordinal));
        bool fetchable = fetchRow is not null;
        string canonicalSet = chosenSet.EndsWith("-{edition}", StringComparison.Ordinal)
            ? chosenSet[..^"-{edition}".Length]
            : chosenSet;
        return (canonicalSet, fetchable, fetchRow?.Kind ?? setRows[0].Kind);
    }

    private static string? ResolveAuxiliaryShareFile(string envKey, string fileName)
    {
        var fromEnv = LaplaceInstall.TryGetProcessOrMachineSetting(envKey);
        if (!string.IsNullOrWhiteSpace(fromEnv) && File.Exists(fromEnv.Trim()))
            return Path.GetFullPath(fromEnv.Trim());

        var bundled = Path.Combine(AppContext.BaseDirectory, "share", "laplace", fileName);
        if (File.Exists(bundled)) return Path.GetFullPath(bundled);

        var prefix = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_INSTALL_PREFIX");
        if (!string.IsNullOrWhiteSpace(prefix))
        {
            var p = Path.Combine(prefix.Trim(), "share", "laplace", fileName);
            if (File.Exists(p)) return Path.GetFullPath(p);
        }

        try
        {
            var t0Dir = Path.GetDirectoryName(LaplaceInstall.ResolveT0Perfcache());
            if (t0Dir is not null)
            {
                var sibling = Path.Combine(t0Dir, fileName);
                if (File.Exists(sibling)) return Path.GetFullPath(sibling);
            }
        }
        catch (Exception) { }

        return null;
    }

    private static string? ResolveManifestDir()
    {
        var fromEnv = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_MANIFEST");
        if (!string.IsNullOrWhiteSpace(fromEnv) && Directory.Exists(fromEnv.Trim()))
            return Path.GetFullPath(fromEnv.Trim());

        var bundled = Path.Combine(AppContext.BaseDirectory, "share", "laplace", "manifest");
        if (Directory.Exists(bundled)) return Path.GetFullPath(bundled);

        var prefix = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_INSTALL_PREFIX");
        if (!string.IsNullOrWhiteSpace(prefix))
        {
            var p = Path.Combine(prefix.Trim(), "share", "laplace", "manifest");
            if (Directory.Exists(p)) return Path.GetFullPath(p);
        }

        if (LaplaceInstall.TryRepoRoot(out var repoRoot))
        {
            var parent = Path.GetDirectoryName(repoRoot);
            if (parent is not null)
            {
                var nativeManifest = Path.Combine(parent, "Laplace-Native", "manifest");
                if (Directory.Exists(nativeManifest)) return Path.GetFullPath(nativeManifest);
            }
        }

        return null;
    }

    private static IReadOnlyList<string> LoadTrustClasses()
    {
        var manifestDir = ResolveManifestDir();
        if (manifestDir is not null)
        {
            var tomlPath = Path.Combine(manifestDir, "trust_classes.toml");
            if (File.Exists(tomlPath))
            {
                var parsed = new List<string>();
                foreach (var raw in File.ReadLines(tomlPath))
                {
                    var line = raw.Split('#', 2)[0].Trim();
                    if (line.Length == 0 || line.StartsWith('[')) continue;
                    int eq = line.IndexOf('=');
                    if (eq > 0)
                        parsed.Add(line[..eq].Trim());
                }
                if (parsed.Count > 0) return parsed;
            }
        }
        return DefaultTrustClasses;
    }

    private static IReadOnlyList<string> EnumerateCompiledGrammars(string? grammarsDir)
    {
        if (grammarsDir is null || !Directory.Exists(grammarsDir))
            return [];

        var result = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(grammarsDir))
        {
            var name = Path.GetFileName(file);
            string? trimmed = null;
            if (name.StartsWith("libtree-sitter-", StringComparison.OrdinalIgnoreCase))
                trimmed = name["libtree-sitter-".Length..];
            else if (name.StartsWith("tree-sitter-", StringComparison.OrdinalIgnoreCase))
                trimmed = name["tree-sitter-".Length..];
            if (trimmed is null) continue;

            if (trimmed.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                trimmed = trimmed[..^4];
            else if (trimmed.EndsWith(".so", StringComparison.OrdinalIgnoreCase))
                trimmed = trimmed[..^3];
            else if (trimmed.EndsWith(".dylib", StringComparison.OrdinalIgnoreCase))
                trimmed = trimmed[..^6];
            else
                continue;

            if (trimmed.Length > 0)
                result.Add(trimmed);
        }
        return result.ToArray();
    }

    private static IReadOnlyList<string> ReadOrderFile(string recipesDir)
    {
        var orderPath = Path.Combine(recipesDir, "order");
        if (!File.Exists(orderPath)) return [];
        var list = new List<string>();
        foreach (var raw in File.ReadLines(orderPath))
        {
            var name = StripRecipeComment(raw).Trim();
            if (name.Length > 0) list.Add(name);
        }
        return list;
    }

    private sealed class ParsedSource
    {
        public string Name = "";
        public List<string> Aliases = [];
        public string Category = "";
        public bool Foundation;
        public bool OptIn;
        public string Witness = "";
        public string Called = "";
        public string Lineage = "";
        public string TrustClass = "";
        public string Held = "";
        public List<string> Roots = [];
        public List<string> Files = [];
        public List<string> After = [];
        public List<string> Reads = [];
        public double? Room;
    }

    private static ParsedSource ParseSourceFile(string path, string fallbackName)
    {
        var src = new ParsedSource { Name = fallbackName };
        foreach (var raw in File.ReadLines(path))
        {
            var line = StripRecipeComment(raw).Trim();
            if (line.Length == 0) continue;
            var parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            string key = parts[0];
            string rest = parts.Length > 1 ? parts[1].Trim() : "";
            switch (key)
            {
                case "name":
                    if (rest.Length > 0) src.Name = rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0];
                    break;
                case "aliases":
                    src.Aliases.AddRange(rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                    break;
                case "category":
                    if (rest.Length > 0) src.Category = rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0];
                    break;
                case "foundation":
                    src.Foundation = true;
                    break;
                case "opt-in":
                    src.OptIn = true;
                    break;
                case "witness":
                    src.Witness = rest;
                    break;
                case "called":
                    src.Called = rest;
                    break;
                case "lineage":
                    src.Lineage = rest;
                    break;
                case "class":
                    if (rest.Length > 0) src.TrustClass = rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0];
                    break;
                case "held":
                    src.Held = rest;
                    break;
                case "root":
                    if (rest.Length > 0) src.Roots.Add(rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0]);
                    break;
                case "files":
                    if (rest.Length > 0) src.Files.Add(rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0]);
                    break;
                case "after":
                    src.After.AddRange(rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                    break;
                case "reads":
                    src.Reads.AddRange(rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                    break;
                case "room":
                    if (double.TryParse(rest, NumberStyles.Float, CultureInfo.InvariantCulture, out double r))
                        src.Room = r;
                    break;
            }
        }
        return src;
    }

    private static IReadOnlyList<EstateRecipeSummary> EnumerateRecipesIn(string dir, string recipesRoot)
    {
        var list = new List<EstateRecipeSummary>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.recipe").OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
        {
            var meta = ReadRecipeHeader(file);
            list.Add(new EstateRecipeSummary(
                Name: meta.Name,
                FileName: Path.GetFileName(file),
                RelativePath: Path.GetRelativePath(recipesRoot, file).Replace('\\', '/'),
                Grammar: meta.Grammar,
                Format: meta.Format,
                Like: meta.Like,
                Matches: meta.Matches));
        }
        return list;
    }

    private static StudioRecipeCatalogItem ReadCatalogItem(string file, string recipesRoot, string? sourceName)
    {
        var meta = ReadRecipeHeader(file);
        return new StudioRecipeCatalogItem(
            Name: meta.Name,
            Source: sourceName,
            RelativePath: Path.GetRelativePath(recipesRoot, file).Replace('\\', '/'),
            Grammar: meta.Grammar,
            Format: meta.Format,
            Like: meta.Like,
            Matches: meta.Matches,
            Content: File.ReadAllText(file));
    }

    private static (string Name, string Grammar, string Format, string Like, IReadOnlyList<string> Matches) ReadRecipeHeader(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        string grammar = "", format = "", like = "";
        var matches = new List<string>();
        foreach (var raw in File.ReadLines(path))
        {
            var stripped = StripRecipeComment(raw).Trim();
            if (stripped.Length == 0 || !TryTokenizeLine(stripped, out var tokens) || tokens.Count == 0)
                continue;
            switch (tokens[0])
            {
                case "name" when tokens.Count > 1:
                    name = tokens[1];
                    break;
                case "grammar" when tokens.Count > 1:
                    grammar = tokens[1];
                    break;
                case "format" when tokens.Count > 1:
                    format = tokens[1];
                    break;
                case "like" when tokens.Count > 1:
                    like = tokens[1];
                    break;
                case "match" when tokens.Count > 1:
                    matches.AddRange(tokens.Skip(1));
                    break;
            }
        }
        return (name, grammar, format, like, matches);
    }

    private static string ResolveWitnessLabel(ParsedSource src)
    {
        if (!string.IsNullOrWhiteSpace(src.Called))
            return src.Called;
        if (!string.IsNullOrWhiteSpace(src.Witness) && !src.Witness.Contains('{', StringComparison.Ordinal))
            return src.Witness;
        return src.Name;
    }

    private static string? TryComputeWitnessId(string label)
    {
        if (string.IsNullOrWhiteSpace(label)) return null;
        try
        {
            return Hash128.Text(label).ToHex();
        }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or FileNotFoundException)
        {
            return null;
        }
    }

    private static (bool Staged, string Status, string? MatchedPath) EvaluateStaging(ParsedSource src, string? dataDir)
    {
        bool needsData = src.Roots.Concat(src.Files).Any(p => p.Contains("$LAPLACE_DATA", StringComparison.Ordinal));
        if (needsData && string.IsNullOrWhiteSpace(dataDir))
            return (false, !string.IsNullOrWhiteSpace(src.Held) ? "held" : "not_staged", null);

        if (src.Files.Count > 0)
        {
            foreach (var rawPattern in src.Files)
            {
                var hit = FindFirstExpandedMatch(rawPattern, dataDir, requireNonEmptyFile: true);
                if (hit is not null)
                    return (true, "staged_on_disk", hit);
            }
            return (false, !string.IsNullOrWhiteSpace(src.Held) ? "held" : "not_staged", null);
        }

        foreach (var rawPattern in src.Roots)
        {
            var hit = FindFirstExpandedMatch(rawPattern, dataDir, requireNonEmptyFile: false);
            if (hit is not null)
                return (true, "staged_on_disk", hit);
        }

        return (false, !string.IsNullOrWhiteSpace(src.Held) ? "held" : "not_staged", null);
    }

    private static string? FindFirstExpandedMatch(string pattern, string? dataDir, bool requireNonEmptyFile)
    {
        bool missingEnv = false;
        string expanded = Regex.Replace(pattern, @"\$([A-Za-z_][A-Za-z0-9_]*)", m =>
        {
            string varName = m.Groups[1].Value;
            string? value = varName switch
            {
                "LAPLACE_DATA" => dataDir,
                "HOME" => Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } h
                    ? h
                    : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "LAPLACE_SRC" => LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_SRC")
                    ?? (LaplaceInstall.TryRepoRoot(out var r) ? Path.GetDirectoryName(r) : null),
                _ => LaplaceInstall.TryGetProcessOrMachineSetting(varName),
            };
            if (string.IsNullOrWhiteSpace(value))
            {
                missingEnv = true;
                return "";
            }
            return value.Trim();
        });

        if (missingEnv || string.IsNullOrWhiteSpace(expanded))
            return null;

        expanded = expanded.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        foreach (var candidate in ExpandGlobPaths(expanded).Take(8))
        {
            if (File.Exists(candidate))
            {
                if (!requireNonEmptyFile || new FileInfo(candidate).Length > 0)
                    return candidate;
            }
            else if (Directory.Exists(candidate))
            {
                try
                {
                    if (Directory.EnumerateFileSystemEntries(candidate).Any())
                        return candidate;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return null;
    }

    private static IEnumerable<string> ExpandGlobPaths(string path)
    {
        if (path.IndexOfAny(['*', '?', '[']) < 0)
        {
            if (File.Exists(path) || Directory.Exists(path))
                yield return path;
            yield break;
        }

        string? root = Path.GetPathRoot(path);
        string remainder = string.IsNullOrEmpty(root) ? path : path[root.Length..];
        var segments = remainder.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        IEnumerable<string> current = [string.IsNullOrEmpty(root) ? "." : root];
        foreach (var seg in segments)
        {
            bool isWild = seg.IndexOfAny(['*', '?', '[']) >= 0;
            if (!isWild)
            {
                current = current
                    .Select(dir => Path.Combine(dir, seg))
                    .Where(p => Directory.Exists(p) || File.Exists(p));
            }
            else
            {
                var regex = GlobSegmentToRegex(seg);
                current = current.SelectMany(dir =>
                {
                    if (!Directory.Exists(dir)) return [];
                    try
                    {
                        return Directory.EnumerateFileSystemEntries(dir)
                            .Where(entry => regex.IsMatch(Path.GetFileName(entry)));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        return [];
                    }
                });
            }
        }

        foreach (var hit in current)
            yield return hit;
    }

    private static Regex GlobSegmentToRegex(string glob)
    {
        var sb = new StringBuilder("^");
        for (int i = 0; i < glob.Length; i++)
        {
            char c = glob[i];
            if (c == '*') sb.Append(".*");
            else if (c == '?') sb.Append('.');
            else if (c == '[')
            {
                int close = glob.IndexOf(']', i + 1);
                if (close > i + 1)
                {
                    sb.Append(glob.AsSpan(i, close - i + 1));
                    i = close;
                }
                else
                {
                    sb.Append(@"\[");
                }
            }
            else
            {
                sb.Append(Regex.Escape(c.ToString()));
            }
        }
        sb.Append('$');
        var options = OperatingSystem.IsWindows()
            ? RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
            : RegexOptions.CultureInvariant;
        return new Regex(sb.ToString(), options);
    }

    private static bool GlobMatches(string pattern, string fileName)
    {
        string target = pattern.Contains('/', StringComparison.Ordinal)
            ? pattern[(pattern.LastIndexOf('/') + 1)..]
            : pattern;
        return GlobSegmentToRegex(target).IsMatch(fileName);
    }
}
