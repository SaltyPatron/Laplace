using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Laplace.Engine.Core;

/// <summary>
/// Install-time discovery: repo layout, Postgres, perfcache, ingest data.
/// Postgres uses LAPLACE_DB when set (IIS/deploy); otherwise localhost defaults.
/// </summary>
public static class LaplaceInstall
{
    public const int EndpointPort = 5187;

    public static string InstallRoot => AppContext.BaseDirectory;

    /// <summary>The active checkout's declared build root; installed runtimes do not require one.</summary>
    public static string DefaultBuildRoot =>
        TryDefaultBuildRoot(out var root) ? root : throw new InvalidOperationException("No build root declared. Use the development entry point or set LAPLACE_BUILD_ROOT.");

    public static bool TryDefaultBuildRoot(out string buildRoot)
    {
        var fromEnv = TryGetProcessOrMachineSetting("LAPLACE_BUILD_ROOT");
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            buildRoot = Path.GetFullPath(fromEnv.Trim());
            return true;
        }

        var declaredBuild = TryGetProcessOrMachineSetting("LAPLACE_BUILD");
        if (!string.IsNullOrWhiteSpace(declaredBuild) && TryRepoRoot(out var repoRoot))
        {
            var checkout = Path.GetFullPath(repoRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (OperatingSystem.IsWindows())
                checkout = checkout.ToLowerInvariant();
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(checkout)))[..12].ToLowerInvariant();
            var workspaceId = $"{Path.GetFileName(checkout)}-{hash}";
            var candidate = Path.GetFullPath(Path.Combine(declaredBuild.Trim(), "worktrees", workspaceId));
            if (Directory.Exists(candidate))
            {
                buildRoot = candidate;
                return true;
            }
        }

        buildRoot = "";
        return false;
    }

    public static string WebRoot => Path.Combine(InstallRoot, "wwwroot");

    public static string EndpointBaseUrl => $"http://127.0.0.1:{EndpointPort}";

    public static bool TryFindRepoRoot(out string root) => TryRepoRoot(out root);

    public static bool TryRepoRoot(out string root)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            if (IsSourceRoot(dir))
            {
                root = Path.GetFullPath(dir);
                return true;
            }

            dir = Directory.GetParent(dir)?.FullName;
        }

        var stamped = TryStampedRepoRoot();
        if (!string.IsNullOrEmpty(stamped) && IsSourceRoot(stamped))
        {
            root = Path.GetFullPath(stamped);
            return true;
        }

        root = "";
        return false;
    }

    // Relocated build output also contains app/ and engine/. Only source markers
    // distinguish that output from the checkout whose path is stamped at build time.
    private static bool IsSourceRoot(string directory) =>
        File.Exists(Path.Combine(directory, "app", "Laplace.slnx"))
        && Directory.Exists(Path.Combine(directory, "db", "schema"));

    /// <summary>
    /// The application's own database: accounts, sessions, API keys, billing, the <c>app</c> schema.
    /// LAPLACE_APP_DB when it is set; otherwise the database LAPLACE_DB names, so a host with one
    /// database is unchanged. The content substrate never lives here.
    /// </summary>
    public static string AppConnectionString()
    {
        var fromEnv = TryGetProcessOrMachineSetting("LAPLACE_APP_DB");
        return string.IsNullOrWhiteSpace(fromEnv) ? PostgresConnectionString() : fromEnv.Trim();
    }

    /// <summary>True when LAPLACE_APP_DB names a database of its own for the <c>app</c> schema.</summary>
    public static bool HasSeparateAppDatabase =>
        !string.IsNullOrWhiteSpace(TryGetProcessOrMachineSetting("LAPLACE_APP_DB"));

    public static string PostgresConnectionString(string database = "laplace")
    {
        var fromEnv = TryGetProcessOrMachineSetting("LAPLACE_DB");
        string s;
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            // Precedence: an explicit non-default caller argument overrides the env;
            // otherwise an explicit Database= inside LAPLACE_DB is kept as given.
            if (database != "laplace")
                s = WithDatabase(fromEnv.Trim(),
                    OperatingSystem.IsWindows() ? database : ResolveLinuxDatabaseName(database));
            else if (HasDatabase(fromEnv))
                s = fromEnv.Trim();
            else
                s = WithDatabase(fromEnv.Trim(),
                    OperatingSystem.IsWindows() ? database : ResolveLinuxDatabaseName(database));
        }
        else
        {
            var dbName = OperatingSystem.IsWindows()
                ? database
                : ResolveLinuxDatabaseName(database);
            var fromConfig = LaplaceConfiguration.TryBuildNpgsqlConnectionString(dbName);
            if (!string.IsNullOrWhiteSpace(fromConfig))
            {
                s = fromConfig;
            }
            else if (OperatingSystem.IsWindows())
            {
                var host = TryGetProcessOrMachineSetting("LAPLACE_PGHOST") ?? "localhost";
                var port = TryGetProcessOrMachineSetting("LAPLACE_PGPORT") ?? "5432";
                var user = TryGetProcessOrMachineSetting("LAPLACE_PGUSER")
                           ?? TryGetProcessOrMachineSetting("LAPLACE_ROLE")
                           ?? "laplace";
                s = $"Host={host};Port={port};Username={user};Database={dbName};Command Timeout=0";
            }
            else
            {
                s = $"Host=/var/run/postgresql;Username=laplace_admin;Database={dbName}";
            }
        }

        return EnsurePostgresConnectionDefaults(s);
    }

    private static bool HasDatabase(string connectionString)
    {
        foreach (var part in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            if (string.Equals(part[..eq].Trim(), "Database", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(part[(eq + 1)..]))
                return true;
        }
        return false;
    }

    private static string WithDatabase(string connectionString, string database)
    {
        var parts = connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var replaced = false;
        for (var i = 0; i < parts.Length; i++)
        {
            var eq = parts[i].IndexOf('=');
            if (eq <= 0) continue;
            if (!string.Equals(parts[i][..eq].Trim(), "Database", StringComparison.OrdinalIgnoreCase)) continue;
            parts[i] = $"Database={database}";
            replaced = true;
            break;
        }

        if (!replaced)
            parts = [..parts, $"Database={database}"];

        return string.Join(';', parts);
    }

    private static string EnsurePostgresConnectionDefaults(string s)
    {
        if (!s.Contains("Include Error Detail", StringComparison.OrdinalIgnoreCase))
            s += ";Include Error Detail=true";
        if (!s.Contains("Search Path", StringComparison.OrdinalIgnoreCase))
            s += ";Search Path=laplace,public";
        if (!s.Contains("Command Timeout", StringComparison.OrdinalIgnoreCase)
            && !s.Contains("Timeout", StringComparison.OrdinalIgnoreCase))
            s += ";Command Timeout=0";
        return s;
    }

    /// <summary>
    /// Mask the password in a connection string for safe logging. Covers both the
    /// `Password=` and `Pwd=` spellings.
    /// </summary>
    public static string RedactConnectionString(string conn)
    {
        if (string.IsNullOrEmpty(conn)) return conn;
        try
        {
            var parsed = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = conn };
            foreach (var key in parsed.Keys.Cast<string>().ToArray())
                if (key.Contains("password", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("pwd", StringComparison.OrdinalIgnoreCase)) parsed[key] = "***";
            return parsed.ConnectionString;
        }
        catch (ArgumentException)
        {
            // A malformed quoted password cannot safely be redacted with a regex.
            return "(invalid connection string; contents withheld)";
        }
    }

    public static string ResolveT0Perfcache()
    {
        // LAPLACE_PERFCACHE_BIN belongs to the former LPPC image format. It
        // cannot select the Native scalar floor shipped by current runtimes.
        var fromEnv = TryGetProcessOrMachineSetting("LAPLACE_TIER0");
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            var selected = Path.GetFullPath(fromEnv.Trim());
            if (!File.Exists(selected)) throw new FileNotFoundException("The selected Native tier0.bin does not exist.", selected);
            return selected;
        }

        var bundled = Path.Combine(AppContext.BaseDirectory, "share", "laplace", "tier0.bin");
        if (File.Exists(bundled)) return bundled;

        var work = TryGetProcessOrMachineSetting("LAPLACE_WORK");
        if (!string.IsNullOrWhiteSpace(work))
        {
            var fromWork = Path.Combine(work, "tier0", "tier0.bin");
            if (File.Exists(fromWork)) return fromWork;
        }

        var installPrefix = TryGetProcessOrMachineSetting("LAPLACE_INSTALL_PREFIX");
        var share = string.IsNullOrWhiteSpace(installPrefix) ? Path.Combine(InstallRoot, "share", "laplace")
            : Path.Combine(installPrefix.Trim(), "share", "laplace");
        if (Directory.Exists(share))
        {
            var hit = Path.Combine(share, "tier0.bin");
            if (File.Exists(hit)) return hit;
        }

        throw new InvalidOperationException(
            $"Canonical Native tier0.bin not found. Configure LAPLACE_TIER0; checked LAPLACE_WORK={work ?? "(unset)"} and {share}.");
    }

    public static string ResolveIngestRoot()
        => ExistingDirectory(DeclaredIngestRoot(), "LAPLACE_DATA");

    /// <summary>The declared corpus path, including when the data is not installed.</summary>
    public static string DeclaredIngestRoot()
    {
        var configured = TryGetProcessOrMachineSetting("LAPLACE_DATA");
        if (string.IsNullOrWhiteSpace(configured))
            throw new InvalidOperationException("Declare LAPLACE_DATA as the ingest corpus directory in the installation configuration.");
        return Path.GetFullPath(configured.Trim());
    }

    private static string ExistingDirectory(string value, string setting)
    {
        var path = Path.GetFullPath(value.Trim());
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException($"The selected {setting} directory does not exist: {path}");
        return path;
    }

    public static string ResolvePathUnderIngest(params string[] relative)
        => Path.GetFullPath(Path.Combine(ResolveIngestRoot(), Path.Combine(relative)));

    public static string ResolveDataRoot() => ResolveIngestRoot();

    /// <summary>
    /// Resolves the model root declared by LAPLACE_MODELS in the environment or machine.env.
    /// </summary>
    public static string ResolveModelsRoot()
        => ExistingDirectory(DeclaredModelsRoot(), "LAPLACE_MODELS");

    /// <summary>The declared model path, including when the models are not installed.</summary>
    public static string DeclaredModelsRoot()
    {
        var configured = TryGetProcessOrMachineSetting("LAPLACE_MODELS");
        if (string.IsNullOrWhiteSpace(configured))
            throw new InvalidOperationException("Declare LAPLACE_MODELS as the model directory in the installation configuration.");
        return Path.GetFullPath(configured.Trim());
    }

    public static string ResolvePathUnderModels(params string[] relative)
        => Path.GetFullPath(Path.Combine(ResolveModelsRoot(), Path.Combine(relative)));

    public static string ResolveIso639Dir() => ResolvePathUnderIngest("ISO639");

    public static string ResolveCiliDir() => ResolvePathUnderIngest("CILI");

    public static string ResolveChessGamesDir() => ResolvePathUnderIngest("Games", "Chess");

    public static string ResolveHighwayPerfcache()
    {
        var configured = TryGetProcessOrMachineSetting("LAPLACE_HIGHWAY");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var path = Path.GetFullPath(configured.Trim());
            if (!File.Exists(path)) throw new FileNotFoundException("The selected Native highway cache does not exist.", path);
            return path;
        }
        foreach (var fileName in new[] { "highway.bin", "tier0.highway" })
        {
            var bundled = Path.Combine(AppContext.BaseDirectory, "share", "laplace", fileName);
            if (File.Exists(bundled)) return bundled;
        }

        if (TryResolveEngineBuildRoot(out var build))
        {
            foreach (var fileName in new[] { "highway.bin", "tier0.highway" })
            {
                var packaged = Path.Combine(build, "core", "perfcache", fileName);
                if (File.Exists(packaged)) return Path.GetFullPath(packaged);
            }
        }
        var t0Dir = Path.GetDirectoryName(ResolveT0Perfcache())!;
        foreach (var fileName in new[] { "tier0.highway", "highway.bin" })
        {
            var sibling = Path.Combine(t0Dir, fileName);
            if (File.Exists(sibling)) return Path.GetFullPath(sibling);
        }
        var prefix = TryGetProcessOrMachineSetting("LAPLACE_INSTALL_PREFIX");
        var installed = Path.Combine(string.IsNullOrWhiteSpace(prefix) ? InstallRoot : prefix, "share", "laplace", "highway.bin");
        if (File.Exists(installed)) return Path.GetFullPath(installed);
        throw new InvalidOperationException("Native highway.bin not found. Set LAPLACE_HIGHWAY to the cache built by Laplace-Engine.");
    }

    public static string ResolveModelHub()
    {
        var cache = Environment.GetEnvironmentVariable("HF_HUB_CACHE");
        if (!string.IsNullOrWhiteSpace(cache)) return ExistingDirectory(cache, "HF_HUB_CACHE");
        var home = Environment.GetEnvironmentVariable("HF_HOME");
        if (!string.IsNullOrWhiteSpace(home)) return ExistingDirectory(Path.Combine(home.Trim(), "hub"), "HF_HOME/hub");
        var xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        var cacheRoot = !string.IsNullOrWhiteSpace(xdg) ? xdg.Trim()
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
        return ExistingDirectory(Path.Combine(cacheRoot, "huggingface", "hub"), "Hugging Face cache (or set HF_HUB_CACHE)");
    }

    public static string ResolveGgufOutputDir()
    {
        var outRoot = TryGetProcessOrMachineSetting("LAPLACE_OUT");
        if (!string.IsNullOrWhiteSpace(outRoot))
            return Path.GetFullPath(Path.Combine(outRoot.Trim(), "models"));

        var buildRoot = TryGetProcessOrMachineSetting("LAPLACE_BUILD_ROOT");
        if (!string.IsNullOrWhiteSpace(buildRoot))
            return Path.GetFullPath(Path.Combine(buildRoot.Trim(), "out", "models"));

        if (TryDefaultBuildRoot(out buildRoot))
            return Path.GetFullPath(Path.Combine(buildRoot, "out", "models"));

        throw new InvalidOperationException("Declare LAPLACE_OUT for model output; installed runtimes do not write into build or binary directories.");
    }

    /// <summary>Process environment first, then <c>deploy/secrets/{secretFile}</c>.</summary>
    public static string? TryReadConfig(string key, string? secretFile = null)
    {
        var fromEnv = TryGetProcessOrMachineSetting(key);
        if (!string.IsNullOrWhiteSpace(fromEnv))
            return fromEnv.Trim();

        return secretFile is null ? null : TryReadDeploySecret(secretFile, key);
    }

    /// <summary>Read a key from <c>deploy/secrets/{fileName}</c> when present.</summary>
    public static string? TryReadDeploySecret(string fileName, string key)
    {
        foreach (var path in DeploySecretCandidates(fileName))
        {
            if (!File.Exists(path)) continue;
            foreach (var line in File.ReadLines(path))
            {
                if (line.TrimStart().StartsWith('#')) continue;
                var eq = line.IndexOf('=');
                if (eq < 0) continue;
                if (!string.Equals(line[..eq].Trim(), key, StringComparison.Ordinal)) continue;
                var val = line[(eq + 1)..].Trim();
                return string.IsNullOrEmpty(val) ? null : val;
            }
        }

        return null;
    }

    /// <summary>
    /// Reads a setting from unified <see cref="LaplaceConfiguration"/>:
    /// explicit <c>--config</c>/<c>LAPLACE_CONFIG</c> &gt; process environment &gt; auto-discovered JSON &gt; <c>machine.env</c>.
    /// </summary>
    public static string? TryGetProcessOrMachineSetting(string key)
        => LaplaceConfiguration.TryGetSetting(key);

    public static string? TryResolveWorkDir()
        => TryGetProcessOrMachineSetting("LAPLACE_WORK")
           ?? TryGetProcessOrMachineSetting("LAPLACE_WORK_ROOT");

    public static string? TryResolveNativeEngineExecutable()
    {
        var name = OperatingSystem.IsWindows() ? "laplace.exe" : "laplace";
        var candidates = new List<string>();
        foreach (var envKey in new[] { "LAPLACE_ENGINE_EXE", "LAPLACE_ENGINE_BIN", "LAPLACE_ENGINE" })
        {
            var v = TryGetProcessOrMachineSetting(envKey);
            if (!string.IsNullOrWhiteSpace(v)) candidates.Add(v);
        }
        candidates.Add(Path.Combine(AppContext.BaseDirectory, name));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "native", "recipe-engine", "bin", name));

        var pkg = TryGetProcessOrMachineSetting("LAPLACE_ENGINE_PACKAGE");
        if (!string.IsNullOrWhiteSpace(pkg))
            candidates.Add(Path.Combine(pkg, "bin", name));

        var activeRelease = LaplaceConfiguration.TryGetActiveJson()?.Release;
        if (!string.IsNullOrWhiteSpace(activeRelease))
            candidates.Add(Path.Combine(activeRelease, "bin", name));

        var declaredBuild = TryGetProcessOrMachineSetting("LAPLACE_BUILD");
        if (!string.IsNullOrWhiteSpace(declaredBuild))
            candidates.Add(Path.Combine(declaredBuild, "Laplace-Engine", "icx-release", name));

        var prefix = TryGetProcessOrMachineSetting("LAPLACE_INSTALL_PREFIX");
        if (!string.IsNullOrWhiteSpace(prefix))
            candidates.Add(Path.Combine(prefix, "bin", name));

        foreach (var path in candidates)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            var full = Path.GetFullPath(path);
            if (File.Exists(full)) return full;
        }
        return null;
    }

    public static string ResolveNativeEngineExecutable()
        => TryResolveNativeEngineExecutable()
           ?? throw new FileNotFoundException("Canonical native engine executable ('laplace') not found.");

    public static string? TryResolveNativeMcpExecutable()
    {
        var exeName = OperatingSystem.IsWindows() ? "lpm.exe" : "lpm";
        var explicitExe = TryGetProcessOrMachineSetting("LAPLACE_MCP_EXE");
        if (!string.IsNullOrWhiteSpace(explicitExe))
        {
            var selected = Path.GetFullPath(explicitExe.Trim());
            if (!File.Exists(selected))
                throw new FileNotFoundException("The configured native MCP executable is missing or inaccessible.", selected);
            return selected;
        }

        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, exeName),
            Path.Combine(AppContext.BaseDirectory, "bin", exeName),
        };

        if (!OperatingSystem.IsWindows())
            candidates.Add("/hosting/laplace/modular/current/bin/lpm");

        var prefix = TryGetProcessOrMachineSetting("LAPLACE_INSTALL_PREFIX");
        if (!string.IsNullOrWhiteSpace(prefix))
            candidates.Add(Path.Combine(prefix.Trim(), "bin", exeName));

        var activeRelease = LaplaceConfiguration.TryGetActiveJson()?.Release;
        if (!string.IsNullOrWhiteSpace(activeRelease))
            candidates.Add(Path.Combine(activeRelease, "bin", exeName));

        var build = TryGetProcessOrMachineSetting("LAPLACE_BUILD");
        if (!string.IsNullOrWhiteSpace(build))
            candidates.Add(Path.Combine(build.Trim(), "Laplace-MCP", "icx-release", exeName));

        foreach (var path in candidates)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                return Path.GetFullPath(path);
        }
        return null;
    }

    public static string ResolveRecipesDir()
    {
        var configured = TryGetProcessOrMachineSetting("LAPLACE_RECIPES");
        if (string.IsNullOrWhiteSpace(configured))
        {
            var candidates = new List<string>
            {
                Path.Combine(AppContext.BaseDirectory, "native", "recipe-engine", "share", "laplace", "recipes"),
                Path.Combine(AppContext.BaseDirectory, "share", "laplace", "recipes"),
            };
            var pkg = TryGetProcessOrMachineSetting("LAPLACE_ENGINE_PACKAGE");
            if (!string.IsNullOrWhiteSpace(pkg))
                candidates.Add(Path.Combine(pkg, "share", "laplace", "recipes"));
            var activeRelease = LaplaceConfiguration.TryGetActiveJson()?.Release;
            if (!string.IsNullOrWhiteSpace(activeRelease))
                candidates.Add(Path.Combine(activeRelease, "share", "recipes"));
            var workspace = TryGetProcessOrMachineSetting("LAPLACE_SRC");
            if (!string.IsNullOrWhiteSpace(workspace))
                candidates.Add(Path.Combine(workspace, "Laplace-Engine", "recipes"));
            if (TryRepoRoot(out var repository))
                candidates.Add(Path.Combine(Path.GetDirectoryName(repository)!, "Laplace-Engine", "recipes"));
            candidates.Add(Path.Combine(AppContext.BaseDirectory, "recipes"));

            configured = candidates.FirstOrDefault(dir => File.Exists(Path.Combine(dir, "order")))
                ?? candidates[^1];
        }
        var root = Path.GetFullPath(configured);
        if (!File.Exists(Path.Combine(root, "order")))
            throw new InvalidOperationException($"Native recipe estate has no order declaration: {root}. Declare LAPLACE_RECIPES.");
        return root;
    }

    private static string? TryStampedRepoRoot()
        => typeof(LaplaceInstall).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "LaplaceRepoRoot")?.Value;

    private static bool TryResolveEngineBuildRoot(out string engineBuild)
    {
        var fromEnv = TryGetProcessOrMachineSetting("LAPLACE_ENGINE_BUILD");
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            engineBuild = Path.GetFullPath(fromEnv.Trim());
            if (Directory.Exists(engineBuild)) return true;
        }

        fromEnv = TryGetProcessOrMachineSetting("LAPLACE_BUILD_ROOT");
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            engineBuild = Path.GetFullPath(Path.Combine(fromEnv.Trim(), "build-win"));
            if (Directory.Exists(engineBuild)) return true;
        }

        if (TryDefaultBuildRoot(out var buildRoot))
        {
            var candidate = Path.GetFullPath(Path.Combine(buildRoot, OperatingSystem.IsWindows() ? "build-win" : "engine"));
            if (Directory.Exists(candidate))
            {
                engineBuild = candidate;
                return true;
            }
            candidate = Path.GetFullPath(Path.Combine(buildRoot, "build-win"));
            if (Directory.Exists(candidate))
            {
                engineBuild = candidate;
                return true;
            }
        }

        engineBuild = "";
        return false;
    }

    private static IEnumerable<string> DeploySecretCandidates(string fileName)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in DeploySecretCandidatePaths(fileName))
        {
            if (seen.Add(candidate))
                yield return candidate;
        }
    }

    private static IEnumerable<string> DeploySecretCandidatePaths(string fileName)
    {
        // Install-prefix secrets drop (Linux): setup-host seeds
        // /opt/laplace/secrets/{fileName} from ~/.config/shell/secrets.env.
        var prefix = TryGetProcessOrMachineSetting("LAPLACE_INSTALL_PREFIX");
        if (string.IsNullOrWhiteSpace(prefix))
            prefix = OperatingSystem.IsWindows() ? null : "/opt/laplace";
        if (!string.IsNullOrWhiteSpace(prefix))
            yield return Path.Combine(prefix.Trim(), "secrets", fileName);

        yield return Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "deploy", "secrets", fileName));

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            yield return Path.Combine(dir.FullName, "deploy", "secrets", fileName);

        if (TryRepoRoot(out var root))
            yield return Path.Combine(root, "deploy", "secrets", fileName);

        var stamped = TryStampedRepoRoot();
        if (!string.IsNullOrEmpty(stamped))
            yield return Path.Combine(stamped, "deploy", "secrets", fileName);
    }

    /// <summary>
    /// The default database is laplace; PGDATABASE overrides the default, and any other
    /// explicit name is used as-is.
    /// </summary>
    private static string ResolveLinuxDatabaseName(string database)
    {
        if (database != "laplace")
            return database;

        var fromEnv = Environment.GetEnvironmentVariable("PGDATABASE");
        if (!string.IsNullOrWhiteSpace(fromEnv))
            return fromEnv;

        return "laplace";
    }
}
