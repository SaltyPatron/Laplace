using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Laplace.Engine.Core;

/// <summary>
/// Unified, cached configuration loader for managed Laplace clients and services.
/// Supports <c>laplace.config/v1</c>, <c>laplace.modular-client/v1</c> + <c>laplace.modular-installation/v1</c>,
/// service <c>installation.json</c>, and <c>machine.env</c> with deterministic precedence:
/// explicit <c>--config</c>/<c>LAPLACE_CONFIG</c> &gt; process environment &gt; auto-discovered JSON &gt; <c>machine.env</c>.
/// </summary>
public sealed class LaplaceConfiguration
{
    private static readonly object Sync = new();
    private static string? s_explicitPath;
    private static string? s_explicitProfile;

    private static readonly ConcurrentDictionary<string, (DateTime WriteUtc, long Length, IReadOnlyDictionary<string, string> Values)> s_envFileCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, (DateTime WriteUtc, long Length, JsonSnapshot Snapshot)> s_jsonCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, string> s_autoSeededEnv =
        new(StringComparer.OrdinalIgnoreCase);

    internal static void RecordAutoSeededEnv(string key, string value)
    {
        if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
            s_autoSeededEnv[key] = value;
    }

    public sealed record DatabaseSettings(
        string? ConnInfo,
        string? Host,
        string? HostAddr,
        int? Port,
        string? Database,
        string? User,
        string? SslMode,
        string? SslRootCert,
        string? RequireAuth,
        string? PassFile,
        int? ConnectTimeout);

    public sealed record JsonSnapshot(
        string ConfigPath,
        string? InstallationPath,
        string? Profile,
        string Source,
        string? Release,
        DatabaseSettings Database,
        IReadOnlyDictionary<string, string> Settings);

    /// <summary>
    /// Parse leading global CLI configuration flags (<c>--config</c>/<c>-C</c>, <c>--profile</c>, <c>--where</c>).
    /// Returns <c>true</c> if the caller should continue executing with <paramref name="remainingArgs"/>,
    /// or <c>false</c> if the command already completed (<c>--where</c>) or failed argument validation
    /// with <paramref name="exitCode"/>.
    /// </summary>
    public static bool TryParseCliArgs(string[] args, string implementation, out string[] remainingArgs, out int exitCode)
    {
        string? configPath = null;
        string? profile = null;
        bool showWhere = false;
        int offset = 0;
        while (offset < args.Length)
        {
            if (args[offset] is "--config" or "-C")
            {
                if (offset + 1 >= args.Length || string.IsNullOrWhiteSpace(args[offset + 1]))
                {
                    Console.Error.WriteLine($"error: {args[offset]} requires a file path.");
                    remainingArgs = [];
                    exitCode = 2;
                    return false;
                }
                configPath = args[offset + 1];
                offset += 2;
            }
            else if (args[offset] == "--profile")
            {
                if (offset + 1 >= args.Length || string.IsNullOrWhiteSpace(args[offset + 1]))
                {
                    Console.Error.WriteLine("error: --profile requires a profile name.");
                    remainingArgs = [];
                    exitCode = 2;
                    return false;
                }
                profile = args[offset + 1];
                offset += 2;
            }
            else if (args[offset] == "--where")
            {
                showWhere = true;
                offset++;
            }
            else
            {
                break;
            }
        }

        remainingArgs = [];
        try
        {
            if (configPath is not null || profile is not null)
                SelectExplicitConfig(configPath, profile);
            if (TryGetActiveJson() is null && profile is not null)
                throw new InvalidDataException($"Cannot select profile '{profile}' without a configuration file.");
            if (showWhere)
            {
                Console.WriteLine(FormatWhereJson(implementation));
                exitCode = 0;
                return false;
            }
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException
                                      or JsonException or ArgumentException or InvalidOperationException)
        {
            Console.Error.WriteLine($"{implementation}: {error.Message}");
            exitCode = 2;
            return false;
        }

        remainingArgs = offset > 0 ? args[offset..] : args;
        exitCode = 0;
        return true;
    }

