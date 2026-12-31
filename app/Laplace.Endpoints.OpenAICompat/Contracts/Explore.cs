using System.Text.Json.Serialization;

namespace Laplace.Api.Contracts;

public sealed record ExploreCatalogResponse(
    [property: JsonPropertyName("counts")] IReadOnlyList<SubstrateCount> Counts,
    [property: JsonPropertyName("consensus")] ConsensusHealth? Consensus,
    [property: JsonPropertyName("multi_source_entity_count")] long? MultiSourceEntityCount,
    [property: JsonPropertyName("top_relations")] IReadOnlyList<VisualizationEdge> TopRelations,
    [property: JsonPropertyName("sources")] IReadOnlyList<ExploreSourceRow> Sources,
    [property: JsonPropertyName("stages")] IReadOnlyList<ExploreStageRow> Stages,
    [property: JsonPropertyName("featured_refs")] IReadOnlyList<string> FeaturedRefs,
    [property: JsonPropertyName("captured_at")] DateTimeOffset? CapturedAt = null,
    [property: JsonPropertyName("multi_match_claim_count")] long? MultiMatchClaimCount = null);

public sealed record ExploreSourceRow(
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("evidence")] long? Evidence,
    [property: JsonPropertyName("content")] long? Content,
    [property: JsonPropertyName("stage")] string? Stage,
    [property: JsonPropertyName("layer")] string? Layer,
    [property: JsonPropertyName("role")] string? Role,
    // The source entity id attestations carry; the roster endpoint reads by it.
    [property: JsonPropertyName("id_hex")] string? IdHex = null,
    [property: JsonPropertyName("record_id_hex")] string? RecordIdHex = null,
    [property: JsonPropertyName("registration_count")] long? RegistrationCount = null,
    [property: JsonPropertyName("trunk_parts")] long? TrunkParts = null,
    [property: JsonPropertyName("trust")] double? Trust = null,
    [property: JsonPropertyName("witness_kind")] string? WitnessKind = null,
    [property: JsonPropertyName("parent_witness_hex")] string? ParentWitnessHex = null,
    [property: JsonPropertyName("sub_witness_count")] int? SubWitnessCount = null,
    [property: JsonPropertyName("source_slug")] string? SourceSlug = null);

/// <summary>One sampled assertion the source attested, with its observation count.</summary>
public sealed record SourceRosterRow(
    [property: JsonPropertyName("subject_id")] string SubjectId,
    [property: JsonPropertyName("subject")] string Subject,
    [property: JsonPropertyName("relation")] string Relation,
    [property: JsonPropertyName("object_id")] string ObjectId,
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("observations")] long Observations);

public sealed record SourceRosterResponse(
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("id")] string IdHex,
    [property: JsonPropertyName("rows")] IReadOnlyList<SourceRosterRow> Rows);

public sealed record ExploreStageRow(
    [property: JsonPropertyName("stage")] string Stage,
    [property: JsonPropertyName("order")] int Order,
    [property: JsonPropertyName("law")] string? Law,
    [property: JsonPropertyName("sources")] IReadOnlyList<ExploreStageSourceRow> Sources);

public sealed record ExploreStageSourceRow(
    [property: JsonPropertyName("cli")] string Cli,
    [property: JsonPropertyName("layer")] string? Layer,
    [property: JsonPropertyName("role")] string? Role,
    [property: JsonPropertyName("links")] string? Links,
    // The admitted source this manifest entry resolves to; null when nothing under
    // it has been admitted.
    [property: JsonPropertyName("source_key")] string? SourceKey = null,
    [property: JsonPropertyName("evidence")] long? Evidence = null);

public sealed record ExploreResolveResponse(
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("ref_kind")] string RefKind,
    [property: JsonPropertyName("exists")] bool Exists,
    [property: JsonPropertyName("preview_facts")] IReadOnlyList<SalientFactRow> PreviewFacts);

