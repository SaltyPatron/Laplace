using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Laplace.Engine.Core;

namespace Laplace.Ops;

/// <summary>
/// Starts <c>Laplace.Cli ingest</c> as a child process, so every interface drives the one
/// ingest recipe and the CLI stays the authority for source names, defaults and argument
/// validation.
///
/// Children this host started are retained while alive, so a caller can find and stop the
/// real process later. It never attaches to arbitrary PIDs, which avoids PID-reuse races.
/// </summary>
public static class IngestProcessRunner
{
    private sealed class LiveOutputBuffer
    {
        private const int LiveTailLimit = 65536;
        private readonly object _gate = new();
        private readonly StringBuilder _stdout = new();
        private readonly StringBuilder _stderr = new();

        public void Append(string stream, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            lock (_gate)
            {
                var target = string.Equals(stream, "stderr", StringComparison.OrdinalIgnoreCase)
                    ? _stderr : _stdout;
                target.AppendLine(text);
                if (target.Length > LiveTailLimit)
                    target.Remove(0, target.Length - LiveTailLimit);
            }
        }

        public (string Stdout, string Stderr) Snapshot()
        {
            lock (_gate)
                return (_stdout.ToString(), _stderr.ToString());
        }
    }

    private sealed class OwnedProcess(
        CapturedProcess process,
        StartReceipt receipt,
        LiveOutputBuffer output,
        RunLog log)
    {
        public CapturedProcess Process { get; } = process;
        public StartReceipt Receipt { get; } = receipt;
        public LiveOutputBuffer Output { get; } = output;
        public RunLog Log { get; } = log;
        public TaskCompletionSource<CompletionReceipt> Observed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int StopRequested;
    }

    /// <summary>A child run's logger: its identity rides every event, including callbacks after the request ends.</summary>
    private sealed class RunLog(ILogger logger, IReadOnlyDictionary<string, object?> state)
    {
        public RunLog With(string name, object? value) =>
            new(logger, new Dictionary<string, object?>(state) { [name] = value });
        public void Write(LogLevel level, Exception? error, string message, params object?[] values)
        {
            using (logger.BeginScope(state)) logger.Log(level, error, message, values);
        }
    }

    public sealed record ActiveProcessSnapshot(StartReceipt Start, string Stdout, string Stderr);
    private static readonly ConcurrentDictionary<int, OwnedProcess> OwnedProcesses = new();
    private static readonly ConcurrentQueue<CompletionReceipt> Completed = new();

    public sealed record StartReceipt(
        int ProcessId,
        string Source,
        string? Path,
        string CliPath,
        IReadOnlyList<string> Arguments,
        DateTimeOffset StartedAt)
    {
        public Guid ProcessRunId { get; init; } = Guid.NewGuid();
        public string? TraceId { get; init; }
    }

    public sealed record CompletionReceipt(StartReceipt Start, DateTimeOffset EndedAt,
        string Status, int? ExitCode, bool OutputIncomplete)
    {
        // Bounded by CapturedProcess, including for a caller that starts waiting
        // after the child leaves the active list.
        public string Stdout { get; init; } = "";
        public string Stderr { get; init; } = "";
    }

    public sealed record StopReceipt(
        int ProcessId,
        bool Found,
        bool WasRunning,
        bool StopRequested);

    public static StartReceipt Start(
        string source,
        string? path = null,
        IReadOnlyList<string>? extraArguments = null)
    {
        source = (source ?? string.Empty).Trim();
        path = string.IsNullOrWhiteSpace(path) ? null : path.Trim();
        if (source.Length == 0)
            throw new ArgumentException("Ingest source is required.", nameof(source));
        if (source.Any(char.IsControl))
            throw new ArgumentException("Ingest source contains control characters.", nameof(source));
        if (path is not null && !File.Exists(path) && !Directory.Exists(path))
            throw new FileNotFoundException($"Ingest path not found: {path}", path);

        var cliPath = ResolveCliBinary()
            ?? throw new FileNotFoundException(
                "Laplace.Cli binary not found. Publish the CLI at LAPLACE_CLI_EXE or install the release's cli directory.");

        var args = new List<string> { "ingest", source };
        if (path is not null) args.Add(path);
        if (extraArguments is not null)
        {
            foreach (var value in extraArguments)
            {
                if (string.IsNullOrWhiteSpace(value)) continue;
                if (value.Any(char.IsControl))
                    throw new ArgumentException("An ingest argument contains control characters.", nameof(extraArguments));
                args.Add(value);
            }
        }

        var start = new ProcessStartInfo(cliPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var value in args) start.ArgumentList.Add(value);

        return Start(start, source, path, args);
    }

