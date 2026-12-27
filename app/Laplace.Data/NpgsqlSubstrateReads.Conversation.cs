using Npgsql;
using NpgsqlTypes;

namespace Laplace.Data;

public static class RecallShape
{
    public const int Depth = 4, Breadth = 5, Limit = 40;

    public static bool UsesFrontier(string shape) => shape is "walk" or "reason" or "is_a" or "what_is";
    public static bool Supports(string shape) => UsesFrontier(shape) ||
        shape is "define" or "describe" or "related" or "complete";

    public static string? InvalidInput(string shape, bool second, string? relation, string? language,
        int? depth, int? breadth, int? limit)
    {
        if (!Supports(shape)) return $"Unknown recall shape '{shape}'.";
        if (shape is "reason" or "is_a")
        {
            if (!second) return $"Shape '{shape}' requires topic2.";
        }
        else if (second && shape != "related") return $"Shape '{shape}' does not accept topic2.";
        if (shape == "related" && string.IsNullOrWhiteSpace(relation)) return "Shape 'related' requires relation_type.";
        if (relation != null && shape is not ("related" or "walk" or "reason"))
            return $"Shape '{shape}' does not accept relation_type.";
        if (relation != null && string.IsNullOrWhiteSpace(relation)) return "relation_type cannot be empty.";
        if (language != null && shape is not ("define" or "describe" or "what_is" or "related"))
            return $"Shape '{shape}' does not accept lang.";
        if (!UsesFrontier(shape))
        {
            if (depth != null) return $"Shape '{shape}' does not accept depth.";
            if (breadth != null) return $"Shape '{shape}' does not accept breadth.";
        }
        if (depth < 0 || breadth < 0 || limit < 0) return "Work counts must be nonnegative.";
        return null;
    }
}

public static partial class NpgsqlSubstrateReads
{
    public readonly record struct ConverseReplyRow(string Reply, decimal? EffMu, long? Witnesses);

    private static ConverseReplyRow MapConverseReply(NpgsqlDataReader r) => new(
        r.IsDBNull(0) ? "" : r.GetString(0),
        r.IsDBNull(1) ? null : (decimal)r.GetDouble(1),
        r.IsDBNull(2) ? null : r.GetInt64(2));

    private const string ConverseIntentSql = """
        SELECT reply, eff_mu, witnesses
        FROM public.laplace_converse_intent(
            $1::text, $2::bytea, $3::bytea, $4::text, $5::int4[], $6::text, $7::bytea[],
            $8::int4, $9::int4, $10::int4, $11::boolean, $12::boolean, $13::text)
        """;

