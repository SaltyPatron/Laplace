using System.Text.Json.Nodes;
using Laplace.Api.Contracts;
using Laplace.Data;
using Laplace.Engine.Core;

namespace Laplace.Endpoints.OpenAICompat;

internal sealed record CodeSymbolHit(
    string FileIdHex,
    string FilePath,
    string Kind,
    string Name,
    string UnitIdHex,
    int MatchedKeyCount,
    string Snippet,
    string Language);

internal sealed record ExploreGraphWalkOptions(
    string[]? Families = null,
    short? MinTier = null,
    short? MaxTier = null,
    long MinWitnesses = 0);

internal sealed record ExploreEntityReadOptions(
    int ConsensusLimit = 80,
    int EvidenceLimit = 40,
    string? PreferredLang = null,
    bool Full = false,
    int Hops = 0,
    int Fanout = 24,
    int? MaxNodes = null,
    ExploreGraphWalkOptions? GraphOptions = null,
    int? LexiconRounds = null);

internal interface ISubstrateClient
{

    Task<string?> PerfcacheReceiptHexAsync(CancellationToken ct) =>
        Task.FromResult<string?>(null);

    Task<IReadOnlyList<QueryShape>> QueryShapesAsync(CancellationToken ct);

    Task<IReadOnlyList<RelationBand>> RelationBandsAsync(CancellationToken ct);

    Task<HighwayPopulationStatus> HighwayPopulationAsync(CancellationToken ct) =>
        Task.FromException<HighwayPopulationStatus>(
            new NotSupportedException("This substrate client does not expose Highway population state."));

    Task<IReadOnlyList<(byte[] Id, string Label)?>> ResolveTopicsAsync(IReadOnlyList<string> references, CancellationToken ct);
    Task<(byte[] Id, string Label)?> ResolveTopicAsync(string reference, CancellationToken ct);

    Task<IReadOnlyList<QueryRow>> QueryAsync(
        string shape, byte[] topic, byte[]? topic2, string? relationType, string? lang,
        byte[][]? contextIds, int[]? bands, QueryDials dials, CancellationToken ct);

    Task<PulseResponse> PulseAsync(long nowUnix, CancellationToken ct);

    Task<ModalitiesResponse> ModalitiesAsync(CancellationToken ct);

    Task<MeshResponse?> MeshAsync(string idHex, int relationLimit, int memberLimit, CancellationToken ct);

    Task<TaxonomyResponse?> TaxonomyAsync(string idHex, int depth, int childLimit, CancellationToken ct);

    Task<IReadOnlyList<SourceRosterRow>> SourceRosterAsync(byte[] sourceId, int limit, CancellationToken ct);

    Task<IReadOnlyList<BandLeaders>> LeadersAsync(int[] bands, int perBand, CancellationToken ct);
    Task<IReadOnlyList<BandLeaders>> LeadersAsync(int[] bands, int perBand, string? preferredLang, CancellationToken ct) =>
        LeadersAsync(bands, perBand, ct);

    Task<EntityRecordResponse?> EntityRecordAsync(string idHex, CancellationToken ct);

    Task<MatchupResponse?> MatchupAsync(string xRef, string yRef, CancellationToken ct);

    Task<MatchupVerdictResponse?> MatchupVerdictAsync(string xRef, string yRef, CancellationToken ct);

    Task<ResponseFieldResponse?> ResponseFieldAsync(string xRef, string yRef, int? fanout, int nearest, CancellationToken ct);
    Task<ResponseFieldResponse?> ResponseFieldAsync(string xRef, string yRef, int? fanout, int nearest, string? preferredLang, CancellationToken ct) =>
        ResponseFieldAsync(xRef, yRef, fanout, nearest, ct);
    Task<ResponseFieldResponse?> LexiconAsync(string xRef, string? yRef, CancellationToken ct);
    Task<ResponseFieldResponse?> LexiconAsync(string xRef, string? yRef, string? preferredLang, CancellationToken ct) =>
        LexiconAsync(xRef, yRef, ct);
    Task<ResponseFieldResponse?> LexiconAsync(string xRef, string? yRef, string? preferredLang, int rounds, CancellationToken ct) =>
        rounds == 2 ? LexiconAsync(xRef, yRef, preferredLang, ct) : throw new NotSupportedException("Explicit lexical depth is unavailable.");

    Task<IReadOnlyList<CompletionRow>> CompletionsAsync(string prompt, int limit, CancellationToken ct);

    Task<SubstrateAuditReport> AuditReportAsync(
        bool includeConsensus, bool includeConvergence, int topRelationLimit, CancellationToken ct);