    public static StartReceipt Start(ProcessStartInfo start, string source, string? path = null,
        IReadOnlyList<string>? arguments = null)
    {
        var runId = Guid.NewGuid();
        if (!start.Environment.ContainsKey("LAPLACE_INGEST_RUN_ID"))
            start.Environment["LAPLACE_INGEST_RUN_ID"] = runId.ToString("D");

        var appConn = LaplaceInstall.AppConnectionString();
        if (!string.IsNullOrWhiteSpace(appConn))
        {
            if (!start.Environment.ContainsKey("LAPLACE_APP_DB"))
                start.Environment["LAPLACE_APP_DB"] = appConn;
            if (!start.Environment.ContainsKey("LAPLACE_JOURNAL_CONNINFO"))
            {
                var journalConn = Laplace.Engine.Core.LaplaceEngineRuntime.TryResolveJournalLibpqConnInfo();
                if (!string.IsNullOrWhiteSpace(journalConn))
                    start.Environment["LAPLACE_JOURNAL_CONNINFO"] = journalConn;
            }
            if (!start.Environment.ContainsKey("LAPLACE_INGEST_JOURNAL"))
                start.Environment["LAPLACE_INGEST_JOURNAL"] = "require";
        }

        var activity = Activity.Current;
        string? traceId = activity?.TraceId.ToHexString();
        if (activity?.Id is { Length: > 0 } traceParent && !start.Environment.ContainsKey("TRACEPARENT"))
            start.Environment["TRACEPARENT"] = traceParent;
        if (!string.IsNullOrWhiteSpace(traceId) && !start.Environment.ContainsKey("LAPLACE_INGEST_TRACE_ID"))
            start.Environment["LAPLACE_INGEST_TRACE_ID"] = traceId;

        // The run's identity is fixed now; completion and stop can run after the request ends.
        var log = new RunLog(LaplaceLogging.For(typeof(IngestProcessRunner)),
            new Dictionary<string, object?> { ["ProcessRunId"] = runId, ["Source"] = source, ["TraceId"] = traceId });
        var outputBuf = new LiveOutputBuffer();
        CapturedProcess process;
        try
        {
            process = CapturedProcess.Start(start, output: (stream, text) =>
            {
                outputBuf.Append(stream, text);
                log.Write(stream == "stderr" ? LogLevel.Warning : LogLevel.Information, null,
                    "INGEST_CHILD_OUTPUT run={ProcessRunId} stream={ChildStream} {ChildOutput}", runId, stream, text);
            });
        }
        catch (Exception ex)
        {
            log.Write(LogLevel.Error, ex, "INGEST_CHILD_START_FAILED run={ProcessRunId} cli={CliPath}", runId, start.FileName);
            throw;
        }
        var receipt = new StartReceipt(process.Id, source, path, start.FileName,
            arguments?.ToArray() ?? start.ArgumentList.ToArray(), DateTimeOffset.UtcNow) { ProcessRunId = runId, TraceId = traceId };
        var owned = new OwnedProcess(process, receipt, outputBuf, log.With("ChildProcessId", process.Id));
        if (!OwnedProcesses.TryAdd(process.Id, owned))
        {
            // Retain observation even if a previous exit's terminal receipt is being finalized.
            _ = ObserveAsync(owned);
            try { process.TerminateAsync().GetAwaiter().GetResult(); }
            catch (Exception ex) { owned.Log.Write(LogLevel.Error, ex, "INGEST_CHILD_REGISTRATION_CLEANUP_FAILED run={ProcessRunId}", runId); }
            throw new InvalidOperationException($"Ingest process {process.Id} could not be registered for operator control.");
        }
        owned.Log.Write(LogLevel.Information, null, "INGEST_CHILD_STARTED run={ProcessRunId} cli={CliPath}", runId, receipt.CliPath);
        _ = ObserveAsync(owned);
        return receipt;
    }

    public static IReadOnlyList<StartReceipt> ActiveProcesses() => OwnedProcesses.Values
        .Where(owned => !owned.Process.Completion.IsCompleted).Select(owned => owned.Receipt)
        .OrderByDescending(receipt => receipt.StartedAt).ToArray();

    public static IReadOnlyList<ActiveProcessSnapshot> ActiveProcessSnapshots() => OwnedProcesses.Values
        .Where(owned => !owned.Process.Completion.IsCompleted)
        .Select(owned =>
        {
            var (stdout, stderr) = owned.Output.Snapshot();
            return new ActiveProcessSnapshot(owned.Receipt, stdout, stderr);
        })
        .OrderByDescending(snap => snap.Start.StartedAt)
        .ToArray();

    public static IReadOnlyList<CompletionReceipt> CompletedProcesses() => Completed.ToArray()
        .OrderByDescending(receipt => receipt.EndedAt).ToArray();

    public static async Task<CompletionReceipt> WaitForCompletionAsync(Guid runId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var completed = Completed.FirstOrDefault(item => item.Start.ProcessRunId == runId);
        if (completed is not null) return completed;
        var owned = OwnedProcesses.Values.FirstOrDefault(item => item.Receipt.ProcessRunId == runId);
        if (owned is not null) return await owned.Observed.Task.WaitAsync(ct).ConfigureAwait(false);
        // Completion can move from active ownership to retained history between reads.
        return Completed.FirstOrDefault(item => item.Start.ProcessRunId == runId)
            ?? throw new KeyNotFoundException($"Ingest process run {runId} is not retained.");
    }

