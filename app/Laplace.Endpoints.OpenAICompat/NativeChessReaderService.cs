using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Laplace.Engine.Core;

namespace Laplace.Endpoints.OpenAICompat;

/// <summary>
/// Thin pooled proxy to the native C <c>lpm</c> HTTP reader for chess database, opening,
/// tablebase, and multi-plane audit queries. Uses an external loopback service when configured
/// (<c>LAPLACE_MODULAR_HTTP_ENDPOINT</c>) or manages a lazy pool of up to 4 local <c>lpm serve</c>
/// workers wired to this host's verified database connection and shared mmapped ROM caches
/// (<c>tier0.bin</c>, <c>tier0.flags</c>, <c>tier0.highway</c>, <c>tier0.chess</c>, Syzygy).
/// </summary>
internal sealed class NativeChessReaderService : IDisposable
{
    private const int MaxWorkers = 4;
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private sealed class WorkerSlot : IDisposable
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public Process? Process;
        public volatile JsonObject? Identity;
        public Uri? Origin;
        public string Token = "";

        public bool IsWarm => Process is { HasExited: false } && Origin is not null;

        public void Stop()
        {
            Identity = null;
            Origin = null;
            Token = "";
            if (Process is null) return;
            try { if (!Process.HasExited) Process.Kill(entireProcessTree: true); } catch { }
            try { Process.Dispose(); } catch { }
            Process = null;
        }