    private static void BindConverseIntent(
        NpgsqlParameterCollection p,
        string shape,
        byte[]? topic = null,
        byte[]? topic2 = null,
        string? relType = null,
        int[]? bands = null,
        string? lang = null,
        byte[][]? contextIds = null,
        int depth = RecallShape.Depth,
        int breadth = RecallShape.Breadth,
        int limit = RecallShape.Limit,
        bool directed = false,
        bool useGeometry = false,
        string? prompt = null)
    {
        p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = shape });
        p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = (object?)topic ?? DBNull.Value });
        p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = (object?)topic2 ?? DBNull.Value });
        p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)relType ?? DBNull.Value });
        p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Integer, Value = (object?)bands ?? DBNull.Value });
        p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)lang ?? DBNull.Value });
        p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = (object?)contextIds ?? DBNull.Value });
        p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = depth });
        p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = breadth });
        p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = limit });
        p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Boolean, Value = directed });
        p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Boolean, Value = useGeometry });
        p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)prompt ?? DBNull.Value });
    }

    private static void ValidateBands(int[]? bands)
    {
        if (bands is null) return;
        foreach (var b in bands)
        {
            if (b is < 1 or > 5)
                throw new ArgumentException($"Unknown relation band {b}. Valid bands are 1..5.", nameof(bands));
        }
    }

    public static Task<IReadOnlyList<ConverseReplyRow>> RecallSessionAsync(
        NpgsqlConnection conn, string prompt, byte[]? session, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        if (session is not null && session.Length != 16)
            throw new ArgumentException("Session identifier must be a 16-byte BLAKE3-128 ID.", nameof(session));
        byte[]? topic = string.IsNullOrWhiteSpace(prompt) ? session : null;
        byte[][]? contextIds = session is { Length: 16 } ? [session] : null;
        return NpgsqlRead.ReadRowsAsync(conn, ConverseIntentSql, MapConverseReply,
            p => BindConverseIntent(p, "session", topic: topic, contextIds: contextIds, limit: 24, prompt: prompt),
            ct: ct, label: "recall_session", onError: onError);
    }

    public static async Task<IReadOnlyList<ConverseReplyRow>> RecallSessionAsync(
        NpgsqlDataSource dataSource, string prompt, byte[]? session, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        return await RecallSessionAsync(conn, prompt, session, ct, onError).ConfigureAwait(false);
    }

    public static Task<IReadOnlyList<ConverseReplyRow>> RecallIntentAsync(
        NpgsqlDataSource dataSource, string shape, byte[] topic, byte[]? topic2,
        string? relationType, string? lang, byte[][]? contextIds, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null,
        int? depth = null, int? breadth = null, int? rowLimit = null)
    {
        string normalized = (shape ?? string.Empty).Trim().ToLowerInvariant();
        string? rel = string.IsNullOrWhiteSpace(relationType) ? null : relationType.Trim();
        string? langTrimmed = string.IsNullOrWhiteSpace(lang) ? null : lang.Trim();
        byte[][]? ctx = contextIds is { Length: > 0 } ? contextIds : null;

        var error = RecallShape.InvalidInput(normalized, topic2 != null, relationType, lang, depth, breadth, rowLimit);
        if (error != null) throw new ArgumentException(error);
        if (depth == 0 || breadth == 0 || rowLimit == 0)
            return Task.FromResult<IReadOnlyList<ConverseReplyRow>>([]);
        int limit = rowLimit ?? RecallShape.Limit;
        return NpgsqlRead.ReadRowsAsync(dataSource, ConverseIntentSql, MapConverseReply,
            p => BindConverseIntent(p, normalized, topic: topic, topic2: topic2, relType: rel, lang: langTrimmed, contextIds: ctx,
                depth: depth ?? RecallShape.Depth, breadth: breadth ?? RecallShape.Breadth, limit: limit),
            ct: ct, label: $"recall_intent_{normalized}", onError: onError);
    }

    public readonly record struct CompletionRow(
        string ObjectIdHex, string TypeIdHex, decimal EffectiveMu, long Witnesses, string ObjectLabel);

    public static Task<IReadOnlyList<CompletionRow>> CompletionsAsync(
        NpgsqlConnection conn, string prompt, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT encode(c.id, 'hex'),
                   repeat('0', 32),
                   c.total_times::numeric,
                   c.total_paths,
                   c.label
            FROM public.laplace_completions($1::text, $2::int4) c
            """;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new CompletionRow(r.GetString(0), r.GetString(1), r.GetDecimal(2), r.GetInt64(3), r.GetString(4)),
            p =>
            {
                p.AddWithValue(prompt);
                p.AddWithValue(limit);
            }, ct: ct, label: "completions", onError: onError);
    }

    public readonly record struct WalkBranchStepRow(
        int Depth, string[] PathHex, string[] TypePathHex, string EntityIdHex, string EntityLabel,
        decimal EffMu, decimal PathMu, long Witnesses);

    public static Task<IReadOnlyList<WalkBranchStepRow>> ExplainTraceStepsAsync(
        NpgsqlConnection conn, string prompt, int depth, int beam, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT w.hops,
                   w.path_hex,
                   w.claim_hex,
                   encode(w.entity_id, 'hex'),
                   coalesce(w.entity_label, encode(w.entity_id, 'hex')),
                   w.confidence::numeric,
                   w.cost::numeric,
                   w.witnesses
            FROM public.laplace_walk_trace($1::text, NULL::text, NULL::text, $2, $3, $4) w
            """;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new WalkBranchStepRow(
                r.GetInt32(0), r.GetFieldValue<string[]>(1), r.GetFieldValue<string[]>(2),
                r.GetString(3), r.GetString(4), r.GetDecimal(5), r.GetDecimal(6), r.GetInt64(7)),
            p =>
            {
                p.AddWithValue(prompt);
                p.AddWithValue(depth);
                p.AddWithValue(beam);
                // Explain returns the complete walk. int4 is the SQL row-count type.
                p.AddWithValue(int.MaxValue);
            }, ct: ct, label: "explain_trace_steps", onError: onError);
    }

    public readonly record struct WalkBranchRow(
        int Depth, string Path, decimal EffMu, decimal PathMu, long Witnesses);

    public static Task<IReadOnlyList<WalkBranchRow>> WalkBranchesAsync(
        NpgsqlDataSource dataSource, string? prompt, string? entityHex, string? relationType,
        int depth, int breadth, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null, int limit = 100)
    {
        const string sql = """
            SELECT w.hops,
                   w.chain_text,
                   w.confidence::numeric,
                   w.cost::numeric,
                   w.witnesses
            FROM public.laplace_walk_trace($1::text, $2::text, $3::text, $4, $5, $6) w
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new WalkBranchRow(r.GetInt32(0), r.GetString(1), r.GetDecimal(2), r.GetDecimal(3), r.GetInt64(4)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)prompt ?? DBNull.Value });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)entityHex ?? DBNull.Value });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)relationType ?? DBNull.Value });
                p.AddWithValue(depth);
                p.AddWithValue(breadth);
                p.AddWithValue(limit);
            }, ct: ct, label: "walk_branches", onError: onError);
    }

    public readonly record struct QueryShapeRow(
        string Shape, string Summary, bool NeedsTopic2, bool NeedsType, bool AcceptsLang);

    public static async Task<IReadOnlyList<QueryShapeRow>> QueryShapesAsync(
        NpgsqlDataSource dataSource, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string probeSql = """
            SELECT to_regprocedure('public.laplace_converse_intent(text,bytea,bytea,text,integer[],text,bytea[],integer,integer,integer,boolean,boolean,text)') IS NOT NULL,
                   to_regprocedure('public.laplace_neighbors4d(bytea,double precision,double precision,double precision,double precision,double precision[],integer,integer,double precision,integer)') IS NOT NULL,
                   to_regprocedure('public.laplace_walk_continuations(bytea,integer,integer,double precision,integer,bigint)') IS NOT NULL
            """;
        var available = await NpgsqlRead.ReadRowsAsync(
            dataSource, probeSql, static r => (Converse: r.GetBoolean(0), Neighbors: r.GetBoolean(1), Generate: r.GetBoolean(2)),
            ct: ct, label: "query_shapes", onError: onError).ConfigureAwait(false);
        var installed = available.Single();
        var shapes = new List<QueryShapeRow>();
        if (installed.Converse) shapes.AddRange(new QueryShapeRow[]
        {
            new("define", "Definitional assertions for a topic", false, false, true),
            new("describe", "Definitions and highest-standing assertions for a topic", false, false, true),
            new("what_is", "Taxonomic supertype (hypernym) assertions", false, false, true),
            new("related", "Rated assertions filtered by relation type", false, true, true),
            new("is_a", "Test taxonomic hypernym chain between two topics", true, false, false),
            new("reason", "Shortest rated chain between two topics", true, false, false),
            new("walk", "Best-first rated beam walk from a topic", false, false, false),
            new("complete", "Forward trajectory suffix continuation", false, false, false),
            new("path", "Path between two topics", true, false, false),
            new("beam", "Rated paths with optional relation or band filters", false, false, false),
            new("band_facts", "Claims in selected relation bands", false, false, false),
        });
        if (installed.Neighbors) shapes.Add(new("neighbors", "Neighbors by form", false, false, false));
        if (installed.Generate) shapes.Add(new("generate", "Ordered continuations from a topic", false, false, false));
        return shapes;
    }

    public readonly record struct RelationBandRow(
        int Band, string Name, double Rank, long RelationTypes, long ConsensusRows);

    public static Task<IReadOnlyList<RelationBandRow>> RelationBandsAsync(
        NpgsqlDataSource dataSource, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT band, name, rank::float8, relation_types, consensus_rows
            FROM public.laplace_relation_bands()
            ORDER BY band ASC
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new RelationBandRow(r.GetInt32(0), r.GetString(1), r.GetDouble(2), r.GetInt64(3), r.GetInt64(4)),
            ct: ct, label: "relation_bands", onError: onError);
    }

    public static Task<IReadOnlyList<ConverseReplyRow>> BandFactsAsync(
        NpgsqlDataSource dataSource, byte[] topic, int[]? bands, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        ValidateBands(bands);
        return NpgsqlRead.ReadRowsAsync(dataSource, ConverseIntentSql, MapConverseReply,
            p => BindConverseIntent(p, "band_facts", topic: topic, bands: bands is { Length: > 0 } ? bands : null, limit: Math.Max(0, limit)),
            ct: ct, label: "band_facts", onError: onError);
    }

    public static Task<IReadOnlyList<ConverseReplyRow>> WalkStrongestAsync(
        NpgsqlDataSource dataSource, byte[] topic, int depth, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null) =>
        WalkBranchesBeamAsync(dataSource, topic, null, null, depth, 8, 20, ct, onError);

    public static Task<IReadOnlyList<ConverseReplyRow>> WalkBranchesBeamAsync(
        NpgsqlDataSource dataSource, byte[] topic, string? relationType, int[]? bands,
        int depth, int breadth, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        ValidateBands(bands);
        string? rel = string.IsNullOrWhiteSpace(relationType) ? null : relationType.Trim();
        return NpgsqlRead.ReadRowsAsync(dataSource, ConverseIntentSql, MapConverseReply,
            p => BindConverseIntent(
                p, "walk_beam", topic: topic, relType: rel,
                bands: bands is { Length: > 0 } ? bands : null,
                depth: Math.Max(1, depth), breadth: Math.Max(1, breadth), limit: Math.Max(0, limit)),
            ct: ct, label: "walk_branches_beam", onError: onError);
    }

    public static Task<IReadOnlyList<ConverseReplyRow>> AstarPathAsync(
        NpgsqlDataSource dataSource, byte[] topic, byte[] topic2, int depth,
        bool directed, bool useGeometry, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        return NpgsqlRead.ReadRowsAsync(dataSource, ConverseIntentSql, MapConverseReply,
            p => BindConverseIntent(
                p, "astar", topic: topic, topic2: topic2,
                depth: Math.Max(1, depth), limit: 20, directed: directed, useGeometry: useGeometry),
            ct: ct, label: "astar_path", onError: onError);
    }

    public static Task<IReadOnlyList<ConverseReplyRow>> WalkContinuationsAsync(
        NpgsqlDataSource dataSource, byte[] topic, int steps, int maxStride,
        double spread, int breadth, long? seed, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT w.reply, w.times::numeric, w.paths
            FROM public.laplace_walk_continuations($1::bytea, $2::int4, $3::int4, $4::float8, $5::int4, $6::int8) w
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new ConverseReplyRow(
                r.IsDBNull(0) ? "" : r.GetString(0),
                r.IsDBNull(1) ? null : r.GetDecimal(1),
                r.IsDBNull(2) ? null : r.GetInt64(2)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic });
                p.AddWithValue(Math.Max(1, steps));
                p.AddWithValue(maxStride);
                p.AddWithValue(spread);
                p.AddWithValue(Math.Max(1, breadth));
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bigint, Value = (object?)seed ?? DBNull.Value });
            }, ct: ct, label: "walk_continuations", onError: onError);
    }
}
