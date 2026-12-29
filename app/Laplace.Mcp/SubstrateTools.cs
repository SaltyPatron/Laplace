using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Laplace.Agents;
using Laplace.Data;
using Laplace.Engine.Core;
using Npgsql;

namespace Laplace.Mcp;

public sealed partial class SubstrateTools : IMcpTools
{
    private readonly McpSessionOwner? _owner;
    private readonly Func<JsonArray>? _serviceReaders;
    private string McpTenant => _owner?.Participant ?? "mcp-local";
    private const string FeedbackTrustClass = "UserPromptContent";

    private readonly NpgsqlDataSource _db;
    private readonly NpgsqlDataSource _dbReadOnly;
    private readonly bool _ownsDataSources;
    private readonly string? _explicitConnectionString;
    private readonly Lazy<LaplaceEngineRuntime> _engine;
    private readonly bool _ownsEngine = true;
    private readonly string _processSessionKey = $"s-{Guid.NewGuid():N}";
    private readonly Lazy<ExternalAgentClient> _agents = new(
        () => new ExternalAgentClient(),
        LazyThreadSafetyMode.ExecutionAndPublication);

    public SubstrateTools(string? connectionString = null)
    {
        var resolved = ManagedServiceDatabase.Resolve(connectionString);
        _explicitConnectionString = resolved;
        _db = LaplaceDataSource.Create(SubstrateAccess.Serving, resolved);
        _dbReadOnly = LaplaceDataSource.CreateReadOnly(resolved);
        _ownsDataSources = true;
        _engine = new Lazy<LaplaceEngineRuntime>(() => new LaplaceEngineRuntime(
            ToLibpqConnInfo(_explicitConnectionString!)),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public SubstrateTools(NpgsqlDataSource db, NpgsqlDataSource dbReadOnly, McpSessionOwner? owner = null,
        Func<JsonArray>? serviceReaders = null, Func<LaplaceEngineRuntime>? sharedEngine = null)
    {
        _owner = owner;
        _serviceReaders = serviceReaders;
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(dbReadOnly);
        _explicitConnectionString = db.ConnectionString;
        _db = db;
        _dbReadOnly = dbReadOnly;
        _ownsDataSources = false;
        _ownsEngine = sharedEngine is null;
        _engine = new Lazy<LaplaceEngineRuntime>(sharedEngine ?? (() => new LaplaceEngineRuntime(
            string.IsNullOrWhiteSpace(_explicitConnectionString) ? null : ToLibpqConnInfo(_explicitConnectionString))),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public async ValueTask DisposeAsync()
    {
        if (_agents.IsValueCreated)
            _agents.Value.Dispose();
        if (_ownsEngine && _engine.IsValueCreated)
            _engine.Value.Dispose();
        if (_ownsDataSources)
        {
            await _db.DisposeAsync().ConfigureAwait(false);
            if (!ReferenceEquals(_dbReadOnly, _db))
                await _dbReadOnly.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed record ToolSpec(
        string Name,
        string Summary,
        string Description,
        Func<JsonObject> BuildSchema,
        Func<SubstrateTools, JsonObject?, CancellationToken, (string Text, bool IsError)> Invoke);

    private static readonly ToolSpec[] ToolCatalog =
    [
        new("api", "Search the installed SQL function catalog by substring.",
            "Search public.laplace_* / blake3* and ops.* routines by substring.",
            () => Schema(("query", "string", "substring to match, '' lists everything", true)),
            (s, a, ct) => s.Api(a, ct)),
        new("recall", "Ask the substrate about a topic (stateless read).",
            "Couples the topic across attested claims inside the canonical database (stateless read; use chat for session-carried turns).",
            () => Schema(
                ("prompt", "string", "the topic (a word or phrase)", true)),
            (s, a, ct) => s.Recall(a, ct)),
        new("query", "A structural read naming an explicit shape (define, is_a, walk, ...).",
            "Executes a structural pull over rated claims matching a named query shape.",
            () => Schema(
                ("shape", "string", "the read shape (define, describe, what_is, related, is_a, reason, walk, complete)", true),
                ("topic", "string", "the primary topic", true),
                ("topic2", "string", "optional second topic", false),
                ("relation_type", "string", "optional relation constraint", false),
                ("lang", "string", "optional language code", false),
                ("depth", "integer", "total hops for reason, is_a, what_is or walk", false),
                ("breadth", "integer", "frontier width, measured in connected paths per source reading for reason", false),
                ("limit", "integer", "maximum reply rows", false)),
            (s, a, ct) => s.Query(a, ct)),
        new("taxonomy", "The IS_A tree around a topic (up to root, or child kinds).",
            "Climbs hypernym or child chains from a resolved synset/entity.",
            () => Schema(
                ("term", "string", "the topic (omit if entity given)", false),
                ("entity", "string", "hex entity id", false),
                ("dir", "string", "up or child (default up)", false),
                ("depth", "integer", "max hops (default 4)", false),
                ("limit", "integer", "max child rows (default 24)", false)),
            (s, a, ct) => s.Taxonomy(a, ct)),
        new("translate", "Cross-lingual surfaces for a topic via the ILI hub.",
            "Pulls translation_of / has_translation surfaces for a term.",
            () => Schema(
                ("term", "string", "the topic", true),
                ("limit", "integer", "max rows (default 24)", false)),
            (s, a, ct) => s.Translate(a, ct)),
        new("leaders", "Per-band leaderboards of the strongest consensus edges.",
            "Returns highest-confidence consensus claims per relation band.",
            () => Schema(
                ("bands", "string", "comma-separated band numbers, default '1,2,4,5'", false),
                ("limit", "integer", "rows per band (default 10)", false)),
            (s, a, ct) => s.Leaders(a, ct)),
        new("chat", "One turn of a session, answered by the forward program and witnessed.",
            "Runs in-process Engine lp_engine_turn across consensus and witnesses the turn.",
            () => Schema(
                ("prompt", "string", "the message", true),
                ("session", "string", "optional session key", false),
                ("user", "string", "optional participant identifier", false),
                ("read_only", "boolean", "do not witness turn when true", false)),
            (s, a, ct) => s.ChatTurn(a, ct)),
        new("witness", "Record a note as content this agent gives (the write lane).",
            "Writes content through native `laplace witness` as the current MCP participant.",
            () => Schema(("text", "string", "the note, as it is", true)),
            (s, a, ct) => s.WitnessFact(a, ct)),
        new("feedback", "Confirm or refute one claim (a statement this agent witnesses).",
            "Records a confirm/refute statement via native `laplace witness` and returns before/after standing.",
            () => Schema(
                ("verdict", "string", "'confirm' or 'refute'", true),
                ("subject", "string", "claim subject", true),
                ("relation", "string", "claim relation", true),
                ("object", "string", "optional claim object", false)),
            (s, a, ct) => s.Feedback(a, ct)),
        new("walk", "Beam-walk the consensus graph from a prompt or entity.",
            "Best-first walk over rated claims in the consensus graph.",
            () => Schema(
                ("prompt", "string", "starting content (omit if entity given)", false),
                ("entity", "string", "hex entity id to start from", false),
                ("relation_type", "string", "optional relation constraint", false),
                ("depth", "integer", "max depth (default 3)", false),
                ("breadth", "integer", "beam breadth (default 8)", false),
                ("limit", "integer", "maximum returned paths (default 100)", false)),
            (s, a, ct) => s.Walk(a, ct)),
        new("infer", "One forward pass: the topic's distribution reweighted by the prompt's bias tokens.",
            "Computes forward continuation candidates for a prompt.",
            () => Schema(
                ("prompt", "string", "the prompt to complete", true),
                ("limit", "integer", "max completions (default 12)", false)),
            (s, a, ct) => s.Infer(a, ct)),
        new("sense_audit", "Why lexical senses returned what they returned — type, relation, strength.",
            "Inspects lexical sense candidates and consensus standings for a term.",
            () => Schema(("term", "string", "the surface word", true)),
            (s, a, ct) => s.SenseAudit(a, ct)),
        new("prompt_language", "Which language a prompt is written in, as a ranked tally.",
            "Counts prompt occurrences supported by language claims or lexical senses. No evidence returns an empty list.",
            () => Schema(
                ("prompt", "string", "the prompt", true),
                ("limit", "integer", "max languages (default 16)", false)),
            (s, a, ct) => s.PromptLanguage(a, ct)),
        new("bubble", "Bubble a surface term to its sense/synset frontier.",
            "Resolves sense and neighbor links for a term so downstream queries can target exact IDs.",
            () => Schema(
                ("term", "string", "the surface word or phrase", true),
                ("k", "integer", "max rows (default 12)", false)),
            (s, a, ct) => s.Bubble(a, ct)),
        new("facts", "Salient rated facts about a word or entity.",
            "Reads salient consensus facts about a word or entity.",
            () => Schema(
                ("term", "string", "the word (omit if entity given)", false),
                ("entity", "string", "hex entity id", false),
                ("limit", "integer", "max facts (default 24)", false)),
            (s, a, ct) => s.Facts(a, ct)),
        new("health", "Substrate health and row-count inventory.",
            "Reports fingerprint, entity presence, and estimated substrate counts.",
            () => Schema(),
            (s, _, ct) => s.Health(ct)),
        new("mcp_runtime", "Identity of the deployed MCP process.",
            "Returns PID, binary path, and .NET runtime identity.",
            () => Schema(),
            (s, _, _) => s.McpRuntime()),
        new("source_status", "Is a source ingested, and how do we know.",
            "Counts stored testimony by registered witness. A registration alone has no evidence. Filter by source name or witness ID.",
            () => Schema(("source", "string", "declared source name; omit for all sources", false)),
            (s, a, ct) => s.SourceStatus(a, ct)),
        new("ingest", "Run a corpus ingest through the CLI's tested pipeline.",
            "Launches `Laplace.Cli ingest` under bounded supervision.",
            () => Schema(
                ("source", "string", "registered ingest source name", true),
                ("path", "string", "optional file or directory path", false),
                ("timeout_seconds", "integer", "timeout in seconds (default 600)", false)),
            (s, a, ct) => s.Ingest(a, ct)),
        new("op", "Call an installed SQL operation by name, with bound arguments.",
            "Invokes whitelisted read-only SQL operations in public.* / ops.*.",
            () => Schema(
                ("name", "string", "installed function name", true),
                ("args", "object", "keys from api parameters, including typed ordinals for unnamed inputs", false),
                ("max_rows", "integer", "max rows, 1–2000 (default 200)", false),
                ("timeout_seconds", "integer", "timeout in seconds, 1–120 (default 15)", false)),
            (s, a, ct) => s.Op(a, ct)),
        new("pipeline", "Inspect Laplace pipeline build stamps and deployment status.",
            "Reports binary stamps, schema readiness, and substrate counts.",
            () => Schema(),
            (s, a, ct) => s.PipelineStatus(a, ct)),
        new("ask", "Put one turn to an external model (OpenAI, Anthropic, xAI, Google, local).",
            "Routes one prompt to a configured external agent in agents.json.",
            () => Schema(
                ("prompt", "string", "the message to send", true),
                ("agent", "string", "optional agent alias or provider/model", false),
                ("system", "string", "optional system prompt", false),
                ("max_tokens", "integer", "optional token cap", false),
                ("temperature", "number", "optional sampling temperature", false)),
            (s, a, ct) => s.Ask(a, ct)),
        new("agents", "Which external models are routable from here, and which have credentials.",
            "Lists configured routes from AgentCatalog.",
            () => Schema(),
            (s, _, _) => s.AgentRoutes()),
        new("embeddings", "Deterministic 4-D S^3 coordinate and Merkle content id for text or code.",
            "Decomposes text via TextDecomposer over tier0.bin to return canonical ID and 4D coords.",
            () => Schema(
                ("input", "string", "text or code snippet", false),
                ("inputs", "array", "array of strings", false),
                ("include_meaning", "boolean", "include substrate neighbors when true", false),
                ("meaning_limit", "integer", "max neighbors per item (default 8)", false)),
            (s, a, ct) => s.Embeddings(a, ct)),
        new("rerank", "Deterministic 4-D Fréchet trajectory and Merkle constituent overlap reranker.",
            "Scores candidate documents using Math4d.SubTrajectoryFrechet and constituent overlap.",
            () => Schema(
                ("query", "string", "the search query or code snippet", true),
                ("documents", "array", "array of candidate strings", true),
                ("top_n", "integer", "max results", false)),
            (s, a, ct) => s.Rerank(a, ct)),
        new("contrast", "Compare attested outcomes and identify missing experiments.",
            "Select witnesses and a relation/object pair or directly attested subjects. Returns controls, scoped requirements, alternatives and an unverified proposal.",
            () => Schema(
                ("witness_ids", "string", "comma-separated witness trunk IDs", true),
                ("relation", "string", "outcome relation, with object", false),
                ("object", "string", "outcome object, with relation", false),
                ("subject_ids", "string", "optional comma-separated state IDs", false),
                ("paths", "boolean", "inspect ordered native child IDs instead of Unicode spans", false)),
            (s, a, _) => s.Contrast(a, null)),
        new("code_search", "Search recorded files in native match order, or explicitly select local workspace files.",
            "Substrate scores report distinct query key coverage across the recorded file. Peers are separate from ranked rows.",
            () => Schema(
                ("query", "string", "code symbol, identifier, or query (up to 64 distinct substrate keys)", true),
                ("path", "string", "restrict results to matching file paths", false),
                ("source", "string", "substrate (default) or workspace (local only)", false),
                ("offset", "integer", "skip this many ranked files", false),
                ("limit", "integer", "max hits (default 16)", false),
                ("include_peers", "boolean", "include semantic peers from DB", false)),
            (s, a, ct) => s.CodeSearch(a, ct)),
        new("reindex", "Refresh the workspace declaration index for code_search.",
            "Rebuilds the in-memory workspace source file index.",
            () => Schema(("force", "boolean", "force full reindex regardless of cache", false)),
            (s, a, ct) => s.Reindex(a, ct)),
        new("help", "List every tool (one-line each), or full detail for one name.",
            "Prints catalog summaries or schema details for one tool.",
            () => Schema(("name", "string", "tool name for full detail", false)),
            (_, a, _) => Help(a)),
    ];

    internal (string Text, bool IsError) Contrast(JsonObject? args, EngineAuthorityScope? authority)
    {
        if (_owner is not null && authority is null) return ("A hosted contrast requires read authority.", true);
        if (args is null || args.Any(p => p.Key is not ("witness_ids" or "relation" or "object" or "subject_ids" or "paths")))
            return ("Unsupported contrast argument.", true);
        foreach (var (key, value) in args)
            if (value is not JsonValue scalar ||
                (key == "paths" ? !scalar.TryGetValue<bool>(out _) : !scalar.TryGetValue<string>(out _)))
                return ($"Invalid contrast argument {key}.", true);
        if (args["witness_ids"]?.GetValue<string>() is not { Length: > 0 } ids)
            return ("contrast requires witness_ids.", true);
        return (_engine.Value.Contrast(ids, args["relation"]?.GetValue<string>(), args["object"]?.GetValue<string>(),
                args["subject_ids"]?.GetValue<string>(), args["paths"]?.GetValue<bool>() ?? false, authority), false);
    }

    public JsonArray ListTools() => new(
        ToolCatalog.Select(t => (JsonNode)Tool(t.Name, t.Summary, t.BuildSchema())).ToArray());

    public (string Text, bool IsError) Call(string name, JsonObject? args, CancellationToken ct = default)
    {
        var spec = ToolCatalog.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));
        if (spec is null)
            return ($"unknown tool: {name}", true);

        var clock = Stopwatch.StartNew();
        try
        {
            ct.ThrowIfCancellationRequested();
            var result = spec.Invoke(this, args, ct);
            return AttachPerformance(result, clock.Elapsed.TotalMilliseconds);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Laplace.Ops.LaplaceLogging.For<SubstrateTools>().LogWarning(ex, "MCP tool {ToolName} threw.", name);
            return ($"{name} error: {ex.Message}", true);
        }
    }

    private static (string Text, bool IsError) AttachPerformance((string Text, bool IsError) result, double elapsedMs)
    {
        if (result.IsError || string.IsNullOrWhiteSpace(result.Text))
            return result;
        var span = result.Text.AsSpan().Trim();
        if (span.Length < 2 || span[0] != '{' || span[^1] != '}')
            return result;
        if (span.Contains("\"elapsed_ms\"", StringComparison.Ordinal))
            return result;
        string ms = Math.Round(elapsedMs, 2).ToString(CultureInfo.InvariantCulture);
        bool emptyObj = span.Slice(1, span.Length - 2).Trim().IsEmpty;
        string prefix = emptyObj ? "{\"elapsed_ms\":" : string.Concat(span.Slice(0, span.Length - 1), ",\"elapsed_ms\":");
        return (string.Concat(prefix, ms, "}"), false);
    }

    private byte[]? SessionBytes(string? sessionKey)
    {
        var key = string.IsNullOrWhiteSpace(sessionKey) ? null : sessionKey.Trim();
        if (key is null) return null;
        // Engine lp_program_session_handle composes the ordered [participant, session] pair.
        return Hash128.Merkle(0, [Hash128.Text(McpTenant), Hash128.Text(key)]).ToBytes();
    }

    private (string, bool) TurnAsync(string prompt, string session, string participant, bool readOnly, CancellationToken ct)
    {
        EngineTurnResponse response = _engine.Value.TurnAsync(new EngineTurnRequest(
            FirmwarePath: null,
            ModelName: "program",
            Prompt: prompt,
            Messages: null,
            SystemPrompt: null,
            User: participant,
            Session: session,
            ReadOnly: readOnly), ct).GetAwaiter().GetResult();

        var obj = new JsonObject
        {
            ["reply"] = response.Text,
            ["prompt_id"] = response.PromptId.ToHex(),
            ["response_id"] = response.ResponseId.ToHex(),
            ["turn_id"] = response.TurnId == Hash128.Zero ? null : response.TurnId.ToHex(),
            ["disposition"] = response.Disposition,
            ["top_salience"] = response.TopSalience,
            ["mean_confidence"] = response.MeanConfidence,
            ["wall_us"] = response.Work.wall_us,
            ["db_probes"] = response.Work.db_probes,
            ["rows_scanned"] = response.Work.rows_scanned,
        };
        if (response.StatusCode != 0 && string.IsNullOrEmpty(response.Text) && !string.IsNullOrWhiteSpace(response.Error))
            return (response.Error, true);
        return (obj.ToJsonString(), false);
    }

    private (string, bool) Recall(JsonObject? args, CancellationToken ct)
    {
        string prompt = Req(args, "prompt");
        var session = SessionBytes(Opt(args, "session") ?? _processSessionKey);
        var rows = NpgsqlSubstrateReads.RecallSessionAsync(_dbReadOnly, prompt, session, ct)
            .GetAwaiter().GetResult();
        return JsonRows(rows.Select(r => new JsonObject
        {
            ["reply"] = r.Reply,
            ["eff_mu"] = r.EffMu,
            ["witnesses"] = r.Witnesses,
        }));
    }

    private (string, bool) Infer(JsonObject? args, CancellationToken ct)
    {
        string prompt = Req(args, "prompt");
        int limit = PositiveInt(args, "limit", 12);
        using var conn = _dbReadOnly.OpenConnectionAsync(ct).AsTask().GetAwaiter().GetResult();
        var rows = NpgsqlSubstrateReads.CompletionsAsync(conn, prompt, limit, ct)
            .GetAwaiter().GetResult();
        return JsonRows(rows.Select(r => new JsonObject
        {
            ["entity_id"] = r.ObjectIdHex,
            ["type_id"] = r.TypeIdHex,
            ["label"] = r.ObjectLabel,
            ["score"] = r.EffectiveMu,
            ["witnesses"] = r.Witnesses,
        }));
    }

    private (string, bool) SenseAudit(JsonObject? args, CancellationToken ct)
    {
        string term = Req(args, "term");
        var id = NpgsqlSubstrateReads.ResolveRefAsync(_dbReadOnly, term, ct).GetAwaiter().GetResult()
            ?? Hash128.Text(term).ToBytes();
        using var conn = _dbReadOnly.OpenConnectionAsync(ct).AsTask().GetAwaiter().GetResult();
        var rows = NpgsqlSubstrateReads.SensesAsync(conn, id, ct).GetAwaiter().GetResult();
        return JsonRows(rows.Select(r => new JsonObject
        {
            ["sense_id"] = r.SenseIdHex,
            ["synset_id"] = r.SynsetIdHex,
            ["synset"] = r.SynsetLabel,
            ["eff_mu"] = r.EffMu,
            ["witnesses"] = r.Witnesses,
        }));
    }

    private (string, bool) PromptLanguage(JsonObject? args, CancellationToken ct)
    {
        var prompt = Req(args, "prompt");
        int limit = PositiveInt(args, "limit", 16);
        var rows = NpgsqlSubstrateReads.PromptLanguagesAsync(_dbReadOnly, prompt, limit, ct)
            .GetAwaiter().GetResult();
        return JsonRows(rows.Select(r => new JsonObject
        {
            ["language"] = r.Language,
            ["score"] = r.Score,
            ["source"] = "substrate",
        }));
    }

    private (string, bool) Query(JsonObject? args, CancellationToken ct)
    {
        string shape = Req(args, "shape").Trim().ToLowerInvariant();
        string topicRef = Req(args, "topic");
        string? second = Opt(args, "topic2");
        string? relation = Opt(args, "relation_type"), lang = Opt(args, "lang");
        int? Count(string key) => args?.ContainsKey(key) == true
            ? OptInt(args, key) ?? throw new ArgumentException($"{key} must be an integer.") : null;
        try
        {
            int? depth = Count("depth"), breadth = Count("breadth"), limit = Count("limit");
            bool paired = !string.IsNullOrWhiteSpace(second);
            var error = RecallShape.InvalidInput(shape, paired, relation, lang, depth, breadth, limit);
            if (error != null) return (error, true);
            if (depth == 0 || breadth == 0 || limit == 0) return JsonRows([]);
            var resolved = NpgsqlSubstrateReads.ResolveRefsWithLabelsAsync(
                _dbReadOnly, paired ? [topicRef, second!] : [topicRef], ct).GetAwaiter().GetResult();
            if (resolved[0] is not { } first) return ($"unknown topic: {topicRef}", true);
            if (paired && resolved[1] is null) return ($"unknown topic2: {second}", true);
            var rows = NpgsqlSubstrateReads.RecallIntentAsync(
                _dbReadOnly, shape, first.Id, paired ? resolved[1]!.Id : null, relation, lang, null, ct,
                depth: depth, breadth: breadth, rowLimit: limit).GetAwaiter().GetResult();
            return JsonRows(rows.Select(r => new JsonObject
            {
                ["reply"] = r.Reply,
                ["eff_mu"] = r.EffMu,
                ["witnesses"] = r.Witnesses,
            }));
        }
        catch (ArgumentException ex)
        {
            return (ex.Message, true);
        }
    }

    private (string, bool) Taxonomy(JsonObject? args, CancellationToken ct)
    {
        byte[]? id = null;
        if (Opt(args, "entity") is { } entityHex && !string.IsNullOrWhiteSpace(entityHex))
        {
            if (!Hash128.TryParseHex(entityHex, out var parsed))
                return ($"invalid hex entity id: {entityHex}", true);
            id = parsed.ToBytes();
        }
        else if (Opt(args, "term") is { } term && !string.IsNullOrWhiteSpace(term))
            id = NpgsqlSubstrateReads.ResolveRefAsync(_dbReadOnly, term, ct).GetAwaiter().GetResult();

        if (id is null)
            return ("taxonomy requires 'term' or valid hex 'entity'", true);

        int depth = PositiveInt(args, "depth", 4);
        int limit = PositiveInt(args, "limit", 24);
        string dir = (Opt(args, "dir") ?? "up").Trim().ToLowerInvariant();
        if (dir is not ("up" or "child" or "down" or "both"))
            return ($"taxonomy 'dir' must be 'up', 'child', 'down', or 'both' (got '{dir}')", true);

        var rows = NpgsqlSubstrateReads.TaxonomyTreeAsync(_dbReadOnly, id, depth, limit, ct, oneDirection: dir != "both")
            .GetAwaiter().GetResult();
        var filtered = dir switch
        {
            "up" => rows.Where(r => r.Dir is "self" or "up"),
            "child" or "down" => rows.Where(r => r.Dir is "self" or "down"),
            _ => rows.AsEnumerable(),
        };
        return JsonRows(filtered.Take(checked(limit + 1)).Select(r => new JsonObject
        {
            ["dir"] = r.Dir,
            ["ord"] = r.Ord,
            ["entity_id"] = r.IdHex,
            ["label"] = r.Label,
            ["eff_mu"] = r.EffMu,
        }));
    }

    private (string, bool) Leaders(JsonObject? args, CancellationToken ct)
    {
        var bandsStr = Opt(args, "bands") ?? "1,2,4,5";
        var bandList = new List<int>();
        foreach (var part in bandsStr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) || v < 0)
                return ($"invalid band number: '{part}'", true);
            if (!bandList.Contains(v))
                bandList.Add(v);
        }
        if (bandList.Count == 0)
            return ("bands must contain at least one non-negative integer", true);
        int[] bands = bandList.ToArray();
        int per = PositiveInt(args, "limit", 10);

        var rows = NpgsqlSubstrateReads.ClaimLeadersNamedAsync(_dbReadOnly, bands, per, ct)
            .GetAwaiter().GetResult();
        return JsonRows(rows.Where(r => r.ClaimId is not null).Select(r => new JsonObject
        {
            ["band"] = r.Band,
            ["name"] = r.BandName,
            ["claim_id"] = r.ClaimId,
            ["parts"] = r.Parts,
            ["confidence"] = r.Confidence,
            ["witnesses"] = r.Witnesses,
            ["trajectory"] = r.Trajectory,
        }));
    }

    private (string, bool) Facts(JsonObject? args, CancellationToken ct)
    {
        byte[]? id = null;
        if (Opt(args, "entity") is { } entityHex && !string.IsNullOrWhiteSpace(entityHex))
        {
            if (!Hash128.TryParseHex(entityHex, out var parsed))
                return ($"invalid hex entity id: {entityHex}", true);
            id = parsed.ToBytes();
        }
        else if (Opt(args, "term") is { } term && !string.IsNullOrWhiteSpace(term))
            id = NpgsqlSubstrateReads.ResolveRefAsync(_dbReadOnly, term, ct).GetAwaiter().GetResult()
                ?? Hash128.Text(term).ToBytes();

        if (id is null)
            return ("facts requires 'term' or valid hex 'entity'", true);

        int limit = PositiveInt(args, "limit", 24);
        var rows = NpgsqlSubstrateReads.SalientFactsAsync(_dbReadOnly, id, limit, ct)
            .GetAwaiter().GetResult();
        return JsonRows(rows.Select(r => new JsonObject
        {
            ["type"] = r.Type,
            ["fact"] = r.Fact,
            ["eff_mu"] = r.EffMu,
            ["witnesses"] = r.Witnesses,
        }));
    }
}
