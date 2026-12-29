using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Laplace.Native;

namespace Laplace.Engine.Core;

[StructLayout(LayoutKind.Sequential)]
public struct LpEnginePoolStatus
{
    public uint Capacity, Active, Waiting, Peak;
    public uint Interactive, Turn, Background, Chess;
    public ulong Leases, CacheHits, CacheMisses, PathHits, PathMisses;
    public ulong SalienceHits, RegistryHits, CacheBytes, CacheEntries, Evictions;
}

public interface IEnginePoolReader
{
    LpEnginePoolStatus PoolStatus();
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct LpEngineSubject
{
    public lp_id subject, claim, relation, target;
    public double confidence;
    public long matches;
    public byte* text;
    public nuint length;
    public short tier;
}

public sealed record ClaimSubject(Hash128 Subject, Hash128 Claim, Hash128 Relation, Hash128 Target,
    double Confidence, long Matches, short Tier, string Text);

public interface IClaimSubjectReader
{
    ClaimSubject[] ClaimSubjects(Hash128[] members, Hash128[] relations, Hash128[] excluded,
        int limit, int offset, CancellationToken cancellationToken);
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct LpEngineAuthorityScope
{
    public lp_id* witnesses;
    public uint nwitnesses;
    public int scoped;
    public uint capabilities;
    public int disposition;
    public double min_trust;
    public int allow_write;
    public int reserved;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct LpEngineChatMessage
{
    public byte* role;
    public byte* content;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct LpEngineTurnRequest
{
    public byte* firmware_path;
    public byte* model_name;
    public byte* prompt;
    public LpEngineChatMessage* messages;
    public uint nmessages;
    public byte* system_prompt;
    public byte* user;
    public byte* session;
    public int read_only;
    public int max_tokens;
    public double temperature;
    public byte** stop_sequences;
    public uint nstop_sequences;
    public long seed;
    public LpEngineAuthorityScope* authority;
    public lp_envelope* envelope;
    public byte* code_path;
    public byte* code_text;
    public nuint code_len;
    public byte* code_lang;
    public byte* verify_cmd;
    public int ooda_rounds;
    public int write_file;
}

[StructLayout(LayoutKind.Sequential)]
public struct LpEngineWitnessShare
{
    public lp_id witness;
    public double trust;
    public double fisher_info;
    public ulong games;
    public int share_bp;
    public int reserved;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct LpEngineTurnStep
{
    public int step;
    public int continuity;
    public lp_id entity_id;
    public double grounds;
    public double confidence;
    public fixed byte kind[16];
    public byte* text;
    public nuint text_len;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct LpEngineTurnResponse
{
    public int status_code;
    public int ooda_verified;
    public int ooda_unverified;
    public int ooda_rounds_run;
    public lp_id firmware_id;
    public lp_id program_id;
    public lp_id decision_id;
    public lp_id prompt_id;
    public lp_id response_id;
    public lp_id turn_id;
    public lp_id culprit_id;
    public double culprit_contrast;
    public double top_salience;
    public double mean_confidence;
    public lp_work_counters work;
    public byte* text;
    public nuint text_len;
    public byte* patched_code;
    public nuint patched_len;
    public fixed byte disposition[160];
    public fixed byte error[512];
    public LpEngineWitnessShare* shares;
    public uint nshares;
    public int ordinal;
    public int turns_before;
    public uint nsteps;
    public LpEngineTurnStep* steps;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct LpEngineChessRequest
{
    public byte* fen;
    public byte* variant;
    public LpEngineAuthorityScope* authority;
    public int max_depth;
    public int quiesce_depth;
    public ulong max_nodes;
    public ulong max_wall_us;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct LpEngineChessResponse
{
    public int status_code;
    public int score_cp;
    public int depth_reached;
    public int syzygy_wdl;
    public int from_syzygy;
    public int reserved;
    public ulong nodes_searched;
    public ulong wall_us;
    public ulong db_probes;
    public lp_id position_id;
    public lp_id move_id;
    public lp_id next_position_id;
    public lp_id claim_id;
    public fixed byte best_uci[8];
    public fixed byte best_san[16];
    public fixed byte source[24];
    public fixed byte error[256];
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct LpEngineChessRequestV2
{
    public LpEngineChessRequest request;
    public double temperature;
    public long seed;
    public byte** uci_moves;
    public uint nuci_moves;
    public int* cancel_flag;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct LpEngineChessResponseV2
{
    public LpEngineChessResponse response;
    public uint npv;
    public fixed byte pv[32 * 8];
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct LpEngineMoldRequest
{
    public byte* out_path;
    public byte* model_name;
    public LpEngineAuthorityScope* authority;
    public uint max_vocab;
    public uint hidden_dim;
    public uint n_layers;
    public uint n_heads;
    public int f16_weights;
    public int format;
    public uint n_kv_heads;
    public uint ffn_dim;
    public int tied_embeddings;
    public int reserved;
    public byte* recipe_json;
    public byte* recipe_id_prefix;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct LpEngineMoldResponse
{
    public int status_code;
    public uint n_vocab;
    public uint n_edges;
    public uint hidden_dim;
    public ulong raw_weight_bytes_retained;
    public fixed byte out_path[512];
    public fixed byte error[256];
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct LpEngineConfig
{
    public byte* config_path;
    public byte* profile;
    public byte* conninfo;
    public byte* tier0_path;
    public byte* flags_path;
    public byte* highway_path;
    public byte* chess_path;
    public byte* recipes_path;
    public byte* grammars_path;
    public byte* firmware_path;
    public byte* chess_firmware_path;
    public byte* manifest_path;
    public byte* ucd_path;
    public byte* syzygy_path;
    public byte* data_path;
    public byte* work_path;
    public int threads;
    public int abi_trace;
}

public static unsafe partial class LaplaceEngineAbi
{
    public const string LibraryName = "laplace_engine_abi";

    private static readonly Lazy<nint> Handle = new(LoadLibrary, LazyThreadSafetyMode.ExecutionAndPublication);

    private static delegate* unmanaged[Cdecl]<byte*, byte*, nuint, nint> _init;
    private static delegate* unmanaged[Cdecl]<LpEngineConfig*, byte*, nuint, nint> _initConfig;
    private static delegate* unmanaged[Cdecl]<nint, LpEngineTurnRequest*, LpEngineTurnResponse*, int> _turn;
    private static delegate* unmanaged[Cdecl]<LpEngineTurnResponse*, void> _turnResponseFree;
    private static delegate* unmanaged[Cdecl]<nint, LpEngineChessRequest*, LpEngineChessResponse*, int> _chessPlay;
    private static delegate* unmanaged[Cdecl]<nint, LpEngineMoldRequest*, LpEngineMoldResponse*, int> _moldCheckpoint;
    private static delegate* unmanaged[Cdecl]<nint, void> _free;

    public static bool SupportsInitConfig
    {
        get
        {
            EnsureLoaded();
            return _initConfig != null;
        }
    }

    private static nint EnsureLoaded() => Handle.Value;

    // On Windows HMODULE is the image base. Match the bound handle, even
    // when another copy of the library is present on the search path.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static string LoadedWindowsImageSha256()
    {
        var image = EnsureLoaded();
        using var worker = System.Diagnostics.Process.GetCurrentProcess();
        foreach (System.Diagnostics.ProcessModule module in worker.Modules)
        {
            if (module.BaseAddress != image) continue;
            using var stream = File.OpenRead(module.FileName);
            return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
        }
        throw new InvalidOperationException("The bound Engine module is absent from the worker module list.");
    }

    private static nint LoadLibrary()
    {
        EnsureNativeSearchEnvironment();
        var fileName = OperatingSystem.IsWindows() ? "laplace_engine_abi.dll" : "liblaplace_engine_abi.so";
        var candidates = new List<string>();
        var baseDir = AppContext.BaseDirectory;
        if (!string.IsNullOrWhiteSpace(baseDir))
            candidates.Add(Path.Combine(baseDir, fileName));

        var activeRelease = LaplaceConfiguration.TryGetActiveJson()?.Release;
        if (!string.IsNullOrWhiteSpace(activeRelease))
            candidates.Add(Path.Combine(activeRelease, OperatingSystem.IsWindows() ? "bin" : "lib", fileName));

        var envPkg = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_ENGINE_PACKAGE");
        if (!string.IsNullOrWhiteSpace(envPkg))
            candidates.Add(Path.Combine(envPkg, OperatingSystem.IsWindows() ? "bin" : "lib", fileName));

        var envBuild = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_ENGINE_BUILD");
        if (!string.IsNullOrWhiteSpace(envBuild))
            candidates.Add(Path.Combine(envBuild, fileName));

        if (LaplaceInstall.TryFindRepoRoot(out var repoRoot))
        {
            var lockFile = Path.GetFullPath(Path.Combine(repoRoot, "..", "Laplace-Operations", "components.lock.tsv"));
            var packagesRoot = Path.Combine(
                LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_BUILD") ?? (OperatingSystem.IsWindows() ? @"D:\Libraries\build\Laplace" : Path.GetFullPath(Path.Combine(repoRoot, "..", "build"))),
                "packages", "laplace-engine");
            if (File.Exists(lockFile) && Directory.Exists(packagesRoot))
            {
                var match = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(lockFile), @"(?m)^engine\tLaplace-Engine\t([0-9a-f]+)");
                if (match.Success)
                {
                    foreach (var dir in Directory.GetDirectories(packagesRoot, match.Groups[1].Value + "-*"))
                        candidates.Add(Path.Combine(dir, OperatingSystem.IsWindows() ? "bin" : "lib", fileName));
                }
            }
        }

        nint handle = IntPtr.Zero;
        if (NativeLibrary.TryLoad(LibraryName, typeof(LaplaceEngineAbi).Assembly, null, out var direct))
        {
            handle = direct;
        }
        else
        {
            foreach (var path in candidates.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (NativeLibrary.TryLoad(path, out handle))
                    break;
            }
        }

        if (handle == IntPtr.Zero)
            throw new DllNotFoundException($"Unable to load {fileName}. Checked: {string.Join("; ", candidates)}");

        _init = (delegate* unmanaged[Cdecl]<byte*, byte*, nuint, nint>)NativeLibrary.GetExport(handle, "lp_engine_init");
        if (NativeLibrary.TryGetExport(handle, "lp_engine_init_config", out var initCfgAddr))
            _initConfig = (delegate* unmanaged[Cdecl]<LpEngineConfig*, byte*, nuint, nint>)initCfgAddr;
        _turn = (delegate* unmanaged[Cdecl]<nint, LpEngineTurnRequest*, LpEngineTurnResponse*, int>)NativeLibrary.GetExport(handle, "lp_engine_turn");
        _turnResponseFree = (delegate* unmanaged[Cdecl]<LpEngineTurnResponse*, void>)NativeLibrary.GetExport(handle, "lp_engine_turn_response_free");
        _chessPlay = (delegate* unmanaged[Cdecl]<nint, LpEngineChessRequest*, LpEngineChessResponse*, int>)NativeLibrary.GetExport(handle, "lp_engine_chess_play");
        _moldCheckpoint = (delegate* unmanaged[Cdecl]<nint, LpEngineMoldRequest*, LpEngineMoldResponse*, int>)NativeLibrary.GetExport(handle, "lp_engine_mold_checkpoint");
        _free = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(handle, "lp_engine_free");
        return handle;
    }

    private static void EnsureNativeSearchEnvironment()
    {
        if (!OperatingSystem.IsWindows()) return;
        var extra = new List<string>();
        if (!string.IsNullOrWhiteSpace(AppContext.BaseDirectory))
            extra.Add(AppContext.BaseDirectory);
        foreach (var dir in new[]
        {
            @"C:\Program Files (x86)\Intel\oneAPI\mkl\latest\bin",
            @"C:\Program Files (x86)\Intel\oneAPI\tbb\latest\bin",
            @"C:\Program Files (x86)\Intel\oneAPI\compiler\latest\bin",
        })
        {
            if (Directory.Exists(dir)) extra.Add(dir);
        }
        var pgDir = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_PG_DIR");
        if (!string.IsNullOrWhiteSpace(pgDir))
        {
            var pgBin = Path.Combine(pgDir, "bin");
            if (Directory.Exists(pgBin)) extra.Add(pgBin);
        }
        var activeRelease = LaplaceConfiguration.TryGetActiveJson()?.Release;
        if (!string.IsNullOrWhiteSpace(activeRelease))
        {
            var relBin = Path.Combine(activeRelease, "bin");
            if (Directory.Exists(relBin)) extra.Add(relBin);
        }
        var current = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var missing = extra.Where(d => current.IndexOf(d, StringComparison.OrdinalIgnoreCase) < 0).ToArray();
        if (missing.Length > 0)
            Environment.SetEnvironmentVariable("PATH", string.Join(Path.PathSeparator, missing) + Path.PathSeparator + current);
    }

    public static nint lp_engine_init(byte* conninfo, byte* err, nuint err_cap)
    {
        EnsureLoaded();
        return _init(conninfo, err, err_cap);
    }

    public static nint lp_engine_init_config(LpEngineConfig* cfg, byte* err, nuint err_cap)
    {
        EnsureLoaded();
        if (_initConfig == null)
            throw new EntryPointNotFoundException("lp_engine_init_config is not exported by the loaded laplace_engine_abi library.");
        return _initConfig(cfg, err, err_cap);
    }

    public static int lp_engine_turn(nint h, LpEngineTurnRequest* req, LpEngineTurnResponse* @out)
    {
        EnsureLoaded();
        return _turn(h, req, @out);
    }

    internal static LpEnginePoolStatus PoolStatus(nint handle)
    {
        EnsureLoaded();
        var inspect = (delegate* unmanaged[Cdecl]<nint, LpEnginePoolStatus*, int>)
            NativeLibrary.GetExport(Handle.Value, "lp_engine_pool_status");
        LpEnginePoolStatus status = default;
        if (inspect(handle, &status) != 0)
            throw new InvalidOperationException("Engine pool status unavailable.");
        return status;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeDiagnostics
    {
        public byte* receipt;
        public nuint receiptBytes;
        public byte* trace;
        public nuint traceBytes;
    }

    internal static int Turn(nint handle, LpEngineTurnRequest* request,
        LpEngineTurnResponse* response, CancellationToken ct, bool capture, out EngineTurnDiagnostics? diagnostics)
    {
        diagnostics = null;
        if (capture)
        {
            ct.ThrowIfCancellationRequested();
            EnsureLoaded();
            var read = (delegate* unmanaged[Cdecl]<nint, LpEngineTurnRequest*, LpEngineTurnResponse*,
                delegate* unmanaged[Cdecl]<nint, int>, nint, NativeDiagnostics*, int>)
                NativeLibrary.GetExport(Handle.Value, "lp_engine_turn_diagnostics");
            var release = (delegate* unmanaged[Cdecl]<NativeDiagnostics*, void>)
                NativeLibrary.GetExport(Handle.Value, "lp_engine_diagnostics_free");
            var guard = GCHandle.Alloc(ct);
            NativeDiagnostics channels = default;
            try
            {
                int status = read(handle, request, response, &IsCancelled, GCHandle.ToIntPtr(guard), &channels);
                if (status != 0) ct.ThrowIfCancellationRequested();
                else diagnostics = new EngineTurnDiagnostics(
                    Encoding.UTF8.GetString(channels.receipt, checked((int)channels.receiptBytes)),
                    Encoding.UTF8.GetString(channels.trace, checked((int)channels.traceBytes)));
                return status;
            }
            finally
            {
                release(&channels);
                guard.Free();
            }
        }
        if (!ct.CanBeCanceled) return lp_engine_turn(handle, request, response);
        ct.ThrowIfCancellationRequested();
        EnsureLoaded();
        var invoke = (delegate* unmanaged[Cdecl]<nint, LpEngineTurnRequest*, LpEngineTurnResponse*,
            delegate* unmanaged[Cdecl]<nint, int>, nint, int>)
            NativeLibrary.GetExport(Handle.Value, "lp_engine_turn_cancelable");
        var token = GCHandle.Alloc(ct);
        try
        {
            int rc = invoke(handle, request, response, &IsCancelled, GCHandle.ToIntPtr(token));
            if (rc != 0) ct.ThrowIfCancellationRequested();
            return rc;
        }
        finally { token.Free(); }
    }

    public static void lp_engine_turn_response_free(LpEngineTurnResponse* @out)
    {
        EnsureLoaded();
        _turnResponseFree(@out);
    }

    public static int lp_engine_chess_play(nint h, LpEngineChessRequest* req, LpEngineChessResponse* @out)
    {
        EnsureLoaded();
        return _chessPlay(h, req, @out);
    }

    internal static void ChessPrepare(nint handle, string fen, string? variant, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(fen);
        var prepare = (delegate* unmanaged[Cdecl]<nint, byte*, byte*, delegate* unmanaged[Cdecl]<nint, int>, nint, byte*, nuint, int>)
            NativeLibrary.GetExport(EnsureLoaded(), "lp_engine_chess_prepare");
        var token = GCHandle.Alloc(ct);
        try
        {
            byte* error = stackalloc byte[512];
            fixed (byte* position = Encoding.UTF8.GetBytes(fen + '\0'))
            fixed (byte* law = variant is null ? null : Encoding.UTF8.GetBytes(variant + '\0'))
            {
                int rc = prepare(handle, position, law, &IsCancelled, GCHandle.ToIntPtr(token), error, 512);
                ct.ThrowIfCancellationRequested();
                if (rc != 0) throw new IOException(ReadFixedUtf8(error, 512));
            }
        }
        finally { token.Free(); }
    }

    private sealed class ProgressSink(Action<EngineChessIteration> publish)
    {
        internal readonly Action<EngineChessIteration> Publish = publish;
        internal Exception? Failure;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void CompletedDepth(nint state, int depth, int score, ulong nodes, ulong wallUs, ulong probes,
        byte* line, uint length)
    {
        var sink = (ProgressSink)GCHandle.FromIntPtr(state).Target!;
        try
        {
            if (length > 32) throw new InvalidDataException("Invalid native PV length.");
            var pv = new string[length];
            for (int i = 0; i < pv.Length; i++) pv[i] = ReadFixedUtf8(line + i * 8, 8);
            sink.Publish(new(depth, score, nodes, wallUs, probes, pv));
        }
        catch (Exception ex) { sink.Failure ??= ex; }
    }

    internal static int ChessPlay(nint handle, LpEngineChessRequestV2* request, LpEngineChessResponseV2* response,
        Action<EngineChessIteration>? completed = null)
    {
        EnsureLoaded();
        if (completed is not null)
        {
            var analyse = (delegate* unmanaged[Cdecl]<nint, LpEngineChessRequestV2*, LpEngineChessResponseV2*,
                delegate* unmanaged[Cdecl]<nint, int, int, ulong, ulong, ulong, byte*, uint, void>, nint, int>)
                NativeLibrary.GetExport(Handle.Value, "lp_engine_chess_analyse");
            var sink = new ProgressSink(completed);
            var state = GCHandle.Alloc(sink);
            try
            {
                int rc = analyse(handle, request, response, &CompletedDepth, GCHandle.ToIntPtr(state));
                if (sink.Failure is { } error) throw new IOException("Chess progress delivery failed.", error);
                return rc;
            }
            finally { state.Free(); }
        }
        var play = (delegate* unmanaged[Cdecl]<nint, LpEngineChessRequestV2*, LpEngineChessResponseV2*, int>)
            NativeLibrary.GetExport(Handle.Value, "lp_engine_chess_play_v2");
        return play(handle, request, response);
    }

    public static int ChessTrajectoryCap()
    {
        EnsureLoaded();
        var read = (delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(Handle.Value, "lp_engine_chess_trajectory_cap");
        int cap = read();
        return cap > 0 ? cap : throw new InvalidOperationException("Chess firmware must supply a positive trajectory cap.");
    }

    public static int lp_engine_mold_checkpoint(nint h, LpEngineMoldRequest* req, LpEngineMoldResponse* @out)
    {
        EnsureLoaded();
        return _moldCheckpoint(h, req, @out);
    }

    internal static string Contrast(nint handle, string witnesses, string? relation, string? target,
                                    string? subjects, bool paths, EngineAuthorityScope? authority)
    {
        EnsureLoaded();
        var compare = (delegate* unmanaged[Cdecl]<nint, byte*, byte*, byte*, byte*, int,
            LpEngineAuthorityScope*, byte**, byte*, nuint, int>)NativeLibrary.GetExport(Handle.Value, "lp_engine_contrast");
        var release = (delegate* unmanaged[Cdecl]<byte*, void>)NativeLibrary.GetExport(Handle.Value, "lp_engine_contrast_free");
        static byte[]? Utf8(string? s)
        {
            if (s?.Contains('\0') == true) throw new ArgumentException("NUL in contrast input.");
            return s is null ? null : Encoding.UTF8.GetBytes(s + '\0');
        }
        byte* json = null;
        byte* error = stackalloc byte[512];
        var allowed = authority?.Witnesses?.Select(id => id.ToNative()).ToArray();
        fixed (lp_id* ids = allowed)
        fixed (byte* w = Utf8(witnesses), r = Utf8(relation), o = Utf8(target), s = Utf8(subjects))
        {
            var auth = new LpEngineAuthorityScope();
            if (authority is not null)
            {
                auth.witnesses = ids;
                auth.nwitnesses = (uint)(allowed?.Length ?? 0);
                auth.scoped = authority.Scoped ? 1 : 0;
                auth.capabilities = authority.Capabilities;
                auth.disposition = authority.Disposition;
                auth.min_trust = authority.MinTrust;
            }
            try
            {
                int rc = compare(handle, w, r, o, s, paths ? 1 : 0, authority is null ? null : &auth, &json, error, 512);
                if (rc != 0) throw new InvalidOperationException(ReadFixedUtf8(error, 512));
                return Marshal.PtrToStringUTF8((nint)json) ?? throw new InvalidOperationException("Missing contrast receipt.");
            }
            finally
            {
                if (json != null) release(json);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsCancelled(nint context) =>
        GCHandle.FromIntPtr(context).Target is CancellationToken { IsCancellationRequested: true } ? 1 : 0;

    internal static ClaimSubject[] ClaimSubjects(nint handle, Hash128[] members, Hash128[] relations,
        Hash128[] excluded, int limit, int offset, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        EnsureLoaded();
        var select = (delegate* unmanaged[Cdecl]<nint, lp_id*, int, lp_id*, int, lp_id*, int,
            int, int, LpEngineAuthorityScope*, delegate* unmanaged[Cdecl]<nint, int>, nint,
            LpEngineSubject**, int*, byte*, nuint, int>)NativeLibrary.GetExport(Handle.Value, "lp_engine_claim_subjects");
        var release = (delegate* unmanaged[Cdecl]<LpEngineSubject*, int, void>)
            NativeLibrary.GetExport(Handle.Value, "lp_engine_claim_subjects_free");
        LpEngineSubject* page = null;
        int count = 0;
        byte* error = stackalloc byte[512];
        var token = GCHandle.Alloc(ct);
        try
        {
            fixed (lp_id* m = Array.ConvertAll(members, id => id.ToNative()))
            fixed (lp_id* r = Array.ConvertAll(relations, id => id.ToNative()))
            fixed (lp_id* x = Array.ConvertAll(excluded, id => id.ToNative()))
            {
                int rc = select(handle, m, members.Length, r, relations.Length, x, excluded.Length,
                    limit, offset, null, &IsCancelled, GCHandle.ToIntPtr(token), &page, &count, error, 512);
                ct.ThrowIfCancellationRequested();
                if (rc != 0) throw new IOException(ReadFixedUtf8(error, 512));
            }
            if (count < 0 || count > limit || (count > 0 && page == null))
                throw new InvalidDataException("Invalid subject page.");
            var result = new ClaimSubject[count];
            for (int i = 0; i < count; i++)
            {
                ref readonly var p = ref page[i];
                if (p.text == null) throw new InvalidDataException("Missing subject text.");
                result[i] = new(Hash128.FromNative(p.subject), Hash128.FromNative(p.claim),
                    Hash128.FromNative(p.relation), Hash128.FromNative(p.target), p.confidence,
                    p.matches, p.tier, Encoding.UTF8.GetString(p.text, checked((int)p.length)));
            }
            return result;
        }
        finally
        {
            token.Free();
            if (page != null) release(page, count);
        }
    }

    public static void lp_engine_free(nint h)
    {
        EnsureLoaded();
        _free(h);
    }

    internal static string ReadFixedUtf8(byte* buf, int cap)
    {
        if (buf == null || cap <= 0) return string.Empty;
        int len = 0;
        while (len < cap && buf[len] != 0) len++;
        return Encoding.UTF8.GetString(buf, len);
    }
}

public sealed record EngineAuthorityScope(
    IReadOnlyList<Hash128>? Witnesses = null,
    bool Scoped = false,
    uint Capabilities = 0,
    int Disposition = 0,
    double MinTrust = 0.0,
    bool AllowWrite = false);

public sealed record EngineChatMessage(string Role, string Content);

public sealed record EngineTurnRequest(
    string? FirmwarePath = null,
    string? ModelName = null,
    string? Prompt = null,
    IReadOnlyList<EngineChatMessage>? Messages = null,
    string? SystemPrompt = null,
    string? User = null,
    string? Session = null,
    bool ReadOnly = false,
    int MaxTokens = 0,
    double Temperature = -1.0,
    IReadOnlyList<string>? StopSequences = null,
    long Seed = -1,
    EngineAuthorityScope? Authority = null,
    lp_envelope? Envelope = null,
    string? CodePath = null,
    string? CodeText = null,
    string? CodeLang = null,
    string? VerifyCommand = null,
    int OodaRounds = 0,
    bool WriteFile = false)
{
    public bool IncludeDiagnostics { get; init; }
}

public sealed record EngineTurnDiagnostics(string Receipt, string Trace);

public sealed record EngineWitnessShare(
    Hash128 Witness,
    double Trust,
    double FisherInfo,
    ulong Games,
    int ShareBasisPoints);

public sealed record EngineTurnStep(
    int Step,
    string Kind,
    Hash128 EntityId,
    string Text,
    double Grounds,
    int Continuity,
    double Confidence);

public sealed record EngineTurnResponse(
    int StatusCode,
    bool OodaVerified,
    bool OodaUnverified,
    int OodaRoundsRun,
    Hash128 FirmwareId,
    Hash128 ProgramId,
    Hash128 DecisionId,
    Hash128 PromptId,
    Hash128 ResponseId,
    Hash128 TurnId,
    Hash128 CulpritId,
    double CulpritContrast,
    double TopSalience,
    double MeanConfidence,
    lp_work_counters Work,
    string Text,
    string? PatchedCode,
    string Disposition,
    string Error,
    IReadOnlyList<EngineWitnessShare> Shares,
    int Ordinal = 1,
    int TurnsBefore = 0,
    IReadOnlyList<EngineTurnStep>? Steps = null)
{
    public EngineTurnDiagnostics? Diagnostics { get; init; }
}

public sealed record EngineChessIteration(int Depth, int ScoreCp, ulong Nodes, ulong WallUs, ulong Probes, string[] Pv);

public sealed record EngineChessRequest(
    string Fen,
    string? Variant = null,
    EngineAuthorityScope? Authority = null,
    int MaxDepth = 0,
    int QuiesceDepth = 0,
    ulong MaxNodes = 0,
    ulong MaxWallUs = 0,
    double Temperature = 0,
    long Seed = 0,
    IReadOnlyList<string>? UciMoves = null,
    CancellationToken CancellationToken = default,
    bool ReadSubstrate = true,
    Action<EngineChessIteration>? Completed = null);

public sealed record EngineChessResponse(
    int StatusCode,
    int ScoreCp,
    int DepthReached,
    int SyzygyWdl,
    bool FromSyzygy,
    ulong NodesSearched,
    ulong WallUs,
    ulong DbProbes,
    Hash128 PositionId,
    Hash128 MoveId,
    Hash128 NextPositionId,
    Hash128 ClaimId,
    string BestUci,
    string BestSan,
    string Source,
    string Error)
{
    public IReadOnlyList<string> PrincipalVariation { get; init; } = [];
}

public sealed record EngineMoldRequest(
    string OutPath,
    string? ModelName = null,
    EngineAuthorityScope? Authority = null,
    uint MaxVocab = 1024,
    uint HiddenDim = 64,
    uint NLayers = 4,
    uint NHeads = 4,
    bool F16Weights = false,
    int Format = 0,
    uint NKvHeads = 0,
    uint FfnDim = 0,
    bool TiedEmbeddings = false,
    string? RecipeJson = null,
    string? RecipeIdPrefix = null);

public sealed record EngineMoldResponse(
    int StatusCode,
    uint NVocab,
    uint NEdges,
    uint HiddenDim,
    ulong RawWeightBytesRetained,
    string OutPath,
    string Error);

public interface ILaplaceEngineRuntime : IDisposable
{
    EngineTurnResponse Turn(EngineTurnRequest request);
    Task<EngineTurnResponse> TurnAsync(EngineTurnRequest request, CancellationToken ct = default);
    EngineChessResponse ChessPlay(EngineChessRequest request);
    EngineMoldResponse MoldCheckpoint(EngineMoldRequest request);
}

