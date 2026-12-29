using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Laplace.Agents;
using Laplace.Data;
using Laplace.Engine.Core;
using Laplace.Ops;

namespace Laplace.Mcp;

public sealed partial class SubstrateTools
{
    private (string, bool) Bubble(JsonObject? args, CancellationToken ct)
    {
        string term = Req(args, "term");
        int k = PositiveInt(args, "k", 12);
        var id = NpgsqlSubstrateReads.ResolveRefAsync(_dbReadOnly, term, ct).GetAwaiter().GetResult()
            ?? Hash128.Text(term).ToBytes();

        using (var conn = _dbReadOnly.OpenConnectionAsync(ct).AsTask().GetAwaiter().GetResult())
        {
            var senses = NpgsqlSubstrateReads.SensesAsync(conn, id, ct).GetAwaiter().GetResult();
            if (senses.Count > 0)
            {
                return JsonRows(senses.Take(k).Select(r => new JsonObject
                {
                    ["sense_id"] = r.SenseIdHex,
                    ["synset_id"] = r.SynsetIdHex,
                    ["synset"] = r.SynsetLabel,
                    ["eff_mu"] = r.EffMu,
                    ["witnesses"] = r.Witnesses,
                }));
            }
        }

        var mesh = NpgsqlSubstrateReads.MeshPositionAsync(_dbReadOnly, id, k, k, ct)
            .GetAwaiter().GetResult();
        return JsonRows(mesh.Select(r => new JsonObject
        {
            ["dir"] = r.Dir,
            ["entity_id"] = r.IdHex,
            ["label"] = r.Label,
            ["relation"] = r.Relation,
            ["eff_mu"] = r.EffMu,
            ["witnesses"] = r.Witnesses,
        }));
    }

    private (string, bool) Api(JsonObject? args, CancellationToken ct)
    {
        string query = Opt(args, "query") ?? string.Empty;
        var rows = NpgsqlSubstrateReads.ApiCatalogAsync(_dbReadOnly, query, ct).GetAwaiter().GetResult();
        return JsonRows(rows.Where(r => !InstalledOpInvoker.IsWritable(r.Name)).Select(r => new JsonObject
        {
            ["name"] = r.Name,
            ["args"] = r.Args,
            ["parameters"] = new JsonArray(InstalledOpInvoker.ParseSignature(r.Args)
                .Select(p => new JsonObject { ["name"] = p.Name, ["type"] = p.Type, ["optional"] = p.Optional })
                .ToArray()),
            ["returns"] = r.Returns,
            ["kind"] = r.Kind,
        }));
    }

    private (string, bool) Op(JsonObject? args, CancellationToken ct)
    {
        string name = Req(args, "name");
        if (InstalledOpInvoker.IsWritable(name))
            return ($"refusing writable op '{name}' via MCP read lane", true);

        if (args?["args"] is not null and not JsonObject)
            return ("args must be an object keyed by the installed catalog parameters", true);
        var namedArgs = args?["args"] as JsonObject;
        IReadOnlyDictionary<string, JsonNode?>? dictArgs = namedArgs is null
            ? null
            : namedArgs.ToDictionary(static kv => kv.Key, static kv => kv.Value, StringComparer.Ordinal);
        int maxRows = args?.ContainsKey("max_rows") == true ? OptInt(args, "max_rows") ?? 0 : InstalledOpInvoker.DefaultRowCap;
        int timeoutSeconds = args?.ContainsKey("timeout_seconds") == true ? OptInt(args, "timeout_seconds") ?? 0 : InstalledOpInvoker.DefaultCommandTimeoutSeconds;
        if (maxRows is < 1 or > 2000 || timeoutSeconds is < 1 or > 120)
            return ("max_rows must be 1–2000 and timeout_seconds must be 1–120", true);
        var result = InstalledOpInvoker.InvokeAsync(_dbReadOnly, name, dictArgs, maxRows, timeoutSeconds, ct)
            .GetAwaiter().GetResult();
        if (!string.IsNullOrEmpty(result.Error))
            return (result.Error, true);

        var rows = new JsonArray();
        foreach (var dict in result.Rows)
        {
            var obj = new JsonObject();
            foreach (var kv in dict)
                obj[kv.Key] = kv.Value is Array or Hash128
                    ? System.Text.Json.JsonSerializer.SerializeToNode(kv.Value, System.Text.Json.JsonSerializerOptions.Web)
                    : ToJson(kv.Value);
            rows.Add(obj);
        }
        return (new JsonObject
        {
            ["rows"] = rows,
            ["truncated_at"] = result.TruncatedAt,
        }.ToJsonString(), false);
    }

