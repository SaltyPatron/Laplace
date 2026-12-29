using System.Globalization;
using System.Text.Json;
using Npgsql;
using Laplace.Api.Contracts;
using Laplace.Chess.Service;
using Laplace.Data;
using Laplace.Engine.Core;

namespace Laplace.Endpoints.OpenAICompat;

internal sealed partial class SubstrateClient
{

    public Task<string?> PerfcacheReceiptHexAsync(CancellationToken ct) =>
        NpgsqlSubstrateReads.PerfcacheReceiptHexAsync(
            _dataSource, ct, TranslateReadError);

    private static readonly WitnessCatalog WitnessCatalog = WitnessCatalog.Load();

    // Only the shared world counts are reusable. A requested refresh always
    // reads the database or joins a simultaneous successful refresh.
    private sealed record CatalogSnapshot(ExploreCatalogResponse Response, DateTimeOffset Captured);
    private static readonly TimeSpan CatalogTtl = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim _catalogGate = new(1, 1);
    private readonly SemaphoreSlim _sourcesCatalogGate = new(1, 1);
    private CatalogSnapshot? _catalog;
    private CatalogSnapshot? _sourcesCatalog;

    public async Task<ExploreCatalogResponse> ExploreCatalogAsync(CancellationToken ct, bool fresh = false, bool includeRelations = true)
    {
        if (!includeRelations)
        {
            var full = Volatile.Read(ref _catalog);
            if (!fresh && full != null && DateTimeOffset.UtcNow - full.Captured < CatalogTtl)
                return full.Response;
            var initialSources = Volatile.Read(ref _sourcesCatalog);
            if (!fresh && initialSources != null && DateTimeOffset.UtcNow - initialSources.Captured < CatalogTtl)
                return initialSources.Response;

            await _sourcesCatalogGate.WaitAsync(ct);
            try
            {
                var current = _sourcesCatalog;
                if (current != null && !ReferenceEquals(initialSources, current) && DateTimeOffset.UtcNow - current.Captured < CatalogTtl)
                    return current.Response;
                var response = await LoadCatalogAsync(ct, includeRelations: false);
                Volatile.Write(ref _sourcesCatalog, new CatalogSnapshot(response, DateTimeOffset.UtcNow));
                return response;
            }
            finally
            {
                _sourcesCatalogGate.Release();
            }
        }

        var initial = Volatile.Read(ref _catalog);
        if (!fresh && initial != null && DateTimeOffset.UtcNow - initial.Captured < CatalogTtl)
            return initial.Response;

        await _catalogGate.WaitAsync(ct);
        try
        {
            var current = _catalog;
            if (current != null && !ReferenceEquals(initial, current) && DateTimeOffset.UtcNow - current.Captured < CatalogTtl)
                return current.Response;
            var response = await LoadCatalogAsync(ct, includeRelations: true);
            Volatile.Write(ref _catalog, new CatalogSnapshot(response, DateTimeOffset.UtcNow));
            return response;
        }
        finally
        {
            _catalogGate.Release();
        }
    }