        public void Dispose()
        {
            Stop();
            Gate.Dispose();
        }
    }

    private readonly WorkerSlot[] _workers = Enumerable.Range(0, MaxWorkers).Select(_ => new WorkerSlot()).ToArray();
    private readonly HttpClient _http = CreateReaderClient();
    private readonly ILogger<NativeChessReaderService> _logger;
    private int _nextOverflowSlot;
    private bool _disposed;

    public NativeChessReaderService(ILogger<NativeChessReaderService> logger) => _logger = logger;

    // Report only directly owned children. Never publish process arguments,
    // connection strings, loopback tokens or installation paths.
    internal JsonArray ActiveReaders()
    {
        var readers = new JsonArray();
        foreach (var slot in _workers)
        {
            var identity = slot.Identity;
            if (identity is not null) readers.Add(identity.DeepClone());
        }
        return readers;
    }

    // Every read follows the request lifetime. Closing the HTTP connection
    // lets the native reader cancel and drain its own PostgreSQL command.
    internal static HttpClient CreateReaderClient() => new() { Timeout = Timeout.InfiniteTimeSpan };

    public async Task<JsonElement> ReadAsync(string path, object? body, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (TryGetExternalEndpoint() is { } external)
        {
            var extToken = ReadExternalToken()
                ?? throw new SubstrateUnavailableException("The external native reader token is unavailable.");
            return await SendRequestAsync(external, extToken, path, body, null, ct).ConfigureAwait(false);
        }

        // Prefer an idle warm worker (already holding the opening-book cache), then an unstarted slot,
        // and only wait on a busy worker if all MaxWorkers are simultaneously active.
        WorkerSlot? slot = null;
        for (int i = 0; i < _workers.Length; i++)
        {
            if (_workers[i].IsWarm && _workers[i].Gate.Wait(0))
            {
                slot = _workers[i];
                break;
            }
        }
        if (slot is null)
        {
            for (int i = 0; i < _workers.Length; i++)
            {
                if (_workers[i].Gate.Wait(0))
                {
                    slot = _workers[i];
                    break;
                }
            }
        }
        if (slot is null)
        {
            int idx = (Interlocked.Increment(ref _nextOverflowSlot) & int.MaxValue) % _workers.Length;
            slot = _workers[idx];
            await slot.Gate.WaitAsync(ct).ConfigureAwait(false);
        }

        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await EnsureWorkerStartedAsync(slot, ct).ConfigureAwait(false);
            return await SendRequestAsync(slot.Origin!, slot.Token, path, body, slot, ct).ConfigureAwait(false);
        }
        finally
        {
            slot.Gate.Release();
        }
    }

    private async Task<JsonElement> SendRequestAsync(
        Uri origin, string bearerToken, string path, object? body,
        WorkerSlot? localSlot, CancellationToken callerToken)
    {
        try
        {
            using var req = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, new Uri(origin, path));
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
            if (body is not null)
                req.Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req, callerToken).ConfigureAwait(false);
            var text = await resp.Content.ReadAsStringAsync(callerToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("Native chess reader {Path} returned HTTP {Status}", path, (int)resp.StatusCode);
                throw new SubstrateUnavailableException("The native chess reader could not complete this read.");
            }
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
        {
            // Keep the worker alive to send cancellation and drain the result.
            throw;
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogWarning(ex, "Native chess reader timed out on {Path}", path);
            localSlot?.Stop();
            throw new SubstrateUnavailableException("The native chess reader timed out on this query.", ex);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Native chess reader transport failed on {Path}", path);
            localSlot?.Stop();
            throw new SubstrateUnavailableException("The native chess reader is reconnecting. Retry the request.", ex);
        }
    }

    private static Uri? TryGetExternalEndpoint()
    {
        var raw = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_MODULAR_HTTP_ENDPOINT")
            ?? LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_NATIVE_READER_URL");
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp || !uri.IsLoopback)
            throw new SubstrateUnavailableException("LAPLACE_MODULAR_HTTP_ENDPOINT must be a loopback http URL.");
        return uri;
    }

    private static string? ReadExternalToken()
    {
        var direct = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_MODULAR_MCP_TOKEN")
            ?? LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_MCP_TOKEN");
        if (!string.IsNullOrWhiteSpace(direct) && direct.Trim().Length >= 32)
            return direct.Trim();

        foreach (var candidate in new[]
        {
            LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_MODULAR_MCP_TOKEN_FILE"),
            LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_MCP_TOKEN_FILE"),
            "/etc/laplace/secrets/modular-mcp.env",
        })
        {
            var token = LaplaceConfiguration.TryReadTokenFile(candidate, "LAPLACE_MCP_TOKEN");
            if (!string.IsNullOrWhiteSpace(token) && token.Length >= 32)
                return token;
        }
        return null;
    }

    private async Task EnsureWorkerStartedAsync(WorkerSlot slot, CancellationToken ct)
    {
        if (slot.IsWarm) return;
        slot.Stop();

        var lpmExe = ResolveLpmBinary()
            ?? throw new SubstrateUnavailableException("The installed native reader (lpm) is unavailable.");
        var releaseRoot = Path.GetDirectoryName(Path.GetDirectoryName(lpmExe));

        var tier0 = ResolveAsset("LAPLACE_TIER0", "tier0.bin", releaseRoot);
        var flags = ResolveAsset("LAPLACE_FLAGS", "tier0.flags", releaseRoot);
        var highway = ResolveAsset("LAPLACE_HIGHWAY", "highway.bin", releaseRoot, altName: "tier0.highway");
        var chess = ResolveAsset("LAPLACE_CHESS", "tier0.chess", releaseRoot);
        if (tier0 is null || flags is null || highway is null || chess is null)
        {
            var missing = new List<string>();
            if (tier0 is null) missing.Add("tier0");
            if (flags is null) missing.Add("flags");
            if (highway is null) missing.Add("highway");
            if (chess is null) missing.Add("chess");
            throw new SubstrateUnavailableException(
                $"The installed native reader or perf-cache is unavailable. ({string.Join(", ", missing)})");
        }

        var port = PickLoopbackPort();
        var secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var connInfo = LaplaceEngineRuntime.ResolveLibpqConnInfo();

        var psi = new ProcessStartInfo(lpmExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        var activeJson = LaplaceConfiguration.TryGetActiveJson();
        if (activeJson is not null && string.Equals(activeJson.Source, "cli", StringComparison.Ordinal))
        {
            psi.ArgumentList.Add("--config");
            psi.ArgumentList.Add(activeJson.ConfigPath);
            if (!string.IsNullOrWhiteSpace(activeJson.Profile))
            {
                psi.ArgumentList.Add("--profile");
                psi.ArgumentList.Add(activeJson.Profile);
            }
        }
        if (!string.IsNullOrWhiteSpace(connInfo))
        {
            psi.ArgumentList.Add("-d");
            psi.ArgumentList.Add(connInfo);
        }
        psi.ArgumentList.Add("serve");
        psi.ArgumentList.Add("--host");
        psi.ArgumentList.Add("127.0.0.1");
        psi.ArgumentList.Add("--port");
        psi.ArgumentList.Add(port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        psi.Environment["LAPLACE_MCP_TOKEN"] = secret;
        psi.Environment["LAPLACE_TIER0"] = tier0;
        psi.Environment["LAPLACE_FLAGS"] = flags;
        psi.Environment["LAPLACE_HIGHWAY"] = highway;
        psi.Environment["LAPLACE_CHESS"] = chess;

        if (ResolveDir("LAPLACE_MANIFEST", "manifest", releaseRoot) is { } manifest)
            psi.Environment["LAPLACE_MANIFEST"] = manifest;
        if (ResolveDir("LAPLACE_RECIPES", "recipes", releaseRoot) is { } recipes)
            psi.Environment["LAPLACE_RECIPES"] = recipes;
        if (ResolveDir("LAPLACE_FIRMWARE", "firmware", releaseRoot) is { } firmware)
            psi.Environment["LAPLACE_FIRMWARE"] = firmware;
        if (ResolveDir("LAPLACE_GRAMMARS", "grammars", releaseRoot) is { } grammars)
            psi.Environment["LAPLACE_GRAMMARS"] = grammars;
        if (LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_DATA") is { Length: > 0 } dataDir
            && Directory.Exists(dataDir.Trim()))
        {
            var fullData = Path.GetFullPath(dataDir.Trim());
            psi.Environment["LAPLACE_DATA"] = fullData;
            var defaultSyzygy = Path.Combine(fullData, "Games", "Chess", "syzygy");
            if (Directory.Exists(defaultSyzygy))
                psi.Environment["LAPLACE_SYZYGY"] = defaultSyzygy;
        }
        if (LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_SYZYGY") is { Length: > 0 } syzygyDir
            && Directory.Exists(syzygyDir.Trim()))
            psi.Environment["LAPLACE_SYZYGY"] = Path.GetFullPath(syzygyDir.Trim());

        using var image = File.OpenRead(lpmExe);
        var executableHash = Convert.ToHexStringLower(SHA256.HashData(image));
        var proc = Process.Start(psi)
            ?? throw new SubstrateUnavailableException("The installed native reader (lpm) could not be started.");
        slot.Process = proc;
        try
        {
            slot.Identity = new JsonObject
            {
                ["pid"] = proc.Id, ["parent_pid"] = Environment.ProcessId,
                ["started_utc"] = proc.StartTime.ToUniversalTime().ToString("O"),
                ["executable_sha256"] = executableHash,
                ["release"] = Path.GetFileName(releaseRoot),
            };
            proc.OutputDataReceived += (_, _) => { };
            proc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _logger.LogDebug("lpm: {Line}", e.Data); };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            var origin = new Uri($"http://127.0.0.1:{port}");
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline)
            {
                if (proc.HasExited)
                {
                    var code = proc.ExitCode;
                    throw new SubstrateUnavailableException($"The native chess reader exited during startup (code {code}).");
                }
                try
                {
                    using var check = await _http.GetAsync(new Uri(origin, "/health"), ct).ConfigureAwait(false);
                    if (check.IsSuccessStatusCode)
                    {
                        slot.Origin = origin;
                        slot.Token = secret;
                        return;
                    }
                }
                catch (HttpRequestException) { }
                await Task.Delay(100, ct).ConfigureAwait(false);
            }

            throw new SubstrateUnavailableException("The native chess reader did not answer /health within 15 seconds.");
        }
        catch
        {
            slot.Stop();
            throw;
        }
    }

    private static string? ResolveLpmBinary() => LaplaceInstall.TryResolveNativeMcpExecutable();

    private static string? ResolveAsset(string envVar, string primaryName, string? releaseRoot, string? altName = null)
    {
        if (LaplaceInstall.TryGetProcessOrMachineSetting(envVar) is { Length: > 0 } configured
            && File.Exists(configured.Trim()))
            return Path.GetFullPath(configured.Trim());

        var bases = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "share", "laplace"),
        };
        if (!string.IsNullOrWhiteSpace(releaseRoot))
        {
            bases.Add(Path.Combine(releaseRoot, "share", "prepared"));
            bases.Add(Path.Combine(releaseRoot, "share", "laplace"));
        }
        if (LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_WORK") is { Length: > 0 } work)
            bases.Add(Path.Combine(work.Trim(), "tier0"));
        if (LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_INSTALL_PREFIX") is { Length: > 0 } prefix)
            bases.Add(Path.Combine(prefix.Trim(), "share", "laplace"));

        foreach (var dir in bases)
        {
            var p1 = Path.Combine(dir, primaryName);
            if (File.Exists(p1)) return Path.GetFullPath(p1);
            if (altName is not null)
            {
                var p2 = Path.Combine(dir, altName);
                if (File.Exists(p2)) return Path.GetFullPath(p2);
            }
        }
        return null;
    }

    private static string? ResolveDir(string envVar, string subDir, string? releaseRoot)
    {
        if (LaplaceInstall.TryGetProcessOrMachineSetting(envVar) is { Length: > 0 } configured
            && Directory.Exists(configured.Trim()))
            return Path.GetFullPath(configured.Trim());

        foreach (var candidate in new[]
        {
            Path.Combine(AppContext.BaseDirectory, "share", "laplace", subDir),
            Path.Combine(AppContext.BaseDirectory, subDir),
            releaseRoot is not null ? Path.Combine(releaseRoot, "share", subDir) : null,
            releaseRoot is not null ? Path.Combine(releaseRoot, "share", "laplace", subDir) : null,
        })
        {
            if (!string.IsNullOrWhiteSpace(candidate) && Directory.Exists(candidate))
                return Path.GetFullPath(candidate);
        }
        return null;
    }

    private static int PickLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var slot in _workers) slot.Dispose();
        _http.Dispose();
    }
}
