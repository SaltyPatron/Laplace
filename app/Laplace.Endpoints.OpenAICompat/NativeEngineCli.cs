using System.Diagnostics;
using System.Globalization;
using Laplace.Engine.Core;
using Laplace.Ops;

namespace Laplace.Endpoints.OpenAICompat;

/// <summary>
/// Resolves and runs the installed native C <c>laplace</c> CLI binary for transactional witness
/// and ingestion operations (<c>laplace witness</c>). Never invokes external shell interpreters.
/// </summary>
internal static class NativeEngineCli
{
    public static string? ResolveBinary()
    {
        var explicitExe = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_ENGINE_EXE")
            ?? LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_ENGINE_BIN");
        var exeName = OperatingSystem.IsWindows() ? "laplace.exe" : "laplace";
        if (!string.IsNullOrWhiteSpace(explicitExe))
            return File.Exists(explicitExe.Trim()) ? Path.GetFullPath(explicitExe.Trim()) : null;

        var bundled = Path.Combine(AppContext.BaseDirectory, exeName);
        if (File.Exists(bundled)) return Path.GetFullPath(bundled);

        var binDir = Path.Combine(AppContext.BaseDirectory, "bin", exeName);
        if (File.Exists(binDir)) return Path.GetFullPath(binDir);

        var cliDir = Path.Combine(AppContext.BaseDirectory, "cli", exeName);
        if (File.Exists(cliDir)) return Path.GetFullPath(cliDir);

        var prefix = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_INSTALL_PREFIX");
        if (!string.IsNullOrWhiteSpace(prefix))
        {
            var installed = Path.Combine(prefix.Trim(), "bin", exeName);
            if (File.Exists(installed)) return Path.GetFullPath(installed);
        }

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
                var candidate = Path.Combine(declaredBuild.Trim(), sub);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
        }

