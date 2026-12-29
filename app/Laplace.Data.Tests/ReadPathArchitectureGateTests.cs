using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.RegularExpressions;
using System.Reflection;
using Laplace.Data;
using Laplace.Hosting;
using Xunit;

namespace Laplace.Data.Tests;

public sealed class ReadPathArchitectureGateTests
{
    private static string ResolveRepoRoot()
    {
        var attr = typeof(ReadPathArchitectureGateTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "LaplaceRepoRoot")?.Value;
        return attr ?? throw new InvalidOperationException("LaplaceRepoRoot assembly metadata is missing.");
    }

    [Fact]
    public void ServingProjects_DoNotLaunchTheEngineCli()
    {
        string[] projects = ["Laplace.Mcp", "Laplace.Data", "Laplace.Chess", "Laplace.Endpoints.OpenAICompat"];
        var violations = new List<string>();
        foreach (var project in projects)
        {
            var dir = Path.Combine(ResolveRepoRoot(), "app", project);
            foreach (var path in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(dir, path).Replace('\\', '/');
                if (relative.StartsWith("obj/") || relative.StartsWith("bin/")) continue;
                var text = File.ReadAllText(path);
                if (!text.Contains("Process", StringComparison.Ordinal)) continue;
                var tree = CSharpSyntaxTree.ParseText(text).GetRoot();
                var launches = tree.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(call =>
                    call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Start" } member
                    && member.Expression.ToString().Split('.').Last() is "Process" or "CapturedProcess");
                foreach (var launch in launches)
                {
                    // Recipe Studio runs administrative corpus jobs. Other external
                    // tools may never select the Engine as their executable.
                    if (project == "Laplace.Endpoints.OpenAICompat" && relative == "RecipeStudioService.Execution.cs"
                        && launch.Ancestors().OfType<MethodDeclarationSyntax>().First().Identifier.ValueText == "RunNativeCliAsync")
                        continue;
                    var external = (project, relative) is
                        ("Laplace.Chess", "Service/Uci/UciProcess.cs" or "Service/ChessLabPaths.cs" or "Service/CutechessRunner.cs")
                        or ("Laplace.Endpoints.OpenAICompat", "CodeToolchain.cs" or "ServiceControl.cs" or "MachineCostAnalyzer.cs");
                    var owner = launch.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
                    if (!external || Regex.IsMatch(text,
                        @"(?i)LAPLACE_ENGINE_(?:BIN|EXE)|Resolve(?:Native|Cli)Binary|TryResolveNativeEngineExecutable|""laplace\.exe""")
                        || Regex.IsMatch(owner?.ToString() ?? launch.ToString(), @"(?i)""laplace"""))
                        violations.Add($"{project}/{relative}:{launch.GetLocation().GetLineSpan().StartLinePosition.Line + 1}");
                }
            }
        }
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void LaplaceData_HoldsNoLegacySchemaOrWriterSymbols()
    {
        var dataDir = Path.Combine(ResolveRepoRoot(), "app", "Laplace.Data");
        Assert.True(Directory.Exists(dataDir));

        string[] forbidden =
        [
            "laplace_substrate",
            "laplace_geom",
            "laplace.entities",
            "laplace.physicality",
            "consensus.claim_standings",
            "ISubstrateWriter",
            "converse.",
            "browse.",
            "taxonomy.",
            "structural.",
            "generation.",
            "realize.",
            "lexical.",
            "inspection.",
            "e.tier IS NOT NULL",
            "laplace_segments($1 || ' ')",
            "FROM public.entity",
            "FROM public.physicality",
            "FROM public.attestation",
            "FROM public.consensus",
        ];

        foreach (var file in Directory.EnumerateFiles(dataDir, "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            foreach (var token in forbidden)
            {
                Assert.DoesNotContain(token, text, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void ActiveManagedProjects_ContainNoHandWrittenPInvoke()
    {
        var appDir = Path.Combine(ResolveRepoRoot(), "app");
        string[] activeDirs =
        [
            "Laplace.Core",
            "Laplace.Ops",
            "Laplace.Hosting",
            "Laplace.Data",
            "Laplace.Data.Tests",
        ];

        var rx = new System.Text.RegularExpressions.Regex(@"\[(?:LibraryImport|DllImport)\s*\(");
        foreach (var dirName in activeDirs)
        {
            var dir = Path.Combine(appDir, dirName);
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
                var text = File.ReadAllText(file);
                Assert.False(rx.IsMatch(text), $"Unexpected hand-written P/Invoke attribute in {file}");
            }
        }
    }

    [Fact]
    public void LaplaceDataSource_BoundsServingCommandTimeoutAndDisablesAutoPrepare()
    {
        var serving = LaplaceDataSource.ConnectionStringFor(
            SubstrateAccess.Serving,
            "Host=127.0.0.1;Database=laplace;Username=laplace;Command Timeout=0");
        Assert.Contains("Command Timeout=120", serving, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Max Auto Prepare=0", serving, StringComparison.OrdinalIgnoreCase);

        var ingest = LaplaceDataSource.ConnectionStringFor(
            SubstrateAccess.Ingest,
            "Host=127.0.0.1;Database=laplace;Username=laplace;Command Timeout=0");
        Assert.Contains("Command Timeout=0", ingest, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Max Auto Prepare=0", ingest, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ManagedServiceState_DetectsStopMarkerFileOnly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "laplace-stop-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var missing = Path.Combine(tempDir, "api.stopped");
            Assert.False(ManagedServiceState.OperatorStoppedAtPath(missing));

            File.WriteAllText(missing, "stopped");
            Assert.True(ManagedServiceState.OperatorStoppedAtPath(missing));

            var dirMarker = Path.Combine(tempDir, "dir.stopped");
            Directory.CreateDirectory(dirMarker);
            Assert.Throws<InvalidDataException>(() => ManagedServiceState.OperatorStoppedAtPath(dirMarker));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    // Parse the actual C# strings, including raw and interpolated strings.
    // LINQ expressions, source comments and prose containing "select" are not SQL.
    private static readonly Regex Statement = new(
        @"(?:^\s*(?:\(*\s*(?:(?-i:SELECT)\b|SELECT\s+(?:[*$@0-9'(]|\w+\s*(?:[.,(]|$)))|WITH\s+(?:RECURSIVE\s+)?\w+\s+AS\s*\(|CALL\s+\S+\(|VACUUM\b)" +
        @"|\b(?:SELECT\s+[^;]+?\s+FROM\s+\S|INSERT\s+INTO|UPDATE\s+\S+\s+SET|DELETE\s+FROM" +
        @"|(?:CREATE|ALTER|DROP)\s+(?:TABLE|VIEW|EXTENSION|INDEX|SYSTEM|DATABASE)|SET\s+TRANSACTION)\b)",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    [Fact]
    public void ManagedQueriesAndCommandsStayInTheCatalog()
    {
        var app = Path.Combine(ResolveRepoRoot(), "app");
        var violations = new List<string>();
        foreach (string project in Directory.EnumerateDirectories(app, "Laplace.*"))
        {
            var name = Path.GetFileName(project);
            if (name.EndsWith(".Tests", StringComparison.Ordinal) || name == "Laplace.Migrations") continue;
            foreach (string source in Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories))
            {
                var path = Path.GetRelativePath(app, source).Replace('\\', '/');
                if (path.Split('/').Any(part => part is "bin" or "obj")) continue;
                bool catalog = path is "Laplace.Core/Core/SqlCatalog.cs" or "Laplace.Data/SqlCatalog.cs";
                var root = CSharpSyntaxTree.ParseText(File.ReadAllText(source)).GetRoot();
                foreach (var token in root.DescendantTokens())
                {
                    var value = token.ValueText;
                    bool literal = token.Parent is LiteralExpressionSyntax or InterpolatedStringTextSyntax;
                    bool command = token.RawKind == (int)SyntaxKind.IdentifierToken && value == "NpgsqlCommand";
                    bool inline = literal && Statement.IsMatch(value);
                    if ((!catalog && (command || inline)) || (literal &&
                        (value.Contains("ST_DumpPoints", StringComparison.OrdinalIgnoreCase)
                        || (inline && Regex.IsMatch(value, @"\b(?:FROM|JOIN)\s+""?(?:entity|physicality|attestation|consensus)\b",
                            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)))))
                        violations.Add($"{path}:{token.GetLocation().GetLineSpan().StartLinePosition.Line + 1}");
                }
            }
        }
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void ManagedLayers_ContainZeroSubstrateWithCtes()
    {
        var appDir = Path.Combine(ResolveRepoRoot(), "app");
        var cteRx = new System.Text.RegularExpressions.Regex(
            @"\bWITH\s+(?:RECURSIVE\s+)?(?!ORDINALITY\b)[a-zA-Z_][a-zA-Z0-9_]*\s+AS\s*(?:(?:NOT\s+)?MATERIALIZED\s*)?\(");

        string[] zeroCteProjects =
        [
            "Laplace.Data",
            "Laplace.Mcp",
            "Laplace.Endpoints.OpenAICompat",
        ];

        foreach (var proj in zeroCteProjects)
        {
            var dir = Path.Combine(appDir, proj);
            Assert.True(Directory.Exists(dir));
            foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
                var text = File.ReadAllText(file);
                Assert.False(cteRx.IsMatch(text), $"Forbidden inline SQL WITH CTE found in {file}");
            }
        }

        var catalogPath = Path.Combine(appDir, "Laplace.Core", "Core", "SqlCatalog.cs");
        Assert.True(File.Exists(catalogPath));
        string[] allowedAdminPrefixes = ["account.", "advisory.", "identity.", "migration.", "owner."];
        foreach (var line in File.ReadLines(catalogPath))
        {
            if (!cteRx.IsMatch(line))
                continue;
            var trimmed = line.TrimStart();
            Assert.True(
                allowedAdminPrefixes.Any(prefix => trimmed.StartsWith($"[\"{prefix}", StringComparison.Ordinal)),
                $"Forbidden substrate WITH CTE in SqlCatalog.cs: {trimmed}");
        }
    }
}