    /// <summary>
    /// Read a secret/token from a file containing either a raw single-line token
    /// or a <c>KEY=VALUE</c> assignment (e.g. <c>LAPLACE_MCP_TOKEN=...</c>).
    /// </summary>
    public static string? TryReadTokenFile(string? path, string? envKey = "LAPLACE_MCP_TOKEN")
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var full = Path.GetFullPath(path.Trim());
        if (!File.Exists(full)) return null;
        try
        {
            string? firstRaw = null;
            foreach (var rawLine in File.ReadLines(full))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (!string.IsNullOrEmpty(envKey) && line.StartsWith(envKey + "=", StringComparison.Ordinal))
                {
                    var val = line[(envKey.Length + 1)..].Trim().Trim('"', '\'');
                    if (val.Length > 0) return val;
                }
                firstRaw ??= line;
            }
            if (firstRaw is not null && !firstRaw.Contains('='))
                return firstRaw.Trim('"', '\'');
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>Select an explicit configuration file (e.g. from CLI <c>--config</c> / <c>--profile</c>).</summary>
    public static void SelectExplicitConfig(string? path, string? profile = null)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            var full = Path.GetFullPath(path.Trim());
            if (!File.Exists(full))
                throw new FileNotFoundException($"Selected Laplace configuration file does not exist: {full}", full);
            _ = LoadJsonSnapshot(full, profile, isExplicit: true);
            lock (Sync)
            {
                s_explicitPath = full;
                s_explicitProfile = string.IsNullOrWhiteSpace(profile) ? null : profile.Trim();
            }
        }
        else
        {
            lock (Sync)
            {
                s_explicitPath = null;
                s_explicitProfile = string.IsNullOrWhiteSpace(profile) ? null : profile.Trim();
            }
        }
    }

    public static JsonSnapshot? TryGetActiveJson()
    {
        string? explicitPath;
        string? explicitProfile;
        lock (Sync)
        {
            explicitPath = s_explicitPath;
            explicitProfile = s_explicitProfile;
        }

        if (!string.IsNullOrWhiteSpace(explicitPath))
            return LoadJsonSnapshot(explicitPath, explicitProfile, isExplicit: true);

        var envConfig = Environment.GetEnvironmentVariable("LAPLACE_CONFIG");
        if (!string.IsNullOrWhiteSpace(envConfig))
        {
            var full = Path.GetFullPath(envConfig.Trim());
            if (!File.Exists(full))
                throw new FileNotFoundException($"LAPLACE_CONFIG does not exist: {full}", full);
            return LoadJsonSnapshot(full, explicitProfile ?? Environment.GetEnvironmentVariable("LAPLACE_PROFILE"), isExplicit: true);
        }

        var envClientConfig = Environment.GetEnvironmentVariable("LAPLACE_CLIENT_CONFIG");
        if (!string.IsNullOrWhiteSpace(envClientConfig))
        {
            var full = Path.GetFullPath(envClientConfig.Trim());
            if (!File.Exists(full))
                throw new FileNotFoundException($"LAPLACE_CLIENT_CONFIG does not exist: {full}", full);
            return LoadJsonSnapshot(full, explicitProfile, isExplicit: false);
        }

        // Unit-test isolation: if LAPLACE_MACHINE_ENV is explicitly pointed at a missing file
        // and no LAPLACE_CONFIG / LAPLACE_CLIENT_CONFIG was selected, do not read host files.
        var machineEnvOverride = Environment.GetEnvironmentVariable("LAPLACE_MACHINE_ENV");
        if (!string.IsNullOrWhiteSpace(machineEnvOverride) && !File.Exists(machineEnvOverride.Trim()))
            return null;

        foreach (var candidate in DiscoverJsonCandidates())
        {
            if (File.Exists(candidate))
            {
                try { return LoadJsonSnapshot(candidate, explicitProfile, isExplicit: false); }
                catch { /* fall through on unreadable ambient candidate */ }
            }
        }

        return null;
    }

    public static string? TryGetSetting(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;

        // 1. Explicit --config or LAPLACE_CONFIG takes precedence over ambient process env.
        string? explicitPath;
        lock (Sync) explicitPath = s_explicitPath;
        var hasExplicit = !string.IsNullOrWhiteSpace(explicitPath)
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LAPLACE_CONFIG"));

        JsonSnapshot? json = TryGetActiveJson();
        if (hasExplicit && json is not null && json.Settings.TryGetValue(key, out var explicitVal) && !string.IsNullOrWhiteSpace(explicitVal))
            return explicitVal.Trim();

        // 2. Process environment variable (excluding module-init auto-seeded fallback values).
        var fromEnv = Environment.GetEnvironmentVariable(key);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            var trimmed = fromEnv.Trim();
            if (!s_autoSeededEnv.TryGetValue(key, out var seeded)
                || !string.Equals(trimmed, seeded, StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }
        }

        // A published application has its own native ABI and matching assets.
        // An operator's auto-discovered client can point at a different release.
        if (!hasExplicit && PublishedPaths.Value.TryGetValue(key, out var bundled))
            return bundled;

        // 3. Auto-discovered JSON configuration.
        if (json is not null && json.Settings.TryGetValue(key, out var jsonVal) && !string.IsNullOrWhiteSpace(jsonVal))
            return jsonVal.Trim();

        // 4. Cached machine.env.
        var machine = ReadMachineEnv();
        if (machine.TryGetValue(key, out var machineVal) && !string.IsNullOrWhiteSpace(machineVal))
            return machineVal.Trim();

        // 5. Fallback to auto-seeded env value if still present.
        if (!string.IsNullOrWhiteSpace(fromEnv))
            return fromEnv.Trim();

        return null;
    }

    private static readonly Lazy<Dictionary<string, string>> PublishedPaths = new(() =>
    {
        var root = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var share = Path.Combine(root, "share", "laplace");
        var engine = Path.Combine(root, OperatingSystem.IsWindows() ? "laplace.exe" : "laplace");
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(engine) || !File.Exists(Path.Combine(share, "tier0.bin"))) return paths;
        paths["LAPLACE_ENGINE"] = engine;
        paths["LAPLACE_GRAMMARS"] = Path.Combine(root, "grammars");
        paths["LAPLACE_TIER0"] = Path.Combine(share, "tier0.bin");
        paths["LAPLACE_FLAGS"] = Path.Combine(share, "tier0.flags");
        paths["LAPLACE_HIGHWAY"] = Path.Combine(share, File.Exists(Path.Combine(share, "tier0.highway")) ? "tier0.highway" : "highway.bin");
        paths["LAPLACE_CHESS"] = Path.Combine(share, "tier0.chess");
        paths["LAPLACE_RECIPES"] = Path.Combine(share, "recipes");
        paths["LAPLACE_MANIFEST"] = Path.Combine(share, "manifest");
        paths["LAPLACE_FIRMWARE"] = Path.Combine(share, "firmware", "program.firmware");
        paths["LAPLACE_CHESS_FIRMWARE"] = Path.Combine(share, "firmware", "chess.firmware");
        return paths;
    });

    public static string? TryBuildNpgsqlConnectionString(string database = "laplace")
    {
        var json = TryGetActiveJson();
        if (json is null) return null;
        var db = json.Database;
        if (string.IsNullOrWhiteSpace(db.Host) && string.IsNullOrWhiteSpace(db.Database) && string.IsNullOrWhiteSpace(db.User))
            return null;

        var host = !string.IsNullOrWhiteSpace(db.Host) ? db.Host : "localhost";
        var port = db.Port is > 0 and <= 65535 ? db.Port.Value : 5432;
        var user = !string.IsNullOrWhiteSpace(db.User) ? db.User : "laplace";
        var dbName = database != "laplace"
            ? database
            : (!string.IsNullOrWhiteSpace(db.Database) ? db.Database : "laplace");

        var csb = new System.Data.Common.DbConnectionStringBuilder
        {
            ["Host"] = host,
            ["Port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Username"] = user,
            ["Database"] = dbName,
            ["Command Timeout"] = "0",
        };
        if (!string.IsNullOrWhiteSpace(db.SslMode))
        {
            csb["SSL Mode"] = db.SslMode.Trim().ToLowerInvariant() switch
            {
                "verify-full" or "verifyfull" => "VerifyFull",
                "verify-ca" or "verifyca" => "VerifyCA",
                "require" => "Require",
                "prefer" => "Prefer",
                "allow" => "Allow",
                "disable" => "Disable",
                var other => other,
            };
        }
        if (!string.IsNullOrWhiteSpace(db.SslRootCert))
            csb["Root Certificate"] = db.SslRootCert;
        if (!string.IsNullOrWhiteSpace(db.PassFile))
            csb["Passfile"] = db.PassFile;
        if (db.ConnectTimeout is > 0)
            csb["Timeout"] = db.ConnectTimeout.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return csb.ConnectionString;
    }

    public static string? TryBuildLibpqConnInfo(string database = "laplace")
    {
        var json = TryGetActiveJson();
        if (json is null) return null;
        var db = json.Database;
        if (!string.IsNullOrWhiteSpace(db.ConnInfo) && database == "laplace")
            return db.ConnInfo;
        if (string.IsNullOrWhiteSpace(db.Host) && string.IsNullOrWhiteSpace(db.Database) && string.IsNullOrWhiteSpace(db.User))
            return null;

        var parts = new List<string>();
        void Add(string key, string? val, bool normalizeSlashes = false)
        {
            if (string.IsNullOrWhiteSpace(val)) return;
            parts.Add($"{key}={LaplaceEngineRuntime.QuoteLibpqValue(val, normalizeSlashes)}");
        }

        Add("host", !string.IsNullOrWhiteSpace(db.Host) ? db.Host : "localhost");
        Add("hostaddr", db.HostAddr);
        if (db.Port is > 0 and <= 65535)
            Add("port", db.Port.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var dbName = database != "laplace"
            ? database
            : (!string.IsNullOrWhiteSpace(db.Database) ? db.Database : "laplace");
        Add("dbname", dbName);
        Add("user", db.User);
        if (!string.IsNullOrWhiteSpace(db.SslMode))
            Add("sslmode", LaplaceEngineRuntime.NormalizeLibpqSslMode(db.SslMode));
        Add("sslrootcert", db.SslRootCert, normalizeSlashes: true);
        Add("require_auth", db.RequireAuth);
        Add("passfile", db.PassFile, normalizeSlashes: true);
        if (db.ConnectTimeout is > 0)
            Add("connect_timeout", db.ConnectTimeout.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return string.Join(' ', parts);
    }

    public static string FormatWhereJson(string implementation = "laplace-cli")
    {
        var json = TryGetActiveJson();
        var payload = new Dictionary<string, object?>
        {
            ["implementation"] = implementation,
            ["config_source"] = json?.Source ?? (GetMachineEnvPath() is { } mp && File.Exists(mp) ? "machine.env" : "defaults"),
            ["configuration"] = json?.ConfigPath ?? "",
            ["installation"] = json?.InstallationPath ?? "",
            ["machine_env"] = GetMachineEnvPath() ?? "",
            ["profile"] = json?.Profile ?? "",
            ["release"] = PublishedPaths.Value.TryGetValue("LAPLACE_ENGINE", out var bundled)
                && TryGetSetting("LAPLACE_ENGINE") == bundled ? Path.GetDirectoryName(bundled) : json?.Release ?? "",
            ["database_host"] = json?.Database.Host ?? TryGetSetting("LAPLACE_PGHOST") ?? "",
            ["database"] = json?.Database.Database ?? "laplace",
            ["database_role"] = json?.Database.User ?? TryGetSetting("LAPLACE_ROLE") ?? "",
            ["work"] = TryGetSetting("LAPLACE_WORK") ?? "",
            ["data"] = TryGetSetting("LAPLACE_DATA") ?? "",
            ["resolved"] = new Dictionary<string, string?>
            {
                ["tier0"] = TryGetSetting("LAPLACE_TIER0"),
                ["flags"] = TryGetSetting("LAPLACE_FLAGS"),
                ["highway"] = TryGetSetting("LAPLACE_HIGHWAY"),
                ["chess"] = TryGetSetting("LAPLACE_CHESS"),
                ["recipes"] = TryGetSetting("LAPLACE_RECIPES"),
                ["grammars"] = TryGetSetting("LAPLACE_GRAMMARS"),
                ["firmware"] = TryGetSetting("LAPLACE_FIRMWARE"),
                ["manifest"] = TryGetSetting("LAPLACE_MANIFEST"),
                ["engine"] = TryGetSetting("LAPLACE_ENGINE"),
            }
        };
        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
    }

    public static IReadOnlyDictionary<string, string> ReadMachineEnv()
    {
        var path = GetMachineEnvPath();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return EmptyDict;

        var info = new FileInfo(path);
        var full = info.FullName;
        if (s_envFileCache.TryGetValue(full, out var cached)
            && cached.WriteUtc == info.LastWriteTimeUtc
            && cached.Length == info.Length)
        {
            return cached.Values;
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in File.ReadLines(full))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith("export ", StringComparison.Ordinal))
                line = line["export ".Length..].TrimStart();
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var k = line[..eq].Trim();
            var v = line[(eq + 1)..].Trim();
            if (v.Length >= 2 && ((v[0] == '"' && v[^1] == '"') || (v[0] == '\'' && v[^1] == '\'')))
                v = v[1..^1];
            v = Environment.ExpandEnvironmentVariables(v);
            v = Regex.Replace(v, @"\$\{([A-Za-z_][A-Za-z0-9_]*)\}|\$([A-Za-z_][A-Za-z0-9_]*)|%([A-Za-z_][A-Za-z0-9_]*)%", m =>
            {
                var refKey = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
                return Environment.GetEnvironmentVariable(refKey)
                       ?? (values.TryGetValue(refKey, out var refVal) ? refVal : m.Value);
            });
            values[k] = v;
        }

        s_envFileCache[full] = (info.LastWriteTimeUtc, info.Length, values);
        return values;
    }

    private static readonly HashSet<string> V1RootKeys = new(StringComparer.Ordinal)
    {
        "schema", "default_profile", "database", "paths", "runtime", "mcp", "service", "profiles"
    };

    private static readonly HashSet<string> V1ProfileKeys = new(StringComparer.Ordinal)
    {
        "database", "paths", "runtime", "mcp", "service"
    };

    private static readonly HashSet<string> V1DatabaseKeys = new(StringComparer.Ordinal)
    {
        "conninfo", "host", "hostaddr", "port", "database", "user", "role",
        "sslmode", "sslrootcert", "require_auth", "passfile", "connect_timeout", "pool_size"
    };

    private static readonly HashSet<string> V1PathKeys = new(StringComparer.Ordinal)
    {
        "release", "tier0", "flags", "highway", "chess", "recipes", "grammars",
        "firmware", "chess_firmware", "manifest", "ucd", "syzygy",
        "data", "models", "work", "source", "engine"
    };

    private static readonly HashSet<string> V1RuntimeKeys = new(StringComparer.Ordinal)
    {
        "threads", "isa", "tier0_branches", "highway_branches",
        "batch_mb", "nodes_per_mb", "publish_grain_bytes", "working_set_bytes",
        "record_window_bytes", "stream_budget_bytes",
        "times", "unbounded", "couple_sql", "abi_trace", "trunks", "ingest_one", "profile_ingest",
        "stack", "exclude_lps", "no_pin"
    };

    private static readonly HashSet<string> V1McpKeys = new(StringComparer.Ordinal)
    {
        "host", "port", "origin", "http_port", "token_file", "endpoint", "ingest_logs", "ingest_runs",
        "code_source", "code_ingest", "code_bridge", "code_bridge_language",
        "code_bridge_concepts", "code_hub", "code_nodes"
    };

    private static readonly HashSet<string> V1ServiceKeys = new(StringComparer.Ordinal)
    {
        "port", "public_base_url", "auth_mode", "auth_dev_principal", "data_protection_keys",
        "workload_policy_file", "platform_owner_policy_file", "billing_store", "billing_bypass",
        "billing_currency", "commercial_catalog_approved", "log_level", "ingest_console",
        "otlp_endpoint", "api_url", "api_key_file", "cli_bin", "ops_log_dir",
        "skip_hosted_services", "audit_multisource",
        "lichess_port", "lichess_control_config", "lichess_control_client", "lichess_speeds",
        "lichess_rated", "lichess_max_concurrent", "lichess_token_file",
        "chess_env", "chess_native", "chess_shrink_k0", "chess_ladder_dir", "chess_match_dir",
        "chess_spool_dir", "fide_snapshot", "uci_substrate"
    };

    private static readonly IReadOnlyDictionary<string, string> EmptyDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    private static string? GetMachineEnvPath()
    {
        var explicitPath = Environment.GetEnvironmentVariable("LAPLACE_MACHINE_ENV");
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return explicitPath.Trim();
        return OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Laplace", "machine.env")
            : "/etc/laplace/machine.env";
    }

    private static IEnumerable<string> DiscoverJsonCandidates()
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrWhiteSpace(xdg))
        {
            yield return Path.Combine(xdg.Trim(), "laplace", "laplace.json");
            yield return Path.Combine(xdg.Trim(), "laplace", "client.json");
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
        {
            yield return Path.Combine(home, ".config", "laplace", "laplace.json");
            yield return Path.Combine(home, ".config", "laplace", "client.json");
        }
        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrWhiteSpace(appData))
            {
                yield return Path.Combine(appData, "Laplace", "laplace.json");
                yield return Path.Combine(appData, "Laplace", "client.json");
            }
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                yield return Path.Combine(localAppData, "Laplace", "laplace.json");
                yield return Path.Combine(localAppData, "Laplace", "client.json");
            }
        }
        var dataRoot = Environment.GetEnvironmentVariable("LAPLACE_DATA_ROOT");
        if (string.IsNullOrWhiteSpace(dataRoot))
            ReadMachineEnv().TryGetValue("LAPLACE_DATA_ROOT", out dataRoot);
        if (!string.IsNullOrWhiteSpace(dataRoot))
        {
            yield return Path.Combine(dataRoot.Trim(), "clients", "laplace", "laplace.json");
            yield return Path.Combine(dataRoot.Trim(), "clients", "laplace", "client.json");
        }
        if (OperatingSystem.IsWindows())
        {
            var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (!string.IsNullOrWhiteSpace(common))
                yield return Path.Combine(common, "Laplace", "laplace.json");
        }
        else
        {
            yield return "/etc/laplace/laplace.json";
            yield return "/etc/laplace/client.json";
            yield return "/etc/laplace/modular.json";
        }
    }

    private static JsonSnapshot LoadJsonSnapshot(string fullPath, string? profile, bool isExplicit)
    {
        var info = new FileInfo(fullPath);
        var cacheKey = $"{fullPath}|{profile ?? ""}|{(isExplicit ? "1" : "0")}";
        if (s_jsonCache.TryGetValue(cacheKey, out var cached)
            && cached.WriteUtc == info.LastWriteTimeUtc
            && cached.Length == info.Length)
        {
            return cached.Snapshot;
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(fullPath));
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out var schemaEl) || schemaEl.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"Configuration {fullPath} is missing a string 'schema'.");

        var schema = schemaEl.GetString()!;
        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? instPath = null;
        string? release = null;
        string? activeProfile = null;
        string? dbConn = null, dbHost = null, dbHostAddr = null, dbName = null, dbUser = null, dbSslMode = null, dbSslCert = null, dbAuth = null, dbPass = null;
        int? dbPort = null, dbTimeout = null;

        static void ValidateKeys(JsonElement obj, string section, HashSet<string> allowed, string path)
        {
            if (obj.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"Configuration section '{section}' in {path} must be a JSON object.");
            foreach (var prop in obj.EnumerateObject())
            {
                if (!allowed.Contains(prop.Name))
                    throw new InvalidDataException($"Unknown configuration key '{prop.Name}' in '{section}' of {path}.");
            }
        }

        void ApplyV1(JsonElement obj)
        {
            if (obj.TryGetProperty("database", out var db))
            {
                ValidateKeys(db, "database", V1DatabaseKeys, fullPath);
                if (TryStr(db, "conninfo", out var s)) { dbConn = s; settings["LAPLACE_CONNINFO"] = s; }
                if (TryStr(db, "host", out s)) { dbHost = s; settings["LAPLACE_PGHOST"] = s; }
                if (TryStr(db, "hostaddr", out s)) dbHostAddr = s;
                if (TryInt(db, "port", out var p)) { dbPort = p; settings["LAPLACE_PGPORT"] = p.ToString(); }
                if (TryStr(db, "database", out s)) { dbName = s; settings["LAPLACE_DBNAME"] = s; }
                if (TryStr(db, "user", out s) || TryStr(db, "role", out s)) { dbUser = s; settings["LAPLACE_ROLE"] = s; }
                if (TryStr(db, "sslmode", out s)) dbSslMode = s;
                if (TryStr(db, "sslrootcert", out s)) dbSslCert = s;
                if (TryStr(db, "require_auth", out s)) dbAuth = s;
                if (TryStr(db, "passfile", out s)) dbPass = s;
                if (TryInt(db, "connect_timeout", out var ct)) dbTimeout = ct;
                if (db.TryGetProperty("pool_size", out _))
                {
                    if (!TryInt(db, "pool_size", out var ps) || ps < 1)
                        throw new InvalidDataException($"database.pool_size in '{fullPath}' must be a positive 32-bit integer.");
                    settings["LAPLACE_DB_POOL_SIZE"] = ps.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
            }
            if (obj.TryGetProperty("paths", out var paths))
            {
                ValidateKeys(paths, "paths", V1PathKeys, fullPath);
                if (TryStr(paths, "release", out var r)) release = r;
                MapStr(paths, "tier0", "LAPLACE_TIER0", settings);
                MapStr(paths, "flags", "LAPLACE_FLAGS", settings);
                MapStr(paths, "highway", "LAPLACE_HIGHWAY", settings);
                MapStr(paths, "chess", "LAPLACE_CHESS", settings);
                MapStr(paths, "recipes", "LAPLACE_RECIPES", settings);
                MapStr(paths, "grammars", "LAPLACE_GRAMMARS", settings);
                MapStr(paths, "firmware", "LAPLACE_FIRMWARE", settings);
                MapStr(paths, "chess_firmware", "LAPLACE_CHESS_FIRMWARE", settings);
                MapStr(paths, "manifest", "LAPLACE_MANIFEST", settings);
                MapStr(paths, "ucd", "LAPLACE_UCD", settings);
                MapStr(paths, "syzygy", "LAPLACE_SYZYGY", settings);
                MapStr(paths, "data", "LAPLACE_DATA", settings);
                MapStr(paths, "models", "LAPLACE_MODELS", settings);
                MapStr(paths, "work", "LAPLACE_WORK", settings);
                MapStr(paths, "source", "LAPLACE_SRC", settings);
                MapStr(paths, "engine", "LAPLACE_ENGINE", settings);
            }
            if (obj.TryGetProperty("runtime", out var rt))
            {
                ValidateKeys(rt, "runtime", V1RuntimeKeys, fullPath);
                MapInt(rt, "threads", "LAPLACE_NATIVE_THREADS", settings);
                MapStr(rt, "isa", "LAPLACE_ISA", settings);
                MapInt(rt, "batch_mb", "LAPLACE_BATCH_MB", settings);
                MapBool(rt, "stack", "LAPLACE_STACK", settings);
                MapStr(rt, "exclude_lps", "LAPLACE_EXCLUDE_LPS", settings);
                MapBool(rt, "no_pin", "LAPLACE_NO_PIN", settings);
            }
            if (obj.TryGetProperty("mcp", out var mcp))
            {
                ValidateKeys(mcp, "mcp", V1McpKeys, fullPath);
                MapStr(mcp, "host", "LAPLACE_MCP_HOST", settings);
                MapInt(mcp, "port", "LAPLACE_MCP_PORT", settings);
                MapStr(mcp, "origin", "LAPLACE_MCP_ORIGIN", settings);
                MapInt(mcp, "http_port", "LAPLACE_MCP_HTTP_PORT", settings);
                MapStr(mcp, "token_file", "LAPLACE_MCP_TOKEN_FILE", settings);
                MapStr(mcp, "endpoint", "LAPLACE_MODULAR_HTTP_ENDPOINT", settings);
            }
            if (obj.TryGetProperty("service", out var svc))
            {
                ValidateKeys(svc, "service", V1ServiceKeys, fullPath);
                MapInt(svc, "port", "LAPLACE_PORT", settings);
                MapStr(svc, "public_base_url", "LAPLACE_PUBLIC_BASE_URL", settings);
                MapStr(svc, "auth_mode", "LAPLACE_AUTH_MODE", settings);
                MapStr(svc, "auth_dev_principal", "LAPLACE_AUTH_DEV_PRINCIPAL", settings);
                MapStr(svc, "data_protection_keys", "LAPLACE_DATA_PROTECTION_KEYS", settings);
                MapStr(svc, "workload_policy_file", "LAPLACE_WORKLOAD_POLICY_FILE", settings);
                MapStr(svc, "platform_owner_policy_file", "LAPLACE_PLATFORM_OWNER_POLICY_FILE", settings);
                MapStr(svc, "billing_store", "LAPLACE_BILLING_STORE", settings);
                MapBoolOrStr(svc, "billing_bypass", "LAPLACE_BILLING_BYPASS", settings);
                MapStr(svc, "billing_currency", "LAPLACE_BILLING_CURRENCY", settings);
                MapBoolOrStr(svc, "commercial_catalog_approved", "LAPLACE_COMMERCIAL_CATALOG_APPROVED", settings);
                MapStr(svc, "log_level", "LAPLACE_LOG_LEVEL", settings);
                MapStr(svc, "ingest_console", "LAPLACE_INGEST_CONSOLE", settings);
                MapStr(svc, "otlp_endpoint", "OTEL_EXPORTER_OTLP_ENDPOINT", settings);
                MapStr(svc, "api_url", "LAPLACE_API_URL", settings);
                MapStr(svc, "api_key_file", "LAPLACE_API_KEY_FILE", settings);
                MapStr(svc, "cli_bin", "LAPLACE_CLI_BIN", settings);
                MapStr(svc, "ops_log_dir", "LAPLACE_OPS_LOG_DIR", settings);
                MapBool(svc, "skip_hosted_services", "LAPLACE_SKIP_HOSTED_SERVICES", settings);
                MapBool(svc, "audit_multisource", "LAPLACE_AUDIT_MULTISOURCE", settings);
                MapInt(svc, "lichess_port", "LAPLACE_LICHESS_PORT", settings);
                MapStr(svc, "lichess_control_config", "LAPLACE_LICHESS_CONTROL_CONFIG", settings);
                MapStr(svc, "lichess_control_client", "LAPLACE_LICHESS_CONTROL_CLIENT", settings);
                MapStr(svc, "lichess_speeds", "LAPLACE_LICHESS_SPEEDS", settings);
                MapBool(svc, "lichess_rated", "LAPLACE_LICHESS_RATED", settings);
                MapInt(svc, "lichess_max_concurrent", "LAPLACE_LICHESS_MAX_CONCURRENT", settings);
                MapStr(svc, "lichess_token_file", "LICHESS_TOKEN_FILE", settings);
                MapStr(svc, "chess_env", "LAPLACE_CHESS_ENV", settings);
                MapBool(svc, "chess_native", "LAPLACE_CHESS_NATIVE", settings);
                MapStr(svc, "chess_shrink_k0", "LAPLACE_CHESS_SHRINK_K0", settings);
                MapStr(svc, "chess_ladder_dir", "LAPLACE_CHESS_LADDER_DIR", settings);
                MapStr(svc, "chess_match_dir", "LAPLACE_CHESS_MATCH_DIR", settings);
                MapStr(svc, "chess_spool_dir", "LAPLACE_CHESS_SPOOL_DIR", settings);
                MapStr(svc, "fide_snapshot", "LAPLACE_FIDE_SNAPSHOT", settings);
                MapStr(svc, "uci_substrate", "LAPLACE_UCI_SUBSTRATE", settings);
            }
        }

        if (schema == "laplace.config/v1")
        {
            ValidateKeys(root, "root", V1RootKeys, fullPath);
            ApplyV1(root);
            var wantProf = !string.IsNullOrWhiteSpace(profile) ? profile
                : (TryStr(root, "default_profile", out var dp) ? dp : null);
            if (!string.IsNullOrWhiteSpace(wantProf))
            {
                if (!root.TryGetProperty("profiles", out var profs) || profs.ValueKind != JsonValueKind.Object
                    || !profs.TryGetProperty(wantProf, out var profObj) || profObj.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException($"Unknown profile '{wantProf}' in {fullPath}.");
                }
                ValidateKeys(profObj, $"profiles.{wantProf}", V1ProfileKeys, fullPath);
                ApplyV1(profObj);
                activeProfile = wantProf;
            }
        }
        else if (schema == "laplace.modular-client/v1")
        {
            if (!TryStr(root, "installation", out instPath) || !File.Exists(instPath))
                throw new InvalidDataException($"Client configuration {fullPath} references missing installation '{instPath}'.");
            using var instDoc = JsonDocument.Parse(File.ReadAllText(instPath));
            var inst = instDoc.RootElement;
            if (TryStr(inst, "socket", out var sock)) { dbHost = sock; settings["LAPLACE_PGHOST"] = sock; }
            if (TryInt(inst, "port", out var p)) { dbPort = p; settings["LAPLACE_PGPORT"] = p.ToString(); }
            if (TryStr(inst, "database", out var dn)) { dbName = dn; settings["LAPLACE_DBNAME"] = dn; }
            if (TryStr(inst, "ucd", out var ucd)) settings["LAPLACE_UCD"] = ucd;
            if (TryStr(inst, "release", out release))
            {
                settings["LAPLACE_TIER0"] = Path.Combine(release, "share", "prepared", "tier0.bin");
                settings["LAPLACE_FLAGS"] = Path.Combine(release, "share", "prepared", "tier0.flags");
                settings["LAPLACE_HIGHWAY"] = Path.Combine(release, "share", "prepared", "tier0.highway");
                settings["LAPLACE_CHESS"] = Path.Combine(release, "share", "prepared", "tier0.chess");
                settings["LAPLACE_RECIPES"] = Path.Combine(release, "share", "recipes");
                settings["LAPLACE_GRAMMARS"] = Path.Combine(release, "share", "grammars");
                settings["LAPLACE_MANIFEST"] = Path.Combine(release, "share", "manifest");
                settings["LAPLACE_FIRMWARE"] = Path.Combine(release, "share", "firmware", "program.firmware");
                settings["LAPLACE_ENGINE"] = Path.Combine(release, "bin", OperatingSystem.IsWindows() ? "laplace.exe" : "laplace");
            }
            if (TryStr(root, "role", out dbUser)) settings["LAPLACE_ROLE"] = dbUser;
            if (TryStr(root, "work", out var wk)) settings["LAPLACE_WORK"] = wk;
            if (TryStr(root, "data", out var dt)) settings["LAPLACE_DATA"] = dt;
            if (TryStr(root, "source", out var sr)) settings["LAPLACE_SRC"] = sr;
            if (TryStr(root, "models", out var md)) settings["LAPLACE_MODELS"] = md;
            if (root.TryGetProperty("connection", out var conn) && conn.ValueKind == JsonValueKind.Object)
            {
                TryStr(conn, "hostaddr", out dbHostAddr);
                TryStr(conn, "sslmode", out dbSslMode);
                TryStr(conn, "sslrootcert", out dbSslCert);
                TryStr(conn, "require_auth", out dbAuth);
                TryStr(conn, "passfile", out dbPass);
                if (TryInt(conn, "connect_timeout", out var ct)) dbTimeout = ct;
            }
        }
        else if (schema == "laplace.modular-installation/v1")
        {
            instPath = fullPath;
            if (TryStr(root, "socket", out var sock)) { dbHost = sock; settings["LAPLACE_PGHOST"] = sock; }
            if (TryInt(root, "port", out var p)) { dbPort = p; settings["LAPLACE_PGPORT"] = p.ToString(); }
            if (TryStr(root, "database", out var dn)) { dbName = dn; settings["LAPLACE_DBNAME"] = dn; }
            if (TryStr(root, "role", out dbUser)) settings["LAPLACE_ROLE"] = dbUser;
            if (TryStr(root, "release", out release))
                settings["LAPLACE_ENGINE"] = Path.Combine(release, "bin", OperatingSystem.IsWindows() ? "laplace.exe" : "laplace");
        }
        else
        {
            throw new InvalidDataException($"Unsupported configuration schema '{schema}' in {fullPath}.");
        }

        var snapshot = new JsonSnapshot(
            ConfigPath: fullPath,
            InstallationPath: instPath,
            Profile: activeProfile,
            Source: isExplicit ? "cli" : (schema == "laplace.modular-client/v1" ? "client.json" : "laplace.json"),
            Release: release,
            Database: new DatabaseSettings(dbConn, dbHost, dbHostAddr, dbPort, dbName, dbUser, dbSslMode, dbSslCert, dbAuth, dbPass, dbTimeout),
            Settings: settings);

        s_jsonCache[cacheKey] = (info.LastWriteTimeUtc, info.Length, snapshot);
        return snapshot;
    }

    private static bool TryStr(JsonElement obj, string name, out string value)
    {
        if (obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String)
        {
            var s = el.GetString();
            if (!string.IsNullOrWhiteSpace(s)) { value = s.Trim(); return true; }
        }
        value = "";
        return false;
    }

    private static bool TryInt(JsonElement obj, string name, out int value)
    {
        if (obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out value))
            return true;
        value = 0;
        return false;
    }

    private static void MapStr(JsonElement obj, string jsonKey, string envKey, Dictionary<string, string> target)
    {
        if (TryStr(obj, jsonKey, out var val)) target[envKey] = val;
    }

    private static void MapInt(JsonElement obj, string jsonKey, string envKey, Dictionary<string, string> target)
    {
        if (TryInt(obj, jsonKey, out var val)) target[envKey] = val.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void MapBool(JsonElement obj, string jsonKey, string envKey, Dictionary<string, string> target)
    {
        if (obj.TryGetProperty(jsonKey, out var el))
        {
            if (el.ValueKind == JsonValueKind.True) target[envKey] = "1";
            else if (el.ValueKind == JsonValueKind.False) target[envKey] = "0";
            else if (el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
                target[envKey] = el.GetString()!.Trim();
        }
    }

    private static void MapBoolOrStr(JsonElement obj, string jsonKey, string envKey, Dictionary<string, string> target)
    {
        if (obj.TryGetProperty(jsonKey, out var el))
        {
            if (el.ValueKind == JsonValueKind.True) target[envKey] = "true";
            else if (el.ValueKind == JsonValueKind.False) target[envKey] = "false";
            else if (el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
                target[envKey] = el.GetString()!.Trim();
        }
    }
}