        if (LaplaceInstall.TryDefaultBuildRoot(out var buildRoot))
        {
            foreach (var sub in new[]
            {
                Path.Combine("icx-release", exeName),
                Path.Combine("build-win", exeName),
                Path.Combine("engine", exeName),
            })
            {
                var candidate = Path.Combine(buildRoot, sub);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    public static async Task<CapturedProcess.Result> RunWitnessAsync(
        string witnessName,
        string trustClass,
        string rootDir,
        IReadOnlyList<string> files,
        string? lineage = null,
        CancellationToken ct = default,
        string? progressPath = null)
    {
        var exe = ResolveBinary()
            ?? throw new InvalidOperationException(
                "Native C engine executable ('laplace') not found; set LAPLACE_ENGINE_EXE or LAPLACE_BUILD.");

        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        EnsureWritableWorkDir(psi);
        ConfigureResourceBounds(psi);
        ConfigureJournalConnInfo(psi);
        int threads = CpuTopology.ResolveCpuBoundWorkers();
        if (progressPath is not null) psi.Environment["LAPLACE_INGEST_PROGRESS_PATH"] = progressPath;
        psi.ArgumentList.Add("witness");
        psi.ArgumentList.Add("-d");
        psi.ArgumentList.Add(LaplaceEngineRuntime.ResolveLibpqConnInfo());
        if (threads > 0)
        {
            psi.ArgumentList.Add("-j");
            psi.ArgumentList.Add(threads.ToString(CultureInfo.InvariantCulture));
        }
        psi.ArgumentList.Add("--as");
        psi.ArgumentList.Add(witnessName);
        psi.ArgumentList.Add("--class");
        psi.ArgumentList.Add(trustClass);
        if (!string.IsNullOrWhiteSpace(lineage))
        {
            psi.ArgumentList.Add("--lineage");
            psi.ArgumentList.Add(lineage);
        }
        psi.ArgumentList.Add("--root");
        psi.ArgumentList.Add(rootDir);
        foreach (var file in files)
            psi.ArgumentList.Add(file);

        using var proc = CapturedProcess.Start(psi);
        var result = await proc.Completion.WaitAsync(ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr;
            throw new InvalidOperationException(
                $"Native witness command exited with code {result.ExitCode}: {detail.Trim()}");
        }
        return result;
    }

    public static async Task<CapturedProcess.Result> RunIngestSourceFileAsync(
        string sourceName,
        string filePath,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var exe = ResolveBinary()
            ?? throw new InvalidOperationException(
                "Native C engine executable ('laplace') not found; set LAPLACE_ENGINE_EXE or LAPLACE_BUILD.");

        string trimmedSource = sourceName.Trim();
        string fullPath = Path.GetFullPath(filePath);
        string targetPath = string.Equals(
            trimmedSource,
            Laplace.Chess.Service.ChessGameRecorder.CuratedFideLinksSource,
            StringComparison.Ordinal) && !Directory.Exists(fullPath)
            ? (Path.GetDirectoryName(fullPath) ?? fullPath)
            : fullPath;

        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        EnsureWritableWorkDir(psi);
        ConfigureResourceBounds(psi);
        ConfigureJournalConnInfo(psi);
        int threads = CpuTopology.ResolveCpuBoundWorkers();
        psi.ArgumentList.Add("ingest");
        psi.ArgumentList.Add("-d");
        psi.ArgumentList.Add(LaplaceEngineRuntime.ResolveLibpqConnInfo());
        if (threads > 0)
        {
            psi.ArgumentList.Add("-j");
            psi.ArgumentList.Add(threads.ToString(CultureInfo.InvariantCulture));
        }
        psi.ArgumentList.Add("-s");
        psi.ArgumentList.Add(trimmedSource);
        psi.ArgumentList.Add(targetPath);

        using var proc = CapturedProcess.Start(psi);
        var result = await proc.Completion.WaitAsync(ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr;
            throw new InvalidOperationException(
                $"Native ingest command (-s {sourceName}) exited with code {result.ExitCode}: {detail.Trim()}");
        }
        return result;
    }

    private static void EnsureWritableWorkDir(ProcessStartInfo psi)
    {
        var work = LaplaceInstall.TryResolveWorkDir();
        if (string.IsNullOrWhiteSpace(work))
        {
            var opsLogs = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_OPS_LOG_DIR");
            work = !string.IsNullOrWhiteSpace(opsLogs)
                ? Path.GetDirectoryName(Path.GetFullPath(opsLogs.Trim()))
                : null;
        }
        work = string.IsNullOrWhiteSpace(work)
            ? Path.Combine(Path.GetTempPath(), "laplace-work")
            : Path.GetFullPath(work.Trim());
        try
        {
            Directory.CreateDirectory(Path.Combine(work, "logs", "ingest", "runs"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            work = Path.Combine(Path.GetTempPath(), "laplace-work");
            try { Directory.CreateDirectory(Path.Combine(work, "logs", "ingest", "runs")); }
            catch { }
        }
        psi.Environment["LAPLACE_WORK"] = work;
    }

    private static void ConfigureJournalConnInfo(ProcessStartInfo psi)
    {
        if (psi.Environment.TryGetValue("LAPLACE_JOURNAL_CONNINFO", out var existing) && !string.IsNullOrWhiteSpace(existing))
            return;
        var journalConn = LaplaceEngineRuntime.TryResolveJournalLibpqConnInfo();
        if (!string.IsNullOrWhiteSpace(journalConn))
            psi.Environment["LAPLACE_JOURNAL_CONNINFO"] = journalConn;
    }

    private static void ConfigureResourceBounds(ProcessStartInfo psi)
    {
        if (psi.Environment.TryGetValue("LAPLACE_WORKING_SET_BYTES", out var existing) && !string.IsNullOrWhiteSpace(existing))
            return;
        long budget = MemoryTopology.WorkingSetFlushEnvelopeBytes;
        if (MemoryTopology.TotalPhysicalBytes < 8L * 1024 * 1024 * 1024)
            budget = Math.Min(budget, 256L * 1024 * 1024);
        psi.Environment["LAPLACE_WORKING_SET_BYTES"] =
            Math.Max(16L * 1024 * 1024, budget).ToString(CultureInfo.InvariantCulture);
    }
}
