using System.Diagnostics;
using Laplace.Engine.Core;

namespace Laplace.Chess.Service;

public static class ChessLabPaths
{
    private static readonly string[] CutechessPathNames = ["cutechess-cli.exe", "cutechess-cli"];
    private static readonly string[] StockfishPathNames = ["stockfish.exe", "stockfish"];
    private static readonly string[] LaplaceUciPathNames = ["laplace-uci.exe", "laplace-uci"];
    private static readonly string[] FastchessPathNames = ["fastchess.exe", "fastchess"];

    public readonly record struct Probe(string? Path, bool Found, string Source);

    /// <summary>Deployed API hosts ship <c>laplace-uci</c> (<c>.exe</c> on Windows) beside the entry assembly.</summary>
    public static string DeployedLaplaceUciPath => Path.Combine(
        LaplaceInstall.InstallRoot,
        OperatingSystem.IsWindows() ? "laplace-uci.exe" : "laplace-uci");

    public static string LabDir => ResolveLabDirCore(ChessRuntimeConfiguration.Read("LAPLACE_CHESS_LAB_DIR"));

    internal static string ResolveLabDirCore(string? configuredPath)
        => !string.IsNullOrWhiteSpace(configuredPath)
            ? configuredPath.Trim()
            : Path.Combine(Path.GetTempPath(), "laplace-chess-lab");

    /// <summary>
    /// Resolves a writable chess persistence directory for runtime artifacts (curated FIDE links,
    /// Laplace-played PGNs, derived FIDE rating snapshot). An explicit environment override is always
    /// authoritative; next comes the mounted corpus root (<c>LAPLACE_DATA</c>) when it actually exists
    /// on this host; finally hosting-only machines without a local corpus mount fall back to their
    /// writable service state (<c>LAPLACE_OUT</c>, <c>LAPLACE_WORK</c>, or <c>LAPLACE_CHESS_LAB_DIR</c>)
    /// instead of failing trying to create <c>/vault/Data</c>.
    /// </summary>
    public static string ResolveWritableChessStateDir(string? explicitEnvKey, params string[] relative)
    {
        string? explicitPath = string.IsNullOrWhiteSpace(explicitEnvKey)
            ? null
            : ChessRuntimeConfiguration.Read(explicitEnvKey);
        string? dataRoot = ChessRuntimeConfiguration.Read("LAPLACE_DATA");
        string? outRoot = ChessRuntimeConfiguration.Read("LAPLACE_OUT");
        string? workRoot = ChessRuntimeConfiguration.Read("LAPLACE_WORK");
        return ResolveWritableChessStateDirCore(explicitPath, dataRoot, outRoot, workRoot, LabDir, relative);
    }

    internal static string ResolveWritableChessStateDirCore(
        string? explicitPath,
        string? dataRoot,
        string? outRoot,
        string? workRoot,
        string labDir,
        params string[] relative)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return Path.GetFullPath(explicitPath.Trim());

        string suffix = relative.Length == 0 ? "" : Path.Combine(relative);

        if (!string.IsNullOrWhiteSpace(dataRoot))
        {
            string fullDataRoot = Path.GetFullPath(dataRoot.Trim());
            if (Directory.Exists(fullDataRoot))
            {
                string chessRoot = Path.Combine(fullDataRoot, "Games", "Chess");
                return Path.GetFullPath(suffix.Length == 0 ? chessRoot : Path.Combine(chessRoot, suffix));
            }
        }

        if (!string.IsNullOrWhiteSpace(outRoot))
        {
            string chessRoot = Path.Combine(Path.GetFullPath(outRoot.Trim()), "chess");
            return Path.GetFullPath(suffix.Length == 0 ? chessRoot : Path.Combine(chessRoot, suffix));
        }

        if (!string.IsNullOrWhiteSpace(workRoot))
        {
            string chessRoot = Path.Combine(Path.GetFullPath(workRoot.Trim()), "chess");
            return Path.GetFullPath(suffix.Length == 0 ? chessRoot : Path.Combine(chessRoot, suffix));
        }

