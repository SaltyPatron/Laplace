using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using Laplace.Agents;
using Laplace.Data;
using Laplace.Engine.Core;
using Laplace.Ops;
using Npgsql;

namespace Laplace.Mcp;

public sealed partial class SubstrateTools
{
    public sealed record WorkspaceSnapshot(string RootPath, IReadOnlyList<WorkspaceFileEntry> Files)
    {
        public int FileCount => Files.Count;
    }

    public sealed record WorkspaceFileEntry(
        string RelativePath,
        string FullPath,
        string Content,
        HashSet<Hash128> Tokens);

    private static readonly Lock WorkspaceIndexLock = new();
    private static WorkspaceSnapshot? _workspaceSnapshot;

    private static readonly HashSet<string> IndexedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".c", ".h", ".cpp", ".hpp", ".sql", ".ts", ".tsx", ".js", ".py", ".ps1", ".sh", ".md", ".recipe",
    };

    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".vscode", ".idea", ".pytest_cache", "__pycache__", ".venv", "venv",
        "bin", "obj", "node_modules", "dist", "target", "packages", "work", "artifacts",
        "Laplace-Refactor",
    };

    private (string, bool) Ask(JsonObject? args, CancellationToken ct)
    {
        string prompt = Req(args, "prompt");
        string? agentRef = Opt(args, "agent");
        string? system = Opt(args, "system");
        int? maxTokens = OptInt(args, "max_tokens");
        double? temperature = OptDouble(args, "temperature");

        var catalog = AgentCatalog.Load();
        var target = catalog.Resolve(agentRef ?? catalog.DefaultReference());
        var reply = AgentClient.AskAsync(target, new AgentRequest(prompt, system, maxTokens, temperature), TimeSpan.FromSeconds(120), ct)
            .GetAwaiter().GetResult();

        return (new JsonObject
        {
            ["agent"] = reply.Agent,
            ["provider"] = reply.Provider,
            ["model"] = reply.Model,
            ["text"] = reply.Text,
            ["finish_reason"] = reply.FinishReason,
            ["input_tokens"] = reply.InputTokens,
            ["output_tokens"] = reply.OutputTokens,
            ["latency_ms"] = reply.LatencyMs,
            ["attempts"] = reply.Attempts,
        }.ToJsonString(), false);
    }

    private (string, bool) AgentRoutes()
    {
        var catalog = AgentCatalog.Load();
        return JsonRows(catalog.Describe().Select(d => new JsonObject
        {
            ["name"] = d.Name,
            ["provider"] = d.Provider,
            ["model"] = d.Model,
            ["base_url"] = d.BaseUrl,
            ["credentialed"] = d.Credentialed,
            ["is_alias"] = d.IsAlias,
            ["is_default"] = d.IsDefault,
        }));
    }

    private (string, bool) Ingest(JsonObject? args, CancellationToken ct)
    {
        if (_owner is not null)
            return ("ingest is not available to remote sessions.", true);
        string source = Req(args, "source");
        string? path = Opt(args, "path");
        int timeoutSeconds = PositiveInt(args, "timeout_seconds", 600);
        return IngestProcessCommand.Run(source, path ?? string.Empty, timeoutSeconds, () => IngestProcessRunner.Start(source, path));
    }

    private static (string, bool) Help(JsonObject? args)
    {
        string? name = Opt(args, "name");
        if (string.IsNullOrWhiteSpace(name))
        {
            var list = new JsonArray(
                ToolCatalog.Select(t => (JsonNode)new JsonObject { ["name"] = t.Name, ["summary"] = t.Summary }).ToArray());
            return (new JsonObject { ["tools"] = list }.ToJsonString(), false);
        }

        var spec = ToolCatalog.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));
        if (spec is null)
            return ($"unknown tool: {name}", true);

        return (new JsonObject
        {
            ["name"] = spec.Name,
            ["summary"] = spec.Summary,
            ["description"] = spec.Description,
            ["inputSchema"] = spec.BuildSchema(),
        }.ToJsonString(), false);
    }

    private static JsonNode? ToJson(object? value) => value switch
    {
        null => null,
        JsonNode node => node.DeepClone(),
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        int i => JsonValue.Create(i),
        long l => JsonValue.Create(l),
        double d => double.IsFinite(d) ? JsonValue.Create(d) : JsonValue.Create(d.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        float f => float.IsFinite(f) ? JsonValue.Create(f) : JsonValue.Create(f.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        decimal m => JsonValue.Create(m),
        byte[] bytes => JsonValue.Create(Convert.ToHexStringLower(bytes)),
        DateTime dt => JsonValue.Create(dt.ToUniversalTime().ToString("O")),
        DateTimeOffset dto => JsonValue.Create(dto.ToUniversalTime().ToString("O")),
        _ => JsonValue.Create(value.ToString()),
    };

    private static JsonObject Tool(string name, string description, JsonObject inputSchema) => new()
    {
        ["name"] = name,
        ["description"] = description,
        ["inputSchema"] = inputSchema,
    };

    private static JsonObject Schema(params (string Name, string Type, string Description, bool Required)[] props)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var (name, type, description, isRequired) in props)
        {
            var propSchema = new JsonObject
            {
                ["type"] = type,
                ["description"] = description,
            };
            if (string.Equals(type, "array", StringComparison.Ordinal))
                propSchema["items"] = new JsonObject { ["type"] = "string" };
            properties[name] = propSchema;
            if (isRequired) required.Add(name);
        }

        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
        };
        if (required.Count > 0) schema["required"] = required;
        return schema;
    }

    private static string Req(JsonObject? args, string name) =>
        Opt(args, name) ?? throw new ArgumentException($"missing required parameter '{name}'");

    private static string? Opt(JsonObject? args, string name) => NodeText(args, name);

    private static string? NodeText(JsonObject? args, string name)
    {
        if (args?[name] is JsonValue val && val.TryGetValue<string>(out var s))
            return s;
        return null;
    }

    private (string, bool) PipelineStatus(JsonObject? _, CancellationToken ct)
    {
        using var conn = _dbReadOnly.OpenConnectionAsync(ct).AsTask().GetAwaiter().GetResult();
        var readiness = NpgsqlSubstrateReads.ReadinessInventoryAsync(conn, ct).GetAwaiter().GetResult();
        return (new JsonObject
        {
            ["estimated_entities"] = readiness.EstimatedEntities,
            ["estimated_consensus"] = readiness.EstimatedConsensus,
            ["has_entities"] = readiness.HasEntities,
            ["has_consensus"] = readiness.HasConsensus,
            ["missing_native_api"] = new JsonArray(readiness.MissingNativeApi.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
            ["missing_native_indexes"] = new JsonArray(readiness.MissingNativeIndexes.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
        }.ToJsonString(), false);
    }

    private static int Int(JsonObject? args, string name, int fallback) =>
        args?.ContainsKey(name) == true
            ? OptInt(args, name) ?? throw new ArgumentException($"{name} must be an integer.")
            : fallback;

    private static int PositiveInt(JsonObject? args, string name, int fallback)
    {
        int value = Int(args, name, fallback);
        return value > 0 ? value : throw new ArgumentException($"{name} must be positive.");
    }

    private static int? OptInt(JsonObject? args, string name) =>
        args?[name] is JsonValue val && val.TryGetValue<int>(out var v) ? v : null;

    private static double? OptDouble(JsonObject? args, string name) =>
        args?[name] is JsonValue val && val.TryGetValue<double>(out var v) ? v : null;

    private static bool? OptBool(JsonObject? args, string name) =>
        args?[name] is JsonValue val && val.TryGetValue<bool>(out var v) ? v : null;

    private (string, bool) Embeddings(JsonObject? args, CancellationToken ct)
    {
        var inputs = new List<string>();
        if (Opt(args, "input") is { } single && !string.IsNullOrEmpty(single))
            inputs.Add(single);
        if (args?["inputs"] is JsonArray arr)
        {
            foreach (var item in arr)
            {
                if (item is JsonValue val && val.TryGetValue<string>(out var s) && !string.IsNullOrEmpty(s))
                    inputs.Add(s);
            }
        }
        if (inputs.Count == 0)
            return ("embeddings requires 'input' or non-empty 'inputs'", true);

        bool includeMeaning = OptBool(args, "include_meaning") == true;
        int meaningLimit = PositiveInt(args, "meaning_limit", 8);

        NpgsqlConnection? conn = includeMeaning ? _dbReadOnly.OpenConnectionAsync(ct).AsTask().GetAwaiter().GetResult() : null;
        try
        {
            var results = new JsonArray();
            foreach (var text in inputs)
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(text);
                using var tree = TextDecomposer.Run(utf8);
                uint rootIdx = tree.NaturalUnitIndex();
                var root = tree.GetNode(rootIdx);
                double x, y, z, m;
                unsafe
                {
                    x = root.Coord[0];
                    y = root.Coord[1];
                    z = root.Coord[2];
                    m = root.Coord[3];
                }
                double radius = Math.Sqrt(x * x + y * y + z * z + m * m);

                var itemObj = new JsonObject
                {
                    ["input"] = text,
                    ["id"] = root.Id.ToHex(),
                    ["tier"] = root.Tier,
                    ["nodes"] = tree.NodeCount,
                    ["coord"] = new JsonArray(x, y, z, m),
                    ["radius"] = radius,
                };

                if (conn is not null)
                {
                    var segs = TextDecomposer.WordSegments(utf8);
                    var words = segs.Select(s => Encoding.UTF8.GetString(utf8, s.Offset, s.Length)).Distinct().ToArray();
                    var lookupRows = NpgsqlSubstrateReads.EmbeddingLookupAsync(conn, text, meaningLimit, true, ct, constituentTerms: words)
                        .GetAwaiter().GetResult();
                    var neighbors = new JsonArray();
                    foreach (var nr in lookupRows.Where(r => r.Kind == 1))
                    {
                        neighbors.Add(new JsonObject
                        {
                            ["entity_id"] = nr.EntityId is null ? null : Convert.ToHexStringLower(nr.EntityId),
                            ["relation"] = nr.Relation,
                            ["label"] = nr.ObjectLabel,
                            ["eff_mu"] = nr.EffMu,
                            ["witnesses"] = nr.Witnesses,
                        });
                    }
                    itemObj["meaning"] = neighbors;
                }

                results.Add(itemObj);
            }
            return (new JsonObject { ["rows"] = results }.ToJsonString(), false);
        }
        finally
        {
            conn?.Dispose();
        }
    }

    private (string, bool) Rerank(JsonObject? args, CancellationToken ct)
    {
        string query = Req(args, "query");
        if (args?["documents"] is not JsonArray docsArray || docsArray.Count == 0)
            return ("rerank requires non-empty 'documents' array", true);

        int topN = PositiveInt(args, "top_n", docsArray.Count);
        string[] documents = new string[docsArray.Count];
        for (int i = 0; i < documents.Length; i++)
        {
            JsonNode? item = docsArray[i] is JsonObject obj ? obj["text"] : docsArray[i];
            if (item is not JsonValue value || !value.TryGetValue<string>(out var text))
                return ($"documents[{i}] must be a string or a text object", true);
            documents[i] = text;
        }

        var rows = _engine.Value.Rerank(query, documents, Math.Min(documents.Length, topN), null, ct);
        return JsonRows(rows.Select(row => new JsonObject
        {
            ["index"] = row.Index,
            ["score"] = Math.Round(row.Score, 6),
            ["word_overlap"] = Math.Round(row.Coverage, 6),
            ["frechet_distance"] = row.Frechet is double distance ? Math.Round(distance, 6) : null,
            ["document"] = documents[row.Index],
        }));
    }

    private (string, bool) CodeSearch(JsonObject? args, CancellationToken ct)
    {
        string query = Req(args, "query");
        int limit = Int(args, "limit", 16);
        int offset = Int(args, "offset", 0);
        if (limit < 1 || offset < 0) return ("limit must be positive and offset nonnegative", true);
        string? pathFilter = Opt(args, "path");
        bool includePeers = OptBool(args, "include_peers") == true;
        string source = Opt(args, "source") ?? "substrate";
        if (source is not ("substrate" or "workspace")) return ("source must be substrate or workspace", true);
        var hits = new List<JsonObject>();

        if (source == "substrate")
        {
            var keys = NpgsqlSubstrateReads.FileSearchKeys(query);
            if (keys.Length > NpgsqlSubstrateReads.MaxFileSearchKeys)
                return ($"File search supports up to {NpgsqlSubstrateReads.MaxFileSearchKeys} distinct keys.", true);
            const int previewBytes = 2048;
            var files = _engine.Value.CodeSearch(keys, pathFilter, limit, offset, previewBytes, null, ct);

            // The native walk ranks the entire result before pagination. A
            // preview may contain just one of many matching expressions.
            foreach (var file in files)
            {
                int matched = System.Numerics.BitOperations.PopCount(unchecked((ulong)file.MatchedKeys));
                double coverage = NpgsqlSubstrateReads.FileSearchCoverage(matched, keys.Length);
                hits.Add(new JsonObject
                {
                    ["file_id"] = file.File.ToHex(),
                    ["unit_id"] = file.Unit.ToHex(),
                    ["path"] = file.Path,
                    ["kind"] = $"tier-{file.Tier}",
                    ["name"] = Path.GetFileName(file.Path),
                    ["snippet"] = file.Snippet,
                    ["matched_key_count"] = matched,
                    ["score"] = coverage,
                    ["word_overlap"] = coverage,
                });
            }
            var result = new JsonObject
            {
                ["source"] = "substrate",
                ["distinct_query_keys"] = keys.Length,
                ["files_on_page"] = files.Length,
                ["offset"] = offset,
                ["rows"] = new JsonArray(hits.ToArray()),
            };
            if (includePeers) result["peers"] = SearchPeers(keys, ct);
            return (result.ToJsonString(), false);
        }

        if (_owner is not null) return ("Workspace file access requires a local MCP session.", true);
        var qTokens = ExtractWordHashes(query);
        var qTraj = TextDecomposer.ScalarCurve(query);
        var snapshot = EnsureIndex(forceReindex: false);

        var ranked = snapshot.Files
            .Where(f => string.IsNullOrWhiteSpace(pathFilter)
                || f.RelativePath.Contains(pathFilter, StringComparison.OrdinalIgnoreCase))
            .Select(f =>
            {
                double overlap = TokenOverlap(qTokens, f.Tokens);
                bool substr = f.Content.Contains(query, StringComparison.OrdinalIgnoreCase);
                return (File: f, Overlap: overlap, Substr: substr);
            })
            .Where(x => x.Substr || x.Overlap > 0.0)
            .Select(x => (x.File, x.Overlap, x.Substr,
                Frechet: Math4d.SubTrajectoryFrechet(qTraj, TextDecomposer.ScalarCurve(x.File.Content))))
            .OrderByDescending(x => x.Substr)
            .ThenByDescending(x => x.Overlap)
            .ThenBy(x => double.IsFinite(x.Frechet) ? x.Frechet : double.MaxValue)
            .ThenBy(x => x.File.RelativePath, StringComparer.Ordinal)
            .Skip(offset).Take(limit)
            .ToArray();

        foreach (var hit in ranked)
        {
            hits.Add(new JsonObject
            {
                ["path"] = hit.File.RelativePath,
                ["score"] = hit.Overlap,
                ["exact_substring"] = hit.Substr,
                ["word_overlap"] = Math.Round(hit.Overlap, 6),
                ["frechet_distance"] = double.IsFinite(hit.Frechet) ? Math.Round(hit.Frechet, 6) : null,
                ["kind"] = "file",
            });
        }

        var local = new JsonObject
        {
            ["source"] = "workspace",
            ["root"] = snapshot.RootPath,
            ["files_indexed"] = snapshot.FileCount,
            ["rows"] = new JsonArray(hits.ToArray()),
        };
        if (includePeers) local["peers"] = SearchPeers(qTokens, ct);
        return (local.ToJsonString(), false);
    }

    private JsonArray SearchPeers(IEnumerable<Hash128> keys, CancellationToken ct)
    {
        var peers = NpgsqlSubstrateReads.ResolveSemanticPeersAsync(_dbReadOnly, keys, ct)
            .GetAwaiter().GetResult() ?? throw new InvalidOperationException("Peer lookup unavailable.");
        return new JsonArray(keys.Where(peers.ContainsKey).Select(id => (JsonNode)new JsonObject
        {
            ["word_id"] = id.ToHex(),
            ["peers"] = new JsonArray(peers[id].Select(p => (JsonNode)JsonValue.Create(p.ToHex())!).ToArray()),
        }).ToArray());
    }
    private (string, bool) Reindex(JsonObject? args, CancellationToken ct)
    {
        if (_owner is not null)
            return ("reindex is not available to remote sessions.", true);
        bool force = OptBool(args, "force") == true;
        var snapshot = EnsureIndex(force);
        return (new JsonObject
        {
            ["root"] = snapshot.RootPath,
            ["file_count"] = snapshot.FileCount,
        }.ToJsonString(), false);
    }

    public static string ResolveWorkspaceRoot()
    {
        var configured = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_SRC");
        if (string.IsNullOrWhiteSpace(configured))
            throw new InvalidOperationException("LAPLACE_SRC is not configured; cannot resolve workspace source root.");

        var candidate = configured.Trim();
        if (File.Exists(candidate))
            throw new InvalidDataException($"LAPLACE_SRC '{candidate}' points to a file instead of a directory.");
        if (!Directory.Exists(candidate))
            throw new FileNotFoundException($"Workspace source directory '{candidate}' does not exist.", candidate);
        return Path.GetFullPath(candidate);
    }

    public static IReadOnlyList<string> DiscoverSourceFiles(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Workspace directory not found: '{root}'.");

        var enumOpts = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        var files = new List<string>();
        var stack = new Stack<string>();
        stack.Push(Path.GetFullPath(root));
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            foreach (var sub in Directory.EnumerateDirectories(dir, "*", enumOpts))
            {
                var name = Path.GetFileName(sub);
                if (!string.IsNullOrEmpty(name) && !name.StartsWith('.') && !SkippedDirectories.Contains(name))
                    stack.Push(sub);
            }
            foreach (var file in Directory.EnumerateFiles(dir, "*", enumOpts))
            {
                var ext = Path.GetExtension(file);
                if (IndexedExtensions.Contains(ext))
                    files.Add(file);
            }
        }
        files.Sort(StringComparer.Ordinal);
        return files;
    }

    public static WorkspaceSnapshot EnsureIndex(bool forceReindex = false)
    {
        string root = ResolveWorkspaceRoot();
        lock (WorkspaceIndexLock)
        {
            if (!forceReindex && _workspaceSnapshot is { } existing
                && string.Equals(existing.RootPath, root, StringComparison.OrdinalIgnoreCase))
            {
                return existing;
            }

            var paths = DiscoverSourceFiles(root);
            var entries = new WorkspaceFileEntry[paths.Count];
            var errors = new ConcurrentQueue<Exception>();

            Parallel.For(0, paths.Count, i =>
            {
                string path = paths[i];
                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                    string content = reader.ReadToEnd();
                    HashSet<Hash128> tokens = ExtractWordHashes(content);
                    entries[i] = new WorkspaceFileEntry(
                        Path.GetRelativePath(root, path).Replace('\\', '/'),
                        path,
                        content,
                        tokens);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Laplace.Ops.LaplaceLogging.For<SubstrateTools>().LogError(ex, "MCP workspace indexing failed for {FilePath}.", path);
                    errors.Enqueue(ex);
                }
            });

            if (!errors.IsEmpty)
                throw new AggregateException("One or more workspace source files failed during indexing.", errors);

            var snapshot = new WorkspaceSnapshot(root, entries);
            _workspaceSnapshot = snapshot;
            return snapshot;
        }
    }

    public static async Task<IReadOnlyDictionary<Hash128, Hash128[]>?> ResolveSemanticPeersOptionalAsync(
        NpgsqlDataSource? dataSource,
        IEnumerable<Hash128> wordIds,
        CancellationToken ct = default)
    {
        try
        {
            return await NpgsqlSubstrateReads.ResolveSemanticPeersAsync(dataSource, wordIds, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Laplace.Ops.LaplaceLogging.For<SubstrateTools>().LogWarning(ex, "MCP workspace peer lookup failed.");
            return null;
        }
    }

    private static HashSet<Hash128> ExtractWordHashes(string text) =>
        string.IsNullOrWhiteSpace(text) ? [] : NpgsqlSubstrateReads.FileSearchKeys(text).ToHashSet();
    private static double TokenOverlap(HashSet<Hash128> queryTokens, HashSet<Hash128> docTokens)
    {
        if (queryTokens.Count == 0 || docTokens.Count == 0) return 0.0;
        int hits = 0;
        foreach (var id in queryTokens)
            if (docTokens.Contains(id)) hits++;
        return (double)hits / Math.Max(1, queryTokens.Count);
    }
}
