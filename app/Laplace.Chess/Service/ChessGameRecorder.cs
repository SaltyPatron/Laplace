using System.Diagnostics;
using System.Globalization;
using System.Text;
using Laplace.Engine.Core;
using Laplace.Ops;

namespace Laplace.Chess.Service;

internal sealed record ChessNativeWitnessRequest(string? Witness, string TrustClass, string Path, string? SourceName = null);

/// <summary>
/// Records a game Laplace played (a play session, a Lichess game, a lab match, a self-play game) the way
/// every game is recorded: as one PGN file the Engine reads via native <c>laplace witness</c> at
/// AppDerived (the witness is the trunk [Laplace, the file's trunk]).
/// The Engine composes the record [line, tags, layer], attests each [position, move, position] with the
/// result scored for the side that moved, and folds the standings; nothing here composes an identity or
/// writes a substrate row. A game is admitted after it ends (Sequence 27.9).
/// </summary>
public sealed class ChessGameRecorder
{
    /// <summary>The witness of the games Laplace plays, as <c>recipes/laplace-chess/source</c> names it.</summary>
    public const string Witness = "Laplace";

    /// <summary>The class an application's own output states at (Laplace-Native <c>trust_classes.toml</c>).</summary>
    public const string TrustClass = "AppDerived";

    /// <summary>The class curated external game collections (Chess.com, Lichess) state at.</summary>
    public const string CuratedCorpusTrustClass = "StructuredCorpus";

    /// <summary>The witness for admin-curated FIDE-to-provider player identity links.</summary>
    public const string CuratedFideLinkWitness = "Laplace Curated Chess";

    /// <summary>The class admin-curated FIDE-to-provider player identity links state at.</summary>
    public const string CuratedFideLinkTrustClass = "AcademicCurated";

    /// <summary>The declared recipe source name for curated FIDE-to-provider identity links (<c>recipes/fide-links</c>).</summary>
    public const string CuratedFideLinksSource = "fide-links";

    private readonly string _connectionString;
    private readonly string _directory;
    private readonly Func<ChessNativeWitnessRequest, Stream, Stream, CancellationToken, Task<int>> _execute;

    public ChessGameRecorder(string connectionString, string? directory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
        _directory = directory ?? GamesDirectory();
        _execute = ExecuteNativeCliAsync;
    }

