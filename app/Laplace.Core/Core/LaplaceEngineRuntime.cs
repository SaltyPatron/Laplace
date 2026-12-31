using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Laplace.Native;

namespace Laplace.Engine.Core;

/// <summary>
/// Thread-safe managed lifetime wrapper over <c>LpEngineHandle*</c> (<c>laplace_engine_abi</c>).
/// Readers hold the handle alive while the native scheduler leases concurrent lanes.
/// Disposal waits for all in-flight calls.
/// </summary>
public sealed unsafe class LaplaceEngineRuntime : ILaplaceEngineRuntime, IClaimSubjectReader, INameReader, IFieldReader, IEnginePoolReader, ICodeReader, IExplorerReader, IEngineInventory, IEngineRanking, IEditionReader, IEntityReader, IEntitySnapshotReader, IChessPositionReader, IChessDocumentReader, IEnginePublisher, IMediaReader
{

    public SubstrateMediaInfo? ProbeMedia(Hash128 id, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.ProbeMedia(h, id, ct));

    public SubstrateMediaBlob? RealizeMedia(Hash128 id, long frameIndex, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.RealizeMedia(h, id, frameIndex, ct));

    public Task<PublishedFile> PublishAsync(FileAdmission file, CancellationToken ct) =>
        Task.Run(() => WithHandle(h => LaplaceEngineAbi.Publish(h, file, ct)), ct);

    public Task ForgetAsync(Hash128 trunk, CancellationToken ct) =>
        Task.Run(() => WithHandle(h => { LaplaceEngineAbi.Forget(h, trunk, ct); return true; }), ct);

    public string FirmwareInfo(string path, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.FirmwareInfo(h, path, ct));