    public static StopReceipt Stop(int processId)
    {
        if (processId <= 0)
            throw new ArgumentOutOfRangeException(nameof(processId), "Process id must be positive.");

        if (!OwnedProcesses.TryGetValue(processId, out var owned))
            return new StopReceipt(processId, Found: false, WasRunning: false, StopRequested: false);

        try
        {
            if (owned.Process.Completion.IsCompleted)
                return new StopReceipt(processId, Found: true, WasRunning: false, StopRequested: false);
            Interlocked.Exchange(ref owned.StopRequested, 1);
            owned.Process.TerminateAsync().GetAwaiter().GetResult();
            owned.Log.Write(LogLevel.Information, null, "INGEST_CHILD_STOP_CONFIRMED run={ProcessRunId}", owned.Receipt.ProcessRunId);
            return new StopReceipt(processId, Found: true, WasRunning: true, StopRequested: true);
        }
        catch (Exception ex)
        {
            // Keep ownership while alive so a failed termination remains observable and retryable.
            owned.Log.Write(LogLevel.Error, ex, "INGEST_CHILD_STOP_FAILED run={ProcessRunId}", owned.Receipt.ProcessRunId);
            throw;
        }
    }

    private static async Task ObserveAsync(OwnedProcess owned)
    {
        CompletionReceipt completed;
        try
        {
            var result = await owned.Process.Completion.ConfigureAwait(false);
            string status = result.OutputIncomplete ? "observation_failed"
                : Volatile.Read(ref owned.StopRequested) != 0 ? "stopped"
                : result.ExitCode == 0 ? "completed" : "failed";
            completed = new(owned.Receipt, DateTimeOffset.UtcNow, status, result.ExitCode, result.OutputIncomplete)
                { Stdout = result.Stdout, Stderr = result.Stderr };
            owned.Log.Write(status is "failed" or "observation_failed" ? LogLevel.Error : LogLevel.Information, null,
                "INGEST_CHILD_EXITED run={ProcessRunId} status={ChildStatus} exit_code={ExitCode} output_incomplete={OutputIncomplete} stderr={ChildStderr}",
                owned.Receipt.ProcessRunId, status, result.ExitCode, result.OutputIncomplete, result.Stderr);
        }
        catch (Exception ex)
        {
            owned.Log.Write(LogLevel.Error, ex, "INGEST_CHILD_OBSERVATION_FAILED run={ProcessRunId}", owned.Receipt.ProcessRunId);
            completed = new(owned.Receipt, DateTimeOffset.UtcNow, "observation_failed", null, true);
        }
        Completed.Enqueue(completed);
        while (Completed.Count > 128) Completed.TryDequeue(out _);
        OwnedProcesses.TryRemove(new KeyValuePair<int, OwnedProcess>(owned.Receipt.ProcessId, owned));
        try { owned.Process.Dispose(); }
        catch (Exception ex)
        {
            owned.Log.Write(LogLevel.Error, ex, "INGEST_CHILD_RELEASE_FAILED run={ProcessRunId}", owned.Receipt.ProcessRunId);
        }
        finally { owned.Observed.TrySetResult(completed); }
    }

    public static string? ResolveCliBinary()
    {
        // BIN is the existing explicit API override; EXE is the path selected by
        // the build/ingest scripts. A missing explicit selection must not silently
        // launch an older executable from a different checkout.
        var selected = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_CLI_BIN");
        if (string.IsNullOrWhiteSpace(selected))
            selected = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_CLI_EXE");
        return ResolveCliBinary(selected, LaplaceInstall.InstallRoot,
            LaplaceInstall.TryDefaultBuildRoot(out var build) ? build : null,
            LaplaceInstall.TryRepoRoot(out var repo) ? repo : null);
    }

    internal static string? ResolveCliBinary(string? selected, string installRoot, string? buildRoot, string? repoRoot)
    {
        if (!string.IsNullOrWhiteSpace(selected))
            return File.Exists(selected) ? Path.GetFullPath(selected) : null;
        var exeName = OperatingSystem.IsWindows() ? "Laplace.Cli.exe" : "Laplace.Cli";
        var installed = Path.Combine(installRoot, "cli", exeName);
        if (File.Exists(installed)) return Path.GetFullPath(installed);
        if (buildRoot is not null)
        {
            var published = Path.Combine(buildRoot, "app", "bin", "Laplace.Cli", "Release", "net10.0-r2r", exeName);
            if (File.Exists(published)) return Path.GetFullPath(published);
        }
        if (repoRoot is not null)
            foreach (var candidate in Candidates(repoRoot, exeName))
                if (File.Exists(candidate)) return candidate;
        return null;
    }

    private static IEnumerable<string> Candidates(string root, string exeName)
    {
        // ReadyToRun output first, then ordinary build output; every caller resolves
        // the binary through this one list.
        foreach (var config in new[] { "Release", "Debug" })
        {
            yield return Path.Combine(root, "app", "bin", "Laplace.Cli", config, "net10.0-r2r", exeName);
            yield return Path.Combine(root, "app", "Laplace.Cli", "bin", config, "net10.0", exeName);
        }
    }
}