    Task<SubstrateVisualizationGraph> VisualizationGraphAsync(
        int limit, bool includeGeometry, bool includeEvidence, CancellationToken ct);

    /// <summary>
    /// Runs the native forward pass that generation runs and returns its receipts; the
    /// controls are the forward pass's own.
    /// </summary>
    Task<IReadOnlyList<ForwardTraceStep>> ForwardTraceAsync(
        string prompt, int steps, int maxStride, double spread, int topK,
        int hops, int fanout, CancellationToken ct);

    Task<IReadOnlyList<ExplainTraceStep>> ExplainTraceAsync(
        string prompt, int depth, int beam, bool includeEvidence, CancellationToken ct);


    Task<EntityEvidence?> EvidenceAsync(string target, int limit, CancellationToken ct);

    Task<EntityEvidence?> EvidenceAsync(string target, int limit, int offset, CancellationToken ct) =>
        EvidenceAsync(target, limit, ct);


    Task<ReadinessResponse> ReadinessAsync(CancellationToken ct);


    Task<EmbeddingResult> EmbeddingAsync(string input, bool includeMeaning, int meaningLimit, CancellationToken ct);

    Task<ExploreCatalogResponse> ExploreCatalogAsync(CancellationToken ct, bool fresh = false, bool includeRelations = true);

    Task<ExploreResolveResponse?> ExploreResolveAsync(string reference, CancellationToken ct);

    Task<ExploreBrowseResponse> ExploreBrowseAsync(
        string query,
        string queryRootIdHex,
        IReadOnlyList<string> queryMemberIdsHex,
        int offset,
        int limit,
        int candidateCapacity,
        CancellationToken ct) =>
        throw new NotSupportedException("This substrate client does not implement Browse.");

    Task<ExploreBrowseResponse> ExploreBrowseAsync(
        string query,
        string queryRootIdHex,
        IReadOnlyList<string> queryMemberIdsHex,
        IReadOnlyList<string> variantRootIdsHex,
        bool discover,
        int offset,
        int limit,
        int candidateCapacity,
        CancellationToken ct) =>
        ExploreBrowseAsync(
            query,
            queryRootIdHex,
            queryMemberIdsHex,
            offset,
            limit,
            candidateCapacity,
            ct);

    Task<ExploreLeaderboardResponse> ExploreLeaderboardAsync(
        int offset,
        int limit,
        string sort,
        short? tier,
        CancellationToken ct) =>
        Task.FromResult(new ExploreLeaderboardResponse(
            Object: "laplace.explore.leaderboard",
            Offset: Math.Max(0, offset),
            Limit: Math.Clamp(limit, 1, 200),
            Sort: sort,
            Tier: tier,
            ElapsedUs: 0,
            Hits: Array.Empty<ExploreLeaderboardHit>()));

    Task<ExploreLeaderboardResponse> ExploreLeaderboardAsync(
        int offset,
        int limit,
        string sort,
        short? tier,
        string? preferredLang,
        CancellationToken ct) =>
        ExploreLeaderboardAsync(offset, limit, sort, tier, ct);

    Task<ExploreEntityPreviewResponse?> ExploreEntityPreviewAsync(string idHex, CancellationToken ct);
    Task<ExploreParents?> ExploreParentsAsync(string idHex, int offset, int limit, CancellationToken ct);
    Task<ExploreBranch?> ExploreBranchAsync(string idHex, int offset, int limit, CancellationToken ct);
    Task<Dictionary<string, string?>?> ExploreLabelsAsync(string[] ids, short maxTier, CancellationToken ct);

    Task<ExploreEntityResponse?> ExploreEntityAsync(
        string idHex, int consensusLimit, int evidenceLimit, CancellationToken ct);

    Task<ExploreEntityResponse?> ExploreEntityAsync(
        string idHex, int consensusLimit, int evidenceLimit, string? preferredLang, CancellationToken ct) =>
        ExploreEntityAsync(idHex, consensusLimit, evidenceLimit, ct);

    Task<ExploreEntityResponse?> ExploreEntityAsync(
        string idHex, ExploreEntityReadOptions options, CancellationToken ct) =>
        ExploreEntityAsync(idHex, options.ConsensusLimit, options.EvidenceLimit, options.PreferredLang, ct);

    Task<IReadOnlyList<ExploreAnchorNeighborRow>> ExploreAnchorNeighborsAsync(
        ExploreAnchor anchor, int geodesicK, int frechetK, double frechetMax, CancellationToken ct);