    public T ReadSnapshot<T>(Func<LaplaceEngineAbi.EntitySnapshot, T> read, CancellationToken ct)
    {
        _disposeLock.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed || _handle == nint.Zero, this);
            return LaplaceEngineAbi.VisitSnapshot(_handle, read, ct);
        }
        finally { _disposeLock.ExitReadLock(); }
    }

    private readonly ReaderWriterLockSlim _disposeLock = new();
    private nint _handle;
    private bool _disposed;

    private static void EnsureOpenMpThreadPinning()
    {
        static void SetIfUnset(string name, string value)
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)))
                Environment.SetEnvironmentVariable(name, value);
        }

        SetIfUnset("OMP_NUM_THREADS", "1");
        SetIfUnset("MKL_NUM_THREADS", "1");
        SetIfUnset("KMP_BLOCKTIME", "0");

        if (OperatingSystem.IsWindows())
        {
            var laplaceOut = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_OUT");
            if (!string.IsNullOrWhiteSpace(laplaceOut) && Directory.Exists(laplaceOut))
            {
                var writableTmp = Path.Combine(laplaceOut, "tmp");
                Directory.CreateDirectory(writableTmp);
                Environment.SetEnvironmentVariable("TMP", writableTmp);
                Environment.SetEnvironmentVariable("TEMP", writableTmp);
            }
        }
    }

    private static string? ResolveAssetPath(string key, string bundledRelativePath, bool isDir = false, string? altBundledRelativePath = null)
    {
        var existing = LaplaceInstall.TryGetProcessOrMachineSetting(key);
        if (!string.IsNullOrWhiteSpace(existing))
            return existing;

        var baseDir = AppContext.BaseDirectory;
        var primary = Path.Combine(baseDir, bundledRelativePath);
        if (isDir ? Directory.Exists(primary) : File.Exists(primary))
            return primary;

        if (!string.IsNullOrWhiteSpace(altBundledRelativePath))
        {
            var alt = Path.Combine(baseDir, altBundledRelativePath);
            if (isDir ? Directory.Exists(alt) : File.Exists(alt))
                return alt;
        }

        return null;
    }

    public LaplaceEngineRuntime(string? conninfo = null)
    {
        EnsureOpenMpThreadPinning();

        var effectiveConn = string.IsNullOrWhiteSpace(conninfo)
            ? ResolveLibpqConnInfo()
            : conninfo.Trim();

        Span<byte> errBuf = stackalloc byte[512];
        errBuf.Clear();

        if (LaplaceEngineAbi.SupportsInitConfig)
        {
            var allocs = new List<nint>();
            try
            {
                byte* AllocZ(string? s) => AllocHGlobalUtf8(s, allocs, out _);
                var json = LaplaceConfiguration.TryGetActiveJson();
                var cfg = new LpEngineConfig
                {
                    // Passing a path to os_config_init makes it explicit for the whole process.
                    // Preserve operator precedence for auto-discovered client installations.
                    config_path = AllocZ(json is { Source: "cli" } ? json.ConfigPath : null),
                    profile = AllocZ(json?.Profile),
                    conninfo = AllocZ(effectiveConn),
                    tier0_path = AllocZ(ResolveAssetPath("LAPLACE_TIER0", Path.Combine("share", "laplace", "tier0.bin"))),
                    flags_path = AllocZ(ResolveAssetPath("LAPLACE_FLAGS", Path.Combine("share", "laplace", "tier0.flags"))),
                    highway_path = AllocZ(ResolveAssetPath("LAPLACE_HIGHWAY", Path.Combine("share", "laplace", "tier0.highway"),
                        altBundledRelativePath: Path.Combine("share", "laplace", "highway.bin"))),
                    chess_path = AllocZ(ResolveAssetPath("LAPLACE_CHESS", Path.Combine("share", "laplace", "tier0.chess"))),
                    recipes_path = AllocZ(ResolveAssetPath("LAPLACE_RECIPES", Path.Combine("share", "laplace", "recipes"), isDir: true)),
                    grammars_path = AllocZ(ResolveAssetPath("LAPLACE_GRAMMARS", "grammars", isDir: true)),
                    firmware_path = AllocZ(ResolveAssetPath("LAPLACE_FIRMWARE", Path.Combine("share", "laplace", "firmware", "program.firmware"))),
                    chess_firmware_path = AllocZ(LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_CHESS_FIRMWARE")),
                    manifest_path = AllocZ(ResolveAssetPath("LAPLACE_MANIFEST", Path.Combine("share", "laplace", "manifest"), isDir: true)),
                    ucd_path = AllocZ(LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_UCD")),
                    syzygy_path = AllocZ(LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_SYZYGY")),
                    data_path = AllocZ(LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_DATA")),
                    work_path = AllocZ(LaplaceInstall.TryResolveWorkDir()),
                    threads = 0,
                    abi_trace = 0,
                };

                fixed (byte* pErr = errBuf)
                {
                    _handle = LaplaceEngineAbi.lp_engine_init_config(&cfg, pErr, (nuint)errBuf.Length);
                    if (_handle == nint.Zero)
                    {
                        string msg = LaplaceEngineAbi.ReadFixedUtf8(pErr, errBuf.Length);
                        throw new InvalidOperationException(
                            string.IsNullOrEmpty(msg) ? "lp_engine_init_config failed." : $"lp_engine_init_config failed: {msg}");
                    }
                }
            }
            finally
            {
                foreach (var p in allocs) Marshal.FreeHGlobal(p);
            }
        }
        else
        {
            byte[] connBytes = Encoding.UTF8.GetBytes(effectiveConn + '\0');
            fixed (byte* pConn = connBytes)
            fixed (byte* pErr = errBuf)
            {
                _handle = LaplaceEngineAbi.lp_engine_init(pConn, pErr, (nuint)errBuf.Length);
                if (_handle == nint.Zero)
                {
                    string msg = LaplaceEngineAbi.ReadFixedUtf8(pErr, errBuf.Length);
                    throw new InvalidOperationException(
                        string.IsNullOrEmpty(msg) ? "lp_engine_init failed." : $"lp_engine_init failed: {msg}");
                }
            }
        }
    }

    internal static string NormalizeLibpqSslMode(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "verifyfull" or "verify-full" => "verify-full",
        "verifyca" or "verify-ca" => "verify-ca",
        "require" => "require",
        "prefer" => "prefer",
        "allow" => "allow",
        "disable" => "disable",
        var other => other,
    };

    internal static string QuoteLibpqValue(string val, bool normalizeSlashes = false)
    {
        string normalized = normalizeSlashes ? val.Replace('\\', '/') : val;
        foreach (char ch in normalized)
        {
            if (char.IsWhiteSpace(ch) || ch is '\'' or '\\' or ':' or ';')
                return "'" + normalized.Replace("\\", "\\\\").Replace("'", "\\'") + "'";
        }
        return normalized;
    }

    public static string FormatLibpqConnInfo(string npgsql)
    {
        var csb = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = npgsql };
        var parts = new List<string>();
        string? Get(params string[] keys)
        {
            foreach (var key in keys)
            {
                if (csb.TryGetValue(key, out var v) && v is not null)
                {
                    var text = v.ToString()?.Trim();
                    if (!string.IsNullOrEmpty(text))
                        return text;
                }
            }
            return null;
        }

        void Add(string libpqKey, string? value, bool normalizeSlashes = false)
        {
            if (!string.IsNullOrWhiteSpace(value))
                parts.Add($"{libpqKey}={QuoteLibpqValue(value, normalizeSlashes)}");
        }

        Add("host", Get("Host"));
        Add("port", Get("Port"));
        Add("dbname", Get("Database"));
        Add("user", Get("Username", "User ID"));
        Add("password", Get("Password"));
        var sslMode = Get("SSL Mode", "SslMode");
        if (!string.IsNullOrWhiteSpace(sslMode))
            Add("sslmode", NormalizeLibpqSslMode(sslMode));
        Add("sslrootcert", Get("Root Certificate"), normalizeSlashes: true);
        Add("sslcert", Get("SSL Certificate"), normalizeSlashes: true);
        Add("sslkey", Get("SSL Key"), normalizeSlashes: true);
        Add("passfile", Get("Passfile"), normalizeSlashes: true);
        Add("require_auth", Get("Require Auth"));
        return string.Join(' ', parts);
    }

    public static string? TryResolveJournalLibpqConnInfo()
    {
        var explicitJournal = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_JOURNAL_CONNINFO");
        if (!string.IsNullOrWhiteSpace(explicitJournal))
            return explicitJournal.Trim();

        var appConn = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_APP_DB")
            ?? LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_APP_RUNTIME_DB");
        if (string.IsNullOrWhiteSpace(appConn))
            return null;

        var trimmed = appConn.Trim();
        return trimmed.Contains(';') ? FormatLibpqConnInfo(trimmed) : trimmed;
    }

    public static string ResolveLibpqConnInfo()
    {
        var env = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_CONNINFO");
        if (!string.IsNullOrWhiteSpace(env))
            return env.Trim();

        var dbEnv = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_DB");
        if (!string.IsNullOrWhiteSpace(dbEnv))
            return FormatLibpqConnInfo(LaplaceInstall.PostgresConnectionString());

        var fromConfig = LaplaceConfiguration.TryBuildLibpqConnInfo();
        if (!string.IsNullOrWhiteSpace(fromConfig))
            return fromConfig;

        return FormatLibpqConnInfo(LaplaceInstall.PostgresConnectionString());
    }

    private static byte* AllocHGlobalUtf8(string? s, List<nint> allocs, out nuint len)
    {
        if (s is null) { len = 0; return null; }
        int byteCount = Encoding.UTF8.GetByteCount(s);
        len = (nuint)byteCount;
        nint p = Marshal.AllocHGlobal(checked(byteCount + 1));
        allocs.Add(p);
        var span = new Span<byte>((void*)p, byteCount + 1);
        if (byteCount > 0)
            Encoding.UTF8.GetBytes(s.AsSpan(), span[..byteCount]);
        span[byteCount] = 0;
        return (byte*)p;
    }

    public ChessDocument ReadChess(string operation, byte[] input, CancellationToken cancellationToken)
    {
        _disposeLock.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed || _handle == nint.Zero, this);
            return LaplaceEngineAbi.ReadChess(_handle, operation, input, cancellationToken);
        }
        finally { _disposeLock.ExitReadLock(); }
    }

    public LpEnginePoolStatus PoolStatus()
    {
        _disposeLock.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed || _handle == nint.Zero, this);
            return LaplaceEngineAbi.PoolStatus(_handle);
        }
        finally { _disposeLock.ExitReadLock(); }
    }

    public EngineTurnResponse Turn(EngineTurnRequest request) => Turn(request, default);

    private EngineTurnResponse Turn(EngineTurnRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        _disposeLock.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed || _handle == nint.Zero, this);
            var allocs = new List<nint>();
            try
            {
                byte* AllocUtf8(string? s, out nuint len) => AllocHGlobalUtf8(s, allocs, out len);

                byte* AllocZ(string? s) => AllocUtf8(s, out _);

                LpEngineChatMessage* msgPtr = null;
                uint msgCount = 0;
                if (request.Messages is { Count: > 0 } msgs)
                {
                    msgCount = checked((uint)msgs.Count);
                    var pArr = Marshal.AllocHGlobal(checked(msgs.Count * sizeof(LpEngineChatMessage)));
                    allocs.Add(pArr);
                    msgPtr = (LpEngineChatMessage*)pArr;
                    for (int i = 0; i < msgs.Count; i++)
                    {
                        msgPtr[i].role = AllocZ(msgs[i].Role);
                        msgPtr[i].content = AllocZ(msgs[i].Content);
                    }
                }

                byte** stopPtr = null;
                uint stopCount = 0;
                if (request.StopSequences is { Count: > 0 } stops)
                {
                    stopCount = checked((uint)stops.Count);
                    var pArr = Marshal.AllocHGlobal(checked(stops.Count * sizeof(byte*)));
                    allocs.Add(pArr);
                    stopPtr = (byte**)pArr;
                    for (int i = 0; i < stops.Count; i++)
                        stopPtr[i] = AllocZ(stops[i]);
                }

                LpEngineAuthorityScope nativeAuth = default;
                LpEngineAuthorityScope* authPtr = null;
                if (request.Authority is { } auth)
                {
                    authPtr = &nativeAuth;
                    if (auth.Witnesses is { Count: > 0 } wits)
                    {
                        var pW = Marshal.AllocHGlobal(checked(wits.Count * sizeof(lp_id)));
                        allocs.Add(pW);
                        var witBuf = (lp_id*)pW;
                        for (int i = 0; i < wits.Count; i++)
                            witBuf[i] = wits[i].ToNative();
                        nativeAuth.witnesses = witBuf;
                        nativeAuth.nwitnesses = checked((uint)wits.Count);
                    }
                    nativeAuth.scoped = auth.Scoped ? 1 : 0;
                    nativeAuth.capabilities = auth.Capabilities;
                    nativeAuth.disposition = auth.Disposition;
                    nativeAuth.min_trust = auth.MinTrust;
                    nativeAuth.allow_write = auth.AllowWrite ? 1 : 0;
                }

                lp_envelope nativeEnv = request.Envelope ?? default;
                lp_envelope* envPtr = request.Envelope.HasValue ? &nativeEnv : null;

                byte* codePtr = AllocUtf8(request.CodeText, out nuint codeLen);

                var nativeReq = new LpEngineTurnRequest
                {
                    firmware_path = AllocZ(request.FirmwarePath),
                    model_name = AllocZ(request.ModelName),
                    prompt = AllocZ(request.Prompt),
                    messages = msgPtr,
                    nmessages = msgCount,
                    system_prompt = AllocZ(request.SystemPrompt),
                    user = AllocZ(request.User),
                    session = AllocZ(request.Session),
                    read_only = request.ReadOnly ? 1 : 0,
                    max_tokens = request.MaxTokens,
                    temperature = request.Temperature,
                    stop_sequences = stopPtr,
                    nstop_sequences = stopCount,
                    seed = request.Seed,
                    authority = authPtr,
                    envelope = envPtr,
                    code_path = AllocZ(request.CodePath),
                    code_text = codePtr,
                    code_len = codeLen,
                    code_lang = AllocZ(request.CodeLang),
                    verify_cmd = AllocZ(request.VerifyCommand),
                    ooda_rounds = request.OodaRounds,
                    write_file = request.WriteFile ? 1 : 0,
                };

                LpEngineTurnResponse nativeOut = default;
                try
                {
                    int rc = LaplaceEngineAbi.Turn(_handle, &nativeReq, &nativeOut, ct,
                        request.IncludeDiagnostics, out var diagnostics);
                    var shares = new List<EngineWitnessShare>(checked((int)nativeOut.nshares));
                    if (nativeOut.shares != null)
                    {
                        for (uint i = 0; i < nativeOut.nshares; i++)
                        {
                            var s = nativeOut.shares[i];
                            shares.Add(new EngineWitnessShare(
                                Hash128.FromNative(s.witness), s.trust, s.fisher_info, s.games, s.share_bp));
                        }
                    }

                    string text = nativeOut.text != null && nativeOut.text_len > 0
                        ? Encoding.UTF8.GetString(nativeOut.text, checked((int)nativeOut.text_len))
                        : string.Empty;
                    string? patched = nativeOut.patched_code != null
                        ? Encoding.UTF8.GetString(nativeOut.patched_code, checked((int)nativeOut.patched_len))
                        : null;

                    var steps = new List<EngineTurnStep>(checked((int)nativeOut.nsteps));
                    if (nativeOut.steps != null)
                    {
                        for (uint i = 0; i < nativeOut.nsteps; i++)
                        {
                            var st = &nativeOut.steps[i];
                            string stepText = st->text != null && st->text_len > 0
                                ? Encoding.UTF8.GetString(st->text, checked((int)st->text_len))
                                : string.Empty;
                            steps.Add(new EngineTurnStep(
                                Step: st->step,
                                Kind: LaplaceEngineAbi.ReadFixedUtf8(st->kind, 16),
                                EntityId: Hash128.FromNative(st->entity_id),
                                Text: stepText,
                                Grounds: st->grounds,
                                Continuity: st->continuity,
                                Confidence: st->confidence));
                        }
                    }

                    return new EngineTurnResponse(
                        StatusCode: rc != 0 ? rc : nativeOut.status_code,
                        OodaVerified: nativeOut.ooda_verified != 0,
                        OodaUnverified: nativeOut.ooda_unverified != 0,
                        OodaRoundsRun: nativeOut.ooda_rounds_run,
                        FirmwareId: Hash128.FromNative(nativeOut.firmware_id),
                        ProgramId: Hash128.FromNative(nativeOut.program_id),
                        DecisionId: Hash128.FromNative(nativeOut.decision_id),
                        PromptId: Hash128.FromNative(nativeOut.prompt_id),
                        ResponseId: Hash128.FromNative(nativeOut.response_id),
                        TurnId: Hash128.FromNative(nativeOut.turn_id),
                        CulpritId: Hash128.FromNative(nativeOut.culprit_id),
                        CulpritContrast: nativeOut.culprit_contrast,
                        TopSalience: nativeOut.top_salience,
                        MeanConfidence: nativeOut.mean_confidence,
                        Work: nativeOut.work,
                        Text: text,
                        PatchedCode: patched,
                        Disposition: LaplaceEngineAbi.ReadFixedUtf8(nativeOut.disposition, 160),
                        Error: LaplaceEngineAbi.ReadFixedUtf8(nativeOut.error, 512),
                        Shares: shares,
                        Ordinal: nativeOut.ordinal > 0 ? nativeOut.ordinal : 1,
                        TurnsBefore: nativeOut.turns_before,
                        Steps: steps) { Diagnostics = diagnostics };
                }
                finally
                {
                    LaplaceEngineAbi.lp_engine_turn_response_free(&nativeOut);
                }
            }
            finally
            {
                foreach (var p in allocs)
                    Marshal.FreeHGlobal(p);
            }
        }
        finally
        {
            _disposeLock.ExitReadLock();
        }
    }

    private const int NativeTurnStackBytes = 4 * 1024 * 1024;

    public Task<EngineTurnResponse> TurnAsync(EngineTurnRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        var tcs = new TaskCompletionSource<EngineTurnResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                tcs.TrySetResult(Turn(request, ct));
            }
            catch (OperationCanceledException oce)
            {
                tcs.TrySetCanceled(oce.CancellationToken);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }, NativeTurnStackBytes)
        {
            IsBackground = true,
            Name = "laplace-engine-turn",
        };
        thread.Start();
        return tcs.Task;
    }

    internal static byte** AllocMoves(IReadOnlyList<string>? history, List<nint> allocs)
    {
        if (history is not { Count: > 0 }) return null;
        var moves = Marshal.AllocHGlobal(checked(history.Count * IntPtr.Size));
        allocs.Add(moves);
        for (int i = 0; i < history.Count; i++)
        {
            string move = history[i];
            if (string.IsNullOrEmpty(move) || move.Contains('\0'))
                throw new ArgumentException("Empty or malformed UCI move.", nameof(history));
            ((byte**)moves)[i] = AllocHGlobalUtf8(move, allocs, out _);
        }
        return (byte**)moves;
    }

    public ChessPositionEvidence ChessExplore(PositionQuery query, int limit, string? snapshot, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.ReadPosition(h, query, limit, snapshot, ct));

    public ChessPositionEvidence ChessPositionAudit(PositionQuery query, string? snapshot, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.ReadPosition(h, query, null, snapshot, ct));

    public void PrepareChessPosition(string fen, string? variant, CancellationToken ct) =>
        WithHandle(h =>
        {
            LaplaceEngineAbi.ChessPrepare(h, fen, variant, ct);
            return true;
        });

    public EngineChessResponse ChessPlay(EngineChessRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Fen);
        _disposeLock.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed || _handle == nint.Zero, this);
            var allocs = new List<nint>();
            try
            {
                byte* AllocZ(string? s) => AllocHGlobalUtf8(s, allocs, out _);

                LpEngineAuthorityScope nativeAuth = default;
                LpEngineAuthorityScope* authPtr = null;
                if (request.Authority is { } auth)
                {
                    authPtr = &nativeAuth;
                    if (auth.Witnesses is { Count: > 0 } wits)
                    {
                        var pW = Marshal.AllocHGlobal(checked(wits.Count * sizeof(lp_id)));
                        allocs.Add(pW);
                        var witBuf = (lp_id*)pW;
                        for (int i = 0; i < wits.Count; i++)
                            witBuf[i] = wits[i].ToNative();
                        nativeAuth.witnesses = witBuf;
                        nativeAuth.nwitnesses = checked((uint)wits.Count);
                    }
                    nativeAuth.scoped = auth.Scoped ? 1 : 0;
                    nativeAuth.capabilities = auth.Capabilities;
                    nativeAuth.disposition = auth.Disposition;
                    nativeAuth.min_trust = auth.MinTrust;
                    nativeAuth.allow_write = auth.AllowWrite ? 1 : 0;
                }

                var nativeReq = new LpEngineChessRequest
                {
                    fen = AllocZ(request.Fen),
                    variant = AllocZ(request.Variant),
                    authority = authPtr,
                    max_depth = request.MaxDepth,
                    quiesce_depth = request.QuiesceDepth,
                    max_nodes = request.MaxNodes,
                    max_wall_us = request.MaxWallUs,
                };

                var ct = request.CancellationToken;
                ct.ThrowIfCancellationRequested();
                int n = request.UciMoves?.Count ?? 0;
                var moves = AllocMoves(request.UciMoves, allocs);
                int stop = 0;
                using var cancellation = ct.CanBeCanceled
                    ? ct.UnsafeRegister(static p => Interlocked.Exchange(ref *(int*)(nint)p!, 1), (nint)(&stop))
                    : default;
                LpEngineChessRequestV2 v2 = new()
                {
                    request = nativeReq,
                    temperature = request.Temperature,
                    seed = request.Seed,
                    uci_moves = (byte**)moves,
                    nuci_moves = (uint)n,
                    cancel_flag = ct.CanBeCanceled ? &stop : null,
                };
                LpEngineChessResponseV2 result = default;
                if (!request.ReadSubstrate && request.Authority is not null)
                    throw new InvalidOperationException("A scoped chess request requires its substrate.");
                int rc = LaplaceEngineAbi.ChessPlay(request.ReadSubstrate ? _handle : nint.Zero, &v2, &result, request.Completed);
                if (rc != 0) ct.ThrowIfCancellationRequested();
                if (result.npv > 32) throw new InvalidDataException("Native principal variation exceeds the ABI.");
                var pv = new string[result.npv];
                for (int i = 0; i < pv.Length; i++)
                    pv[i] = LaplaceEngineAbi.ReadFixedUtf8(result.pv + 8 * i, 8);
                var nativeOut = result.response;
                return new EngineChessResponse(
                    StatusCode: rc != 0 ? rc : nativeOut.status_code,
                    ScoreCp: nativeOut.score_cp,
                    DepthReached: nativeOut.depth_reached,
                    SyzygyWdl: nativeOut.syzygy_wdl,
                    FromSyzygy: nativeOut.from_syzygy != 0,
                    NodesSearched: nativeOut.nodes_searched,
                    WallUs: nativeOut.wall_us,
                    DbProbes: nativeOut.db_probes,
                    PositionId: Hash128.FromNative(nativeOut.position_id),
                    MoveId: Hash128.FromNative(nativeOut.move_id),
                    NextPositionId: Hash128.FromNative(nativeOut.next_position_id),
                    ClaimId: Hash128.FromNative(nativeOut.claim_id),
                    BestUci: LaplaceEngineAbi.ReadFixedUtf8(nativeOut.best_uci, 8),
                    BestSan: LaplaceEngineAbi.ReadFixedUtf8(nativeOut.best_san, 16),
                    Source: LaplaceEngineAbi.ReadFixedUtf8(nativeOut.source, 24),
                    Error: LaplaceEngineAbi.ReadFixedUtf8(nativeOut.error, 256))
                {
                    PrincipalVariation = pv,
                };
            }
            finally
            {
                foreach (var p in allocs)
                    Marshal.FreeHGlobal(p);
            }
        }
        finally
        {
            _disposeLock.ExitReadLock();
        }
    }

    public EngineMoldResponse MoldCheckpoint(EngineMoldRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.OutPath);
        _disposeLock.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed || _handle == nint.Zero, this);
            var allocs = new List<nint>();
            try
            {
                byte* AllocZ(string? s) => AllocHGlobalUtf8(s, allocs, out _);

                LpEngineAuthorityScope nativeAuth = default;
                LpEngineAuthorityScope* authPtr = null;
                if (request.Authority is { } auth)
                {
                    authPtr = &nativeAuth;
                    if (auth.Witnesses is { Count: > 0 } wits)
                    {
                        var pW = Marshal.AllocHGlobal(checked(wits.Count * sizeof(lp_id)));
                        allocs.Add(pW);
                        var witBuf = (lp_id*)pW;
                        for (int i = 0; i < wits.Count; i++)
                            witBuf[i] = wits[i].ToNative();
                        nativeAuth.witnesses = witBuf;
                        nativeAuth.nwitnesses = checked((uint)wits.Count);
                    }
                    nativeAuth.scoped = auth.Scoped ? 1 : 0;
                    nativeAuth.capabilities = auth.Capabilities;
                    nativeAuth.disposition = auth.Disposition;
                    nativeAuth.min_trust = auth.MinTrust;
                    nativeAuth.allow_write = auth.AllowWrite ? 1 : 0;
                }

                var nativeReq = new LpEngineMoldRequest
                {
                    out_path = AllocZ(request.OutPath),
                    model_name = AllocZ(request.ModelName),
                    authority = authPtr,
                    max_vocab = request.MaxVocab,
                    hidden_dim = request.HiddenDim,
                    n_layers = request.NLayers,
                    n_heads = request.NHeads,
                    f16_weights = request.F16Weights ? 1 : 0,
                    format = request.Format,
                    n_kv_heads = request.NKvHeads,
                    ffn_dim = request.FfnDim,
                    tied_embeddings = request.TiedEmbeddings ? 1 : 0,
                    recipe_json = AllocZ(request.RecipeJson),
                    recipe_id_prefix = AllocZ(request.RecipeIdPrefix),
                };

                LpEngineMoldResponse nativeOut = default;
                int rc = LaplaceEngineAbi.lp_engine_mold_checkpoint(_handle, &nativeReq, &nativeOut);
                return new EngineMoldResponse(
                    StatusCode: rc != 0 ? rc : nativeOut.status_code,
                    NVocab: nativeOut.n_vocab,
                    NEdges: nativeOut.n_edges,
                    HiddenDim: nativeOut.hidden_dim,
                    RawWeightBytesRetained: nativeOut.raw_weight_bytes_retained,
                    OutPath: LaplaceEngineAbi.ReadFixedUtf8(nativeOut.out_path, 512),
                    Error: LaplaceEngineAbi.ReadFixedUtf8(nativeOut.error, 256));
            }
            finally
            {
                foreach (var p in allocs)
                    Marshal.FreeHGlobal(p);
            }
        }
        finally
        {
            _disposeLock.ExitReadLock();
        }
    }

    public string Contrast(string witnesses, string? relation, string? target, string? subjects,
                           bool paths, EngineAuthorityScope? authority = null)
    {
        _disposeLock.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed || _handle == nint.Zero, this);
            return LaplaceEngineAbi.Contrast(_handle, witnesses, relation, target, subjects, paths, authority);
        }
        finally { _disposeLock.ExitReadLock(); }
    }

    public ClaimSubject[] ClaimSubjects(Hash128[] members, Hash128[] relations, Hash128[] excluded,
        int limit, int offset, CancellationToken cancellationToken)
    {
        _disposeLock.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed || _handle == nint.Zero, this);
            return LaplaceEngineAbi.ClaimSubjects(_handle, members, relations, excluded, limit, offset, cancellationToken);
        }
        finally { _disposeLock.ExitReadLock(); }
    }

    public NameKeys ResolveNameKeys(string query, bool discover)
    {
        _disposeLock.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed || _handle == nint.Zero, this);
            return LaplaceEngineAbi.ResolveNameKeys(query, discover);
        }
        finally { _disposeLock.ExitReadLock(); }
    }

    private T WithHandle<T>(Func<nint, T> read)
    {
        _disposeLock.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed || _handle == nint.Zero, this);
            return read(_handle);
        }
        finally { _disposeLock.ExitReadLock(); }
    }

    public EvidenceEdge[] Leaderboard(LeaderQuery query, string? snapshot, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.Leaderboard(h, query, snapshot, ct));

    public EvidenceEdge[] GraphWalk(WalkQuery query, string? snapshot, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.GraphWalk(h, query, snapshot, ct));

    public EvidenceEdge[] EntityWeb(WebQuery query, string? snapshot, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.EntityWeb(h, query, snapshot, ct));

    public PeerPage Cooccurrence(PeerQuery query, string? snapshot, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.Cooccurrence(h, query, snapshot, ct));

    public EntityProjection? ExploreEntity(EntityQuery query, string? snapshot, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.ExploreEntity(h, query, snapshot, ct));

    public EntityPath[] ReadPaths(Hash128[] ids, string? snapshot, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.ReadPaths(h, ids, snapshot, ct));

    public EvidenceLabel[] Realize(Hash128[] ids, string? snapshot, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.Realize(h, ids, snapshot, ct));

    public WriterEdition[] WriterEditionRead(string lineage, Guid? project, Hash128? witness,
        string? snapshot, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.WriterEditionRead(h, lineage, project, witness, snapshot, ct));

    public OccurrenceWeight[] Salience(Hash128[] ids, string? snapshot, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.Salience(h, ids, snapshot, ct));

    public DocumentRank[] Rerank(string query, IReadOnlyList<string> documents, int limit,
        string? snapshot, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.Rerank(h, query, documents, limit, snapshot, ct));

    public SubstrateInventory Inventory(CancellationToken ct) => WithHandle(h => LaplaceEngineAbi.Inventory(h, ct));

    public EngineHealth Health(CancellationToken ct) => WithHandle(h => LaplaceEngineAbi.Health(h, ct));

    public EvidenceEdge[] SourceRoster(Hash128 source, int limit, string? snapshot, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.SourceRoster(h, source, limit, snapshot, ct));

    public EngineWitnessShare[] WitnessAttributionBp(Hash128[] claims, string? snapshot, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.WitnessAttributionBp(h, claims, snapshot, ct));

    public NamedLeader[] BandLeaders(int[] bands, int perBand, string? language, string? snapshot, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.BandLeaders(h, bands, perBand, language, snapshot, ct));

    public LexicalSense[] LexicalSenses(Hash128 term, int limit, bool edition, string? snapshot, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.LexicalSenses(h, term, limit, edition, snapshot, ct));

    public RosterPlayer[] ChessPlayers(PlayerQuery query, string? snapshot, CancellationToken ct) =>
        WithHandle(h => LaplaceEngineAbi.ChessPlayers(h, query, snapshot, ct));

    public CodeFile[] CodeSymbols(Hash128[] files, bool includeText, Hash128 declaration,
        string? snapshot, CancellationToken ct)
    {
        _disposeLock.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed || _handle == nint.Zero, this);
            return LaplaceEngineAbi.CodeSymbols(_handle, files, includeText, declaration, snapshot, ct);
        }
        finally { _disposeLock.ExitReadLock(); }
    }

    public CodeHit[] CodeSearch(Hash128[] terms, string? filter, int limit, int offset, int previewBytes,
        string? snapshot, CancellationToken ct)
    {
        _disposeLock.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed || _handle == nint.Zero, this);
            return LaplaceEngineAbi.CodeSearch(_handle, terms, filter, limit, offset, previewBytes, snapshot, ct);
        }
        finally { _disposeLock.ExitReadLock(); }
    }

    public FieldEvidence[] ReadField(Hash128[] seeds, int? keep, int rounds, int nearest,
        string? language, string? snapshot, CancellationToken ct)
    {
        _disposeLock.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed || _handle == nint.Zero, this);
            return LaplaceEngineAbi.ReadField(_handle, seeds, keep, rounds, nearest, language, snapshot, ct);
        }
        finally { _disposeLock.ExitReadLock(); }
    }

    public NamePage Names(NameQuery query, CancellationToken cancellationToken)
    {
        _disposeLock.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed || _handle == nint.Zero, this);
            return LaplaceEngineAbi.Names(_handle, query, cancellationToken);
        }
        finally { _disposeLock.ExitReadLock(); }
    }

    public void Dispose()
    {
        _disposeLock.EnterWriteLock();
        try
        {
            if (_disposed) return;
            _disposed = true;
            if (_handle != nint.Zero)
            {
                LaplaceEngineAbi.lp_engine_free(_handle);
                _handle = nint.Zero;
            }
        }
        finally
        {
            _disposeLock.ExitWriteLock();
            _disposeLock.Dispose();
        }
    }
}
