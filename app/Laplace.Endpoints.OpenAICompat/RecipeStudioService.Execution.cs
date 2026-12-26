using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Laplace.Engine.Core;
using Laplace.Ops;
using Microsoft.Extensions.Logging;

namespace Laplace.Endpoints.OpenAICompat;

internal sealed partial class RecipeStudioService
{
    private static readonly TimeSpan PlanTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan InspectTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaintenanceTimeout = TimeSpan.FromSeconds(180);

    public Task<StudioCliResult> PlanSourceAsync(string source, CancellationToken ct = default)
    {
        var raw = (source ?? string.Empty).Trim();
        if (string.Equals(raw, "foundation", StringComparison.OrdinalIgnoreCase)
            || string.Equals(raw, "category:foundation", StringComparison.OrdinalIgnoreCase))
        {
            return RunNativeCliAsync(["ingest", "--foundation", "--plan"], offlineConnInfo: true, PlanTimeout, ct);
        }
        if (raw.StartsWith("category:", StringComparison.OrdinalIgnoreCase))
        {
            var slug = ValidateSourceSelector(raw["category:".Length..]).ToLowerInvariant();
            if (slug == "opt-in")
                throw new ArgumentException("Opt-in / local sources cannot be planned as a bulk category; select an individual source.");
            return RunNativeCliAsync(["ingest", "--category", slug, "--plan"], offlineConnInfo: true, PlanTimeout, ct);
        }
        var clean = ValidateSourceSelector(raw);
        return RunNativeCliAsync(["ingest", "--plan", clean], offlineConnInfo: true, PlanTimeout, ct);
    }

    public Task<StudioCliResult> ForgetSourceAsync(string source, CancellationToken ct = default)
    {
        var clean = ValidateSourceSelector(source);
        return RunNativeCliAsync(["forget", clean], offlineConnInfo: false, MaintenanceTimeout, ct);
    }

    public Task<StudioCliResult> SweepAsync(CancellationToken ct = default)
    {
        return RunNativeCliAsync(["sweep"], offlineConnInfo: false, MaintenanceTimeout, ct);
    }

    public async Task<RecipeInspectResult> InspectAsync(
        string filename,
        string sampleText,
        string recipeDsl,
        CancellationToken ct = default)
    {
        var (cleanName, lint, cli) = await RunSampleRecipeCliAsync(
            filename,
            sampleText,
            recipeDsl,
            sourceName: "studio",
            witnessLabel: "Recipe Studio",
            trustClass: "UserCuratedResource",
            maxBytes: 2 * 1024 * 1024,
            offlineConnInfo: true,
            dryRunClaims: true,
            timeout: InspectTimeout,
            skipOnLintError: false,
            ct).ConfigureAwait(false);

        var parsed = ParseInspectStdout(cli!.Stdout);
        return new RecipeInspectResult(
            Object: "recipe_studio.inspect",
            Filename: cleanName,
            Lint: lint,
            Executed: true,
            Ok: cli.Ok,
            ExitCode: cli.ExitCode,
            TimedOut: cli.TimedOut,
            ElapsedMs: cli.ElapsedMs,
            RecordsCount: parsed.RecordsCount,
            ClaimsCount: parsed.ClaimsCount,
            UnresolvedObligationsCount: parsed.UnresolvedObligationsCount,
            CompositionsCount: parsed.CompositionsCount,
            Records: parsed.Records,
            Claims: parsed.Claims,
            Obligations: parsed.Obligations,
            Stdout: cli.Stdout,
            Stderr: cli.Stderr);
    }

