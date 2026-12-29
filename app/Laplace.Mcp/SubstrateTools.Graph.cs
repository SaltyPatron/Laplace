using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Laplace.Agents;
using Laplace.Data;
using Laplace.Engine.Core;

namespace Laplace.Mcp;

public sealed partial class SubstrateTools
{
    private (string, bool) Bubble(JsonObject? args, CancellationToken ct)
    {
        string term = Req(args, "term");
        int k = PositiveInt(args, "k", 12);
        var id = NpgsqlSubstrateReads.ResolveRefAsync(_dbReadOnly, term, ct).GetAwaiter().GetResult()
            ?? Hash128.Text(term).ToBytes();

        var senses = _engine.Value.LexicalSenses(Hash128.FromBytes(id), k, false, null, ct);
        if (senses.Length > 0)
            return JsonRows(senses.Select(r => new JsonObject
            {
                ["sense_id"] = r.SenseIdHex,
                ["synset_id"] = r.SynsetIdHex,
                ["synset"] = r.SynsetLabel,
                ["eff_mu"] = r.EffMu,
                ["witnesses"] = r.Witnesses,
            }));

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

        int limit = PositiveInt(args, "limit", 100);
        var rows = _engine.Value.ReadSnapshot(view =>
            view.WalkBranches(prompt, entityHex, relation, depth, breadth, limit), ct);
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
        var health = _engine.Value.Health(ct);
        var pool = health.Pool;
        var ready = health.RegistryReady && health.MaskPresent && health.Registrations > 0;
        var root = new JsonObject
        {
            ["ready"] = ready,
            ["registry_ready"] = health.RegistryReady,
            ["has_matching_mask"] = health.MaskPresent,
            ["registrations"] = health.Registrations,
            ["pool"] = new JsonObject
            {
                ["capacity"] = pool.Capacity,
                ["active"] = pool.Active,
                ["waiting"] = pool.Waiting,
            },
        };
        return (root.ToJsonString(), !ready);
    }

    private (string, bool) McpRuntime()
    {
        var pool = _engine.Value.PoolStatus();
        var readers = new JsonArray();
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
            var result = PublishWitness(workDir, notePath, ct);
            return (new JsonObject
            {
                ["witness"] = McpTenant,
                ["trust_class"] = FeedbackTrustClass,
                ["content_id"] = Hash128.Text(text).ToHex(),
                ["file_id"] = result.File.ToHex(),
                ["witness_id"] = result.Witness.ToHex(),
                ["bytes"] = result.Bytes,
                ["attestations"] = result.Attestations,
                ["stdout"] = string.Empty,
                ["stderr"] = string.Empty,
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
            PublishWitness(workDir, stmtPath, ct);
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

    private PublishedFile PublishWitness(string root, string path, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(120));
        return _engine.Value.PublishAsync(new(root, path, McpTenant, FeedbackTrustClass, McpTenant),
            deadline.Token).GetAwaiter().GetResult();
    }

    private static string ToLibpqConnInfo(string npgsqlConn)
        => LaplaceEngineRuntime.FormatLibpqConnInfo(npgsqlConn);


    private ExternalAgentClient AgentClient => _agents.Value;
}