    private (string, bool) Translate(JsonObject? args, CancellationToken ct)
    {
        string term = Req(args, "term");
        int limit = PositiveInt(args, "limit", 24);
        var rows = NpgsqlSubstrateReads.TranslationsAsync(_dbReadOnly, term, limit, ct).GetAwaiter().GetResult();
        return JsonRows(rows.Select(r => new JsonObject
        {
            ["translation"] = r.Translation,
            ["language"] = r.Language,
            ["eff_mu"] = r.EffMu,
            ["witnesses"] = r.Witnesses,
        }));
    }

    private (string, bool) Walk(JsonObject? args, CancellationToken ct)
    {
        string? prompt = Opt(args, "prompt");
        string? entityHex = Opt(args, "entity");
        if (string.IsNullOrWhiteSpace(prompt) && string.IsNullOrWhiteSpace(entityHex))
            return ("walk requires 'prompt' or 'entity'", true);

        string? relation = Opt(args, "relation_type");
        int depth = PositiveInt(args, "depth", 3);
        int breadth = PositiveInt(args, "breadth", 8);

        var rows = NpgsqlSubstrateReads.WalkBranchesAsync(_dbReadOnly, prompt, entityHex, relation, depth, breadth, ct,
            limit: PositiveInt(args, "limit", 100))
            .GetAwaiter().GetResult();
        return JsonRows(rows.Select(r => new JsonObject
        {
            ["depth"] = r.Depth,
            ["path"] = r.Path,
            ["eff_mu"] = r.EffMu,
            ["path_mu"] = r.PathMu,
            ["witnesses"] = r.Witnesses,
        }));
    }

    private (string, bool) Health(CancellationToken ct)
    {
        var inventory = _engine.Value.Inventory(ct);
        var estate = JsonNode.Parse(inventory.EstateJson)?.AsObject()
            ?? throw new InvalidDataException("Substrate inventory is empty.");
        var counts = new JsonObject();
        foreach (var metric in estate.OrderBy(p => p.Key, StringComparer.Ordinal))
            if (metric.Value is JsonValue value && value.TryGetValue<long>(out var count))
                counts[metric.Key] = count;
        var root = new JsonObject
        {
            ["fingerprint"] = inventory.Fingerprint,
            ["has_entities"] = inventory.HasEntities ? "true" : "false",
            ["has_standings"] = inventory.HasStandings ? "true" : "false",
            ["counts"] = counts,
        };
        return (root.ToJsonString(), false);
    }

    private (string, bool) McpRuntime()
    {
        var pool = _engine.Value.PoolStatus();
        var readers = _serviceReaders?.Invoke() ?? new JsonArray();
        readers.Add(new JsonObject
        {
            ["name"] = "LaplaceEngine",
            ["capacity"] = pool.Capacity,
            ["active"] = pool.Active,
            ["waiting"] = pool.Waiting,
            ["peak"] = pool.Peak,
            ["interactive"] = pool.Interactive,
            ["turn"] = pool.Turn,
            ["background"] = pool.Background,
            ["chess"] = pool.Chess,
            ["leases"] = pool.Leases,
            ["cache_entries"] = pool.CacheEntries,
            ["cache_bytes"] = pool.CacheBytes,
            ["cache_hits"] = pool.CacheHits,
            ["cache_misses"] = pool.CacheMisses,
            ["path_hits"] = pool.PathHits,
            ["path_misses"] = pool.PathMisses,
            ["salience_hits"] = pool.SalienceHits,
            ["registry_hits"] = pool.RegistryHits,
            ["evictions"] = pool.Evictions,
        });
        var obj = new JsonObject
        {
            ["process_id"] = Environment.ProcessId,
            ["binary"] = Environment.ProcessPath ?? AppContext.BaseDirectory,
            ["framework"] = Environment.Version.ToString(),
            ["machine"] = Environment.MachineName,
            ["service_readers"] = readers,
        };
        return (obj.ToJsonString(), false);
    }

