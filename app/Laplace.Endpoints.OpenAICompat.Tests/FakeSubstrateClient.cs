using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Laplace.Api.Contracts;
using Laplace.Chess.Service;
using Laplace.Endpoints.OpenAICompat;
using Laplace.Data;

namespace Laplace.Endpoints.OpenAICompat.Tests;





internal sealed class UnreachableSubstrateClient : ISubstrateClient
{
    public Task<IReadOnlyList<NpgsqlSubstrateReads.ApiCatalogRow>> OperationCatalogAsync(string filter, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<IReadOnlyList<CompletionRow>> CompletionsAsync(string prompt, int limit, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<SubstrateAuditReport> AuditReportAsync(
        bool includeConsensus, bool includeConvergence, int topRelationLimit, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<SubstrateVisualizationGraph> VisualizationGraphAsync(
        int limit, bool includeGeometry, bool includeEvidence, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<IReadOnlyList<ForwardTraceStep>> ForwardTraceAsync(
        string prompt, int steps, int maxStride, double spread, int topK,
        int hops, int fanout, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<IReadOnlyList<ExplainTraceStep>> ExplainTraceAsync(
        string prompt, int depth, int beam, bool includeEvidence, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<EntityEvidence?> EvidenceAsync(string target, int limit, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<EmbeddingResult> EmbeddingAsync(
        string input, bool includeMeaning, int meaningLimit, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<ReadinessResponse> ReadinessAsync(CancellationToken ct) =>
        Task.FromResult(new ReadinessResponse(
            Ready: false,
            SubstrateReachable: false,
            Entities: 0,
            ConsensusRelations: 0,
            PerfcacheReady: false));

    public Task<ExploreCatalogResponse> ExploreCatalogAsync(CancellationToken ct, bool fresh = false, bool includeRelations = true) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<ExploreResolveResponse?> ExploreResolveAsync(string reference, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<ExploreParents?> ExploreParentsAsync(string idHex, int offset, int limit, CancellationToken ct) =>
        throw new NotSupportedException();
    public Task<Dictionary<string, string?>?> ExploreLabelsAsync(string[] ids, short maxTier, CancellationToken ct) =>
        throw new NotSupportedException();
    public Task<ExploreBranch?> ExploreBranchAsync(string idHex, int offset, int limit, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<ExploreEntityPreviewResponse?> ExploreEntityPreviewAsync(string idHex, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<ExploreEntityResponse?> ExploreEntityAsync(
        string idHex, int consensusLimit, int evidenceLimit, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<IReadOnlyList<ExploreAnchorNeighborRow>> ExploreAnchorNeighborsAsync(
        ExploreAnchor anchor, int geodesicK, int frechetK, double frechetMax, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<IReadOnlyList<WitnessedWord>> WitnessedWordsAsync(
        IReadOnlyList<string> surfaces, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<ExploreTrainingExportResponse?> ExploreTrainingExportAsync(
        string idHex, int consensusLimit, int evidenceLimit, bool includeMembers, bool includePeers, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<ExploreNeighborsResponse?> ExploreNeighborsAsync(string idHex, int k, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<ExploreMembersResponse?> ExploreMembersAsync(string idHex, int limit, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<ExplorePeersResponse?> ExplorePeersAsync(string idHex, int limit, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<ExploreContainersResponse?> ExploreContainersAsync(
        string idHex, int maxHops, int limit, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<ExploreGraphResponse?> ExploreConsensusGraphAsync(
        string idHex, int hops, int fanout, int maxNodes, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<InstalledOpInvoker.OpResult> InvokeOpAsync(
        string name, IReadOnlyDictionary<string, JsonNode?>? args, int maxRows,
        int timeoutSeconds, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<IReadOnlyList<QueryShape>> QueryShapesAsync(CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<IReadOnlyList<RelationBand>> RelationBandsAsync(CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<IReadOnlyList<(byte[] Id, string Label)?>> ResolveTopicsAsync(IReadOnlyList<string> references, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<(byte[] Id, string Label)?> ResolveTopicAsync(string reference, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<IReadOnlyList<QueryRow>> QueryAsync(
        string shape, byte[] topic, byte[]? topic2, string? relationType, string? lang,
        byte[][]? contextIds, int[]? bands, QueryDials dials, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<PulseResponse> PulseAsync(long nowUnix, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<MeshResponse?> MeshAsync(string idHex, int relationLimit, int memberLimit, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<TaxonomyResponse?> TaxonomyAsync(string idHex, int depth, int childLimit, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<ModalitiesResponse> ModalitiesAsync(CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<IReadOnlyList<SourceRosterRow>> SourceRosterAsync(byte[] sourceId, int limit, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<IReadOnlyList<BandLeaders>> LeadersAsync(int[] bands, int perBand, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<EntityRecordResponse?> EntityRecordAsync(string idHex, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<MatchupResponse?> MatchupAsync(string xRef, string yRef, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<MatchupVerdictResponse?> MatchupVerdictAsync(string xRef, string yRef, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<ResponseFieldResponse?> ResponseFieldAsync(string xRef, string yRef, int? fanout, int nearest, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

    public Task<ResponseFieldResponse?> LexiconAsync(string xRef, string? yRef, CancellationToken ct) =>
        throw new SubstrateUnavailableException("substrate unreachable", new InvalidOperationException());

}

internal sealed class FakeSubstrateClient : ISubstrateClient
{
    public Task<IReadOnlyList<NpgsqlSubstrateReads.ApiCatalogRow>> OperationCatalogAsync(string filter, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<NpgsqlSubstrateReads.ApiCatalogRow>>([]);

    public Task<ResponseFieldResponse?> ResponseFieldAsync(string xRef, string yRef, int? fanout, int nearest, CancellationToken ct) =>
        Task.FromResult<ResponseFieldResponse?>(new("response.field", 2, fanout ?? 0, nearest, []));
    public Task<ResponseFieldResponse?> LexiconAsync(string xRef, string? yRef, CancellationToken ct) =>
        Task.FromResult<ResponseFieldResponse?>(new("lexicon", 2, 0, 0, []));
    private const string WhaleIdHex = "00112233445566778899aabbccddeeff";
    private const string CetaceanIdHex = "ffeeddccbbaa99887766554433221100";
    private const string IsAIdHex = "0123456789abcdef0123456789abcdef";
    private const string WordNetIdHex = "fedcba9876543210fedcba9876543210";

    public Task<IReadOnlyList<CompletionRow>> CompletionsAsync(string prompt, int limit, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<CompletionRow>>(
        [
            new CompletionRow(CetaceanIdHex, IsAIdHex, 0.88m, 23, "cetacean")
        ]);

    public Task<SubstrateAuditReport> AuditReportAsync(
        bool includeConsensus, bool includeConvergence, int topRelationLimit, CancellationToken ct) =>
        Task.FromResult(new SubstrateAuditReport(
            Counts:
            [
                new SubstrateCount("entities", 1_000_000),
                new SubstrateCount("attestations", 5_000_000)
            ],
            Consensus: includeConsensus
                ? new ConsensusHealth(5_000_000, 1_500_000, 3.33m, 4.2m, 9001)
                : null,
            MultiSourceEntityCount: includeConvergence ? 250_000 : null,
            TopRelations: [TopEdge()]));

    public Task<SubstrateVisualizationGraph> VisualizationGraphAsync(
        int limit, bool includeGeometry, bool includeEvidence, CancellationToken ct) =>
        Task.FromResult(new SubstrateVisualizationGraph(
            Nodes:
            [
                new VisualizationNode(
                    WhaleIdHex, "whale",
                    X: includeGeometry ? 0.5 : null,
                    Y: includeGeometry ? -0.25 : null,
                    Z: includeGeometry ? 0.125 : null,
                    M: includeGeometry ? 0.8125 : null,
                    Radius: includeGeometry ? 1.0 : null,
                    Constituents: includeGeometry ? 5 : null,
                    EvidenceRows: includeEvidence ? 42 : null),
                new VisualizationNode(
                    CetaceanIdHex, "cetacean",
                    X: includeGeometry ? -0.5 : null,
                    Y: includeGeometry ? 0.25 : null,
                    Z: includeGeometry ? -0.125 : null,
                    M: includeGeometry ? 0.8125 : null,
                    Radius: includeGeometry ? 1.0 : null,
                    Constituents: includeGeometry ? 8 : null,
                    EvidenceRows: includeEvidence ? 17 : null)
            ],
            Edges: [TopEdge()]));

    public string? LastForwardPrompt { get; private set; }

    public Task<IReadOnlyList<ForwardTraceStep>> ForwardTraceAsync(
        string prompt, int steps, int maxStride, double spread, int topK,
        int hops, int fanout, CancellationToken ct)
    {
        LastForwardPrompt = prompt;
        return Task.FromResult<IReadOnlyList<ForwardTraceStep>>(
        [
            new ForwardTraceStep(
                Step: 1,
                EntityIdHex: WhaleIdHex,
                Entity: "whale",
                StrideUsed: 0,
                RootIdHex: WhaleIdHex,
                CandidateCount: 2,
                OrderedContextCount: 3,
                ProposalChannelCount: 4,
                ExactChannelCount: 2,
                SequenceOccurrences: 0,
                CoveredOccurrences: 1,
                RelationFamilies: 1,
                OpposedOccurrences: 0,
                SupportAnchorIdHex: WhaleIdHex,
                SupportAnchor: "whale",
                SupportRelationIdHex: IsAIdHex,
                SupportRelation: "IS_A",
                SupportOutbound: true,
                SupportRating: 1600,
                SupportRd: 50,
                SupportWitnesses: 42,
                SupportSources: 1,
                SupportContexts: 1,
                DeclaredResult: true,
                Event: "emit",
                RoutingRound: 0),
            new ForwardTraceStep(
                Step: 2,
                EntityIdHex: CetaceanIdHex,
                Entity: "cetacean",
                StrideUsed: 0,
                RootIdHex: WhaleIdHex,
                CandidateCount: 3,
                OrderedContextCount: 4,
                ProposalChannelCount: 5,
                ExactChannelCount: 3,
                SequenceOccurrences: 0,
                CoveredOccurrences: 2,
                RelationFamilies: 1,
                OpposedOccurrences: 0,
                SupportAnchorIdHex: WhaleIdHex,
                SupportAnchor: "whale",
                SupportRelationIdHex: IsAIdHex,
                SupportRelation: "IS_A",
                SupportOutbound: true,
                SupportRating: 1580,
                SupportRd: 60,
                SupportWitnesses: 17,
                SupportSources: 1,
                SupportContexts: 1,
                DeclaredResult: true,
                Event: "emit",
                RoutingRound: 0)
        ]);
    }

    public Task<IReadOnlyList<ExplainTraceStep>> ExplainTraceAsync(
        string prompt, int depth, int beam, bool includeEvidence, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ExplainTraceStep>>(
        [
            new ExplainTraceStep(
                Depth: 1,
                PathHex: [WhaleIdHex],
                TypePathHex: [IsAIdHex],
                EntityIdHex: WhaleIdHex,
                EntityLabel: "whale",
                EffectiveMu: 0.91m,
                PathMu: 0.91m,
                Witnesses: 42,
                Evidence: includeEvidence ? [Sample()] : Array.Empty<EvidenceSample>()),
            new ExplainTraceStep(
                Depth: 2,
                PathHex: [WhaleIdHex, CetaceanIdHex],
                TypePathHex: [IsAIdHex, IsAIdHex],
                EntityIdHex: CetaceanIdHex,
                EntityLabel: "cetacean",
                EffectiveMu: 0.84m,
                PathMu: 0.7644m,
                Witnesses: 17,
                Evidence: includeEvidence ? [Sample()] : Array.Empty<EvidenceSample>())
        ]);

    public string? LastEvidenceTarget { get; private set; }
    public Func<string, int, int, CancellationToken, Task<EntityEvidence?>>? EvidenceOverride { get; set; }

    public Task<EntityEvidence?> EvidenceAsync(string target, int limit, CancellationToken ct) =>
        EvidenceAsync(target, limit, 0, ct);

    public Task<EntityEvidence?> EvidenceAsync(string target, int limit, int offset, CancellationToken ct)
    {
        LastEvidenceTarget = target;
        if (EvidenceOverride is not null)
            return EvidenceOverride(target, limit, offset, ct);
        if (target is "unknown-word" or "00000000000000000000000000000000")
            return Task.FromResult<EntityEvidence?>(null);

        LabeledEvidenceItem[] all =
        [
            new LabeledEvidenceItem(
                TypeId: IsAIdHex,
                TypeLabel: "is a",
                ObjectId: CetaceanIdHex,
                ObjectLabel: "cetacean",
                SourceId: "",
                SourceLabel: "WordNetDecomposer",
                ContextId: null,
                Outcome: 2,
                ObservationCount: 42,
                EffMu: 1534.7m)
        ];
        int effectiveLimit = Math.Max(0, limit);
        int effectiveOffset = Math.Max(0, offset);
        var slice = all.Skip(effectiveOffset).Take(effectiveLimit).ToArray();
        bool truncated = all.Length > effectiveOffset + effectiveLimit;
        return Task.FromResult<EntityEvidence?>(new EntityEvidence(
            WhaleIdHex,
            "whale",
            slice,
            Offset: effectiveOffset,
            Limit: effectiveLimit,
            Truncated: truncated,
            NextOffset: truncated ? effectiveOffset + slice.Length : null));
    }

    public Task<EmbeddingResult> EmbeddingAsync(string input, bool includeMeaning, int meaningLimit, CancellationToken ct)
    {
        if (input is "unknown-word")
            return Task.FromResult(new EmbeddingResult(null, null, Array.Empty<MeaningNeighbor>()));

        return Task.FromResult(new EmbeddingResult(
            WhaleIdHex,
            new EmbeddingForm(0.5, -0.25, 0.125, 0.8125, 1.0, 5),
            includeMeaning
                ?
                [
                    new MeaningNeighbor("IS_A", "cetacean", 0.91m, 42),
                    new MeaningNeighbor("HAS_DEFINITION", "a large marine mammal", 0.88m, 30)
                ]
                : Array.Empty<MeaningNeighbor>()));
    }

    public Task<ReadinessResponse> ReadinessAsync(CancellationToken ct) =>
        Task.FromResult(new ReadinessResponse(
            Ready: true,
            SubstrateReachable: true,
            Entities: 4_440_000,
            ConsensusRelations: 6_100_000,
            PerfcacheReady: true));

    public Task<ExploreCatalogResponse> ExploreCatalogAsync(CancellationToken ct, bool fresh = false, bool includeRelations = true) =>
        Task.FromResult(new ExploreCatalogResponse(
            Counts: [new SubstrateCount("entities", 1_000_000), new SubstrateCount("attestations", 5_000_000)],
            Consensus: new ConsensusHealth(5_000_000, 1_500_000, 3.33m, 4.2m, 9001),
            MultiSourceEntityCount: 250_000,
            TopRelations: [TopEdge()],
            Sources: [new ExploreSourceRow("WordNet", 1_000_000, 500_000, "relations", "L2", "synsets")],
            Stages: [new ExploreStageRow("relations", 2, "WordNet hub", [new ExploreStageSourceRow("wordnet", "L2", "synsets", null)])],
            FeaturedRefs: ["dog", "whale"]));

    public string? LastResolveReference { get; private set; }

    public Task<ExploreResolveResponse?> ExploreResolveAsync(string reference, CancellationToken ct)
    {
        LastResolveReference = reference;
        if (reference is "unknown-word") return Task.FromResult<ExploreResolveResponse?>(null);
        return Task.FromResult<ExploreResolveResponse?>(new ExploreResolveResponse(
            WhaleIdHex, "whale", "word", true,
            [new SalientFactRow("IS_A", "cetacean", 0.91m, 42)]));
    }

    public Task<ExploreParents?> ExploreParentsAsync(string idHex, int offset, int limit, CancellationToken ct) =>
        throw new NotSupportedException();
    public Task<Dictionary<string, string?>?> ExploreLabelsAsync(string[] ids, short maxTier, CancellationToken ct) =>
        throw new NotSupportedException();
    public Task<ExploreBranch?> ExploreBranchAsync(string idHex, int offset, int limit, CancellationToken ct) =>
        throw new NotSupportedException("The branch requires a populated substrate.");

    public Task<ExploreEntityPreviewResponse?> ExploreEntityPreviewAsync(string idHex, CancellationToken ct) =>
        Task.FromResult<ExploreEntityPreviewResponse?>(new ExploreEntityPreviewResponse(
            idHex, "whale", 2, "Word", true, 42,
            [new SalientFactRow("IS_A", "cetacean", 0.91m, 42)]));

    public Task<ExploreEntityResponse?> ExploreEntityAsync(
        string idHex, int consensusLimit, int evidenceLimit, CancellationToken ct) =>
        Task.FromResult<ExploreEntityResponse?>(SampleEntity(idHex));

    public Task<IReadOnlyList<ExploreAnchorNeighborRow>> ExploreAnchorNeighborsAsync(
        ExploreAnchor anchor, int geodesicK, int frechetK, double frechetMax, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ExploreAnchorNeighborRow>>(
        [
            new ExploreAnchorNeighborRow("geodesic", CetaceanIdHex, "cetacean", 2, 0.12, null),
            new ExploreAnchorNeighborRow("shape", WhaleIdHex, "whale", 2, null, 0.03),
        ]);

    public Task<IReadOnlyList<WitnessedWord>> WitnessedWordsAsync(
        IReadOnlyList<string> surfaces, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<WitnessedWord>>(
            surfaces.Contains("whale")
                ? [new WitnessedWord("whale", WhaleIdHex, 42)]
                : []);

    public Task<ExploreTrainingExportResponse?> ExploreTrainingExportAsync(
        string idHex, int consensusLimit, int evidenceLimit, bool includeMembers, bool includePeers, CancellationToken ct) =>
        Task.FromResult<ExploreTrainingExportResponse?>(new ExploreTrainingExportResponse(
            idHex, "whale", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), 42, 2,
            SampleEntity(idHex)!,
            includeMembers ? [new ExploreMemberRow(CetaceanIdHex, "cetacean", "synonym", 0.88m, 17)] : [],
            includePeers ? [new ExplorePeerRow("dolphin", "frame", 0.75)] : []));

    public Task<ExploreNeighborsResponse?> ExploreNeighborsAsync(string idHex, int k, CancellationToken ct) =>
        Task.FromResult<ExploreNeighborsResponse?>(new ExploreNeighborsResponse(
            idHex,
            [new ExploreNeighborRow("cetacean", 0.12, 0.34, "structural",
                NeighborIdHex: CetaceanIdHex, X: 0.1, Y: 0.2, Z: 0.3, M: 0.4, Radius: 0.5)],
            [new SalientFactRow("IS_A", "cetacean", 0.91m, 42)]));

    public Task<ExploreMembersResponse?> ExploreMembersAsync(string idHex, int limit, CancellationToken ct) =>
        Task.FromResult<ExploreMembersResponse?>(new ExploreMembersResponse(
            idHex, [new ExploreMemberRow(CetaceanIdHex, "cetacean", "synonym", 0.88m, 17)]));

    public Task<ExplorePeersResponse?> ExplorePeersAsync(string idHex, int limit, CancellationToken ct) =>
        Task.FromResult<ExplorePeersResponse?>(new ExplorePeersResponse(
            idHex, [new ExplorePeerRow("dolphin", "frame", 0.75)]));

    public Task<ExploreContainersResponse?> ExploreContainersAsync(
        string idHex, int maxHops, int limit, CancellationToken ct) =>
        ExploreContainersAsync(idHex, maxHops, limit, 0, ct);

    public Task<ExploreContainersResponse?> ExploreContainersAsync(
        string idHex, int maxHops, int limit, int offset, CancellationToken ct) =>
        Task.FromResult<ExploreContainersResponse?>(new ExploreContainersResponse(
            idHex, [new ExploreContainerRow(WhaleIdHex, "whale document", 4, "Document", 1, WordNetIdHex, "Open English WordNet")],
            1, offset));

    public Task<ExploreShapeComparisonResponse?> ExploreShapeAsync(string xRef, string yRef, CancellationToken ct) =>
        Task.FromResult<ExploreShapeComparisonResponse?>(new ExploreShapeComparisonResponse(
            $"shape-{Guid.NewGuid():N}", "laplace.explore.shape", 1700000000,
            new ExploreShapeSide(xRef, WhaleIdHex, xRef, 1, true, [new ShapePoint4D(1, 0.1, 0.2, 0.3, 0.4), new ShapePoint4D(2, 0.2, 0.3, 0.4, 0.5)]),
            new ExploreShapeSide(yRef, CetaceanIdHex, yRef, 1, true, [new ShapePoint4D(1, 0.15, 0.25, 0.35, 0.45), new ShapePoint4D(2, 0.25, 0.35, 0.45, 0.55)]),
            0.0707, 0.1414, 0.0707));

    public Task<ExploreGraphResponse?> ExploreConsensusGraphAsync(
        string idHex, int hops, int fanout, int maxNodes, CancellationToken ct) =>
        Task.FromResult<ExploreGraphResponse?>(new ExploreGraphResponse(
            IdHex: idHex,
            Label: "whale",
            Hops: hops,
            Fanout: fanout,
            Nodes: [..
            new[] {
                new ExploreGraphNode(idHex, "whale", 0, 2),
                new ExploreGraphNode(CetaceanIdHex, "cetacean", 1, 2),
            }.Take(Math.Max(0, maxNodes))],
            Edges: maxNodes > 1 && hops > 0 && fanout > 0
            ?
            [
                new ExploreGraphEdge(idHex, CetaceanIdHex, "IS_A", 0.91m, 42, 1),
            ] : [],
            Truncated: maxNodes < 2,
            MaxNodes: maxNodes));

    public Task<InstalledOpInvoker.OpResult> InvokeOpAsync(
        string name, IReadOnlyDictionary<string, JsonNode?>? args, int maxRows,
        int timeoutSeconds, CancellationToken ct)
    {
        if (name is "ops.ingest_runs" or "ops.ingest_run_close" or "ops.source_status")
            return Task.FromResult(new InstalledOpInvoker.OpResult([], null, null));
        if (name == "ops.substrate_counts")
        {
            var row = new Dictionary<string, object?>
            {
                ["metric"] = "attestations(MEASURED)",
                ["value"] = 1L,
                ["timeout_seconds"] = timeoutSeconds,
            };
            return Task.FromResult(new InstalledOpInvoker.OpResult([row], null, null));
        }
        if (name is "source_status" or "ops.analyze_substrate")
        {
            var row = new Dictionary<string, object?>
            {
                ["source"] = "WordNetDecomposer",
                ["known"] = true,
                ["ingested"] = true,
                ["timeout_seconds"] = timeoutSeconds,
            };
            return Task.FromResult(new InstalledOpInvoker.OpResult([row], null, null));
        }
        return Task.FromResult(new InstalledOpInvoker.OpResult(
            [], null, $"no installed operation named '{name}'"));
    }

    public Task<IReadOnlyList<QueryShape>> QueryShapesAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<QueryShape>>(
        [
            new QueryShape("define", "witnessed glosses", false, false, false),
            new QueryShape("related", "outgoing edges of one relation type", false, true, false),
            new QueryShape("is_a", "witnessed IS_A chain between two topics", true, false, false),
        ]);

    public Task<IReadOnlyList<RelationBand>> RelationBandsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RelationBand>>(
        [
            new RelationBand(2, "taxonomic", 0.90, 11, 89_414),
            new RelationBand(4, "partitive", 0.73, 26, 9_097),
        ]);

    public IReadOnlyList<string> LastReferences { get; private set; } = [];
    public Task<IReadOnlyList<(byte[] Id, string Label)?>> ResolveTopicsAsync(IReadOnlyList<string> references, CancellationToken ct)
    {
        LastReferences = references.ToArray();
        return Task.FromResult<IReadOnlyList<(byte[] Id, string Label)?>>(references.Select(
            r => r == "unknown-word" ? ((byte[] Id, string Label)?)null : (Convert.FromHexString(WhaleIdHex), "whale")).ToArray());
    }
    public Task<(byte[] Id, string Label)?> ResolveTopicAsync(string reference, CancellationToken ct)
    {
        if (reference is "unknown-word")
            return Task.FromResult<(byte[], string)?>(null);
        return Task.FromResult<(byte[], string)?>((Convert.FromHexString(WhaleIdHex), "whale"));
    }

    public Task<IReadOnlyList<QueryRow>> QueryAsync(
        string shape, byte[] topic, byte[]? topic2, string? relationType, string? lang,
        byte[][]? contextIds, int[]? bands, QueryDials dials, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<QueryRow>>(
        [
            new QueryRow("whale IS_A cetacean.", 0.91m, 42),
            new QueryRow("A whale is a marine mammal.", 0.84m, 17),
        ]);

    public Task<PulseResponse> PulseAsync(long nowUnix, CancellationToken ct) =>
        Task.FromResult(new PulseResponse("pulse", nowUnix, 4_440_000, 6_300_000, 5_700_000,
            4_337_000, nowUnix - 3, 120, true));

    public Task<ModalitiesResponse> ModalitiesAsync(CancellationToken ct) =>
        Task.FromResult(new ModalitiesResponse("modalities", 6_280_000, 781, 0, 0, 22_104));

    public Task<TaxonomyResponse?> TaxonomyAsync(
        string idHex, int depth, int childLimit, CancellationToken ct)
    {
        if (idHex.Length != 32 || !idHex.All(Uri.IsHexDigit))
            return Task.FromResult<TaxonomyResponse?>(null);
        return Task.FromResult<TaxonomyResponse?>(new TaxonomyResponse("taxonomy",
            WhaleIdHex, "whale",
            [.. new[] { new TaxonomyNode(CetaceanIdHex, "cetacean", 1325.09m), new TaxonomyNode(IsAIdHex, "mammal", 1319.14m) }.Take(Math.Max(0, depth))],
            [.. new[] { new TaxonomyNode(WordNetIdHex, "sperm whale", 1325.09m) }.Take(Math.Max(0, childLimit))]));
    }

    public Task<IReadOnlyList<SourceRosterRow>> SourceRosterAsync(byte[] sourceId, int limit, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SourceRosterRow>>(
        [
            new SourceRosterRow(WhaleIdHex, "whale", "IS_A", CetaceanIdHex, "cetacean", 42),
        ]);

    public Task<MeshResponse?> MeshAsync(
        string idHex, int relationLimit, int memberLimit, CancellationToken ct)
    {
        if (idHex.Length != 32 || !idHex.All(Uri.IsHexDigit))
            return Task.FromResult<MeshResponse?>(null);
        return Task.FromResult<MeshResponse?>(new MeshResponse("mesh", idHex.ToLowerInvariant(), "whale",
            "WordNet_Synset",
            [.. new[] { new MeshLink(CetaceanIdHex, "cetacean", "is a", "WordNet_Synset", 0.91m, 42) }.Take(Math.Max(0, relationLimit))],
            [.. new[] { new MeshLink(WhaleIdHex, "whale", "sense", null, 1.0m, 12),
              new MeshLink(CetaceanIdHex, "orca", "sense", null, 0.8m, 5) }.Take(Math.Max(0, memberLimit))]));
    }

    public int LastLeadersPerBand { get; private set; }
    public int[] LastLeadersBands { get; private set; } = [];
    public int LeadersCalls { get; private set; }
    public Func<int[], int, CancellationToken, Task<IReadOnlyList<BandLeaders>>>? LeadersHandler { get; set; }

    public Task<IReadOnlyList<BandLeaders>> LeadersAsync(int[] bands, int perBand, CancellationToken ct)
    {
        LastLeadersPerBand = perBand;
        LastLeadersBands = bands;
        LeadersCalls++;
        if (LeadersHandler is not null) return LeadersHandler(bands, perBand, ct);
        return Task.FromResult<IReadOnlyList<BandLeaders>>(
            bands.Select(b => new BandLeaders(b, b == 2 ? "taxonomic" : $"band {b}",
            [
                new LeaderRow(WhaleIdHex, "whale", "IS_A", CetaceanIdHex, "cetacean", 1325.09m, 42),
            ])).ToList());
    }

    public Task<EntityRecordResponse?> EntityRecordAsync(string idHex, CancellationToken ct)
    {
        // A non-32-hex id resolves to null (→ 404), as in SubstrateClient.
        if (idHex.Length != 32 || !idHex.All(Uri.IsHexDigit))
            return Task.FromResult<EntityRecordResponse?>(null);
        return Task.FromResult<EntityRecordResponse?>(
            new EntityRecordResponse("entity.record", idHex.ToLowerInvariant(), 34, 2, 1, 12));
    }

    public Task<MatchupResponse?> MatchupAsync(string xRef, string yRef, CancellationToken ct)
    {
        if (xRef is "unknown-word" || yRef is "unknown-word")
            return Task.FromResult<MatchupResponse?>(null);
        var record = new EntityRecordResponse("entity.record", WhaleIdHex, 34, 2, 1, 12);
        var facts = new[] { new SalientFactRow("is a", "cetacean", 1325.09m, 42) };
        return Task.FromResult<MatchupResponse?>(new MatchupResponse("matchup",
            new MatchupSide(WhaleIdHex, "whale", record, facts),
            new MatchupSide(CetaceanIdHex, "cetacean", record, facts),
            [
                new TapeRow("both", "is a", "aquatic mammal", 1325.09m),
                new TapeRow("x-only", "is a", "baleen whale", 1201.44m),
            ]));
    }

    public Task<MatchupVerdictResponse?> MatchupVerdictAsync(string xRef, string yRef, CancellationToken ct) =>
        Task.FromResult<MatchupVerdictResponse?>(new MatchupVerdictResponse(
            "matchup.verdict", "whale —is a→ cetacean", "taxonomy", 1325.09m, 42, 0.12,
            "related via taxonomy; strong shared usage (42)"));

    private static ExploreEntityResponse SampleEntity(string idHex) => new(
        idHex, "whale", 2, "Word", true, 42,
        [new ExplorePhysicalityRow(1, 0.5, -0.25, 0.125, 0.8125, 1.0, 5)],
        [new SalientFactRow("IS_A", "cetacean", 0.91m, 42)],
        [new ExploreConsensusRow("out", "IS_A", CetaceanIdHex, "cetacean", 0.91m, 42)],
        [],
        [],
        [],
        [],
        [],
        [
            new LabeledEvidenceItem(
                IsAIdHex, "is a", CetaceanIdHex, "cetacean", "", "WordNetDecomposer", null, 2, 42, 1534.7m)
        ]);

    private static VisualizationEdge TopEdge() => new(
        SubjectIdHex: WhaleIdHex,
        Subject: "whale",
        TypeIdHex: IsAIdHex,
        Type: "IS_A",
        ObjectIdHex: CetaceanIdHex,
        Object: "cetacean",
        EffectiveMu: 0.91m,
        Witnesses: 42);

    public Func<string, string?, int, int, CancellationToken, Task<IReadOnlyList<CodeSymbolHit>>>? SearchCodeSymbolsOverride { get; set; }

    public Task<IReadOnlyList<CodeSymbolHit>> SearchCodeSymbolsAsync(
        string query, string? path, int limit, int offset, CancellationToken ct) =>
        SearchCodeSymbolsOverride is not null
            ? SearchCodeSymbolsOverride(query, path, limit, offset, ct)
            : Task.FromResult<IReadOnlyList<CodeSymbolHit>>([]);

    private static EvidenceSample Sample() => new(
        TypeIdHex: IsAIdHex,
        ObjectIdHex: CetaceanIdHex,
        SourceIdHex: WordNetIdHex,
        ContextIdHex: null,
        Outcome: 2,
        ObservationCount: 12);
}