    Task<IReadOnlyList<WitnessedWord>> WitnessedWordsAsync(
        IReadOnlyList<string> surfaces, CancellationToken ct);

    Task<ExploreTrainingExportResponse?> ExploreTrainingExportAsync(
        string idHex, int consensusLimit, int evidenceLimit, bool includeMembers, bool includePeers, CancellationToken ct);

    Task<ExploreTrainingExportResponse?> ExploreTrainingExportAsync(
        string idHex,
        ExploreEntityReadOptions options,
        bool includeMembers,
        bool includePeers,
        int membersLimit,
        int peersLimit,
        CancellationToken ct) =>
        ExploreTrainingExportAsync(idHex, options.ConsensusLimit, options.EvidenceLimit, includeMembers, includePeers, ct);

    Task<ExploreNeighborsResponse?> ExploreNeighborsAsync(string idHex, int k, CancellationToken ct);

    Task<ExploreMembersResponse?> ExploreMembersAsync(string idHex, int limit, CancellationToken ct);

    Task<ExplorePeersResponse?> ExplorePeersAsync(string idHex, int limit, CancellationToken ct);

    Task<ExploreContainersResponse?> ExploreContainersAsync(string idHex, int maxHops, int limit, CancellationToken ct);

    Task<ExploreContainersResponse?> ExploreContainersAsync(string idHex, int maxHops, int limit, int offset, CancellationToken ct) =>
        ExploreContainersAsync(idHex, maxHops, limit, ct);

    Task<ExploreShapeComparisonResponse?> ExploreShapeAsync(string xRef, string yRef, CancellationToken ct) =>
        Task.FromResult<ExploreShapeComparisonResponse?>(null);

    Task<ExploreAdjacencyResponse?> ExploreAdjacencyAsync(string idHex, int limit, CancellationToken ct) =>
        Task.FromResult<ExploreAdjacencyResponse?>(null);

    Task<ExploreCooccurrenceResponse?> ExploreCooccurrenceAsync(string idHex, int limit, CancellationToken ct) =>
        Task.FromResult<ExploreCooccurrenceResponse?>(null);

    Task<ExploreHighwayResponse> ExploreHighwayAsync(string? division, int limit, int offset, CancellationToken ct) =>
        Task.FromResult(new ExploreHighwayResponse(
            "laplace.explore.highway", division, null, 0, Math.Max(0, offset), Math.Clamp(limit, 1, 200),
            Array.Empty<ExploreHighwayDivisionSummary>(), Array.Empty<ExploreHighwayMemberRow>()));

    Task<IReadOnlyDictionary<string, string>> ResolveWitnessLabelsAsync(
        IReadOnlyList<string> witnessIdsHex, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

    Task<ExploreGraphResponse?> ExploreConsensusGraphAsync(
        string idHex, int hops, int fanout, int maxNodes, CancellationToken ct);

    Task<ExploreGraphResponse?> ExploreConsensusGraphAsync(
        string idHex, int hops, int fanout, int maxNodes,
        ExploreGraphWalkOptions? options, CancellationToken ct) =>
        ExploreConsensusGraphAsync(idHex, hops, fanout, maxNodes, ct);

    Task<IReadOnlyList<NpgsqlSubstrateReads.ApiCatalogRow>> OperationCatalogAsync(string filter, CancellationToken ct);

    /// <summary>Invokes an installed catalog operation by name; the same call as MCP <c>op</c> and <c>POST /v1/op</c>.</summary>
    Task<InstalledOpInvoker.OpResult> InvokeOpAsync(
        string name, IReadOnlyDictionary<string, JsonNode?>? args, int maxRows,
        int timeoutSeconds, CancellationToken ct);

    Task<IReadOnlyDictionary<Hash128, Hash128[]>?> ResolveSemanticPeersAsync(
        IEnumerable<Hash128> wordIds, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<Hash128, Hash128[]>?>(null);

    Task<IReadOnlyDictionary<Hash128, double>?> ResolveWordSalienceAsync(
        IReadOnlyList<Hash128> wordIds, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<Hash128, double>?>(null);

    Task<IReadOnlyList<RoyaltyAttributionShare>> ResolveSourceAttributionAsync(
        IReadOnlyList<string> claimIdsHex,
        IReadOnlyList<string>? scopeWitnessIdsHex,
        CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RoyaltyAttributionShare>>(Array.Empty<RoyaltyAttributionShare>());

    Task<IReadOnlyList<CodeSymbolHit>> SearchCodeSymbolsAsync(
        string query,
        string? path,
        int limit,
        int offset,
        CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<CodeSymbolHit>>(Array.Empty<CodeSymbolHit>());
}