        string fallbackRoot = Path.Combine(Path.GetFullPath(labDir), "state");
        return Path.GetFullPath(suffix.Length == 0 ? fallbackRoot : Path.Combine(fallbackRoot, suffix));
    }

    public static Probe Cutechess => ResolveExecutable(
        "LAPLACE_CUTECHESS",
        _ => TryDefaultCutechessCandidate(),
        CutechessPathNames);

    public static Probe Stockfish => ResolveExecutable(
        "LAPLACE_STOCKFISH",
        _ => TryDefaultCutechessCandidate(OperatingSystem.IsWindows() ? "stockfish.exe" : "stockfish"),
        StockfishPathNames,
        installedCandidate: OperatingSystem.IsWindows() ? null : Path.Combine(
            ChessRuntimeConfiguration.InstallPrefix!, "bin", "stockfish"),
        sourceCandidate: TryDefaultStockfishSourceCandidate(),
        sourceAuthoritative: !string.IsNullOrWhiteSpace(ChessRuntimeConfiguration.Read("LAPLACE_STOCKFISH_SOURCE")));

    /// <summary>
    /// fastchess, the match/SPRT/ladder conductor (Laplace-Wiki Sequence/Conflicts.md: fastchess for matches,
    /// cutechess for the GUI). An explicit <c>LAPLACE_FASTCHESS</c>, the Linux install prefix, or the PATH selects it.
    /// </summary>
    public static Probe Fastchess => ResolveExecutable("LAPLACE_FASTCHESS", null, FastchessPathNames,
        installedCandidate: OperatingSystem.IsWindows() ? null : Path.Combine(
            ChessRuntimeConfiguration.InstallPrefix!, "bin", "fastchess"));

    public static Probe LaplaceUci => ResolveLaplaceUci();

    /// <summary>
    /// The catalog and every engine launcher use the same selection. An explicit
    /// LAPLACE_UCI remains authoritative when unavailable; another installation
    /// must not silently replace the selected engine.
    /// </summary>
    public static string? LaplaceUciExecutable()
        => LaplaceUci is { Found: true, Path: { } found } ? found : null;

    public static Probe QtBin => ResolveQtBin();

    /// <summary>
    /// Syzygy package root (including nested WDL/DTZ and men-count directories).
    /// An explicit <c>LAPLACE_SYZYGY</c> or <c>chess-lab.env</c> selection is authoritative;
    /// otherwise use the complete corpus root under <c>LAPLACE_DATA</c>. Selecting
    /// only the largest bracket hides the smaller tables needed after captures/promotions.
    /// </summary>
    public static Probe SyzygyDir => ResolveSyzygyDir();

    /// <summary>
    /// The installed Syzygy set as an engine's <c>SyzygyPath</c>: the directories that hold its table files,
    /// joined by the platform's path separator (Stockfish does not descend into subdirectories). Null when no
    /// complete set is installed.
    /// </summary>
    public static string? InstalledSyzygyEnginePath()
    {
        var probe = SyzygyDir;
        if (!probe.Found || probe.Path is null) return null;
        try { return ChessSyzygyPaths.ProbePath(probe.Path); }
        catch (Exception error) when (error is ChessInputException or IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static Probe ResolveSyzygyDir()
    {
        string? selected = ChessRuntimeConfiguration.Read("LAPLACE_SYZYGY");
        string? root = ChessRuntimeConfiguration.Read("LAPLACE_DATA");
        if (selected is null && root is null) return new Probe(null, false, "unconfigured");
        return ResolveSyzygyDirCore(selected, root ?? "");
    }

    internal static Probe ResolveSyzygyDirCore(string? configuredPath, string dataRoot)
    {
        bool configured = !string.IsNullOrWhiteSpace(configuredPath);
        string path = configured ? configuredPath!.Trim()
            : Path.Combine(dataRoot, "Games", "Chess", "syzygy");
        bool found;
        try
        {
            path = ChessSyzygyPaths.Resolve(path);
            found = true;
        }
        catch (Exception error) when (error is ChessInputException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            found = false;
        }
        return new Probe(path, found, configured ? "config" : found ? "data-root" : "missing");
    }

    public static IReadOnlyDictionary<string, Probe> Catalog => new Dictionary<string, Probe>(StringComparer.OrdinalIgnoreCase)
    {
        ["cutechess"] = Cutechess,
        ["fastchess"] = Fastchess,
        ["stockfish"] = Stockfish,
        ["qt"] = QtBin,
        ["laplaceUci"] = LaplaceUci,
        ["syzygy"] = SyzygyDir,
    };

    public static bool AllReady()
    {
        var c = Catalog;
        return c["cutechess"].Found && c["stockfish"].Found && c["qt"].Found && c["laplaceUci"].Found;
    }

    internal static Probe ResolveExecutableForTest(
        string? configValue,
        Func<string, string?>? repoCandidate,
        string[] pathNames,
        string? assemblyNeighbor = null,
        string? installedCandidate = null,
        string? sourceCandidate = null,
        bool sourceAuthoritative = false)
        => ResolveExecutableCore(configValue, repoCandidate, pathNames, assemblyNeighbor, installedCandidate, sourceCandidate, sourceAuthoritative);

    internal static Probe ResolveLaplaceUciForTest(string? installExe, Func<string, string?>? buildOutput = null)
    {
        if (!string.IsNullOrEmpty(installExe) && File.Exists(installExe))
            return new Probe(installExe, true, "install");

        if (LaplaceInstall.TryRepoRoot(out var root) && buildOutput is not null)
        {
            var built = buildOutput(root);
            if (!string.IsNullOrEmpty(built) && File.Exists(built))
                return new Probe(built, true, "build");
        }

        return new Probe(installExe, false, "missing");
    }

    internal static Probe ResolveQtBin(string? configValue, string? cutechessPath = null)
    {
        if (!string.IsNullOrWhiteSpace(configValue))
        {
            var p = configValue.Trim();
            return new Probe(p, ContainsQtArtifacts(p), "config");
        }

        if (cutechessPath is not null && Path.GetDirectoryName(cutechessPath) is { } adjacent
            && ContainsQtArtifacts(adjacent))
            return new Probe(adjacent, true, "packaged");

        return new Probe(null, false, "missing");
    }

    private static Probe ResolveExecutable(
        string configKey,
        Func<string, string?>? repoCandidate,
        string[] pathNames,
        string? assemblyNeighbor = null,
        string? installedCandidate = null,
        string? sourceCandidate = null,
        bool sourceAuthoritative = false)
        => ResolveExecutableCore(
            ChessRuntimeConfiguration.Read(configKey),
            repoCandidate,
            pathNames,
            assemblyNeighbor,
            installedCandidate,
            sourceCandidate,
            sourceAuthoritative);

    private static Probe ResolveLaplaceUci()
    {
        if (ChessRuntimeConfiguration.Read("LAPLACE_UCI") is { } configured)
        {
            var selected = Path.GetFullPath(configured);
            return new Probe(selected, File.Exists(selected), "config");
        }

        string exe = OperatingSystem.IsWindows() ? "laplace-uci.exe" : "laplace-uci";
        if (Environment.ProcessPath is { } self && Path.GetFileName(self).Equals(exe, StringComparison.OrdinalIgnoreCase))
            return new Probe(self, true, "process");

        // The application release carries a complete UCI publication, including
        // its runtimeconfig, managed dependencies and native libraries.
        var packaged = Path.Combine(LaplaceInstall.InstallRoot, "uci", exe);
        if (File.Exists(packaged)) return new Probe(packaged, true, "install");
        // CLI publications are a sibling of the API and UCI in one release.
        string parent = Path.GetFullPath(Path.Combine(LaplaceInstall.InstallRoot, ".."));
        if (File.Exists(Path.Combine(parent, "Laplace.Endpoints.OpenAICompat.dll")))
            foreach (string sibling in new[] { Path.Combine(parent, "uci", exe), Path.Combine(parent, exe) })
                if (File.Exists(sibling)) return new Probe(sibling, true, "install");

        if (ChessRuntimeConfiguration.Read("LAPLACE_TOOLS") is { } tools)
        {
            var published = Path.Combine(tools, "chess", "app", exe);
            if (File.Exists(published)) return new Probe(published, true, "tools");
        }

        var installed = DeployedLaplaceUciPath;
        if (File.Exists(installed))
            return new Probe(installed, true, "install");

        if (TryResolveUciBuildOutput(out var built))
            return new Probe(built, true, "build");

        if (TryFindOnPath(LaplaceUciPathNames, out var pathHit))
            return new Probe(pathHit, true, "path");

        return new Probe(installed, false, "missing");
    }

    private static string? TryDefaultCutechessCandidate(string? name = null)
    {
        name ??= OperatingSystem.IsWindows() ? "cutechess-cli.exe" : "cutechess-cli";
        var fromEnv = ChessRuntimeConfiguration.Read("LAPLACE_CUTECHESS_BUILD");
        if (string.IsNullOrWhiteSpace(fromEnv) && LaplaceInstall.TryDefaultBuildRoot(out var buildRoot))
            fromEnv = Path.Combine(buildRoot, "build-cutechess");
        if (string.IsNullOrWhiteSpace(fromEnv))
            return null;
        return Path.Combine(fromEnv.Trim(), name);
    }

    private static string? TryDefaultStockfishSourceCandidate()
    {
        string? source = ChessRuntimeConfiguration.Read("LAPLACE_STOCKFISH_SOURCE");
        if (string.IsNullOrWhiteSpace(source))
        {
            string? external = ChessRuntimeConfiguration.Read("LAPLACE_EXTERNAL");
            if (string.IsNullOrWhiteSpace(external))
            {
                if (LaplaceInstall.TryRepoRoot(out var repo)) external = Path.Combine(repo, "external");
            }
            if (string.IsNullOrWhiteSpace(external)) return null;
            source = Path.Combine(external.Trim(), "stockfish");
        }
        return Path.Combine(source.Trim(), "src", OperatingSystem.IsWindows() ? "stockfish.exe" : "stockfish");
    }

    private static bool TryResolveUciBuildOutput(out string path)
    {
        path = "";
        if (!LaplaceInstall.TryDefaultBuildRoot(out var buildRoot))
            return false;

        var names = OperatingSystem.IsWindows()
            ? new[] { "laplace-uci.exe" }
            : new[] { "laplace-uci", "laplace-uci.exe" };
        foreach (var cfg in new[] { "Release", "Debug" })
        {
            foreach (var name in names)
            {
                var candidate = Path.Combine(
                    buildRoot.Trim(), "app", "bin", "Laplace.Chess.Uci", cfg, "net10.0", name);
                if (File.Exists(candidate))
                {
                    path = candidate;
                    return true;
                }
            }
        }

        return false;
    }

    private static Probe ResolveExecutableCore(
        string? configPath,
        Func<string, string?>? repoCandidate,
        string[] pathNames,
        string? assemblyNeighbor,
        string? installedCandidate,
        string? sourceCandidate,
        bool sourceAuthoritative = false)
    {
        if (!string.IsNullOrWhiteSpace(configPath))
        {
            var p = configPath.Trim();
            // An explicit engine selection is authoritative even when unavailable.
            // Replacing it with a different binary would change the experiment.
            return new Probe(p, File.Exists(p), "config");
        }

        // CLI, ingest and API callers share the locally built upstream source artifact.
        // Older install/PATH copies are fallback locations after the selected source tree.
        if (!string.IsNullOrEmpty(sourceCandidate) && (sourceAuthoritative || File.Exists(sourceCandidate)))
            return new Probe(sourceCandidate, File.Exists(sourceCandidate), "source");

        if (!string.IsNullOrEmpty(installedCandidate) && File.Exists(installedCandidate))
            return new Probe(installedCandidate, true, "install");

        var hasBuildRoot = LaplaceInstall.TryDefaultBuildRoot(out var buildRoot);
        var repoPath = repoCandidate is not null ? repoCandidate(hasBuildRoot ? buildRoot : "") : null;
        if (!string.IsNullOrEmpty(repoPath) && File.Exists(repoPath))
            return new Probe(repoPath, true, "build");

        if (!string.IsNullOrEmpty(assemblyNeighbor) && File.Exists(assemblyNeighbor))
            return new Probe(assemblyNeighbor, true, "path");

        if (TryFindOnPath(pathNames, out var pathHit))
            return new Probe(pathHit, true, "path");

        var missing = !string.IsNullOrWhiteSpace(configPath) ? configPath.Trim()
            : !string.IsNullOrEmpty(sourceCandidate) ? sourceCandidate
            : !string.IsNullOrEmpty(repoPath) ? repoPath
            : assemblyNeighbor;
        return new Probe(missing, false, "missing");
    }

    private static Probe ResolveQtBin()
    {
        var fromConfig = ChessRuntimeConfiguration.Read("LAPLACE_QT_BIN");
        var selected = ResolveQtBin(fromConfig, Cutechess is { Found: true } cc ? cc.Path : null);
        if (selected.Source == "config" || selected.Found) return selected;

        if (!OperatingSystem.IsWindows())
        {
            foreach (var p in new[]
                     {
                         "/usr/lib/qt6/bin",
                         "/usr/lib/x86_64-linux-gnu/qt6/bin",
                         "/usr/lib/x86_64-linux-gnu",
                     })
            {
                if (ContainsQtArtifacts(p))
                    return new Probe(p, true, "system");
            }
        }

        return new Probe(null, false, "missing");
    }

    private static bool ContainsQtArtifacts(string directory)
    {
        if (!Directory.Exists(directory)) return false;
        try
        {
            if (OperatingSystem.IsWindows())
                return File.Exists(Path.Combine(directory, "Qt6Core.dll"))
                    || File.Exists(Path.Combine(directory, "qmake.exe"))
                    || File.Exists(Path.Combine(directory, "qmake6.exe"));

            // Multiarch library directories exist on machines without Qt. Require a
            // Qt runtime artifact, or an executable SDK tool, before declaring readiness.
            string runtimePattern = OperatingSystem.IsMacOS() ? "libQt6Core*.dylib" : "libQt6Core.so*";
            if (Directory.EnumerateFiles(directory, runtimePattern).Any(File.Exists)) return true;
            if (OperatingSystem.IsMacOS()
                && File.Exists(Path.Combine(directory, "QtCore.framework", "QtCore"))) return true;

            const UnixFileMode executable = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            foreach (var name in new[] { "qmake", "qmake6" })
            {
                string path = Path.Combine(directory, name);
                if (File.Exists(path) && (File.GetUnixFileMode(path) & executable) != 0) return true;
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("CHESS_QT_PROBE_FAILED directory={0}: {1}", directory, failure);
        }
        return false;
    }

    private static bool TryFindOnPath(string[] names, out string found)
    {
        found = "";
        foreach (var name in names)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    using var proc = Process.Start(new ProcessStartInfo
                    {
                        FileName = "where.exe",
                        Arguments = name,
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    });
                    if (proc is null) continue;
                    var line = proc.StandardOutput.ReadLine()?.Trim();
                    proc.WaitForExit();
                    if (!string.IsNullOrEmpty(line) && File.Exists(line))
                    {
                        found = line;
                        return true;
                    }
                }
                else
                {
                    using var proc = Process.Start(new ProcessStartInfo
                    {
                        FileName = "/usr/bin/which",
                        Arguments = name,
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    });
                    if (proc is null) continue;
                    var line = proc.StandardOutput.ReadLine()?.Trim();
                    proc.WaitForExit();
                    if (!string.IsNullOrEmpty(line) && File.Exists(line))
                    {
                        found = line;
                        return true;
                    }

                    // Debian/Ubuntu stockfish lives in /usr/games (often not on PATH for services).
                    if (name == "stockfish" && File.Exists("/usr/games/stockfish"))
                    {
                        found = "/usr/games/stockfish";
                        return true;
                    }
                }
            }
            catch (Exception failure)
            {
                // ignore — fall through to missing probe
                Trace.TraceWarning("CHESS_EXECUTABLE_PROBE_FAILED name={0}: {1}", name, failure);
            }
        }

        return false;
    }
}