    public async Task<RecipeAdmitResult> AdmitAsync(
        string filename,
        string sampleText,
        string recipeDsl,
        string? sourceName = null,
        string? witnessName = null,
        CancellationToken ct = default)
    {
        string cleanName = SanitizeSampleFilename(filename);
        var preLint = LintRecipe(recipeDsl ?? "", cleanName);
        string rawSlug = !string.IsNullOrWhiteSpace(sourceName)
            ? sourceName.Trim()
            : (!string.IsNullOrWhiteSpace(preLint.Summary.Name) ? preLint.Summary.Name.Trim() : "studio");
        string safeSlug = SafeSourceRegex.IsMatch(rawSlug)
            ? rawSlug
            : Regex.Replace(rawSlug.ToLowerInvariant(), "[^a-z0-9._-]+", "-").Trim('-', '.');
        if (string.IsNullOrWhiteSpace(safeSlug) || !SafeSourceRegex.IsMatch(safeSlug))
            safeSlug = "studio";

        string witnessLabel = !string.IsNullOrWhiteSpace(witnessName)
            ? witnessName.Trim().Replace('\r', ' ').Replace('\n', ' ')
            : $"Recipe Studio ({safeSlug})";
        string trustClass = !string.IsNullOrWhiteSpace(preLint.Summary.TrustClass)
            ? preLint.Summary.TrustClass.Trim()
            : "UserCuratedResource";

        var (_, lint, cli) = await RunSampleRecipeCliAsync(
            cleanName,
            sampleText,
            recipeDsl ?? "",
            sourceName: safeSlug,
            witnessLabel: witnessLabel,
            trustClass: trustClass,
            maxBytes: 8 * 1024 * 1024,
            offlineConnInfo: false,
            dryRunClaims: false,
            timeout: TimeSpan.FromMinutes(2),
            skipOnLintError: true,
            ct).ConfigureAwait(false);

        if (cli is null)
        {
            return new RecipeAdmitResult(
                Object: "recipe_studio.admit",
                Filename: cleanName,
                Source: safeSlug,
                Witness: witnessLabel,
                TrustClass: trustClass,
                Lint: lint,
                Executed: false,
                Ok: false,
                ExitCode: null,
                TimedOut: false,
                ElapsedMs: 0,
                Stdout: "",
                Stderr: string.Join('\n', lint.Errors));
        }

        return new RecipeAdmitResult(
            Object: "recipe_studio.admit",
            Filename: cleanName,
            Source: safeSlug,
            Witness: witnessLabel,
            TrustClass: trustClass,
            Lint: lint,
            Executed: true,
            Ok: cli.Ok,
            ExitCode: cli.ExitCode,
            TimedOut: cli.TimedOut,
            ElapsedMs: cli.ElapsedMs,
            Stdout: cli.Stdout,
            Stderr: cli.Stderr);
    }

    private async Task<(string CleanName, RecipeLintResult Lint, StudioCliResult? Cli)> RunSampleRecipeCliAsync(
        string filename,
        string sampleText,
        string recipeDsl,
        string sourceName,
        string witnessLabel,
        string trustClass,
        int maxBytes,
        bool offlineConnInfo,
        bool dryRunClaims,
        TimeSpan timeout,
        bool skipOnLintError,
        CancellationToken ct)
    {
        string cleanName = SanitizeSampleFilename(filename);
        if (string.IsNullOrWhiteSpace(recipeDsl))
            throw new ArgumentException("Recipe DSL is required.", nameof(recipeDsl));
        if (sampleText is null)
            throw new ArgumentException("Sample content is required.", nameof(sampleText));
        if (Encoding.UTF8.GetByteCount(sampleText) > maxBytes)
            throw new ArgumentException($"Sample content exceeds the {maxBytes / (1024 * 1024)} MiB studio limit.", nameof(sampleText));

        var lint = LintRecipe(recipeDsl, cleanName);
        if (skipOnLintError && !lint.Valid)
            return (cleanName, lint, null);

        string tempRoot = Path.Combine(Path.GetTempPath(), "laplace-recipe-studio-" + Guid.NewGuid().ToString("N"));
        try
        {
            string tempRecipes = Path.Combine(tempRoot, "recipes");
            string tempSourceDir = Path.Combine(tempRecipes, sourceName);
            string tempSampleDir = Path.Combine(tempRoot, "sample");
            string tempSampleFile = Path.Combine(tempSampleDir, cleanName);

            Directory.CreateDirectory(tempSourceDir);
            Directory.CreateDirectory(tempSampleDir);

            MirrorSharedRecipeAssets(tempRecipes);

            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            await File.WriteAllTextAsync(
                Path.Combine(tempSourceDir, "source"),
                $"name {sourceName}\nwitness {witnessLabel}\nclass {trustClass}\n",
                utf8NoBom,
                ct).ConfigureAwait(false);

            string normalizedDsl = recipeDsl.Replace("\r\n", "\n", StringComparison.Ordinal);
            if (!normalizedDsl.EndsWith('\n')) normalizedDsl += '\n';
            await File.WriteAllTextAsync(
                Path.Combine(tempSourceDir, $"{sourceName}.recipe"),
                normalizedDsl,
                utf8NoBom,
                ct).ConfigureAwait(false);

            await File.WriteAllTextAsync(tempSampleFile, sampleText, utf8NoBom, ct).ConfigureAwait(false);

            List<string> args = dryRunClaims
                ? ["ingest", "--claims", "--no-load", "-r", tempRecipes, "-s", sourceName, tempSampleFile]
                : ["ingest", "-r", tempRecipes, "-s", sourceName, tempSampleFile];

            var cli = await RunNativeCliAsync(
                args,
                offlineConnInfo,
                timeout,
                ct,
                workingDirectory: tempRoot,
                recipesOverride: tempRecipes).ConfigureAwait(false);

            return (cleanName, lint, cli);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
            catch (IOException ex)
            {
                _logger?.LogWarning(ex, "Recipe studio temp cleanup failed for {TempRoot}", tempRoot);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger?.LogWarning(ex, "Recipe studio temp cleanup denied for {TempRoot}", tempRoot);
            }
        }
    }

