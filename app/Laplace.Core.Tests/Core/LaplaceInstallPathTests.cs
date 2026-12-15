using Laplace.Engine.Core;
using Xunit;

namespace Laplace.Engine.Core.Tests;

[CollectionDefinition("Installation paths", DisableParallelization = true)]
public sealed class InstallationPathsCollection;

[Collection("Installation paths")]
public sealed class LaplaceInstallPathTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "laplace-install-paths-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, string?> _prior = new();

    public LaplaceInstallPathTests()
    {
        Directory.CreateDirectory(_root);
        foreach (var name in new[] { "LAPLACE_MACHINE_ENV", "LAPLACE_CONFIG", "LAPLACE_CLIENT_CONFIG", "LAPLACE_PROFILE",
                     "LAPLACE_DB", "LAPLACE_CONNINFO", "LAPLACE_DATA", "LAPLACE_DATA_ROOT", "LAPLACE_WORK", "LAPLACE_MODELS", "LAPLACE_BUILD",
                     "LAPLACE_RECIPES", "LAPLACE_FIRMWARE", "LAPLACE_GRAMMARS", "LAPLACE_MANIFEST", "LAPLACE_ENGINE",
                     "LAPLACE_BUILD_ROOT", "LAPLACE_ENGINE_BUILD", "LAPLACE_TIER0", "LAPLACE_HIGHWAY", "LAPLACE_PERFCACHE_BIN",
                     "LAPLACE_INSTALL_PREFIX", "LAPLACE_OUT", "HF_HUB_CACHE", "HF_HOME" })
        {
            _prior[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, null);
        }
        LaplaceConfiguration.SelectExplicitConfig(null, null);
        Environment.SetEnvironmentVariable("LAPLACE_MACHINE_ENV", Path.Combine(_root, "absent-machine.env"));
    }

    public void Dispose()
    {
        LaplaceConfiguration.SelectExplicitConfig(null, null);
        foreach (var (name, value) in _prior) Environment.SetEnvironmentVariable(name, value);
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void CorpusUsesDeclaredDataInsteadOfOperationalStateOrSourceDrive()
    {
        var corpus = Directory.CreateDirectory(Path.Combine(_root, "corpus with spaces")).FullName;
        Environment.SetEnvironmentVariable("LAPLACE_DATA", corpus);
        Environment.SetEnvironmentVariable("LAPLACE_WORK", _root);
        Assert.Equal(corpus, LaplaceInstall.ResolveIngestRoot());
        Assert.Equal(Path.Combine(corpus, "CILI"), LaplaceInstall.ResolveCiliDir());
    }

    [Fact]
    public void MissingCorpusDeclarationCannotSelectAHostSpecificDirectory()
    {
        Environment.SetEnvironmentVariable("LAPLACE_WORK", _root);
        Assert.Throws<InvalidOperationException>(() => LaplaceInstall.ResolveIngestRoot());
    }

    [Fact]
    public void MissingSelectedCorpusCannotFallBack()
    {
        Environment.SetEnvironmentVariable("LAPLACE_DATA", Path.Combine(_root, "missing"));
        Assert.Throws<DirectoryNotFoundException>(() => LaplaceInstall.ResolveIngestRoot());
    }

    [Fact]
    public void InstalledArtifactUsesDeclaredPrefix()
    {
        var share = Directory.CreateDirectory(Path.Combine(_root, "share", "laplace")).FullName;
        var artifact = Path.Combine(share, "tier0.bin");
        File.WriteAllBytes(artifact, [1]);
        Environment.SetEnvironmentVariable("LAPLACE_INSTALL_PREFIX", _root);
        Assert.Equal(artifact, LaplaceInstall.ResolveT0Perfcache());
        Environment.SetEnvironmentVariable("LAPLACE_TIER0", Path.Combine(_root, "missing.bin"));
        Assert.Throws<FileNotFoundException>(() => LaplaceInstall.ResolveT0Perfcache());
    }

    [Fact]
    public void LegacyPerfcacheSettingCannotOverrideTheInstalledNativeFloor()
    {
        var share = Directory.CreateDirectory(Path.Combine(_root, "share", "laplace")).FullName;
        var native = Path.Combine(share, "tier0.bin");
        var legacy = Path.Combine(_root, "laplace_t0_perfcache_17.0.0.bin");
        File.WriteAllBytes(native, [1]);
        File.WriteAllBytes(legacy, [2]);
        Environment.SetEnvironmentVariable("LAPLACE_INSTALL_PREFIX", _root);
        Environment.SetEnvironmentVariable("LAPLACE_PERFCACHE_BIN", legacy);
        Assert.Equal(native, LaplaceInstall.ResolveT0Perfcache());
    }

    [Fact]
    public void InstalledRuntimeDoesNotInventABuildDirectory()
    {
        Assert.False(LaplaceInstall.TryDefaultBuildRoot(out var absent));
        Assert.Empty(absent);
        Assert.Throws<InvalidOperationException>(() => LaplaceInstall.DefaultBuildRoot);
        Environment.SetEnvironmentVariable("LAPLACE_BUILD_ROOT", _root);
        Assert.True(LaplaceInstall.TryDefaultBuildRoot(out var selected));
        Assert.Equal(_root, selected);
    }

    [Fact]
    public void ModelCacheUsesStandardHuggingFaceSelection()
    {
        var homeHub = Directory.CreateDirectory(Path.Combine(_root, "hub")).FullName;
        Environment.SetEnvironmentVariable("HF_HOME", _root);
        Assert.Equal(homeHub, LaplaceInstall.ResolveModelHub());
        var explicitCache = Directory.CreateDirectory(Path.Combine(_root, "selected")).FullName;
        Environment.SetEnvironmentVariable("HF_HUB_CACHE", explicitCache);
        Assert.Equal(explicitCache, LaplaceInstall.ResolveModelHub());
        Environment.SetEnvironmentVariable("HF_HUB_CACHE", Path.Combine(_root, "missing"));
        Assert.Throws<DirectoryNotFoundException>(() => LaplaceInstall.ResolveModelHub());
    }

    [Fact]
    public void ExportRequiresOutputOrBuildDeclarationWithoutCreatingBinaryNeighbors()
    {
        Assert.Throws<InvalidOperationException>(() => LaplaceInstall.ResolveGgufOutputDir());
        Environment.SetEnvironmentVariable("LAPLACE_OUT", _root);
        Assert.Equal(Path.Combine(_root, "models"), LaplaceInstall.ResolveGgufOutputDir());
    }

    [Fact]
    public void MachineEnvDeclarationSuppliesCorpusAndBuildRootWhenProcessEnvIsUnset()
    {
        var corpus = Directory.CreateDirectory(Path.Combine(_root, "declared-corpus")).FullName;
        var machineEnv = Path.Combine(_root, "machine.env");
        File.WriteAllLines(machineEnv,
        [
            "# Installer-generated machine declaration",
            $"LAPLACE_DATA={corpus}",
            $"LAPLACE_BUILD_ROOT={_root}",
        ]);
        Environment.SetEnvironmentVariable("LAPLACE_MACHINE_ENV", machineEnv);

        Assert.Equal(corpus, LaplaceInstall.ResolveIngestRoot());
        Assert.True(LaplaceInstall.TryDefaultBuildRoot(out var buildRoot));
        Assert.Equal(_root, buildRoot);
    }

    [Fact]
    public void ModelsRootRequiresItsOwnDeclaration()
    {
        var corpus = Directory.CreateDirectory(Path.Combine(_root, "Data")).FullName;
        var models = Directory.CreateDirectory(Path.Combine(_root, "CustomModels")).FullName;
        Environment.SetEnvironmentVariable("LAPLACE_DATA", corpus);
        Assert.Throws<InvalidOperationException>(() => LaplaceInstall.ResolveModelsRoot());

        Environment.SetEnvironmentVariable("LAPLACE_MODELS", models);
        Assert.Equal(models, LaplaceInstall.ResolveModelsRoot());
        Assert.Equal(Path.Combine(models, "stack-v2"), LaplaceInstall.ResolvePathUnderModels("stack-v2"));

        Environment.SetEnvironmentVariable("LAPLACE_MODELS", Path.Combine(_root, "missing-models"));
        Assert.Throws<DirectoryNotFoundException>(() => LaplaceInstall.ResolveModelsRoot());
    }

    [Fact]
    public void FormatLibpqConnInfoNormalizesSslModeAndQuotesPaths()
    {
        var conn = LaplaceEngineRuntime.FormatLibpqConnInfo(
            @"Host=HART-DESKTOP;Port=5432;Database=laplace;Username=laplace_desktop_db;SSL Mode=VerifyFull;Root Certificate=E:\Data\My Certs\postgres-root.crt");

        Assert.Contains("host=HART-DESKTOP", conn);
        Assert.Contains("port=5432", conn);
        Assert.Contains("dbname=laplace", conn);
        Assert.Contains("user=laplace_desktop_db", conn);
        Assert.Contains("sslmode=verify-full", conn);
        Assert.Contains("sslrootcert='E:/Data/My Certs/postgres-root.crt'", conn);
        Assert.DoesNotContain("VerifyFull", conn);
    }

    [Fact]
    public void UnifiedConfigV1WithProfileResolvesPathsAndConnectionStrings()
    {
        var corpus = Directory.CreateDirectory(Path.Combine(_root, "v1-data")).FullName;
        var models = Directory.CreateDirectory(Path.Combine(_root, "v1-models")).FullName;
        var tier0 = Path.Combine(_root, "tier0.bin");
        File.WriteAllBytes(tier0, [1]);
        var ca = Path.Combine(_root, "ca.pem");
        File.WriteAllText(ca, "cert");
        var cfgPath = Path.Combine(_root, "laplace.json");
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            schema = "laplace.config/v1",
            default_profile = "base",
            database = new
            {
                host = "db.example.local",
                port = 5432,
                database = "laplace",
                user = "base_user",
                sslmode = "verify-full",
                sslrootcert = ca,
                require_auth = "sspi",
            },
            paths = new
            {
                data = corpus,
                models,
                tier0,
            },
            profiles = new Dictionary<string, object>
            {
                ["base"] = new { },
                ["dev"] = new
                {
                    database = new
                    {
                        user = "dev_user",
                        port = 5433,
                    }
                }
            }
        });
        File.WriteAllText(cfgPath, json);

        LaplaceConfiguration.SelectExplicitConfig(cfgPath, "dev");

        Assert.Equal(corpus, LaplaceInstall.ResolveIngestRoot());
        Assert.Equal(models, LaplaceInstall.ResolveModelsRoot());
        Assert.Equal(tier0, LaplaceInstall.ResolveT0Perfcache());

        var npgsql = LaplaceInstall.PostgresConnectionString();
        Assert.Contains("Host=db.example.local", npgsql);
        Assert.Contains("Port=5433", npgsql);
        Assert.Contains("Username=dev_user", npgsql);
        Assert.Contains("SSL Mode=VerifyFull", npgsql);
        Assert.Contains("Root Certificate=", npgsql);
        Assert.DoesNotContain("Require Auth", npgsql);

        var libpq = LaplaceEngineRuntime.ResolveLibpqConnInfo();
        Assert.Contains("host=db.example.local", libpq);
        Assert.Contains("port=5433", libpq);
        Assert.Contains("user=dev_user", libpq);
        Assert.Contains("sslmode=verify-full", libpq);
        Assert.Contains("require_auth=sspi", libpq);
        Assert.Contains("sslrootcert=", libpq);
    }

    [Fact]
    public void ModularClientAndInstallationResolveReleaseAssetsAndPrecedence()
    {
        var release = Directory.CreateDirectory(Path.Combine(_root, "release")).FullName;
        var prepared = Directory.CreateDirectory(Path.Combine(release, "share", "prepared")).FullName;
        var recipes = Directory.CreateDirectory(Path.Combine(release, "share", "recipes")).FullName;
        var tier0 = Path.Combine(prepared, "tier0.bin");
        File.WriteAllBytes(tier0, [1]);
        File.WriteAllText(Path.Combine(recipes, "order"), "iso639\n");

        var clientData = Directory.CreateDirectory(Path.Combine(_root, "client-data")).FullName;
        var envData = Directory.CreateDirectory(Path.Combine(_root, "env-data")).FullName;
        var instPath = Path.Combine(_root, "installation.json");
        var clientPath = Path.Combine(_root, "client.json");

        File.WriteAllText(instPath, System.Text.Json.JsonSerializer.Serialize(new
        {
            schema = "laplace.modular-installation/v1",
            socket = "HART-TEST",
            port = 5432,
            database = "laplace",
            release,
        }));
        File.WriteAllText(clientPath, System.Text.Json.JsonSerializer.Serialize(new
        {
            schema = "laplace.modular-client/v1",
            installation = instPath,
            role = "tester",
            data = clientData,
            connection = new
            {
                sslmode = "verify-full",
                require_auth = "sspi",
            }
        }));

        Environment.SetEnvironmentVariable("LAPLACE_CLIENT_CONFIG", clientPath);

        Assert.Equal(tier0, LaplaceInstall.ResolveT0Perfcache());
        Assert.Equal(recipes, LaplaceInstall.ResolveRecipesDir());
        Assert.Equal(clientData, LaplaceInstall.ResolveIngestRoot());

        // Process env overrides ambient client.json
        Environment.SetEnvironmentVariable("LAPLACE_DATA", envData);
        Assert.Equal(envData, LaplaceInstall.ResolveIngestRoot());

        // Explicit --config overrides ambient process env
        var explicitData = Directory.CreateDirectory(Path.Combine(_root, "explicit-data")).FullName;
        var explicitCfg = Path.Combine(_root, "explicit.json");
        File.WriteAllText(explicitCfg, System.Text.Json.JsonSerializer.Serialize(new
        {
            schema = "laplace.config/v1",
            paths = new { data = explicitData }
        }));
        LaplaceConfiguration.SelectExplicitConfig(explicitCfg);
        Assert.Equal(explicitData, LaplaceInstall.ResolveIngestRoot());

        var where = LaplaceConfiguration.FormatWhereJson("laplace-cli");
        Assert.Contains("\"config_source\": \"cli\"", where);
        Assert.Contains("explicit.json", where);
    }

    [Fact]
    public void UnifiedConfigV1ServiceMcpRuntimeAndCliArgsWorkAcrossStack()
    {
        var tokenFile = Path.Combine(_root, "mcp.token");
        File.WriteAllText(tokenFile, "LAPLACE_MCP_TOKEN=0123456789abcdef0123456789abcdef\n");
        var rawTokenFile = Path.Combine(_root, "raw.token");
        File.WriteAllText(rawTokenFile, "fedcba9876543210fedcba9876543210\n");

        Assert.Equal("0123456789abcdef0123456789abcdef", LaplaceConfiguration.TryReadTokenFile(tokenFile));
        Assert.Equal("fedcba9876543210fedcba9876543210", LaplaceConfiguration.TryReadTokenFile(rawTokenFile));

        var cfgPath = Path.Combine(_root, "shared.json");
        File.WriteAllText(cfgPath, System.Text.Json.JsonSerializer.Serialize(new
        {
            schema = "laplace.config/v1",
            database = new { host = "db.shared", port = 5432, database = "laplace", user = "svc" },
            runtime = new { threads = 8, batch_mb = 512, stack = true },
            mcp = new { port = 5199, origin = "https://mcp.local:8443", token_file = tokenFile },
            service = new { port = 5187, auth_mode = "header", billing_bypass = true, skip_hosted_services = true },
            profiles = new Dictionary<string, object>
            {
                ["prod"] = new
                {
                    service = new { port = 6187, auth_mode = "identity", billing_bypass = false }
                }
            }
        }));

        var ok = LaplaceConfiguration.TryParseCliArgs(
            ["--config", cfgPath, "--profile", "prod", "status", "--joins"],
            "laplace-test", out var remaining, out var exitCode);
        Assert.True(ok);
        Assert.Equal(0, exitCode);
        Assert.Equal(["status", "--joins"], remaining);
        Assert.Equal("6187", LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_PORT"));
        Assert.Equal("identity", LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_AUTH_MODE"));
        Assert.Equal("false", LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_BILLING_BYPASS"));
        Assert.Equal("5199", LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_MCP_PORT"));
        Assert.Equal(tokenFile, LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_MCP_TOKEN_FILE"));
        Assert.True(EnvFlag.IsSet("LAPLACE_STACK"));
        Assert.True(EnvFlag.IsSet("LAPLACE_SKIP_HOSTED_SERVICES"));

        var badOk = LaplaceConfiguration.TryParseCliArgs(["--config"], "laplace-test", out _, out var badExit);
        Assert.False(badOk);
        Assert.Equal(2, badExit);

        var unknownKeyCfg = Path.Combine(_root, "bad-key.json");
        File.WriteAllText(unknownKeyCfg, """{"schema":"laplace.config/v1","bogus_root":1}""");
        Assert.Throws<InvalidDataException>(() => LaplaceConfiguration.SelectExplicitConfig(unknownKeyCfg));

        var badSvcKeyCfg = Path.Combine(_root, "bad-svc-key.json");
        File.WriteAllText(badSvcKeyCfg, """{"schema":"laplace.config/v1","service":{"unknown_opt":true}}""");
        Assert.Throws<InvalidDataException>(() => LaplaceConfiguration.SelectExplicitConfig(badSvcKeyCfg));
        foreach (var rejected in new[] { badSvcKeyCfg, unknownKeyCfg, "", Path.Combine(_root, "missing.json") })
        {
            Assert.False(LaplaceConfiguration.TryParseCliArgs(
                ["-C", rejected, "--where"], "laplace-test", out var rejectedArgs, out var rejectedExit));
            Assert.Empty(rejectedArgs);
            Assert.Equal(2, rejectedExit);
            Assert.Equal("6187", LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_PORT"));
        }

        var rtCfg = Path.Combine(_root, "rt.json");
        File.WriteAllText(rtCfg, """{"schema":"laplace.config/v1","runtime":{"exclude_lps":"0,1","no_pin":true}}""");
        LaplaceConfiguration.SelectExplicitConfig(rtCfg);
        Assert.Equal("0,1", LaplaceConfiguration.TryGetSetting("LAPLACE_EXCLUDE_LPS"));
        Assert.True(EnvFlag.IsSet("LAPLACE_NO_PIN"));
    }
}