    private (string, bool) SourceStatus(JsonObject? args, CancellationToken ct)
    {
        string? source = Opt(args, "source");
        var rows = NpgsqlSubstrateReads.SourceStatusAsync(_dbReadOnly, source, ct).GetAwaiter().GetResult();
        return JsonRows(rows.Select(r => new JsonObject
        {
            ["source"] = r.Source,
            ["source_id"] = Convert.ToHexStringLower(r.SourceId),
            ["known"] = r.Known,
            ["ingested"] = r.Ingested,
            ["evidence"] = r.EvidenceApprox,
            ["has_entities"] = r.HasEntities,
        }));
    }

    // Each operation owns its result contract. Serialization must preserve every row.
    private static (string, bool) JsonRows(IEnumerable<JsonObject> rows)
    {
        var arr = new JsonArray();
        foreach (var row in rows) arr.Add(row);
        return (new JsonObject { ["rows"] = arr, ["count"] = arr.Count }.ToJsonString(), false);
    }

    private (string, bool) ChatTurn(JsonObject? args, CancellationToken ct)
    {
        string prompt = Req(args, "prompt");
        string session = Opt(args, "session") ?? _processSessionKey;
        string participant = Opt(args, "user") ?? McpTenant;
        bool readOnly = OptBool(args, "read_only") == true;
        return TurnAsync(prompt, session, participant, readOnly, ct);
    }