    private async Task<StudioCliResult> RunNativeCliAsync(
        IReadOnlyList<string> args,
        bool offlineConnInfo,
        TimeSpan timeout,
        CancellationToken ct,
        string? workingDirectory = null,
        string? recipesOverride = null)
    {
        var cliPath = ResolveNativeCliPath()
            ?? throw new FileNotFoundException(
                "Native C engine executable ('laplace') not found. Set LAPLACE_ENGINE, LAPLACE_ENGINE_EXE, or LAPLACE_INSTALL_PREFIX.");

        var psi = new ProcessStartInfo(cliPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? Path.GetDirectoryName(cliPath) ?? AppContext.BaseDirectory,
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        ConfigureCliEnvironment(psi, offlineConnInfo, recipesOverride);

        var clock = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        using var proc = CapturedProcess.Start(psi, outputLimit: 256 * 1024);
        try
        {
            var result = await proc.Completion.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            clock.Stop();
            return new StudioCliResult(
                Ok: result.ExitCode == 0,
                ExitCode: result.ExitCode,
                TimedOut: false,
                ElapsedMs: Math.Round(clock.Elapsed.TotalMilliseconds, 1),
                Cli: cliPath,
                Arguments: args,
                Stdout: result.Stdout,
                Stderr: result.Stderr,
                OutputIncomplete: result.OutputIncomplete);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            clock.Stop();
            string stdout = "", stderr = "";
            bool incomplete = true;
            try
            {
                await proc.TerminateAsync().ConfigureAwait(false);
                var partial = await proc.Completion.ConfigureAwait(false);
                stdout = partial.Stdout;
                stderr = partial.Stderr;
                incomplete = partial.OutputIncomplete;
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Timed-out CLI termination failed for {CliPath}", cliPath);
            }
            return new StudioCliResult(
                Ok: false,
                ExitCode: null,
                TimedOut: true,
                ElapsedMs: Math.Round(clock.Elapsed.TotalMilliseconds, 1),
                Cli: cliPath,
                Arguments: args,
                Stdout: stdout,
                Stderr: string.IsNullOrEmpty(stderr) ? $"Timed out after {timeout.TotalSeconds:0}s." : stderr,
                OutputIncomplete: incomplete);
        }
    }

    private void ConfigureCliEnvironment(ProcessStartInfo psi, bool offlineConnInfo, string? recipesOverride)
    {
        var recipesDir = recipesOverride ?? ResolveRecipesDir();
        if (!string.IsNullOrWhiteSpace(recipesDir))
            psi.Environment["LAPLACE_RECIPES"] = recipesDir;

        var grammarsDir = ResolveGrammarsDir();
        if (!string.IsNullOrWhiteSpace(grammarsDir))
            psi.Environment["LAPLACE_GRAMMARS"] = grammarsDir;

        var dataDir = ResolveDataDir();
        if (!string.IsNullOrWhiteSpace(dataDir))
            psi.Environment["LAPLACE_DATA"] = dataDir;

        TrySetEnvFile(psi, "LAPLACE_TIER0", () => LaplaceInstall.ResolveT0Perfcache());
        TrySetEnvFile(psi, "LAPLACE_HIGHWAY", () => LaplaceInstall.ResolveHighwayPerfcache());

        var flags = ResolveAuxiliaryShareFile("LAPLACE_FLAGS", "tier0.flags");
        if (!string.IsNullOrWhiteSpace(flags))
            psi.Environment["LAPLACE_FLAGS"] = flags;

        var manifest = ResolveManifestDir();
        if (!string.IsNullOrWhiteSpace(manifest))
            psi.Environment["LAPLACE_MANIFEST"] = manifest;

        psi.Environment["HOME"] = Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } home
            ? home
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        psi.Environment["LAPLACE_CONNINFO"] = offlineConnInfo
            ? "host=127.0.0.1 port=1 dbname=laplace_studio_offline connect_timeout=1"
            : LaplaceEngineRuntime.ResolveLibpqConnInfo();
        if (!offlineConnInfo && !psi.Environment.ContainsKey("LAPLACE_JOURNAL_CONNINFO"))
        {
            var journalConn = LaplaceEngineRuntime.TryResolveJournalLibpqConnInfo();
            if (!string.IsNullOrWhiteSpace(journalConn))
                psi.Environment["LAPLACE_JOURNAL_CONNINFO"] = journalConn;
        }
    }