    private async Task<ExploreCatalogResponse> LoadCatalogAsync(CancellationToken ct, bool includeRelations = true)
    {
        try
        {
            await using var conn = await _dataSource.OpenConnectionAsync(ct);

            var counts = (await NpgsqlSubstrateReads.SubstrateCountsAsync(conn, ct))
                .Select(r => new SubstrateCount(r.Metric.TrimEnd(' ', '~'), r.Value))
                .ToList();

            // Planner-estimate consensus stats only; AuditReportAsync is the read that
            // attempts the exact full aggregate.
            ConsensusHealth? consensus = null;
            var approx = await NpgsqlSubstrateReads.ConsensusStatsApproxAsync(conn, ct);
            if (approx is { } s)
            {
                consensus = new ConsensusHealth(
                    EvidenceRows: s.EvidenceRows,
                    ConsensusRows: s.ConsensusRows,
                    DedupRatio: s.DedupRatio,
                    AvgWitnesses: s.AvgWitnesses,
                    MaxWitnesses: s.MaxWitnesses);
            }

            var multiMatch = includeRelations ? await TryReadMultiMatchCountAsync(conn, budgetSeconds: 5, ct) : null;
            IReadOnlyList<VisualizationEdge> topRelations = includeRelations ? await ReadTopRelationsAsync(conn, 20, ct) : [];

            // Classify every live registered witness deterministically against declared recipes,
            // Merkle umbrella->group parenting, and trust class — eliminating legacy *Decomposer heuristics.
            var declaredSources = new RecipeStudioService().GetDeclaredSources();
            var recipeByRecordId = declaredSources
                .Where(s => !string.IsNullOrEmpty(s.WitnessId))
                .GroupBy(s => s.WitnessId!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var inventory = await NpgsqlSubstrateReads.WitnessInventoryAsync(conn, ct, timeoutSeconds: 15);
            var childrenByParent = inventory
                .Where(w => !string.IsNullOrEmpty(w.ParentWitnessHex))
                .GroupBy(w => w.ParentWitnessHex!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);

            var sources = new List<ExploreSourceRow>(inventory.Count);
            var liveByKey = new Dictionary<string, ExploreSourceRow>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in inventory)
            {
                string witnessKind;
                string? stage;
                string? layer;
                string? role;
                string? slug = null;
                long evidence = row.TestimonyApprox;
                int? subCount = null;

                if (!string.IsNullOrEmpty(row.ParentWitnessHex))
                {
                    witnessKind = "sub_witness";
                    var parent = inventory.FirstOrDefault(p => string.Equals(p.WitnessHex, row.ParentWitnessHex, StringComparison.OrdinalIgnoreCase));
                    if (parent.RecordIdHex is not null && recipeByRecordId.TryGetValue(parent.RecordIdHex, out var parentRecipe))
                    {
                        stage = parentRecipe.Foundation ? "foundation" : (string.IsNullOrWhiteSpace(parentRecipe.Category) ? "corpus" : parentRecipe.Category);
                        layer = string.IsNullOrWhiteSpace(parentRecipe.Category) ? "corpus" : parentRecipe.Category;
                        role = parentRecipe.TrustClass;
                        slug = parentRecipe.Name;
                    }
                    else
                    {
                        stage = "corpus";
                        layer = "sub_witness";
                        role = null;
                    }
                }
                else if (string.Equals(row.Name, "Laplace", StringComparison.Ordinal) && row.Trust < 0.45)
                {
                    witnessKind = "system";
                    stage = "runtime";
                    layer = "session";
                    role = row.Trust <= 0.25 ? "ResponseContent" : "AppDerived";
                }
                else if (Guid.TryParse(row.Name, out _) && row.Trust <= 0.35)
                {
                    witnessKind = "system";
                    stage = "runtime";
                    layer = "session";
                    role = "UserPromptContent";
                }
                else if (row.RecordIdHex is not null && recipeByRecordId.TryGetValue(row.RecordIdHex, out var recipe))
                {
                    witnessKind = "corpus";
                    stage = recipe.Foundation ? "foundation" : (string.IsNullOrWhiteSpace(recipe.Category) ? "corpus" : recipe.Category);
                    layer = string.IsNullOrWhiteSpace(recipe.Category) ? "corpus" : recipe.Category;
                    role = recipe.TrustClass;
                    slug = recipe.Name;
                    if (childrenByParent.TryGetValue(row.WitnessHex, out var kids))
                    {
                        subCount = kids.Length;
                        foreach (var k in kids) evidence += k.TestimonyApprox;
                    }
                }
                else
                {
                    witnessKind = "adhoc";
                    stage = "adhoc";
                    layer = "unmapped";
                    role = null;
                }

                var mapped = new ExploreSourceRow(
                    Key: row.Name,
                    Evidence: evidence,
                    Content: row.ContentParts,
                    Stage: stage,
                    Layer: layer,
                    Role: role,
                    IdHex: row.WitnessHex,
                    RecordIdHex: row.RecordIdHex,
                    RegistrationCount: row.Readings,
                    TrunkParts: row.ContentParts,
                    Trust: row.Trust,
                    WitnessKind: witnessKind,
                    ParentWitnessHex: row.ParentWitnessHex,
                    SubWitnessCount: subCount,
                    SourceSlug: slug);
                sources.Add(mapped);
                liveByKey[row.WitnessHex] = mapped;
            }

            var stages = WitnessCatalog.BuildStages(liveByKey);

            return new ExploreCatalogResponse(
                Counts: counts,
                Consensus: consensus,
                MultiSourceEntityCount: null,
                MultiMatchClaimCount: multiMatch,
                CapturedAt: DateTimeOffset.UtcNow,
                TopRelations: topRelations,
                Sources: sources,
                Stages: stages,
                FeaturedRefs: WitnessCatalog.FeaturedRefsList());
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Explore catalog query failed.", ex);
        }
    }