    private (string, bool) WitnessFact(JsonObject? args, CancellationToken ct)
    {
        string text = Req(args, "text");
        var workDir = Path.Combine(Path.GetTempPath(), "laplace-mcp-witness-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        try
        {
            string notePath = Path.Combine(workDir, "note.txt");
            File.WriteAllText(notePath, text, new UTF8Encoding(false));
            var (stdout, stderr) = RunNativeWitness(workDir, [notePath]);
            return (new JsonObject
            {
                ["witness"] = McpTenant,
                ["trust_class"] = FeedbackTrustClass,
                ["content_id"] = Hash128.Text(text).ToHex(),
                ["stdout"] = stdout,
                ["stderr"] = stderr,
            }.ToJsonString(), false);
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); } catch { }
        }
    }

    private (string, bool) Feedback(JsonObject? args, CancellationToken ct)
    {
        string verdict = (Opt(args, "verdict") ?? string.Empty).Trim().ToLowerInvariant();
        if (verdict is not ("confirm" or "refute"))
            return ("feedback verdict must be 'confirm' or 'refute'", true);

        string subject = Opt(args, "subject")?.Trim() ?? string.Empty;
        string relation = Opt(args, "relation")?.Trim() ?? string.Empty;
        string obj = Opt(args, "object")?.Trim() ?? string.Empty;
        if (subject.Length == 0 || relation.Length == 0)
            return ("feedback names one claim: subject and relation, and object unless the claim has none", true);

        static string Esc(string s) => s.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal);

        var before = NpgsqlClaimStanding.ReadAsync(_dbReadOnly, subject, relation, obj, ct).GetAwaiter().GetResult();
        string score = verdict == "confirm" ? "1.0" : "0.0";
        string line = string.Create(CultureInfo.InvariantCulture, $"{Esc(subject)}\t{Esc(relation)}\t{Esc(obj)}\t{score}\n");

        var workDir = Path.Combine(Path.GetTempPath(), "laplace-mcp-feedback-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        try
        {
            string stmtPath = Path.Combine(workDir, "feedback.statement");
            File.WriteAllText(stmtPath, line, new UTF8Encoding(false));
            RunNativeWitness(workDir, [stmtPath]);
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); } catch { }
        }

        var after = NpgsqlClaimStanding.ReadAsync(_db, subject, relation, obj, ct).GetAwaiter().GetResult();

        static JsonObject? State(NpgsqlClaimStanding.Row? s) => s is null ? null : new JsonObject
        {
            ["claim_id"] = s.Value.Claim.ToHex(),
            ["rating"] = s.Value.Rating,
            ["rd"] = s.Value.Deviation,
            ["matches"] = s.Value.Matches,
            ["confidence"] = s.Value.Confidence,
        };

        return (new JsonObject
        {
            ["verdict"] = verdict,
            ["witness"] = McpTenant,
            ["before"] = State(before),
            ["after"] = State(after),
        }.ToJsonString(), false);
    }

    private (string Stdout, string Stderr) RunNativeWitness(string rootDir, IReadOnlyList<string> files)
    {
        string exe = ResolveNativeBinary()
            ?? throw new InvalidOperationException("Native C engine executable ('laplace') not found; set LAPLACE_ENGINE_EXE or LAPLACE_BUILD.");

        string connInfo = string.IsNullOrWhiteSpace(_explicitConnectionString)
            ? LaplaceEngineRuntime.ResolveLibpqConnInfo()
            : ToLibpqConnInfo(_explicitConnectionString);

        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.Environment["LAPLACE_CONNINFO"] = connInfo;
        psi.ArgumentList.Add("witness");
        psi.ArgumentList.Add("--as");
        psi.ArgumentList.Add(McpTenant);
        psi.ArgumentList.Add("--class");
        psi.ArgumentList.Add(FeedbackTrustClass);
        psi.ArgumentList.Add("--lineage");
        psi.ArgumentList.Add(McpTenant);
        psi.ArgumentList.Add("--root");
        psi.ArgumentList.Add(rootDir);
        foreach (var file in files)
            psi.ArgumentList.Add(file);

        using var proc = CapturedProcess.Start(psi);
        try
        {
            var result = proc.Completion.WaitAsync(TimeSpan.FromSeconds(120)).GetAwaiter().GetResult();
            if (result.ExitCode != 0)
            {
                string detail = string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr;
                throw new InvalidOperationException($"Native witness command exited with code {result.ExitCode}: {detail.Trim()}");
            }
            return (result.Stdout, result.Stderr);
        }
        catch (TimeoutException)
        {
            proc.Dispose();
            throw new TimeoutException("Native witness command timed out after 120 seconds.");
        }
    }

    private static string ToLibpqConnInfo(string npgsqlConn)
        => LaplaceEngineRuntime.FormatLibpqConnInfo(npgsqlConn);

    private static string? ResolveNativeBinary()
    {
        var explicitExe = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_ENGINE_EXE")
            ?? LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_ENGINE_BIN");
        var exeName = OperatingSystem.IsWindows() ? "laplace.exe" : "laplace";
        if (!string.IsNullOrWhiteSpace(explicitExe))
            return File.Exists(explicitExe.Trim()) ? Path.GetFullPath(explicitExe.Trim()) : null;

        foreach (var probe in new[]
        {
            Path.Combine(AppContext.BaseDirectory, exeName),
            Path.Combine(AppContext.BaseDirectory, "bin", exeName),
        })
            if (File.Exists(probe)) return Path.GetFullPath(probe);

        var declaredBuild = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_BUILD");
        if (!string.IsNullOrWhiteSpace(declaredBuild))
        {
            foreach (var sub in new[]
            {
                Path.Combine("Laplace-Engine", "icx-release", exeName),
                Path.Combine("Laplace-Engine", "icx-release", "src", exeName),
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
                Path.Combine("Laplace-Engine", "icx-release", exeName),
                Path.Combine("Laplace-Engine", "icx-release", "src", exeName),
                Path.Combine("icx-release", exeName),
            })
            {
                var candidate = Path.Combine(buildRoot, sub);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    private ExternalAgentClient AgentClient => _agents.Value;
}