    private static void TrySetEnvFile(ProcessStartInfo psi, string key, Func<string> resolver)
    {
        try
        {
            var val = resolver();
            if (!string.IsNullOrWhiteSpace(val))
                psi.Environment[key] = val;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FileNotFoundException or DirectoryNotFoundException)
        {
        }
    }

    private void MirrorSharedRecipeAssets(string targetRecipesDir)
    {
        var sourceRecipesDir = ResolveRecipesDir();
        if (sourceRecipesDir is null || !Directory.Exists(sourceRecipesDir)) return;

        foreach (var file in Directory.EnumerateFiles(sourceRecipesDir, "*.recipe"))
        {
            File.Copy(file, Path.Combine(targetRecipesDir, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var sub in new[] { "formats", "vocabularies" })
        {
            var srcSub = Path.Combine(sourceRecipesDir, sub);
            if (!Directory.Exists(srcSub)) continue;
            var dstSub = Path.Combine(targetRecipesDir, sub);
            Directory.CreateDirectory(dstSub);
            foreach (var file in Directory.EnumerateFiles(srcSub))
                File.Copy(file, Path.Combine(dstSub, Path.GetFileName(file)), overwrite: true);
        }
    }

    private static (
        int RecordsCount,
        int ClaimsCount,
        long? UnresolvedObligationsCount,
        long? CompositionsCount,
        IReadOnlyList<InspectRecordPreview> Records,
        IReadOnlyList<string> Claims,
        IReadOnlyList<string> Obligations) ParseInspectStdout(string stdout)
    {
        var records = new List<InspectRecordPreview>();
        var claims = new List<string>();
        var obligations = new List<string>();
        int recordCount = 0, claimCount = 0;
        long? unresolved = null, compositions = null;

        int? currentRecIndex = null;
        var currentHeld = new List<string>();
        var currentClaims = new List<string>();
        bool inObligationsSection = false;

        void FlushRecord()
        {
            if (currentRecIndex is null) return;
            if (records.Count < 100)
                records.Add(new InspectRecordPreview(currentRecIndex.Value, currentHeld.ToArray(), currentClaims.ToArray()));
            currentHeld.Clear();
            currentClaims.Clear();
        }

        foreach (var raw in stdout.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var trimmed = raw.Trim();
            if (trimmed.Length == 0) continue;

            if (trimmed.StartsWith("-- record ", StringComparison.Ordinal))
            {
                inObligationsSection = false;
                FlushRecord();
                if (int.TryParse(trimmed["-- record ".Length..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx))
                    currentRecIndex = idx;
                else
                    currentRecIndex = recordCount + 1;
                recordCount++;
                continue;
            }

            if (trimmed.StartsWith("== unresolved obligations:", StringComparison.Ordinal))
            {
                FlushRecord();
                currentRecIndex = null;
                inObligationsSection = true;
                var m = Regex.Match(trimmed, @"^== unresolved obligations:\s*([0-9,]+)");
                if (m.Success && long.TryParse(m.Groups[1].Value.Replace(",", "", StringComparison.Ordinal), NumberStyles.Integer, CultureInfo.InvariantCulture, out long u))
                    unresolved = u;
                continue;
            }

            if (trimmed.StartsWith("== ", StringComparison.Ordinal))
            {
                FlushRecord();
                currentRecIndex = null;
                inObligationsSection = false;
                continue;
            }

            if (inObligationsSection)
            {
                if (obligations.Count < 100) obligations.Add(trimmed);
                continue;
            }

            var compMatch = Regex.Match(trimmed, @"^([0-9,]+)\s+compositions,\s+([0-9,]+)\s+reused;\s+([0-9,]+)\s+claims said");
            if (compMatch.Success && long.TryParse(compMatch.Groups[1].Value.Replace(",", "", StringComparison.Ordinal), NumberStyles.Integer, CultureInfo.InvariantCulture, out long comps))
            {
                compositions = comps;
                continue;
            }

            if (currentRecIndex is not null && trimmed.StartsWith("+ ", StringComparison.Ordinal))
            {
                if (currentHeld.Count < 32)
                    currentHeld.Add(trimmed[2..].Trim());
                continue;
            }

            if (trimmed.StartsWith('[') && !trimmed.StartsWith("[earlier output", StringComparison.Ordinal))
            {
                claimCount++;
                if (claims.Count < 200) claims.Add(trimmed);
                if (currentRecIndex is not null && currentClaims.Count < 64)
                    currentClaims.Add(trimmed);
            }
        }

        FlushRecord();
        return (recordCount, claimCount, unresolved, compositions, records, claims, obligations);
    }
}