public sealed record ExploreStatementPart(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("gloss"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Gloss = null,
    [property: JsonPropertyName("role")] string Role = "part",
    [property: JsonPropertyName("said")] uint Said = 0,
    [property: JsonPropertyName("run")] uint Run = 1);

public sealed record ExploreStatementView(
    [property: JsonPropertyName("parts")] IReadOnlyList<ExploreStatementPart> Parts,
    [property: JsonPropertyName("rating"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Rating = null,
    [property: JsonPropertyName("deviation"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Deviation = null,
    [property: JsonPropertyName("confidence"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Confidence = null,
    [property: JsonPropertyName("matches")] long Matches = 0,
    [property: JsonPropertyName("witnesses")] long Witnesses = 0);

public sealed record ExploreEntityPreviewResponse(
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("tier")] short? Tier,
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("exists")] bool Exists,
    [property: JsonPropertyName("evidence_count")] long EvidenceCount,
    [property: JsonPropertyName("preview_facts")] IReadOnlyList<SalientFactRow> PreviewFacts,
    [property: JsonPropertyName("category"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Category = null,
    [property: JsonPropertyName("highway_list"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HighwayList = null,
    [property: JsonPropertyName("highway_say"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HighwaySay = null,
    [property: JsonPropertyName("banks"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? Banks = null,
    [property: JsonPropertyName("hilbert"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Hilbert = null,
    [property: JsonPropertyName("entity_mask"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? EntityMask = null,
    [property: JsonPropertyName("path_mask"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PathMask = null,
    [property: JsonPropertyName("statement"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExploreStatementView? Statement = null);

// A reference whose content id was never witnessed (exists=false). Its coordinate,
// realized curve, and decomposition are computed from content. `neighbors` carries
// both axes ("geodesic" position, "shape" Fréchet); `did_you_mean` is the nearest
// existing surface by edit distance.
public sealed record ExploreNotFoundResponse(
    [property: JsonPropertyName("reference")] string Reference,
    [property: JsonPropertyName("word_id_hex")] string WordIdHex,
    [property: JsonPropertyName("exists")] bool Exists,
    [property: JsonPropertyName("coord")] IReadOnlyList<double> Coord,
    [property: JsonPropertyName("decomposition")] IReadOnlyList<DecomposeNodeRow> Decomposition,
    [property: JsonPropertyName("neighbors")] IReadOnlyList<ExploreAnchorNeighborRow> Neighbors,
    [property: JsonPropertyName("suggestions")] IReadOnlyList<ExploreSuggestion> Suggestions,
    [property: JsonPropertyName("did_you_mean")] string? DidYouMean);

// An existing surface within edit distance of the typed reference, with its id.
public sealed record ExploreSuggestion(
    [property: JsonPropertyName("surface")] string Surface,
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("distance")] int Distance);

public sealed record ExploreAnchorNeighborRow(
    [property: JsonPropertyName("axis")] string Axis,
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("tier")] short? Tier,
    [property: JsonPropertyName("geodesic")] double? Geodesic,
    [property: JsonPropertyName("frechet")] double? Frechet);

public sealed record SalientFactRow(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("fact")] string Fact,
    [property: JsonPropertyName("eff_mu")] decimal EffMu,
    [property: JsonPropertyName("witnesses")] long Witnesses);

public sealed record ExplorePhysicalityRow(
    [property: JsonPropertyName("type")] short? Type,
    [property: JsonPropertyName("x")] double X,
    [property: JsonPropertyName("y")] double Y,
    [property: JsonPropertyName("z")] double Z,
    [property: JsonPropertyName("m")] double M,
    [property: JsonPropertyName("radius")] double Radius,
    [property: JsonPropertyName("n_constituents")] long Constituents,
    [property: JsonPropertyName("tier")] short? Tier = null,
    [property: JsonPropertyName("vertices"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<ExploreConstituentRow>? Vertices = null);

public sealed record ExploreConsensusRow(
    [property: JsonPropertyName("direction")] string Direction,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("entity_id_hex")] string EntityIdHex,
    [property: JsonPropertyName("entity_label")] string EntityLabel,
    [property: JsonPropertyName("eff_mu")] decimal EffMu,
    [property: JsonPropertyName("witnesses")] long Witnesses,
    [property: JsonPropertyName("claim_id_hex"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ClaimIdHex = null,
    [property: JsonPropertyName("spiders"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ExploreSpiderRow>? Spiders = null);

public sealed record ExploreSenseRow(
    [property: JsonPropertyName("sense_id_hex")] string SenseIdHex,
    [property: JsonPropertyName("synset_id_hex")] string SynsetIdHex,
    [property: JsonPropertyName("synset_label")] string SynsetLabel,
    [property: JsonPropertyName("eff_mu")] decimal EffMu,
    [property: JsonPropertyName("witnesses")] long Witnesses);

public sealed record ExploreParents(
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("offset")] int Offset,
    [property: JsonPropertyName("parent_ids")] IReadOnlyList<string> ParentIds,
    [property: JsonPropertyName("has_more")] bool HasMore);

public sealed record ExploreBranch(
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("offset")] int Offset,
    [property: JsonPropertyName("total")] long Total,
    [property: JsonPropertyName("vertices")] IReadOnlyList<ExploreBranchVertex> Vertices);

public sealed record ExploreBranchVertex(
    [property: JsonPropertyName("tier")] short Tier,
    [property: JsonPropertyName("ordinal")] int Ordinal,
    [property: JsonPropertyName("child_id_hex")] string ChildIdHex,
    [property: JsonPropertyName("run_length")] int RunLength,
    [property: JsonPropertyName("flags")] string Flags);

public sealed record ExploreConstituentRow(
    [property: JsonPropertyName("ordinal")] int Ordinal,
    [property: JsonPropertyName("child_id_hex")] string ChildIdHex,
    [property: JsonPropertyName("child_label")] string ChildLabel,
    [property: JsonPropertyName("run_length")] int RunLength,
    [property: JsonPropertyName("flags")] long Flags);

/// <summary>Packed trajectory vertex: the stored GeometryZM carrier values and the child id,
/// run length, and flags they unpack to. The values encode identity, not position.</summary>
public sealed record ExplorePackedVertexRow(
    [property: JsonPropertyName("ordinal")] int Ordinal,
    [property: JsonPropertyName("x")] double X,
    [property: JsonPropertyName("y")] double Y,
    [property: JsonPropertyName("z")] double Z,
    [property: JsonPropertyName("m")] double M,
    [property: JsonPropertyName("child_id_hex")] string ChildIdHex,
    [property: JsonPropertyName("run_length")] int RunLength,
    [property: JsonPropertyName("flags")] long Flags);

/// <summary>Realized curve vertex: the coordinate of the child at this ordinal.</summary>
public sealed record ExploreRealizedVertexRow(
    [property: JsonPropertyName("ordinal")] int Ordinal,
    [property: JsonPropertyName("x")] double X,
    [property: JsonPropertyName("y")] double Y,
    [property: JsonPropertyName("z")] double Z,
    [property: JsonPropertyName("m")] double M,
    [property: JsonPropertyName("child_id_hex")] string ChildIdHex,
    [property: JsonPropertyName("child_label")] string ChildLabel,
    [property: JsonPropertyName("radius")] double Radius);

public sealed record ExploreMemberRow(
    [property: JsonPropertyName("member_id_hex")] string MemberIdHex,
    [property: JsonPropertyName("member_label")] string MemberLabel,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("eff_mu")] decimal EffMu,
    [property: JsonPropertyName("witnesses")] long Witnesses);

public sealed record ExploreScanMetadata(
    [property: JsonPropertyName("full")] bool Full,
    [property: JsonPropertyName("consensus_limit")] int? ConsensusLimit,
    [property: JsonPropertyName("evidence_limit")] int? EvidenceLimit,
    [property: JsonPropertyName("hops")] int Hops,
    [property: JsonPropertyName("fanout")] int Fanout,
    [property: JsonPropertyName("max_nodes")] int? MaxNodes,
    [property: JsonPropertyName("consensus_out_truncated")] bool ConsensusOutTruncated,
    [property: JsonPropertyName("consensus_in_truncated")] bool ConsensusInTruncated,
    [property: JsonPropertyName("evidence_truncated")] bool EvidenceTruncated,
    [property: JsonPropertyName("graph_truncated")] bool GraphTruncated,
    [property: JsonPropertyName("members_truncated")] bool? MembersTruncated = null,
    [property: JsonPropertyName("peers_truncated")] bool? PeersTruncated = null,
    [property: JsonPropertyName("members_limit")] int? MembersLimit = null,
    [property: JsonPropertyName("peers_limit")] int? PeersLimit = null,
    [property: JsonPropertyName("members_loaded")] int? MembersLoaded = null,
    [property: JsonPropertyName("peers_loaded")] int? PeersLoaded = null,
    [property: JsonPropertyName("peer_scope")] string? PeerScope = null);

public sealed record ExploreEntityResponse(
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("tier")] short? Tier,
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("exists")] bool Exists,
    [property: JsonPropertyName("evidence_count")] long EvidenceCount,
    [property: JsonPropertyName("physicalities")] IReadOnlyList<ExplorePhysicalityRow> Physicalities,
    [property: JsonPropertyName("salient_facts")] IReadOnlyList<SalientFactRow> SalientFacts,
    [property: JsonPropertyName("consensus_out")] IReadOnlyList<ExploreConsensusRow> ConsensusOut,
    [property: JsonPropertyName("consensus_in")] IReadOnlyList<ExploreConsensusRow> ConsensusIn,
    [property: JsonPropertyName("senses")] IReadOnlyList<ExploreSenseRow> Senses,
    [property: JsonPropertyName("constituents")] IReadOnlyList<ExploreConstituentRow> Constituents,
    [property: JsonPropertyName("packed_vertices")] IReadOnlyList<ExplorePackedVertexRow> PackedVertices,
    [property: JsonPropertyName("realized_vertices")] IReadOnlyList<ExploreRealizedVertexRow> RealizedVertices,
    [property: JsonPropertyName("evidence")] IReadOnlyList<LabeledEvidenceItem> Evidence,
    [property: JsonPropertyName("lexicon"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ResponseFieldResponse? Lexicon = null,
    [property: JsonPropertyName("category"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Category = null,
    [property: JsonPropertyName("highway_list"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HighwayList = null,
    [property: JsonPropertyName("highway_say"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HighwaySay = null,
    [property: JsonPropertyName("banks"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? Banks = null,
    [property: JsonPropertyName("hilbert"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Hilbert = null,
    [property: JsonPropertyName("entity_mask"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? EntityMask = null,
    [property: JsonPropertyName("path_mask"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PathMask = null,
    [property: JsonPropertyName("statement"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExploreStatementView? Statement = null,
    [property: JsonPropertyName("graph"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExploreGraphResponse? Graph = null,
    [property: JsonPropertyName("scan"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExploreScanMetadata? Scan = null);

public sealed record CoverageMeta(
    [property: JsonPropertyName("loaded")] int Loaded,
    [property: JsonPropertyName("total")] long? Total,
    [property: JsonPropertyName("offset"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Offset = null,
    [property: JsonPropertyName("limit"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Limit = null,
    [property: JsonPropertyName("truncated")] bool Truncated = false,
    [property: JsonPropertyName("truncation_reason"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TruncationReason = null,
    [property: JsonPropertyName("scope"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Scope = null,
    [property: JsonPropertyName("elapsed_ms"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? ElapsedMs = null);

public sealed record EntitySheetMediaMeta(
    [property: JsonPropertyName("media_kind")] string MediaKind,
    [property: JsonPropertyName("mime_type")] string MimeType,
    [property: JsonPropertyName("codec")] string Codec,
    [property: JsonPropertyName("width")] uint Width,
    [property: JsonPropertyName("height")] uint Height,
    [property: JsonPropertyName("channels")] uint Channels,
    [property: JsonPropertyName("sample_rate")] uint SampleRate,
    [property: JsonPropertyName("frame_count")] ulong FrameCount);

public sealed record EntitySheetBootstrapResponse(
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("tier")] short? Tier,
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("category"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Category,
    [property: JsonPropertyName("exists")] bool Exists,
    [property: JsonPropertyName("hilbert"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Hilbert,
    [property: JsonPropertyName("entity_mask"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? EntityMask,
    [property: JsonPropertyName("path_mask"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PathMask,
    [property: JsonPropertyName("banks"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? Banks,
    [property: JsonPropertyName("highways")] IReadOnlyList<string> Highways,
    [property: JsonPropertyName("media"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EntitySheetMediaMeta? Media,
    [property: JsonPropertyName("standing")] EntityRecordResponse? Standing,
    [property: JsonPropertyName("evidence_count")] long EvidenceCount,
    [property: JsonPropertyName("statement"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExploreStatementView? Statement,
    [property: JsonPropertyName("preview_facts")] IReadOnlyList<SalientFactRow> PreviewFacts,
    [property: JsonPropertyName("detected_modalities")] IReadOnlyList<string> DetectedModalities,
    [property: JsonPropertyName("elapsed_ms")] long ElapsedMs);

public sealed record ExploreEntityDetailResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("created")] long Created,
    [property: JsonPropertyName("entity")] ExploreEntityResponse Entity,
    [property: JsonPropertyName("billing")] BillingReceipt? Billing,
    [property: JsonPropertyName("coverage"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CoverageMeta? Coverage = null);

public sealed record ExploreNeighborRow(
    [property: JsonPropertyName("neighbor")] string Neighbor,
    [property: JsonPropertyName("geodesic")] double? Geodesic,
    [property: JsonPropertyName("frechet")] double? Frechet,
    [property: JsonPropertyName("axis")] string Axis,
    [property: JsonPropertyName("neighbor_id_hex")] string? NeighborIdHex = null,
    [property: JsonPropertyName("x")] double? X = null,
    [property: JsonPropertyName("y")] double? Y = null,
    [property: JsonPropertyName("z")] double? Z = null,
    [property: JsonPropertyName("m")] double? M = null,
    [property: JsonPropertyName("radius")] double? Radius = null);

public sealed record ExploreNeighborsResponse(
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("structural")] IReadOnlyList<ExploreNeighborRow> Structural,
    [property: JsonPropertyName("semantic")] IReadOnlyList<SalientFactRow> Semantic);

public sealed record ExploreNeighborsDetailResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("created")] long Created,
    [property: JsonPropertyName("neighbors")] ExploreNeighborsResponse Neighbors,
    [property: JsonPropertyName("billing")] BillingReceipt? Billing,
    [property: JsonPropertyName("coverage"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CoverageMeta? Coverage = null);

public sealed record ExploreMembersResponse(
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("members")] IReadOnlyList<ExploreMemberRow> Members,
    [property: JsonPropertyName("truncated")] bool? Truncated = null,
    [property: JsonPropertyName("limit")] int? Limit = null);

public sealed record ExploreMembersDetailResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("created")] long Created,
    [property: JsonPropertyName("members")] ExploreMembersResponse Members,
    [property: JsonPropertyName("billing")] BillingReceipt? Billing,
    [property: JsonPropertyName("coverage"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CoverageMeta? Coverage = null);

public sealed record ExplorePeersResponse(
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("peers")] IReadOnlyList<ExplorePeerRow> Peers,
    [property: JsonPropertyName("truncated")] bool? Truncated = null,
    [property: JsonPropertyName("limit")] int? Limit = null,
    [property: JsonPropertyName("peer_scope")] string? PeerScope = null);

public sealed record ExplorePeerRow(
    [property: JsonPropertyName("peer")] string Peer,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("strength")] double? Strength,
    [property: JsonPropertyName("peer_id_hex")] string? PeerIdHex = null,
    [property: JsonPropertyName("relation_id_hex")] string? RelationIdHex = null,
    [property: JsonPropertyName("route")] short? Route = null);

public sealed record ExplorePeersDetailResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("created")] long Created,
    [property: JsonPropertyName("peers")] ExplorePeersResponse Peers,
    [property: JsonPropertyName("billing")] BillingReceipt? Billing,
    [property: JsonPropertyName("coverage"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CoverageMeta? Coverage = null);

public sealed record ExploreGraphNode(
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("hop")] int Hop,
    [property: JsonPropertyName("tier")] short? Tier,
    [property: JsonPropertyName("belief_x")] double? BeliefX = null,
    [property: JsonPropertyName("belief_y")] double? BeliefY = null,
    [property: JsonPropertyName("belief_z")] double? BeliefZ = null);

public sealed record ExploreGraphEdge(
    [property: JsonPropertyName("source_id_hex")] string SourceIdHex,
    [property: JsonPropertyName("target_id_hex")] string TargetIdHex,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("eff_mu")] decimal EffMu,
    [property: JsonPropertyName("witnesses")] long Witnesses,
    [property: JsonPropertyName("hop")] int Hop,
    [property: JsonPropertyName("complete_weight")] double CompleteWeight = 0,
    [property: JsonPropertyName("refuted")] bool Refuted = false,
    [property: JsonPropertyName("rating")] decimal Rating = 0,
    [property: JsonPropertyName("rd")] decimal Rd = 0,
    [property: JsonPropertyName("volatility")] decimal Volatility = 0,
    [property: JsonPropertyName("kind")] string Kind = "consensus",
    [property: JsonPropertyName("ordinal")] long? Ordinal = null,
    [property: JsonPropertyName("run_length")] long? RunLength = null,
    [property: JsonPropertyName("said")] int? Said = null,
    [property: JsonPropertyName("claim_id_hex")] string? ClaimIdHex = null,
    [property: JsonPropertyName("predicate_id_hex")] string? PredicateIdHex = null,
    [property: JsonPropertyName("matches")] long? Matches = null);

public sealed record ExploreGraphResponse(
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("hops")] int Hops,
    [property: JsonPropertyName("fanout")] int Fanout,
    [property: JsonPropertyName("nodes")] IReadOnlyList<ExploreGraphNode> Nodes,
    [property: JsonPropertyName("edges")] IReadOnlyList<ExploreGraphEdge> Edges,
    [property: JsonPropertyName("truncated")] bool Truncated = false,
    [property: JsonPropertyName("max_nodes")] int MaxNodes = 0,
    [property: JsonPropertyName("families"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Families = null,
    [property: JsonPropertyName("min_tier"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] short? MinTier = null,
    [property: JsonPropertyName("max_tier"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] short? MaxTier = null,
    [property: JsonPropertyName("min_witnesses"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? MinWitnesses = null);

public sealed record ExploreGraphDetailResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("created")] long Created,
    [property: JsonPropertyName("graph")] ExploreGraphResponse Graph,
    [property: JsonPropertyName("billing")] BillingReceipt? Billing,
    [property: JsonPropertyName("coverage"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CoverageMeta? Coverage = null);

public sealed record ExploreContainerRow(
    [property: JsonPropertyName("entity_id_hex")] string EntityIdHex,
    [property: JsonPropertyName("entity_label")] string EntityLabel,
    [property: JsonPropertyName("tier")] short Tier,
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("hops")] int Hops,
    [property: JsonPropertyName("source_id_hex")] string? SourceIdHex = null,
    [property: JsonPropertyName("source_label")] string? SourceLabel = null);

public sealed record ExploreContainersResponse(
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("containers")] IReadOnlyList<ExploreContainerRow> Containers,
    [property: JsonPropertyName("total_count")] long? TotalCount = null,
    [property: JsonPropertyName("offset")] int Offset = 0);

public sealed record ShapePoint4D(
    [property: JsonPropertyName("ordinal")] int Ordinal,
    [property: JsonPropertyName("x")] double X,
    [property: JsonPropertyName("y")] double Y,
    [property: JsonPropertyName("z")] double Z,
    [property: JsonPropertyName("m")] double M,
    [property: JsonPropertyName("child_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ChildId = null,
    [property: JsonPropertyName("child_label"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ChildLabel = null);

public sealed record ShapeLocation(
    [property: JsonPropertyName("x")] double X,
    [property: JsonPropertyName("y")] double Y,
    [property: JsonPropertyName("z")] double Z,
    [property: JsonPropertyName("m")] double M,
    [property: JsonPropertyName("radius")] double Radius,
    [property: JsonPropertyName("hilbert")] string? Hilbert);

public sealed record ExploreShapeSide(
    [property: JsonPropertyName("reference")] string Reference,
    [property: JsonPropertyName("entity_id_hex")] string EntityIdHex,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("tier")] short Tier,
    [property: JsonPropertyName("exists")] bool Exists,
    [property: JsonPropertyName("points")] IReadOnlyList<ShapePoint4D> Points,
    [property: JsonPropertyName("location"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ShapeLocation? Location = null);

public sealed record ExploreShapeComparisonResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("created")] long Created,
    [property: JsonPropertyName("x")] ExploreShapeSide X,
    [property: JsonPropertyName("y")] ExploreShapeSide Y,
    [property: JsonPropertyName("frechet_distance")] double? FrechetDistance,
    [property: JsonPropertyName("dtw_distance")] double? DtwDistance,
    [property: JsonPropertyName("hausdorff_distance")] double? HausdorffDistance);

public sealed record ExploreContainersDetailResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("created")] long Created,
    [property: JsonPropertyName("containers")] ExploreContainersResponse Containers,
    [property: JsonPropertyName("billing")] BillingReceipt? Billing,
    [property: JsonPropertyName("coverage"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CoverageMeta? Coverage = null);

public sealed record DecomposeNodeRow(
    [property: JsonPropertyName("ordinal")] uint Ordinal,
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("tier")] byte Tier,
    [property: JsonPropertyName("text_offset")] int TextOffset,
    [property: JsonPropertyName("text_length")] int TextLength);

public sealed record DecomposeResponse(
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("root_id_hex")] string RootIdHex,
    [property: JsonPropertyName("natural_unit_ordinal")] uint NaturalUnitOrdinal,
    [property: JsonPropertyName("nodes")] IReadOnlyList<DecomposeNodeRow> Nodes);

public sealed record StorageProofPackedVertexRow(
    [property: JsonPropertyName("vertex")] int Vertex,
    [property: JsonPropertyName("logical_ordinal")] int LogicalOrdinal,
    [property: JsonPropertyName("x")] double X,
    [property: JsonPropertyName("y")] double Y,
    [property: JsonPropertyName("z")] double Z,
    [property: JsonPropertyName("m")] double M,
    [property: JsonPropertyName("child_id_hex")] string ChildIdHex,
    [property: JsonPropertyName("child_label")] string ChildLabel,
    [property: JsonPropertyName("child_tier")] byte ChildTier,
    [property: JsonPropertyName("run_length")] int RunLength,
    [property: JsonPropertyName("said")] int Said,
    [property: JsonPropertyName("outcome")] int Outcome,
    [property: JsonPropertyName("position")] int Position,
    [property: JsonPropertyName("spare")] uint Spare);

public sealed record StorageProofRealizedVertexRow(
    [property: JsonPropertyName("ordinal")] int Ordinal,
    [property: JsonPropertyName("child_id_hex")] string ChildIdHex,
    [property: JsonPropertyName("child_label")] string ChildLabel,
    [property: JsonPropertyName("child_tier")] byte ChildTier,
    [property: JsonPropertyName("x")] double X,
    [property: JsonPropertyName("y")] double Y,
    [property: JsonPropertyName("z")] double Z,
    [property: JsonPropertyName("m")] double M,
    [property: JsonPropertyName("radius")] double Radius);

public sealed record StorageProofNodeRow(
    [property: JsonPropertyName("ordinal")] uint Ordinal,
    [property: JsonPropertyName("parent_ordinal")] uint? ParentOrdinal,
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("tier")] byte Tier,
    [property: JsonPropertyName("atom")] uint? Atom,
    [property: JsonPropertyName("ducet_rank")] uint? DucetRank,
    [property: JsonPropertyName("text_offset")] int TextOffset,
    [property: JsonPropertyName("text_length")] int TextLength,
    [property: JsonPropertyName("x")] double X,
    [property: JsonPropertyName("y")] double Y,
    [property: JsonPropertyName("z")] double Z,
    [property: JsonPropertyName("m")] double M,
    [property: JsonPropertyName("radius")] double Radius,
    [property: JsonPropertyName("hilbert_hex")] string HilbertHex,
    [property: JsonPropertyName("packed_vertices")] IReadOnlyList<StorageProofPackedVertexRow> PackedVertices,
    [property: JsonPropertyName("realized_vertices")] IReadOnlyList<StorageProofRealizedVertexRow> RealizedVertices);

public sealed record StorageProofInvariantRow(
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("passed")] bool Passed,
    [property: JsonPropertyName("observed")] string Observed);

public sealed record StorageProofResponse(
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("root_id_hex")] string RootIdHex,
    [property: JsonPropertyName("natural_unit_ordinal")] uint NaturalUnitOrdinal,
    [property: JsonPropertyName("atom_window")] int AtomWindow,
    [property: JsonPropertyName("perfcache_receipt_hex")] string PerfcacheReceiptHex,
    [property: JsonPropertyName("database_perfcache_receipt_hex")] string? DatabasePerfcacheReceiptHex,
    [property: JsonPropertyName("database_perfcache_error")] string? DatabasePerfcacheError,
    [property: JsonPropertyName("perfcache_aligned")] bool? PerfcacheAligned,
    [property: JsonPropertyName("invariants")] IReadOnlyList<StorageProofInvariantRow> Invariants,
    [property: JsonPropertyName("nodes")] IReadOnlyList<StorageProofNodeRow> Nodes);

public sealed record UnicodeCloudResponse(
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("perfcache_receipt_hex")] string PerfcacheReceiptHex,
    [property: JsonPropertyName("positions_format")] string PositionsFormat,
    [property: JsonPropertyName("positions_bytes")] int PositionsBytes);

public sealed record UnicodePointResponse(
    [property: JsonPropertyName("codepoint")] uint Codepoint,
    [property: JsonPropertyName("display")] string Display,
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("uca_order")] uint UcaOrder,
    [property: JsonPropertyName("x")] double X,
    [property: JsonPropertyName("y")] double Y,
    [property: JsonPropertyName("z")] double Z,
    [property: JsonPropertyName("m")] double M,
    [property: JsonPropertyName("radius")] double Radius,
    [property: JsonPropertyName("hilbert_hex")] string HilbertHex,
    [property: JsonPropertyName("flags")] uint Flags,
    [property: JsonPropertyName("general_category"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GeneralCategory = null,
    [property: JsonPropertyName("script"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Script = null,
    [property: JsonPropertyName("flags_hex"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FlagsHex = null);

public sealed record DecomposeRequest(
    [property: JsonPropertyName("text")] string? Text);

public sealed record ExploreTrainingExportResponse(
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("generated_at")] long GeneratedAt,
    [property: JsonPropertyName("witness_rows")] long WitnessRows,
    [property: JsonPropertyName("consensus_rows")] long ConsensusRows,
    [property: JsonPropertyName("entity")] ExploreEntityResponse Entity,
    [property: JsonPropertyName("members")] IReadOnlyList<ExploreMemberRow> Members,
    [property: JsonPropertyName("peers")] IReadOnlyList<ExplorePeerRow> Peers,
    [property: JsonPropertyName("graph"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExploreGraphResponse? Graph = null,
    [property: JsonPropertyName("scan"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExploreScanMetadata? Scan = null);

public sealed record ExploreTrainingExportDetailResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("created")] long Created,
    [property: JsonPropertyName("export")] ExploreTrainingExportResponse Export,
    [property: JsonPropertyName("billing")] BillingReceipt? Billing);

public sealed record ExploreTrainingExportRequest(
    [property: JsonPropertyName("consensus_limit")] int? ConsensusLimit = null,
    [property: JsonPropertyName("evidence_limit")] int? EvidenceLimit = null,
    [property: JsonPropertyName("include_members")] bool IncludeMembers = true,
    [property: JsonPropertyName("include_peers")] bool IncludePeers = true,
    [property: JsonPropertyName("full")] bool Full = false,
    [property: JsonPropertyName("members_limit")] int? MembersLimit = null,
    [property: JsonPropertyName("peers_limit")] int? PeersLimit = null,
    [property: JsonPropertyName("include_graph")] bool IncludeGraph = false,
    [property: JsonPropertyName("hops")] int? Hops = null,
    [property: JsonPropertyName("fanout")] int? Fanout = null,
    [property: JsonPropertyName("max_nodes")] int? MaxNodes = null,
    [property: JsonPropertyName("families")] string[]? Families = null,
    [property: JsonPropertyName("min_tier")] short? MinTier = null,
    [property: JsonPropertyName("max_tier")] short? MaxTier = null,
    [property: JsonPropertyName("min_witnesses")] long? MinWitnesses = null);

public sealed record ExploreAdjacencyRow(
    [property: JsonPropertyName("direction")] string Direction,
    [property: JsonPropertyName("peer_id_hex")] string PeerIdHex,
    [property: JsonPropertyName("peer_label")] string PeerLabel,
    [property: JsonPropertyName("occurrences")] long Occurrences,
    [property: JsonPropertyName("paths")] long Paths);

public sealed record ExploreAdjacencyResponse(
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("items")] IReadOnlyList<ExploreAdjacencyRow> Items,
    [property: JsonPropertyName("offset")] int Offset = 0,
    [property: JsonPropertyName("precedes_more")] bool PrecedesMore = false,
    [property: JsonPropertyName("follows_more")] bool FollowsMore = false);

public sealed record ExploreCooccurrenceRow(
    [property: JsonPropertyName("peer_id_hex")] string PeerIdHex,
    [property: JsonPropertyName("peer_label")] string PeerLabel,
    [property: JsonPropertyName("co_paths")] long CoPaths,
    [property: JsonPropertyName("salience")] double Salience);

public sealed record ExploreCooccurrenceResponse(
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("items")] IReadOnlyList<ExploreCooccurrenceRow> Items,
    [property: JsonPropertyName("offset")] int Offset = 0,
    [property: JsonPropertyName("has_more")] bool HasMore = false,
    [property: JsonPropertyName("paths_examined")] long PathsExamined = 0,
    [property: JsonPropertyName("paths_total")] long PathsTotal = 0,
    [property: JsonPropertyName("radius_clipped")] long RadiusClipped = 0,
    [property: JsonPropertyName("truncated")] bool Truncated = false);

public sealed record ExploreHighwayDivisionSummary(
    [property: JsonPropertyName("division")] string Division,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("bank_name"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BankName,
    [property: JsonPropertyName("slot_count")] long SlotCount);

public sealed record ExploreHighwayMemberRow(
    [property: JsonPropertyName("entity_id_hex")] string EntityIdHex,
    [property: JsonPropertyName("entity_label")] string EntityLabel,
    [property: JsonPropertyName("present")] bool Present,
    [property: JsonPropertyName("claim_count")] long ClaimCount);

public sealed record ExploreHighwayResponse(
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("division"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Division,
    [property: JsonPropertyName("description"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Description,
    [property: JsonPropertyName("slot_count")] long SlotCount,
    [property: JsonPropertyName("offset")] int Offset,
    [property: JsonPropertyName("limit")] int Limit,
    [property: JsonPropertyName("divisions")] IReadOnlyList<ExploreHighwayDivisionSummary> Divisions,
    [property: JsonPropertyName("members")] IReadOnlyList<ExploreHighwayMemberRow> Members);