    public async Task<ExploreResolveResponse?> ExploreResolveAsync(string reference, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reference)) return null;

        var requested = reference.Trim();

        // A FEN resolves as the id of its composed position.
        if (ChessPositionRef.TryComposeHex(reference) is { } fenHex)
            reference = fenHex;

        try
        {
            NpgsqlSubstrateReads.ExploreResolveRow? resolved;
            await using (var conn = await _dataSource.OpenConnectionAsync(ct))
            {
                resolved = await NpgsqlSubstrateReads.ExploreResolveAsync(conn, reference, ct);
                if (resolved is { Exists: true } value)
                {
                    var facts = await ReadPreviewFactsAsync(conn, value.Id, ct);
                    var resolvedHex = Convert.ToHexStringLower(value.Id);
                    return new ExploreResolveResponse(
                        IdHex: resolvedHex,
                        Label: value.Label,
                        RefKind: value.RefKind,
                        Exists: true,
                        PreviewFacts: facts);
                }
            }

            if (resolved is not { } unresolved) return null;

            var unresolvedLabel = unresolved.Label;

            return new ExploreResolveResponse(
                IdHex: Convert.ToHexStringLower(unresolved.Id),
                Label: unresolvedLabel,
                RefKind: unresolved.RefKind,
                Exists: false,
                PreviewFacts: []);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Explore resolve query failed.", ex);
        }
    }

    private static bool LooksLikeEntityHex(string value) =>
        value.Length == 32 && value.All(static ch =>
            ch is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');

    private static IReadOnlyDictionary<string, string>? ParseFacetBanks(string? banksJson)
    {
        if (string.IsNullOrWhiteSpace(banksJson))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(banksJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String && prop.Value.GetString() is { Length: > 0 } str)
                {
                    map[prop.Name] = str;
                }
                else if (prop.Value.ValueKind == JsonValueKind.Array)
                {
                    var items = prop.Value.EnumerateArray()
                        .Where(static x => x.ValueKind == JsonValueKind.String)
                        .Select(static x => x.GetString()!)
                        .Where(static s => !string.IsNullOrWhiteSpace(s))
                        .ToArray();
                    if (items.Length > 0)
                        map[prop.Name] = string.Join(", ", items);
                }
            }
            return map.Count > 0 ? map : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? FormatHilbertHex(long? hilbert) =>
        hilbert is { } h
            ? $"0x{((ulong)h ^ 0x8000000000000000UL):x16}"
            : null;

    private static ExploreStatementView? ParseFacetStatement(NpgsqlSubstrateReads.EntityFacetDetailRow detail)
    {
        if (string.IsNullOrWhiteSpace(detail.PartsJson))
            return null;
        try
        {
            var parts = JsonSerializer.Deserialize<ExploreStatementPart[]>(detail.PartsJson);
            if (parts is null || parts.Length == 0)
                return null;
            return new ExploreStatementView(
                Parts: parts,
                Rating: detail.Rating,
                Deviation: detail.Deviation,
                Confidence: detail.Confidence,
                Matches: detail.Matches ?? 0,
                Witnesses: detail.Witnesses ?? 0);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<ExploreParents?> ExploreParentsAsync(string idHex, int offset, int limit, CancellationToken ct)
    {
        var id = TryParseIdHex(idHex);
        if (id is null) return null;
        try
        {
            await using var conn = await _dataSourceReadOnly.OpenConnectionAsync(ct);
            var page = await NpgsqlSubstrateReads.BranchParentsAsync(conn, id, offset, limit, ct);
            if (offset > 0 && page.Count == 0) return null;
            return new ExploreParents(idHex.ToLowerInvariant(), offset, page.Take(limit).ToArray(), page.Count > limit);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Stored parent query failed.", ex);
        }
    }

    public async Task<ExploreBranch?> ExploreBranchAsync(string idHex, int offset, int limit, CancellationToken ct)
    {
        var id = TryParseIdHex(idHex);
        if (id is null) return null;
        try
        {
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
            if (_engineRuntime.Runtime is not IRecordReader reader)
                throw new SubstrateUnavailableException(_engineRuntime.Unavailable ?? "Engine path reader unavailable.");
            var paths = await Task.Run(() => reader.ReadPaths([Hash128.FromBytes(id)], null, ct), ct);
            long total = paths.Sum(p => (long)p.Vertices.Length);
            if (offset > 0 && offset >= total) return null;
            var page = new List<ExploreBranchVertex>((int)Math.Min(total - offset, limit));
            int skip = offset;
            foreach (var path in paths.OrderBy(p => p.Tier))
            {
                if (skip >= path.Vertices.Length) { skip -= path.Vertices.Length; continue; }
                for (int i = skip; i < path.Vertices.Length && page.Count < limit; i++)
                {
                    var v = path.Vertices[i];
                    page.Add(new ExploreBranchVertex(path.Tier, i + 1, v.ChildId.ToHex(), v.Run,
                        v.StoredFlags.ToString(CultureInfo.InvariantCulture)));
                }
                if (page.Count == limit) break;
                skip = 0;
            }
            return new ExploreBranch(idHex.ToLowerInvariant(), offset, total, page.ToArray());
        }
        catch (Exception ex) when (ex is IOException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Stored branch query failed.", ex);
        }
    }

    public async Task<Dictionary<string, string?>?> ExploreLabelsAsync(string[] ids, short maxTier, CancellationToken ct)
    {
        if (ids.Length == 0) return null;
        var keys = ids.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var handles = new byte[keys.Length][];
        for (int i = 0; i < keys.Length; i++)
        {
            if (TryParseIdHex(keys[i]) is not { } handle) return null;
            handles[i] = handle;
            keys[i] = keys[i].ToLowerInvariant();
        }
        try
        {
            await using var conn = await _dataSourceReadOnly.OpenConnectionAsync(ct);
            return await PreviewLabelsAsync(conn, keys, handles, maxTier, ct);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Display label query failed.", ex);
        }
    }

    private static async Task<Dictionary<string, string?>> PreviewLabelsAsync(
        NpgsqlConnection conn, string[] keys, byte[][] handles, short maxTier, CancellationToken ct)
    {
        // A truncated label still walks the underlying tree. Inspect direct
        // placement sizes first and keep document bodies out of inline text.
        var shapes = (await NpgsqlSubstrateReads.BranchShapesAsync(conn, handles, ct))
            .ToDictionary(s => s.Id, StringComparer.Ordinal);
        var result = keys.ToDictionary(key => key, _ => (string?)null, StringComparer.Ordinal);
        var files = new List<byte[]>();
        var inline = new List<int>();
        for (int i = 0; i < keys.Length; i++)
        {
            // Unicode atoms have no physicality. The preview policy applies
            // only to text in the row, never to a branch, file name or ID.
            if (!shapes.TryGetValue(keys[i], out var shape)) inline.Add(i);
            else if (shape.HasMetadata) files.Add(handles[i]);
            else if (shape.MaxTier <= maxTier && shape.Length <= 128) inline.Add(i);
        }
        if (files.Count > 0)
            foreach (var row in await NpgsqlSubstrateReads.BranchFileNamesAsync(conn, files.ToArray(), ct))
                if (result.ContainsKey(row.Id)) result[row.Id] = row.Path;
        if (inline.Count > 0)
        {
            var labels = await NpgsqlSubstrateReads.BranchLabelsAsync(conn, inline.Select(i => handles[i]).ToArray(), ct);
            if (labels.Count != inline.Count)
                throw new InvalidOperationException("Display labels lost input positions.");
            for (int i = 0; i < inline.Count; i++) result[keys[inline[i]]] = labels[i];
        }
        return result;
    }

    public async Task<ExploreEntityPreviewResponse?> ExploreEntityPreviewAsync(string idHex, CancellationToken ct)
    {
        var id = TryParseIdHex(idHex);
        if (id is null) return null;

        try
        {
            await using var conn = await _dataSource.OpenConnectionAsync(ct);
            var detail = await NpgsqlSubstrateReads.EntityFacetsDetailAsync(conn, id, ct);
            var normHex = idHex.ToLowerInvariant();
            string label = detail is { } d
                ? PreferredDisplayLabel(d.Label, normHex, d.Category)
                : IdentityDisplayLabel(normHex);
            bool exists = detail?.Present ?? false;
            short? tier = detail?.Tier;
            string? category = detail?.Category;
            long? entityMask = detail?.EntityMask;

            var evidenceCount = await ReadEvidenceCountAsync(conn, id, ct);
            var facts = exists ? await ReadPreviewFactsAsync(conn, id, ct) : [];

            return new ExploreEntityPreviewResponse(
                IdHex: normHex,
                Label: label,
                Tier: tier,
                Type: category,
                Exists: exists,
                EvidenceCount: evidenceCount,
                PreviewFacts: facts,
                Category: category,
                HighwayList: detail?.HighwayList,
                HighwaySay: detail?.HighwaySay,
                Banks: detail is { } db ? ParseFacetBanks(db.BanksJson) : null,
                Hilbert: FormatHilbertHex(detail?.Hilbert),
                EntityMask: entityMask,
                PathMask: detail?.PathMask,
                Statement: detail is { } ds ? ParseFacetStatement(ds) : null);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Explore entity preview query failed.", ex);
        }
    }

    // Neighbour search from a computed anchor (ExploreDecomposeService): the id has no
    // stored physicality, so its coordinate and trajectory are bound as parameters to
    // explore_anchor_neighbors.
    public async Task<IReadOnlyList<ExploreAnchorNeighborRow>> ExploreAnchorNeighborsAsync(
        ExploreAnchor anchor, int geodesicK, int frechetK, double frechetMax, CancellationToken ct)
    {
        try
        {
            await using var conn = await _dataSource.OpenConnectionAsync(ct);
            // The Fréchet arm over the prefiltered candidates dominates cost; it runs
            // under at least a 20 s command budget.
            var rows = await NpgsqlSubstrateReads.ExploreAnchorNeighborsAsync(
                conn, anchor.Cx, anchor.Cy, anchor.Cz, anchor.Cm, anchor.TrajectoryWkt,
                geodesicK, frechetK, frechetMax, Math.Max(DefaultCommandTimeoutSeconds, 20), ct);
            var missingIds = rows
                .Where(r => string.IsNullOrWhiteSpace(r.Label)
                         || LooksLikeEntityHex(r.Label)
                         || IsGenericUnrealizedLabel(r.Label))
                .Select(r => r.IdHex)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var labels = missingIds.Count > 0
                ? await ReadDisplayLabelsAsync(conn, missingIds, ct)
                : new Dictionary<string, (string Label, short? Tier)>(StringComparer.OrdinalIgnoreCase);
            return [.. rows.Select(r => new ExploreAnchorNeighborRow(
                r.Axis, r.IdHex, DisplayLabel(labels, r.IdHex, r.Label),
                r.Tier, r.Geodesic, r.Frechet))];
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Explore anchor neighbours query failed.", ex);
        }
    }

    // Of a batch of candidate surfaces, keeps those whose content id (word_id) exists.
    // One round trip of exact index probes; no fuzzy match or surface scan.
    public async Task<IReadOnlyList<WitnessedWord>> WitnessedWordsAsync(
        IReadOnlyList<string> surfaces, CancellationToken ct)
    {
        if (surfaces.Count == 0) return Array.Empty<WitnessedWord>();

        try
        {
            await using var conn = await _dataSource.OpenConnectionAsync(ct);
            var rows = await NpgsqlSubstrateReads.WitnessedWordsAsync(conn, surfaces.ToArray(), ct);
            return [.. rows.Select(r => new WitnessedWord(r.Surface, r.IdHex, r.Witnesses))];
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Explore witnessed-words query failed.", ex);
        }
    }

    public Task<ExploreEntityResponse?> ExploreEntityAsync(
        string idHex, int consensusLimit, int evidenceLimit, CancellationToken ct) =>
        ExploreEntityAsync(idHex, new ExploreEntityReadOptions(consensusLimit, evidenceLimit), ct);

    public Task<ExploreEntityResponse?> ExploreEntityAsync(
        string idHex, int consensusLimit, int evidenceLimit, string? preferredLang, CancellationToken ct) =>
        ExploreEntityAsync(idHex, new ExploreEntityReadOptions(consensusLimit, evidenceLimit, preferredLang), ct);

    public async Task<ExploreEntityResponse?> ExploreEntityAsync(
        string idHex, ExploreEntityReadOptions options, CancellationToken ct)
    {
        var id = TryParseIdHex(idHex);
        if (id is null) return null;

        bool full = options.Full;
        int consensusLimit = full ? -1 : options.ConsensusLimit;
        int evidenceLimit = full ? -1 : options.EvidenceLimit;
        var claims = new ExploreWindow(consensusLimit);
        ArgumentOutOfRangeException.ThrowIfLessThan(evidenceLimit, -1);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Hops);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.Fanout);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxNodes ?? 0);
        int hops = options.Hops;
        int fanout = options.Fanout;
        int resolvedMaxNodes = options.MaxNodes ?? ExploreEndpoints.DeriveGraphNodeCapacity(hops, fanout)
            ?? throw new ArgumentOutOfRangeException(nameof(options), "Specify max_nodes for a graph larger than int4.");
        string? preferredLang = options.PreferredLang;
        // Explicit field expansion is independent of graph depth. Lexical
        // reference resolution still follows witnessed senses in either case.
        int lexiconRounds = options.LexiconRounds ?? (hops > 0 ? hops : 2);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lexiconRounds);
        short evidenceDirection = (full || evidenceLimit < 0) ? (short)0 : (short)1;

        try
        {
            // Every section describes the same entity under one read snapshot.
            // Borrowing eight more pooled connections while retaining this one
            // both exhausted small pools and let concurrent ingestion make the
            // count, evidence and graph sections disagree.
            await using var conn = await _dataSourceReadOnly.OpenConnectionAsync(ct);
            await using var transaction = await conn.BeginTransactionAsync(
                System.Data.IsolationLevel.RepeatableRead, ct);
            var detail = await NpgsqlSubstrateReads.EntityFacetsDetailAsync(conn, id, ct);
            var normHex = idHex.ToLowerInvariant();
            string label = detail is { } d
                ? PreferredDisplayLabel(d.Label, normHex, d.Category)
                : IdentityDisplayLabel(normHex);
            bool exists = detail?.Present ?? false;
            short? tier = detail?.Tier;
            string? category = detail?.Category;
            long? entityMask = detail?.EntityMask;

            var evidenceCount = await ReadEvidenceCountAsync(conn, id, ct);

            var physicalities = await ReadPhysicalitiesAsync(conn, id, ct);

            var (consensusOut, moreOut) = claims.Slice(await ReadConsensusAsync(conn, id, "out", claims.Probe, ct));
            var (consensusIn, moreIn) = claims.Slice(await ReadConsensusAsync(conn, id, "in", claims.Probe, ct));
            var snapshot = await NpgsqlSubstrateReads.ExportSnapshotAsync(conn, ct);
            var senses = ReadSenses(id, snapshot, ct);
            var lexicon = await ReadLexiconEntryAsync(conn, id, preferredLang, fanout, lexiconRounds, ct);
            var trajectory = await NpgsqlSubstrateReads.TrajectoryAsync(conn, id, ct);
            var constituents = trajectory.Select(v => new ExploreConstituentRow(
                v.Ordinal, v.ChildIdHex, v.ChildLabel, v.RunLength, v.Flags)).ToArray();
            if (physicalities.Count > 1)
            {
                var labelsByChild = trajectory.ToLookup(v => v.ChildIdHex, v => v.ChildLabel);
                var paths = (await NpgsqlSubstrateReads.PathVerticesAsync(conn, id, ct)).ToLookup(v => v.Tier);
                physicalities = physicalities.Select(p => p with
                {
                    Vertices = p.Tier is short pathTier ? paths[pathTier].Select(v => new ExploreConstituentRow(
                        v.Ordinal, v.ChildId, labelsByChild[v.ChildId].FirstOrDefault() ?? v.ChildId,
                        v.Run, v.StoredFlags)).ToArray() : null
                }).ToArray();
            }
            var packed = trajectory.Select(v => new ExplorePackedVertexRow(
                v.Ordinal, v.CarrierX, v.CarrierY, v.CarrierZ, v.CarrierM,
                v.ChildIdHex, v.RunLength, v.Flags)).ToArray();
            var realized = trajectory.Select(v => new ExploreRealizedVertexRow(
                v.Ordinal, v.X, v.Y, v.Z, v.M, v.ChildIdHex, v.ChildLabel, v.Radius)).ToArray();
            var evidence = await ReadEvidenceItemsAsync(conn, id, evidenceLimit, evidenceDirection, ct);

            var claimHexSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in consensusOut)
                if (!string.IsNullOrWhiteSpace(c.ClaimIdHex) && LooksLikeEntityHex(c.ClaimIdHex))
                    claimHexSet.Add(c.ClaimIdHex);
            foreach (var c in consensusIn)
                if (!string.IsNullOrWhiteSpace(c.ClaimIdHex) && LooksLikeEntityHex(c.ClaimIdHex))
                    claimHexSet.Add(c.ClaimIdHex);
            if (lexicon?.Readings is { Count: > 0 } lexReadings)
            {
                foreach (var r in lexReadings)
                    if (r.ClaimId is { } cid && LooksLikeEntityHex(cid))
                        claimHexSet.Add(cid);
            }

            if (claimHexSet.Count > 0)
            {
                var allClaimBytes = claimHexSet.Select(Convert.FromHexString).ToArray();
                var spiderRows = await NpgsqlSubstrateReads.ClaimSpidersByClaimsAsync(conn, allClaimBytes, -1, ct);

                var spidersByClaim = spiderRows
                    .GroupBy(static s => s.ClaimIdHex.ToLowerInvariant(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(
                        static g => g.Key,
                        static g => (IReadOnlyList<ExploreSpiderRow>)g
                            .Select(static s => new ExploreSpiderRow(
                                s.WitnessIdHex, s.WitnessLabel, s.Trust, s.Games, s.Score, s.LineageIdHex, s.Position))
                            .ToArray(),
                        StringComparer.OrdinalIgnoreCase);

                consensusOut = consensusOut
                    .Select(c => c.ClaimIdHex is not null && spidersByClaim.TryGetValue(c.ClaimIdHex, out var sp)
                        ? c with { Spiders = sp }
                        : c)
                    .ToArray();
                consensusIn = consensusIn
                    .Select(c => c.ClaimIdHex is not null && spidersByClaim.TryGetValue(c.ClaimIdHex, out var sp)
                        ? c with { Spiders = sp }
                        : c)
                    .ToArray();

                if (lexicon?.Readings is { Count: > 0 } rdList)
                {
                    var enrichedReadings = rdList.Select(rd =>
                    {
                        // A witness to a lexical binding need not have supplied
                        // the definition. Its own claim stays in the path.
                        return rd.ClaimId is { } cid && spidersByClaim.TryGetValue(cid, out var testimony)
                            ? rd with { Spiders = testimony }
                            : rd;
                    }).ToArray();
                    lexicon = lexicon with { Readings = enrichedReadings };
                }
            }

            await transaction.CommitAsync(ct);

            ExploreGraphResponse? graph = null;
            if (hops > 0)
            {
                graph = await ExploreConsensusGraphAsync(normHex, hops, fanout, resolvedMaxNodes, options.GraphOptions, ct);
            }

            var scan = new ExploreScanMetadata(
                Full: full || (consensusLimit < 0 && evidenceLimit < 0),
                ConsensusLimit: consensusLimit < 0 ? null : consensusLimit,
                EvidenceLimit: evidenceLimit < 0 ? null : evidenceLimit,
                Hops: hops,
                Fanout: fanout,
                MaxNodes: hops > 0 ? resolvedMaxNodes : null,
                ConsensusOutTruncated: moreOut,
                ConsensusInTruncated: moreIn,
                EvidenceTruncated: evidence.Count < evidenceCount,
                GraphTruncated: graph?.Truncated ?? false);

            IReadOnlyList<SalientFactRow> exactFacts =
            [
                .. senses.Select(r=>new SalientFactRow("meaning",r.SynsetLabel,r.EffMu,r.Witnesses))
            ];

            return new ExploreEntityResponse(
                IdHex: normHex,
                Label: label,
                Tier: tier,
                Type: category,
                Exists: exists,
                EvidenceCount: evidenceCount,
                Physicalities: physicalities,
                SalientFacts: exactFacts,
                ConsensusOut: consensusOut,
                ConsensusIn: consensusIn,
                Senses: senses,
                Constituents: constituents,
                PackedVertices: packed,
                RealizedVertices: realized,
                Evidence: evidence,
                Lexicon: lexicon,
                Category: category,
                HighwayList: detail?.HighwayList,
                HighwaySay: detail?.HighwaySay,
                Banks: detail is { } db ? ParseFacetBanks(db.BanksJson) : null,
                Hilbert: FormatHilbertHex(detail?.Hilbert),
                EntityMask: entityMask,
                PathMask: detail?.PathMask,
                Statement: detail is { } ds ? ParseFacetStatement(ds) : null,
                Graph: graph,
                Scan: scan);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Explore entity query failed.", ex);
        }
    }

    public Task<ExploreTrainingExportResponse?> ExploreTrainingExportAsync(
        string idHex, int consensusLimit, int evidenceLimit, bool includeMembers, bool includePeers, CancellationToken ct) =>
        ExploreTrainingExportAsync(
            idHex,
            new ExploreEntityReadOptions(consensusLimit, evidenceLimit),
            includeMembers,
            includePeers,
            100,
            48,
            ct);

    public async Task<ExploreTrainingExportResponse?> ExploreTrainingExportAsync(
        string idHex,
        ExploreEntityReadOptions options,
        bool includeMembers,
        bool includePeers,
        int membersLimit,
        int peersLimit,
        CancellationToken ct)
    {
        var entity = await ExploreEntityAsync(idHex, options, ct);
        if (entity is null) return null;

        var members = includeMembers
            ? await ExploreMembersAsync(idHex, options.Full ? -1 : membersLimit, ct)
                ?? throw new SubstrateUnavailableException("Export could not read members.")
            : null;
        var peers = includePeers
            ? await ExplorePeersAsync(idHex, options.Full ? -1 : peersLimit, ct)
                ?? throw new SubstrateUnavailableException("Export could not read peers.")
            : null;

        // EvidenceCount is the exact number of attestation rows for this entity.
        // ObservationCount is multiplicity carried by those rows, not additional rows.
        var witnessRows = entity.EvidenceCount;
        var consensusRows = entity.ConsensusOut.Count + entity.ConsensusIn.Count;

        return new ExploreTrainingExportResponse(
            IdHex: entity.IdHex,
            Label: entity.Label,
            GeneratedAt: DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            WitnessRows: witnessRows,
            ConsensusRows: consensusRows,
            Entity: entity,
            Members: members?.Members ?? [],
            Peers: peers?.Peers ?? [],
            Graph: entity.Graph,
            Scan: entity.Scan is { } scan ? scan with
            {
                MembersTruncated = members?.Truncated, MembersLimit = members?.Limit,
                MembersLoaded = members?.Members.Count,
                PeersTruncated = peers?.Truncated, PeersLimit = peers?.Limit,
                PeersLoaded = peers?.Peers.Count, PeerScope = peers?.PeerScope
            } : null);
    }

    public async Task<ExploreNeighborsResponse?> ExploreNeighborsAsync(string idHex, int k, CancellationToken ct)
    {
        var id = TryParseIdHex(idHex);
        if (id is null) return null;
        k = Math.Max(0, k);

        try
        {
            await using var conn = await _dataSource.OpenConnectionAsync(ct);
            var label = await ReadLabelAsync(conn, id, ct);
            if (label is null) return null;

            // KNN over the entity's own stored physicality coordinate.
            var structuralRows = await NpgsqlSubstrateReads.StructuralNeighborsAsync(conn, id, k, ct);
            var missingIds = structuralRows
                .Where(r => r.IdHex is not null &&
                    (string.IsNullOrWhiteSpace(r.Label)
                     || LooksLikeEntityHex(r.Label)
                     || IsGenericUnrealizedLabel(r.Label)))
                .Select(r => r.IdHex!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var structuralLabels = missingIds.Count > 0
                ? await ReadDisplayLabelsAsync(conn, missingIds, ct)
                : new Dictionary<string, (string Label, short? Tier)>(StringComparer.OrdinalIgnoreCase);
            var structural = structuralRows
                .Select(r => new ExploreNeighborRow(
                    Neighbor: DisplayLabel(structuralLabels, r.IdHex, r.Label),
                    Geodesic: r.Geodesic, Frechet: r.Frechet,
                    Axis: "structural", NeighborIdHex: r.IdHex?.ToLowerInvariant(),
                    X: r.X, Y: r.Y, Z: r.Z, M: r.M, Radius: r.Radius))
                .ToList();

            var semantic = await ReadSalientFactsAsync(conn, id, k, ct);

            return new ExploreNeighborsResponse(
                IdHex: idHex.ToLowerInvariant(),
                Structural: structural,
                Semantic: semantic);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Explore neighbors query failed.", ex);
        }
    }

    public async Task<ExploreMembersResponse?> ExploreMembersAsync(string idHex, int limit, CancellationToken ct)
    {
        var id = TryParseIdHex(idHex);
        if (id is null) return null;
        var window = new ExploreWindow(limit);

        try
        {
            await using var conn = await _dataSource.OpenConnectionAsync(ct);
            if (await ReadLabelAsync(conn, id, ct) is null) return null;

            var (memberRows, more) = window.Slice(
                await NpgsqlSubstrateReads.ConceptMembersAsync(conn, id, window.Probe, ct));
            var missingIds = memberRows
                .Where(r => string.IsNullOrWhiteSpace(r.Label)
                         || LooksLikeEntityHex(r.Label)
                         || IsGenericUnrealizedLabel(r.Label))
                .Select(r => r.IdHex)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var labels = missingIds.Count > 0
                ? await ReadDisplayLabelsAsync(conn, missingIds, ct)
                : new Dictionary<string, (string Label, short? Tier)>(StringComparer.OrdinalIgnoreCase);
            var members = memberRows
                .Select(r => new ExploreMemberRow(
                    r.IdHex, DisplayLabel(labels, r.IdHex, r.Label), r.Kind, r.EffMu, r.Witnesses))
                .ToList();

            return new ExploreMembersResponse(idHex.ToLowerInvariant(), members, more, limit);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Explore members query failed.", ex);
        }
    }

    public async Task<ExplorePeersResponse?> ExplorePeersAsync(string idHex, int limit, CancellationToken ct)
    {
        var id = TryParseIdHex(idHex);
        if (id is null) return null;
        var window = new ExploreWindow(limit);

        try
        {
            await using var conn = await _dataSource.OpenConnectionAsync(ct);
            if (await ReadLabelAsync(conn, id, ct) is null) return null;

            var (rows, more) = window.Slice(
                await NpgsqlSubstrateReads.ConceptPeersAsync(conn, id, window.Probe, ct));
            var peers = rows.Select(r => new ExplorePeerRow(r.Peer, r.Kind, r.Strength,
                    r.PeerIdHex, r.RelationIdHex, r.Route))
                .ToList();

            return new ExplorePeersResponse(idHex.ToLowerInvariant(), peers, more, limit,
                "Attested links ranked by confidence, then unscored containers");
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Explore peers query failed.", ex);
        }
    }

    public Task<ExploreContainersResponse?> ExploreContainersAsync(
        string idHex, int maxHops, int limit, CancellationToken ct) =>
        ExploreContainersAsync(idHex, maxHops, limit, 0, ct);

    public async Task<ExploreContainersResponse?> ExploreContainersAsync(
        string idHex, int maxHops, int limit, int offset, CancellationToken ct)
    {
        var id = TryParseIdHex(idHex);
        if (id is null) return null;
        ArgumentOutOfRangeException.ThrowIfNegative(maxHops);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);

        try
        {
            await using var conn = await _dataSource.OpenConnectionAsync(ct);

            var containerRows = await NpgsqlSubstrateReads.ContainersAsync(conn, id, maxHops, limit, ct, offset: offset);
            var labels = await ReadDisplayLabelsAsync(
                conn, containerRows.Select(r => r.IdHex).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), ct);
            var containers = containerRows
                .Select(r => new ExploreContainerRow(
                    r.IdHex, DisplayLabel(labels, r.IdHex, r.Label), r.Tier, r.Type, r.Hops,
                    r.SourceIdHex, r.SourceLabel))
                .ToList();
            long? totalCount = containerRows.Count > 0 ? containerRows[0].TotalCount : offset == 0 ? 0L : null;

            return new ExploreContainersResponse(idHex.ToLowerInvariant(), containers, totalCount, offset);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Explore containers query failed.", ex);
        }
    }

    public async Task<ExploreShapeComparisonResponse?> ExploreShapeAsync(
        string xRef, string yRef, CancellationToken ct)
    {
        try
        {
            var pair = await NpgsqlSubstrateReads.ResolveRefsWithLabelsAsync(
                _dataSourceReadOnly, [xRef, yRef], ct, includeMissing: true);
            if (pair[0] is not { } xr || pair[1] is not { } yr) return null;
            // An opaque handle has no surface from which to compute a missing curve.
            if ((!xr.Present && TryParseIdHex(xRef) is not null) ||
                (!yr.Present && TryParseIdHex(yRef) is not null)) return null;
            await using var conn = await _dataSourceReadOnly.OpenConnectionAsync(ct);
            var curveRows = await NpgsqlSubstrateReads.CompareShapeCurvesAsync(conn, xr.Id, yr.Id, ct);
            ExploreShapeSide Project(int side, string reference, NpgsqlSubstrateReads.ResolvedRefRow root)
            {
                var rows = curveRows.Where(r => r.Side == side);
                var p = rows.FirstOrDefault().Placement;
                var pts = rows.Select(static r => new ShapePoint4D(r.Ordinal, r.X, r.Y, r.Z, r.M, r.ChildId, r.ChildLabel)).ToList();
                return new ExploreShapeSide(reference, Convert.ToHexStringLower(root.Id), root.Label, p?.Tier ?? 0, root.Present, pts,
                    p is null ? null : new ShapeLocation(p.X, p.Y, p.Z, p.M, p.Radius, p.Hilbert));
            }

            var firstMetric = curveRows.FirstOrDefault();
            return new ExploreShapeComparisonResponse(
                Id: $"shape-{Guid.NewGuid():N}",
                Object: "laplace.explore.shape",
                Created: DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                X: Project(1, xRef, xr),
                Y: Project(2, yRef, yr),
                FrechetDistance: firstMetric.Frechet,
                DtwDistance: firstMetric.Dtw,
                HausdorffDistance: firstMetric.Hausdorff);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Explore shape comparison query failed.", ex);
        }
    }

    public async Task<ExploreAdjacencyResponse?> ExploreAdjacencyAsync(
        string idHex, int limit, CancellationToken ct)
    {
        var id = TryParseIdHex(idHex);
        if (id is null) return null;

        try
        {
            await using var conn = await _dataSourceReadOnly.OpenConnectionAsync(ct);
            var rows = await NpgsqlSubstrateReads.EntityAdjacencyAsync(conn, id, limit, ct);
            var items = rows
                .Select(static r => new ExploreAdjacencyRow(
                    r.Direction, r.PeerIdHex, r.PeerLabel, r.Occurrences, r.Paths))
                .ToArray();
            return new ExploreAdjacencyResponse(idHex.ToLowerInvariant(), items);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Explore adjacency query failed.", ex);
        }
    }

    public async Task<ExploreCooccurrenceResponse?> ExploreCooccurrenceAsync(
        string idHex, int limit, CancellationToken ct)
    {
        var id = TryParseIdHex(idHex);
        if (id is null) return null;

        try
        {
            await using var conn = await _dataSourceReadOnly.OpenConnectionAsync(ct);
            var rows = await NpgsqlSubstrateReads.EntityCooccurrenceAsync(conn, id, limit, ct);
            if (rows.Count == 0)
                throw new InvalidDataException("Missing co-occurrence scope.");
            var scope = rows[0];
            var items = rows
                .Where(static r => r.PeerIdHex is not null)
                .Select(static r => new ExploreCooccurrenceRow(
                    r.PeerIdHex!, r.PeerLabel!, r.CoPaths!.Value, r.Salience!.Value))
                .ToArray();
            return new ExploreCooccurrenceResponse(idHex.ToLowerInvariant(), items,
                PathsExamined: scope.PathsExamined, PathsTotal: scope.PathsTotal,
                RadiusClipped: scope.RadiusClipped, Truncated: scope.Truncated);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Explore co-occurrence query failed.", ex);
        }
    }

    public async Task<ExploreHighwayResponse> ExploreHighwayAsync(
        string? division, int limit, int offset, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        string? trimmedDiv = string.IsNullOrWhiteSpace(division) ? null : division.Trim();

        try
        {
            var rows = await NpgsqlBrowseReads.HighwayDivisionsAsync(
                _dataSourceReadOnly, trimmedDiv, limit, offset, ct, TranslateSubstrateError);

            if (trimmedDiv is null)
            {
                var divisions = rows
                    .Select(static r => new ExploreHighwayDivisionSummary(
                        r.Division, r.Description, r.BankName, r.SlotCount))
                    .ToArray();
                long totalSlots = divisions.Sum(static d => d.SlotCount);
                return new ExploreHighwayResponse(
                    Object: "laplace.explore.highway",
                    Division: null,
                    Description: null,
                    SlotCount: totalSlots,
                    Offset: offset,
                    Limit: limit,
                    Divisions: divisions,
                    Members: Array.Empty<ExploreHighwayMemberRow>());
            }

            string? desc = rows.Count > 0 ? rows[0].Description : null;
            long slotCount = rows.Count > 0 ? rows[0].SlotCount : 0;
            var members = rows
                .Where(static r => r.EntityIdHex is not null)
                .Select(static r => new ExploreHighwayMemberRow(
                    r.EntityIdHex!, r.EntityLabel ?? r.EntityIdHex!, r.Present, r.ClaimCount))
                .ToArray();

            return new ExploreHighwayResponse(
                Object: "laplace.explore.highway",
                Division: trimmedDiv,
                Description: desc,
                SlotCount: slotCount,
                Offset: offset,
                Limit: limit,
                Divisions: Array.Empty<ExploreHighwayDivisionSummary>(),
                Members: members);
        }
        catch (PostgresException pg) when (pg.SqlState == PostgresErrorCodes.InvalidParameterValue)
        {
            throw new ArgumentException(pg.MessageText, nameof(division));
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            throw new SubstrateUnavailableException("Explore highway divisions query failed.", ex);
        }
    }
}
