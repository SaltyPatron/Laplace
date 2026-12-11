using Microsoft.Extensions.Logging;
using System.Text.Json.Nodes;
using Laplace.Api.Contracts;
using Laplace.Chess.Service;
using Laplace.Data;
using Laplace.Engine.Core;
using Npgsql;

namespace Laplace.Endpoints.OpenAICompat;

internal sealed partial class SubstrateClient : ISubstrateClient, IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly NpgsqlDataSource _dataSourceReadOnly;
    private readonly EngineRuntimeService? _engineRuntime;

    public SubstrateClient() : this(null, null) { }

    internal SubstrateClient(string? baseConnectionString, EngineRuntimeService? engineRuntime = null)
    {
        _engineRuntime = engineRuntime;
        _dataSource = baseConnectionString is null
            ? LaplaceDataSource.Create(SubstrateAccess.Serving, dsb =>
            {
                if (!dsb.ConnectionStringBuilder.ShouldSerialize("Minimum Pool Size"))
                    dsb.ConnectionStringBuilder.MinPoolSize =
                        Math.Min(4, dsb.ConnectionStringBuilder.MaxPoolSize);
            }, null)
            : LaplaceDataSource.Create(SubstrateAccess.Serving, baseConnectionString);
        // Read-only is enforced by the server session. Each command sets its own
        // timeout; a datasource-wide statement_timeout would override it.
        _dataSourceReadOnly = LaplaceDataSource.Create(SubstrateAccess.Serving, dsb =>
        {
            if (baseConnectionString is null &&
                !dsb.ConnectionStringBuilder.ShouldSerialize("Minimum Pool Size"))
                dsb.ConnectionStringBuilder.MinPoolSize =
                    Math.Min(2, dsb.ConnectionStringBuilder.MaxPoolSize);
            dsb.ConnectionStringBuilder.CommandTimeout =
                InstalledOpInvoker.DefaultCommandTimeoutSeconds;
            var options = dsb.ConnectionStringBuilder.Options;
            dsb.ConnectionStringBuilder.Options = string.IsNullOrWhiteSpace(options)
                ? "-c default_transaction_read_only=on"
                : options + " -c default_transaction_read_only=on";
        }, baseConnectionString);
    }

    internal NpgsqlDataSource DataSource => _dataSource;

    public Task<IReadOnlyDictionary<Hash128, Hash128[]>?> ResolveSemanticPeersAsync(
        IEnumerable<Hash128> wordIds, CancellationToken ct) =>
        Laplace.Mcp.SubstrateTools.ResolveSemanticPeersOptionalAsync(_dataSourceReadOnly, wordIds, ct);

    public async Task<IReadOnlyDictionary<Hash128, double>?> ResolveWordSalienceAsync(
        IReadOnlyList<Hash128> wordIds, CancellationToken ct)
    {
        if (wordIds.Count == 0)
            return new Dictionary<Hash128, double>();
        try
        {
            return await NpgsqlSubstrateReads.ComputeSalienceAsync(
                _dataSourceReadOnly, wordIds, ct, TranslateSubstrateError).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or PostgresException or SubstrateUnavailableException or SubstrateQueryException)
        {
            if (ct.IsCancellationRequested) throw;
            Laplace.Ops.LaplaceLogging.For<SubstrateClient>().LogWarning(ex, "Word salience lookup failed; continuing without salience weighting.");
            return null;
        }
    }

    public async Task<IReadOnlyList<RoyaltyAttributionShare>> ResolveSourceAttributionAsync(
        IReadOnlyList<string> claimIdsHex,
        IReadOnlyList<string>? scopeWitnessIdsHex,
        CancellationToken ct)
    {
        byte[][] ParseHexIds(IReadOnlyList<string>? list)
        {
            if (list is null || list.Count == 0) return Array.Empty<byte[]>();
            var res = new List<byte[]>(list.Count);
            foreach (var h in list)
            {
                if (string.IsNullOrWhiteSpace(h) || h.Length != 32) continue;
                try { res.Add(Convert.FromHexString(h)); }
                catch (FormatException) { }
            }
            return res.ToArray();
        }

        var claimBytes = ParseHexIds(claimIdsHex);
        var scopeBytes = ParseHexIds(scopeWitnessIdsHex);
        if (claimBytes.Length == 0 && scopeBytes.Length == 0)
            return Array.Empty<RoyaltyAttributionShare>();

        try
        {
            await using var conn = await _dataSourceReadOnly.OpenConnectionAsync(ct).ConfigureAwait(false);
            if (claimBytes.Length > 0)
            {
                const string sql = """
                    SELECT encode(public.blake3_send(a.source_id), 'hex'),
                           a.share_bp,
                           a.games,
                           a.fisher_weight
                    FROM public.laplace_source_attribution(
                        ARRAY(SELECT public.blake3_from_bytea(x) FROM unnest($1::bytea[]) AS x),
                        ARRAY(SELECT public.blake3_from_bytea(y) FROM unnest($2::bytea[]) AS y)) a
                    WHERE a.share_bp > 0
                    ORDER BY a.share_bp DESC, a.source_id ASC
                    """;
                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Bytea, Value = claimBytes });
                cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Bytea, Value = scopeBytes });
                var shares = new List<RoyaltyAttributionShare>();
                await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                {
                    shares.Add(new RoyaltyAttributionShare(
                        SourceIdHex: r.GetString(0),
                        ShareBp: r.GetInt32(1),
                        HitCount: r.GetInt64(2),
                        TotalWeight: r.GetDouble(3)));
                }
                return shares;
            }
            else
            {
                // Scoped export without explicit claim IDs: walk each witness trunk's physicality
                // containment index via laplace_contained_series instead of seq-scanning attestation.
                const string sql = """
                    SELECT encode(public.blake3_send(s.source_id), 'hex'),
                           s.share_bp,
                           s.games,
                           s.fisher_weight
                    FROM (
                        SELECT ARRAY(SELECT public.blake3_from_bytea(y) FROM unnest($1::bytea[]) AS y) AS ids
                    ) sc,
                    public.laplace_source_attribution(
                        ARRAY(
                            SELECT DISTINCT cs.claim
                            FROM public.laplace_contained_series(sc.ids) cs
                            WHERE cs.claim IS NOT NULL AND cs.games > 0
                            LIMIT 4096
                        ),
                        sc.ids) s
                    WHERE s.share_bp > 0
                    ORDER BY s.share_bp DESC, s.source_id ASC
                    """;
                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Bytea, Value = scopeBytes });
                var shares = new List<RoyaltyAttributionShare>();
                await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                {
                    shares.Add(new RoyaltyAttributionShare(
                        SourceIdHex: r.GetString(0),
                        ShareBp: r.GetInt32(1),
                        HitCount: r.GetInt64(2),
                        TotalWeight: r.GetDouble(3)));
                }
                return shares;
            }
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or PostgresException)
        {
            if (ct.IsCancellationRequested) throw;
            Laplace.Ops.LaplaceLogging.For<SubstrateClient>().LogWarning(ex, "Source attribution resolution failed.");
            return Array.Empty<RoyaltyAttributionShare>();
        }
    }

    private readonly SemaphoreSlim _witnessLabelGate = new(1, 1);
    private Dictionary<string, string>? _witnessLabelCache;
    private DateTimeOffset _witnessLabelCachedAt;

    public async Task<IReadOnlyDictionary<string, string>> ResolveWitnessLabelsAsync(
        IReadOnlyList<string> witnessIdsHex,
        CancellationToken ct)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (witnessIdsHex.Count == 0)
            return result;

        var cached = _witnessLabelCache;
        if (cached is null || DateTimeOffset.UtcNow - _witnessLabelCachedAt >= TimeSpan.FromMinutes(2))
        {
            await _witnessLabelGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_witnessLabelCache is null || DateTimeOffset.UtcNow - _witnessLabelCachedAt >= TimeSpan.FromMinutes(2))
                {
                    await using var conn = await _dataSourceReadOnly.OpenConnectionAsync(ct).ConfigureAwait(false);
                    var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var row in await NpgsqlSubstrateReads.SourceCountsApproxAsync(conn, ct, timeoutSeconds: 10).ConfigureAwait(false))
                    {
                        if (!string.IsNullOrWhiteSpace(row.IdHex) && !string.IsNullOrWhiteSpace(row.Source))
                            map[row.IdHex.Trim().ToLowerInvariant()] = row.Source.Trim();
                    }
                    _witnessLabelCache = map;
                    _witnessLabelCachedAt = DateTimeOffset.UtcNow;
                }
                cached = _witnessLabelCache;
            }
            catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
            {
                cached = _witnessLabelCache ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
            finally
            {
                _witnessLabelGate.Release();
            }
        }

        var missingBytes = new List<byte[]>();
        foreach (var raw in witnessIdsHex)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var hex = raw.Trim().ToLowerInvariant();
            if (cached is not null && cached.TryGetValue(hex, out var known) && !string.IsNullOrWhiteSpace(known))
            {
                result[hex] = known;
            }
            else if (hex.Length == 32 && hex.All(Uri.IsHexDigit))
            {
                missingBytes.Add(Convert.FromHexString(hex));
            }
        }

        if (missingBytes.Count > 0)
        {
            try
            {
                var display = await NpgsqlDisplayLabels.ReadAsync(_dataSourceReadOnly, missingBytes.ToArray(), ct).ConfigureAwait(false);
                foreach (var d in display)
                {
                    if (!string.IsNullOrWhiteSpace(d.Label))
                        result[d.IdHex.ToLowerInvariant()] = d.Label;
                }
            }
            catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
            {
                // Keep known registry witness names if ad-hoc label lookup fails.
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<CodeSymbolHit>> SearchCodeSymbolsAsync(
        string query, string? path, int limit, int offset, CancellationToken ct)
    {
        var trace = NativeTextDecomposition.ComputeTrace(query);
        var termBytes = trace.WordIds
            .Where(static id => id != default)
            .Distinct()
            .Take(64)
            .Select(static id => id.ToBytes())
            .ToArray();
        if (termBytes.Length == 0)
            return Array.Empty<CodeSymbolHit>();

        var rows = await NpgsqlSubstrateReads.SearchCodeFilesAsync(
            _dataSourceReadOnly, termBytes, path, limit, offset, ct, TranslateSubstrateError).ConfigureAwait(false);

        return rows.Select(static r =>
        {
            string fileName = Path.GetFileName(r.FilePath);
            string ext = Path.GetExtension(r.FilePath).TrimStart('.');
            int matchedCount = System.Numerics.BitOperations.PopCount((ulong)r.MatchedKeys);
            return new CodeSymbolHit(
                FileIdHex: r.FileIdHex,
                FilePath: r.FilePath,
                Kind: $"tier-{r.UnitTier}",
                Name: string.IsNullOrEmpty(fileName) ? r.UnitIdHex[..Math.Min(12, r.UnitIdHex.Length)] : fileName,
                Ordinal: matchedCount,
                Snippet: r.Snippet,
                Language: ext);
        }).ToArray();
    }








    public async Task<IReadOnlyList<CompletionRow>> CompletionsAsync(string prompt, int limit, CancellationToken ct)
    {
        try
        {
            await using var conn = await _dataSource.OpenConnectionAsync(ct);
            var rows = await NpgsqlSubstrateReads.CompletionsAsync(conn, prompt, Math.Max(0, limit), ct);
            return [.. rows.Select(r => new CompletionRow(
                r.ObjectIdHex, r.TypeIdHex, r.EffectiveMu, r.Witnesses, r.ObjectLabel))];
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Substrate completions query failed.", ex);
        }
    }

    public async Task<SubstrateAuditReport> AuditReportAsync(bool includeConsensus, bool includeConvergence, int topRelationLimit, CancellationToken ct)
    {
        try
        {
            await using var conn = await _dataSource.OpenConnectionAsync(ct);

            var counts = (await NpgsqlSubstrateReads.SubstrateCountsAsync(conn, ct))
                .Select(r => new SubstrateCount(r.Metric, r.Value))
                .ToList();

            ConsensusHealth? consensus = null;
            if (includeConsensus)
                consensus = await ReadConsensusHealthAsync(conn, exactBudgetSeconds: 20, ct);

            long? multiSource = null;
            if (includeConvergence)
                multiSource = await TryReadMultiSourceCountAsync(conn, budgetSeconds: 20, ct);

            var topRelations = await ReadTopRelationsAsync(conn, Math.Max(0, topRelationLimit), ct);
            return new SubstrateAuditReport(counts, consensus, multiSource, topRelations);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Substrate audit query failed.", ex);
        }
    }

    public async Task<SubstrateVisualizationGraph> VisualizationGraphAsync(int limit, bool includeGeometry, bool includeEvidence, CancellationToken ct)
    {
        try
        {
            await using var conn = await _dataSource.OpenConnectionAsync(ct);
            var samples = await NpgsqlSubstrateReads.ConstellationSampleAsync(
                conn, Math.Max(0, limit), ct);
            if (samples.Count == 0)
                return new SubstrateVisualizationGraph([], []);

            var sampleHex = samples.Select(s => s.IdHex).ToList();
            var labels = await ReadDisplayLabelsAsync(conn, sampleHex, ct);
            var nodeIds = samples.Select(s => Convert.FromHexString(s.IdHex)).ToArray();

            var evidence = new long?[samples.Count];
            if (includeEvidence)
            {
                foreach (var row in await NpgsqlSubstrateReads.EvidenceCountsBatchAsync(conn, nodeIds, ct))
                {
                    var idx = (int)row.Ordinal - 1;
                    if ((uint)idx < (uint)evidence.Length) evidence[idx] = row.Count;
                }
            }

            var output = new List<VisualizationNode>(samples.Count);
            for (var i = 0; i < samples.Count; i++)
            {
                var sample = samples[i];
                output.Add(new VisualizationNode(
                    IdHex: sample.IdHex,
                    Label: DisplayLabel(labels, sample.IdHex, sample.IdHex),
                    X: includeGeometry ? sample.X : null,
                    Y: includeGeometry ? sample.Y : null,
                    Z: includeGeometry ? sample.Z : null,
                    M: includeGeometry ? sample.M : null,
                    Radius: includeGeometry ? sample.Radius : null,
                    Constituents: includeGeometry ? sample.Constituents : null,
                    EvidenceRows: evidence[i]));
            }

            // The nodes are a spatial sample of physicality coordinates. Edges between
            // sampled nodes are not implied by that sample, so none are returned.
            return new SubstrateVisualizationGraph(output, []);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Substrate visualization query failed.", ex);
        }
    }

    public async Task<IReadOnlyList<ExplainTraceStep>> ExplainTraceAsync(string prompt, int depth, int beam, bool includeEvidence, CancellationToken ct)
    {
        try
        {
            await using var conn = await _dataSource.OpenConnectionAsync(ct);
            var steps = await NpgsqlSubstrateReads.ExplainTraceStepsAsync(
                conn, prompt, Math.Max(0, depth), Math.Max(0, beam), ct);
            var rows = steps.Select(s => new ExplainTraceStep(
                Depth: s.Depth,
                PathHex: s.PathHex,
                TypePathHex: s.TypePathHex,
                EntityIdHex: s.EntityIdHex,
                EntityLabel: s.EntityLabel,
                EffectiveMu: s.EffMu,
                PathMu: s.PathMu,
                Witnesses: s.Witnesses,
                Evidence: Array.Empty<EvidenceSample>())).ToList();

            if (!includeEvidence || rows.Count == 0)
                return rows;

            // ONE round-trip: batch evidence for every step's entity via LATERAL attestations_out,
            // then bucket client-side. Distinct ids collapse the (frequently repeated) entity_ids.
            var distinctHex = rows.Select(r => r.EntityIdHex).Distinct(StringComparer.Ordinal).ToArray();
            var ids = new byte[distinctHex.Length][];
            for (int i = 0; i < distinctHex.Length; i++)
                ids[i] = Convert.FromHexString(distinctHex[i]);

            var buckets = new Dictionary<string, List<EvidenceSample>>(StringComparer.Ordinal);
            foreach (var a in await NpgsqlSubstrateReads.AttestationsOutBatchAsync(conn, ids, perId: 5, ct))
            {
                var hex = distinctHex[(int)a.Ordinal - 1];
                if (!buckets.TryGetValue(hex, out var list))
                {
                    list = new List<EvidenceSample>();
                    buckets[hex] = list;
                }
                list.Add(new EvidenceSample(
                    TypeIdHex: a.TypeIdHex,
                    ObjectIdHex: a.ObjectIdHex,
                    SourceIdHex: a.SourceIdHex,
                    ContextIdHex: a.ContextIdHex,
                    Outcome: a.Outcome,
                    ObservationCount: a.ObservationCount));
            }

            var enriched = new List<ExplainTraceStep>(rows.Count);
            foreach (var row in rows)
            {
                IReadOnlyList<EvidenceSample> evidence =
                    buckets.TryGetValue(row.EntityIdHex, out var list) ? list : Array.Empty<EvidenceSample>();
                enriched.Add(row with { Evidence = evidence });
            }

            return enriched;
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Substrate explainability trace query failed.", ex);
        }
    }

    /// <summary>
    /// consensus.stats() scans every attestation and consensus row, so it runs under
    /// <paramref name="exactBudgetSeconds"/>; on timeout consensus.stats_approx() answers
    /// from planner estimates, with null avg/max witnesses marking the estimate. Null when
    /// both time out.
    /// </summary>
    private static async Task<ConsensusHealth?> ReadConsensusHealthAsync(
        NpgsqlConnection conn, int exactBudgetSeconds, CancellationToken ct)
    {
        static ConsensusHealth? Map(NpgsqlSubstrateReads.ConsensusStatsRow? s) =>
            s is { } v
                ? new ConsensusHealth(
                    EvidenceRows: v.EvidenceRows,
                    ConsensusRows: v.ConsensusRows,
                    DedupRatio: v.DedupRatio,
                    AvgWitnesses: v.AvgWitnesses,
                    MaxWitnesses: v.MaxWitnesses)
                : null;

        try
        {
            var exact = await NpgsqlSubstrateReads.ConsensusStatsExactAsync(
                conn, ct, timeoutSeconds: exactBudgetSeconds);
            if (exact is not null) return Map(exact);
        }
        catch (Exception ex) when (IsStatementTimeout(ex) && !ct.IsCancellationRequested)
        {
            Laplace.Ops.LaplaceLogging.For<SubstrateClient>().LogWarning(ex,
                "Exact consensus health read timed out; falling back to planner estimates.");
        }

        try
        {
            return Map(await NpgsqlSubstrateReads.ConsensusStatsApproxAsync(
                conn, ct, timeoutSeconds: DefaultCommandTimeoutSeconds));
        }
        catch (Exception ex) when (IsStatementTimeout(ex) && !ct.IsCancellationRequested)
        {
            Laplace.Ops.LaplaceLogging.For<SubstrateClient>().LogWarning(ex,
                "Estimated consensus health read also timed out; health statistics are unavailable.");
            return null;
        }
    }

    /// <summary>
    /// ops.multi_source_entity_count() groups every attestation by count(DISTINCT
    /// source_id) with no bounding index; a timeout spends the whole budget in I/O and
    /// still yields nothing. It runs only when LAPLACE_AUDIT_MULTISOURCE=1; otherwise the
    /// field is null, which the contract reads as "not computed".
    /// </summary>
    private static bool MultiSourceCountEnabled =>
        Environment.GetEnvironmentVariable("LAPLACE_AUDIT_MULTISOURCE") == "1";

    private static async Task<long?> TryReadMultiSourceCountAsync(
        NpgsqlConnection conn, int budgetSeconds, CancellationToken ct)
    {
        if (!MultiSourceCountEnabled) return null;
        try
        {
            return await NpgsqlSubstrateReads.MultiSourceEntityCountAsync(
                conn, ct, timeoutSeconds: budgetSeconds);
        }
        catch (Exception ex) when (IsStatementTimeout(ex) && !ct.IsCancellationRequested)
        {
            Laplace.Ops.LaplaceLogging.For<SubstrateClient>().LogWarning(ex,
                "Exact multi-source health count exceeded its query budget; the count is unavailable.");
            return null;
        }
    }

    /// <summary>Npgsql surfaces a tripped CommandTimeout as NpgsqlException wrapping a
    /// TimeoutException, or as PostgresException 57014 (query_canceled) when the server
    /// processed the cancel first. Connection-level failures are neither and must keep
    /// propagating as substrate_unavailable.</summary>
    private static bool IsStatementTimeout(Exception ex) => ex switch
    {
        PostgresException pg => pg.SqlState == PostgresErrorCodes.QueryCanceled,
        NpgsqlException npg => npg.InnerException is TimeoutException,
        TimeoutException => true,
        _ => false
    };

    /// <summary>
    /// consensus.top_relations(@limit, NULL) reads the governed edge-rank expression
    /// index on every consensus leaf, so the top edges come from one bounded merge
    /// rather than a sort of the consensus table.
    /// </summary>
    private static async Task<IReadOnlyList<VisualizationEdge>> ReadTopRelationsAsync(NpgsqlConnection conn, int limit, CancellationToken ct)
    {
        var rows = await NpgsqlSubstrateReads.TopRelationsAsync(conn, limit, ct);
        return [.. rows.Select(t => new VisualizationEdge(
            SubjectIdHex: t.SubjectIdHex,
            Subject: t.Subject,
            TypeIdHex: t.TypeIdHex,
            Type: t.Type,
            ObjectIdHex: t.ObjectIdHex,
            Object: t.Object,
            EffectiveMu: t.EffMu,
            Witnesses: t.Witnesses))];
    }




    public async Task<EntityEvidence?> EvidenceAsync(string target, int limit, CancellationToken ct)
    {
        // Provenance receipts: one row per deduped (type, object) claim with its source
        // labels and witness count, not one row per source/context attestation.
        try
        {
            await using var conn = await _dataSource.OpenConnectionAsync(ct);

            byte[]? entityId = null;
            string? entityLabel = null;
            var items = new List<Laplace.Api.Contracts.LabeledEvidenceItem>(limit);

            // A FEN resolves as the id of its composed position.
            target = ChessPositionRef.RewriteFenToHex(target) ?? target;
            foreach (var r in await NpgsqlSubstrateReads.EvidenceForTargetAsync(conn, target.Trim(), limit, ct))
            {
                if (entityId is null && r.EntityId is not null)
                {
                    entityId = r.EntityId;
                    entityLabel = r.EntityLabel;
                }
                if (r.ObjectIdHex is null)
                    continue; // anchor row with no evidence
                items.Add(new Laplace.Api.Contracts.LabeledEvidenceItem(
                    TypeId: r.TypeIdHex,
                    TypeLabel: r.TypeLabel!,
                    ObjectId: r.ObjectIdHex!,
                    ObjectLabel: r.ObjectLabel!,
                    SourceId: null,
                    SourceLabel: r.SourceLabels ?? "",
                    ContextId: null,
                    Outcome: null,
                    ObservationCount: null,
                    EffMu: r.EffMu ?? 0m,
                    WitnessCount: r.WitnessCount));
            }

            if (entityId is null)
                return null;

            return new EntityEvidence(Convert.ToHexStringLower(entityId), entityLabel!, items);
        }
        catch (PostgresException pg)
        {
            throw new SubstrateQueryException(
                $"evidence query failed [{pg.SqlState}] {pg.MessageText}", pg);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Substrate evidence query failed.", ex);
        }
    }





    public async Task<ReadinessResponse> ReadinessAsync(CancellationToken ct)
    {
        try
        {
            await using var conn = await _dataSource.OpenConnectionAsync(ct);

            var inventory = await NpgsqlSubstrateReads.ReadinessInventoryAsync(conn, ct);
            long entities = inventory.EstimatedEntities, consensus = inventory.EstimatedConsensus;

            bool postgresPerfcacheReady;
            string? detail = inventory.MissingNativeApi.Length == 0 ? null
                : "Native API is missing declared functions: " + string.Join(", ", inventory.MissingNativeApi);
            if (inventory.MissingNativeIndexes.Length != 0)
            {
                var indexes = "Native indexes are missing or invalid: " + string.Join(", ", inventory.MissingNativeIndexes);
                detail = string.IsNullOrEmpty(detail) ? indexes : detail + "; " + indexes;
            }
            try
            {
                await NpgsqlSubstrateReads.PerfCacheProbeAsync(conn, ct);
                postgresPerfcacheReady = true;
            }
            catch (PostgresException pg) when (pg.SqlState == PostgresErrorCodes.ObjectNotInPrerequisiteState)
            {
                Laplace.Ops.LaplaceLogging.For<SubstrateClient>().LogWarning(pg,
                    "Readiness failed during the PostgreSQL perfcache probe.");
                postgresPerfcacheReady = false;
                detail = pg.MessageText;
            }

            // The PostgreSQL backend and this process load the T0 perfcache
            // independently; readiness requires both.
            bool processPerfcacheReady = CodepointPerfcache.IsLoaded;
            if (!processPerfcacheReady)
            {
                try
                {
                    CodepointPerfcache.LoadDefault();
                    processPerfcacheReady = true;
                }
                catch (Exception ex)
                {
                    Laplace.Ops.LaplaceLogging.For<SubstrateClient>().LogWarning(ex,
                        "Readiness failed while loading the process T0 perfcache.");
                    processPerfcacheReady = false;
                    detail = string.IsNullOrEmpty(detail)
                        ? ex.Message
                        : detail + "; " + ex.Message;
                }
            }

            bool perfcacheReady = postgresPerfcacheReady && processPerfcacheReady;
            var ready = inventory.HasEntities && inventory.HasConsensus && perfcacheReady
                && inventory.MissingNativeApi.Length == 0 && inventory.MissingNativeIndexes.Length == 0;
            if (ready)
                return new ReadinessResponse(true, true, entities, consensus, true,
                    HasEntities: inventory.HasEntities, HasConsensus: inventory.HasConsensus);

            detail ??= !inventory.HasEntities ? "substrate has no entities (unseeded)"
                : !inventory.HasConsensus ? "substrate has no consensus relations (unseeded)"
                : !postgresPerfcacheReady ? "T0 perfcache not loaded in PostgreSQL"
                : "T0 perfcache not loaded in this process";
            return new ReadinessResponse(false, true, entities, consensus, perfcacheReady, detail,
                HasEntities: inventory.HasEntities, HasConsensus: inventory.HasConsensus);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            Laplace.Ops.LaplaceLogging.For<SubstrateClient>().LogWarning(ex,
                "Readiness failed while reading substrate inventory.");
            return new ReadinessResponse(false, false, 0, 0, false, $"substrate unreachable: {ex.Message}");
        }
    }



    public async Task<EmbeddingResult> EmbeddingAsync(string input, bool includeMeaning, int meaningLimit, CancellationToken ct)
    {
        // ONE round-trip: resolve CTE feeds both the physical form (kind=0 anchor row) and the
        // meaning neighbors (kind=1 rows, gated by @include). ORDER BY kind, ord preserves the
        // form-then-meaning read order and consensus_out_readable's internal ranking.
        try
        {
            await using var conn = await _dataSource.OpenConnectionAsync(ct);

            byte[]? entityId = null;
            EmbeddingForm? form = null;
            var meaning = new List<MeaningNeighbor>();

            // A FEN resolves as the id of its composed position.
            input = ChessPositionRef.RewriteFenToHex(input) ?? input;
            var rows = await NpgsqlSubstrateReads.EmbeddingLookupAsync(
                conn, input.Trim(), Math.Max(0, meaningLimit), includeMeaning, ct);
            foreach (var row in rows)
            {
                if (row.Kind == 0)
                {
                    entityId = row.EntityId;
                    if (row.X is not null)
                        form = new EmbeddingForm(
                            row.X.Value, row.Y!.Value, row.Z!.Value,
                            row.M!.Value, row.Radius!.Value, row.Constituents!.Value);
                }
                else
                {
                    meaning.Add(new MeaningNeighbor(
                        Relation: row.Relation ?? "?",
                        ObjectLabel: row.ObjectLabel ?? "?",
                        EffMu: row.EffMu ?? 0m,
                        Witnesses: row.Witnesses ?? 0L));
                }
            }

            if (entityId is null)
                return new EmbeddingResult(null, null, Array.Empty<MeaningNeighbor>());

            return new EmbeddingResult(Convert.ToHexStringLower(entityId), form, meaning);
        }
        catch (PostgresException pg)
        {
            throw new SubstrateQueryException(
                $"embedding query failed [{pg.SqlState}] {pg.MessageText}", pg);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Substrate embedding query failed.", ex);
        }
    }

    public async Task<InstalledOpInvoker.OpResult> InvokeOpAsync(
        string name, IReadOnlyDictionary<string, JsonNode?>? args, int maxRows,
        int timeoutSeconds, CancellationToken ct)
    {
        try
        {
            var requestedTimeout = InstalledOpInvoker.RequestedCommandTimeout(timeoutSeconds);
            // Ops on the write allow-list run on the writable datasource; every
            // other op runs under default_transaction_read_only.
            var dataSource = InstalledOpInvoker.IsWritable(name)
                ? _dataSource
                : _dataSourceReadOnly;
            return await InstalledOpInvoker.InvokeAsync(
                dataSource, name, args, maxRows, requestedTimeout, ct).ConfigureAwait(false);
        }
        // A PostgresException outside the availability classes is the operation's
        // own answer (a RAISE, a bad argument, a failed precondition). It returns as
        // an op error carrying the function's message, not as unavailability.
        catch (PostgresException pg) when (!IsAvailabilitySqlState(pg.SqlState))
        {
            Laplace.Ops.LaplaceLogging.For<SubstrateClient>().LogError(pg,
                "Installed operation {Operation} failed with SQLSTATE {SqlState}.", name, pg.SqlState);
            return new InstalledOpInvoker.OpResult(
                [], null, $"op '{name}' failed [{pg.SqlState}] {pg.MessageText}");
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or PostgresException)
        {
            throw new SubstrateUnavailableException("Substrate is unreachable for op.", ex);
        }
    }

    /// <summary>
    /// SQLSTATE classes that mean the cluster rather than the query, and so must stay
    /// 503: 08 connection_exception, 53 insufficient_resources, 57 operator_intervention,
    /// 58 system_error (53000 covers fd exhaustion, "could not open shared memory
    /// segment"). PostgresException derives from NpgsqlException, so this is tested first.
    /// </summary>
    private static bool IsAvailabilitySqlState(string? sqlState) =>
        sqlState is { Length: >= 2 } && sqlState[..2] is "08" or "53" or "57" or "58";

    public async ValueTask DisposeAsync()
    {
        await _dataSourceReadOnly.DisposeAsync();
        await _dataSource.DisposeAsync();
    }

    /// <summary>
    /// Serving command timeout, as applied by <see cref="LaplaceDataSource"/>.
    /// </summary>
    internal const int DefaultCommandTimeoutSeconds = LaplaceDataSource.ServingCommandTimeoutSeconds;

    /// <summary>
    /// Exception translation passed as the <c>onError</c> delegate to
    /// <see cref="Laplace.Data.NpgsqlSubstrateReads"/>: a
    /// <see cref="PostgresException"/> is the query's own rejection and is named with its
    /// SQL state; a plain <see cref="NpgsqlException"/> or <see cref="TimeoutException"/>
    /// means the server was unreachable.
    /// </summary>
    private static Exception TranslateSubstrateError(Exception failure, string label) =>
        failure is PostgresException pg
            ? new SubstrateQueryException(
                $"{label} query failed [{pg.SqlState}] {pg.MessageText}"
                + (pg.Where is null ? "" : $" @ {pg.Where}"), pg)
            : new SubstrateUnavailableException("Substrate is unreachable.", failure);
}

internal sealed class SubstrateUnavailableException : Exception
{
    public SubstrateUnavailableException(string message)
        : base(message)
    {
    }

    public SubstrateUnavailableException(string message, Exception inner)
        : base(message, inner)
    {
    }
}






internal sealed class SubstrateQueryException : Exception
{
    public SubstrateQueryException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