    internal ChessGameRecorder(
        string connectionString, string? directory,
        Func<ChessNativeWitnessRequest, Stream, Stream, CancellationToken, Task<int>> execute)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
        _directory = directory ?? GamesDirectory();
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
    }

    /// <summary>Where Laplace's games are kept: the laplace-chess source's root (or writable service state on hosting-only hosts).</summary>
    public static string GamesDirectory()
        => ChessLabPaths.ResolveWritableChessStateDir("LAPLACE_CHESS_GAMES", "laplace");

    /// <summary>The file a game's PGN is kept in: its text's BLAKE3, so one game is one file.</summary>
    public string PathFor(string pgn)
        => Path.Combine(_directory, Convert.ToHexStringLower(Hash128.Blake3(Encoding.UTF8.GetBytes(pgn)).ToBytes()) + ".pgn");

    /// <summary>
    /// Writes the game's PGN and has the Engine record it. Returns the file read. A failed read throws
    /// with what the Engine said: a game that is not recorded is never reported as recorded.
    /// </summary>
    public async Task<string> RecordAsync(string pgn, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pgn);
        Directory.CreateDirectory(_directory);
        string path = PathFor(pgn);
        if (!File.Exists(path))
        {
            string partial = path + ".partial";
            await File.WriteAllTextAsync(partial, pgn, new UTF8Encoding(false), ct).ConfigureAwait(false);
            File.Move(partial, path, overwrite: true);
        }
        await IngestFileAsync(Witness, path, ct).ConfigureAwait(false);
        return path;
    }

    /// <summary>
    /// Has the Engine read a PGN file: stated by the runtime witness <paramref name="witness"/> at
    /// <see cref="TrustClass"/> (Laplace's own games), or, when it is null, as a file of no corpus by the
    /// generic pgn recipe, its trunk its own witness. A failed read throws with what the Engine said.
    /// </summary>
    public Task IngestFileAsync(string? witness, string path, CancellationToken ct = default)
        => IngestFileAsync(witness, path, TrustClass, ct);

    /// <summary>
    /// Has the Engine read a file stated by the runtime witness <paramref name="witness"/> at an explicit
    /// <paramref name="trustClass"/> (for example <see cref="CuratedCorpusTrustClass"/> for curated Chess.com/Lichess
    /// archives or <see cref="CuratedFideLinkTrustClass"/> for curated FIDE identity links), or, when
    /// <paramref name="witness"/> is null, via <c>laplace ingest</c>.
    /// </summary>
    public async Task IngestFileAsync(string? witness, string path, string trustClass, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(trustClass);
        var request = new ChessNativeWitnessRequest(witness, trustClass, path);
        using var output = new MemoryStream();
        using var error = new MemoryStream();
        int code = await _execute(request, output, error, ct).ConfigureAwait(false);
        if (code != 0)
            throw new InvalidOperationException($"The Engine did not record {path} ({code}): {Tail(error)}");
    }

    /// <summary>
    /// Has the Engine ingest a single file under a declared source recipe (<c>laplace ingest -d &lt;conn&gt; -s &lt;source&gt; &lt;path&gt;</c>),
    /// such as <c>fide-links</c> (<c>recipes/fide-links/links.recipe</c>).
    /// </summary>
    public async Task IngestSourceFileAsync(string sourceName, string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var request = new ChessNativeWitnessRequest(null, TrustClass, path, SourceName: sourceName.Trim());
        using var output = new MemoryStream();
        using var error = new MemoryStream();
        int code = await _execute(request, output, error, ct).ConfigureAwait(false);
        if (code != 0)
            throw new InvalidOperationException($"The Engine did not ingest {path} under source '{sourceName}' ({code}): {Tail(error)}");
    }

    private async Task<int> ExecuteNativeCliAsync(
        ChessNativeWitnessRequest request, Stream output, Stream error, CancellationToken ct)
    {
        string exe = ResolveNativeBinary()
            ?? throw new InvalidOperationException(
                "Native C engine executable ('laplace') not found; set LAPLACE_ENGINE_EXE or LAPLACE_BUILD.");

        string connInfo = ToLibpqConnInfo(_connectionString);
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        EnsureWritableWorkDir(psi);
        ConfigureResourceBounds(psi);
        ConfigureJournalConnInfo(psi);
        int threads = CpuTopology.ResolveCpuBoundWorkers();

        string fullPath = Path.GetFullPath(request.Path);
        string rootDir = Path.GetDirectoryName(fullPath) ?? _directory;
        if (!string.IsNullOrWhiteSpace(request.SourceName))
        {
            string trimmedSource = request.SourceName.Trim();
            string targetPath = string.Equals(trimmedSource, CuratedFideLinksSource, StringComparison.Ordinal)
                                && !Directory.Exists(fullPath)
                ? rootDir
                : fullPath;
            psi.ArgumentList.Add("ingest");
            psi.ArgumentList.Add("-d");
            psi.ArgumentList.Add(connInfo);
            if (threads > 0)
            {
                psi.ArgumentList.Add("-j");
                psi.ArgumentList.Add(threads.ToString(CultureInfo.InvariantCulture));
            }
            psi.ArgumentList.Add("-s");
            psi.ArgumentList.Add(trimmedSource);
            psi.ArgumentList.Add(targetPath);
        }
        else if (!string.IsNullOrWhiteSpace(request.Witness))
        {
            psi.ArgumentList.Add("witness");
            psi.ArgumentList.Add("-d");
            psi.ArgumentList.Add(connInfo);
            if (threads > 0)
            {
                psi.ArgumentList.Add("-j");
                psi.ArgumentList.Add(threads.ToString(CultureInfo.InvariantCulture));
            }
            psi.ArgumentList.Add("--as");
            psi.ArgumentList.Add(request.Witness);
            psi.ArgumentList.Add("--class");
            psi.ArgumentList.Add(request.TrustClass);
            psi.ArgumentList.Add("--lineage");
            psi.ArgumentList.Add(request.Witness);
            psi.ArgumentList.Add("--root");
            psi.ArgumentList.Add(rootDir);
            psi.ArgumentList.Add(fullPath);
        }
        else
        {
            psi.ArgumentList.Add("ingest");
            psi.ArgumentList.Add("-d");
            psi.ArgumentList.Add(connInfo);
            if (threads > 0)
            {
                psi.ArgumentList.Add("-j");
                psi.ArgumentList.Add(threads.ToString(CultureInfo.InvariantCulture));
            }
            psi.ArgumentList.Add(fullPath);
        }

        using var proc = CapturedProcess.Start(psi);
        CapturedProcess.Result res;
        try
        {
            res = await proc.Completion.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await proc.TerminateAsync().ConfigureAwait(false);
            throw;
        }
        if (!string.IsNullOrEmpty(res.Stdout))
        {
            var outBytes = Encoding.UTF8.GetBytes(res.Stdout);
            await output.WriteAsync(outBytes, ct).ConfigureAwait(false);
        }
        if (!string.IsNullOrEmpty(res.Stderr))
        {
            var errBytes = Encoding.UTF8.GetBytes(res.Stderr);
            await error.WriteAsync(errBytes, ct).ConfigureAwait(false);
        }
        return res.ExitCode;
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
        if (string.IsNullOrWhiteSpace(work))
            work = Path.Combine(Path.GetTempPath(), "laplace-work");
        else
            work = Path.GetFullPath(work.Trim());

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

    internal static string ToLibpqConnInfo(string npgsqlConn)
    {
        var formatted = LaplaceEngineRuntime.FormatLibpqConnInfo(npgsqlConn);
        return !string.IsNullOrWhiteSpace(formatted) ? formatted : LaplaceEngineRuntime.ResolveLibpqConnInfo();
    }

    internal static string? ResolveNativeBinary()
        => LaplaceInstall.TryResolveNativeEngineExecutable();

    /// <summary>
    /// What the Engine said, bounded: its first lines carry the cause (a grammar that did not load, a recipe that did
    /// not parse) and its last lines the consequence, so a long report keeps both rather than only its tail.
    /// </summary>
    private static string Tail(MemoryStream error)
    {
        string said = Encoding.UTF8.GetString(error.ToArray()).Trim();
        if (said.Length <= 2000) return said;
        return said[..1200] + "\n…\n" + said[^800..];
    }
}
