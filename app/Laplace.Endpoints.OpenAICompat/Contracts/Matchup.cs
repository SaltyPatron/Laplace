using System.Text.Json.Serialization;

namespace Laplace.Api.Contracts;

/// <summary>One row of a per-band leaderboard: a consensus edge at full label.</summary>
public sealed record LeaderRow(
    [property: JsonPropertyName("subject_id")] string SubjectId,
    [property: JsonPropertyName("subject")] string Subject,
    [property: JsonPropertyName("relation")] string Relation,
    [property: JsonPropertyName("object_id")] string ObjectId,
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("eff_mu")] decimal EffMu,
    [property: JsonPropertyName("witnesses")] long Witnesses);

public sealed record ClaimLeaderPart(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("label")] string? Label,
    [property: JsonPropertyName("run")] long Run);

public sealed record ClaimLeaderRow(
    [property: JsonPropertyName("claim_id")] string ClaimId,
    [property: JsonPropertyName("parts")] IReadOnlyList<ClaimLeaderPart> Parts,
    [property: JsonPropertyName("confidence")] double Confidence,
    [property: JsonPropertyName("witnesses")] long Witnesses,
    [property: JsonPropertyName("trajectory")] string Trajectory);

public sealed record BandLeaders(
    [property: JsonPropertyName("band")] int Band,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("rows")] IReadOnlyList<LeaderRow> Rows,
    [property: JsonPropertyName("claims"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ClaimLeaderRow>? Claims = null);

public sealed record LeadersResponse(
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("bands")] IReadOnlyList<BandLeaders> Bands);

/// <summary>An entity's verdict record — its edges scored by epistemic status.</summary>
public sealed record EntityRecordResponse(
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("id")] string IdHex,
    [property: JsonPropertyName("confirmed")] long Confirmed,
    [property: JsonPropertyName("contested")] long Contested,
    [property: JsonPropertyName("refuted")] long Refuted,
    [property: JsonPropertyName("thin")] long Thin);

/// <summary>One tale-of-the-tape row: a fact held by x, y, or both.</summary>
public sealed record TapeRow(
    [property: JsonPropertyName("holder")] string Holder,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("fact")] string Fact,
    [property: JsonPropertyName("eff_mu")] decimal? EffMu);

public sealed record MatchupSide(
    [property: JsonPropertyName("id")] string IdHex,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("record")] EntityRecordResponse Record,
    [property: JsonPropertyName("top_facts")] IReadOnlyList<SalientFactRow> TopFacts,
    [property: JsonPropertyName("readings")] IReadOnlyList<MatchupReading>? Readings = null);

public sealed record MatchupReading(
    [property: JsonPropertyName("entity_id")] string EntityId,
    [property: JsonPropertyName("definition_id")] string DefinitionId,
    [property: JsonPropertyName("definition")] string Definition,
    [property: JsonPropertyName("eff_mu")] decimal EffMu,
    [property: JsonPropertyName("witnesses")] long Witnesses,
    [property: JsonPropertyName("paths")] IReadOnlyList<IReadOnlyList<MatchupReadingStep>> Paths);

public sealed record MatchupReadingStep(
    [property: JsonPropertyName("claim_id")] string ClaimId,
    [property: JsonPropertyName("relation")] string Relation,
    [property: JsonPropertyName("entity_id")] string EntityId,
    [property: JsonPropertyName("label")] string Label);

/// <summary>A matchup's two side cards and the tape.</summary>
public sealed record MatchupResponse(
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("x")] MatchupSide X,
    [property: JsonPropertyName("y")] MatchupSide Y,
    [property: JsonPropertyName("tape")] IReadOnlyList<TapeRow> Tape);

/// <summary>The relation verdict between the two sides, read separately from the cards.</summary>
public sealed record MatchupVerdictResponse(
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("relation")] string? Relation,
    [property: JsonPropertyName("plane")] string? Plane,
    [property: JsonPropertyName("eff_mu")] decimal? EffMu,
    [property: JsonPropertyName("usage")] long? Usage,
    [property: JsonPropertyName("geodesic")] double? Geodesic,
    [property: JsonPropertyName("verdict")] string? Verdict);

public sealed record ResponseFieldResponse(
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("rounds")] int Rounds,
    [property: JsonPropertyName("fanout")] int Fanout,
    [property: JsonPropertyName("nearest")] int Nearest,
    [property: JsonPropertyName("rows")] IReadOnlyList<ResponseFieldEntry> Rows,
    [property: JsonPropertyName("readings")] IReadOnlyList<LexiconReading>? Readings = null,
    [property: JsonPropertyName("connections")] IReadOnlyList<LexiconConnection>? Connections = null,
    [property: JsonPropertyName("shared_references")] IReadOnlyList<LexiconConnection>? SharedReferences = null);

public sealed record ExploreSpiderRow(
    [property: JsonPropertyName("witness_id_hex")] string WitnessIdHex,
    [property: JsonPropertyName("witness_label")] string WitnessLabel,
    [property: JsonPropertyName("trust")] double Trust,
    [property: JsonPropertyName("games")] double Games,
    [property: JsonPropertyName("score")] double Score,
    [property: JsonPropertyName("lineage_id_hex"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LineageIdHex = null,
    [property: JsonPropertyName("position"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Position = null);

public sealed record LexiconReading(
    [property: JsonPropertyName("side")] int Side,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("relation")] string Relation,
    [property: JsonPropertyName("via")] string Via,
    [property: JsonPropertyName("claim_ids")] IReadOnlyList<string> ClaimIds,
    [property: JsonPropertyName("witnesses")] long? Witnesses,
    [property: JsonPropertyName("standing")] double Standing,
    [property: JsonPropertyName("anchor_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AnchorId = null,
    [property: JsonPropertyName("spiders"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ExploreSpiderRow>? Spiders = null,
    [property: JsonPropertyName("target_id")] string? TargetId = null,
    [property: JsonPropertyName("claim_id")] string? ClaimId = null,
    [property: JsonPropertyName("subject_upos"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? SubjectUpos = null);

public sealed record LexiconConnection(
    [property: JsonPropertyName("relation")] string Relation,
    [property: JsonPropertyName("claim_id")] string ClaimId,
    [property: JsonPropertyName("from")] string From,
    [property: JsonPropertyName("to")] string To,
    [property: JsonPropertyName("witnesses")] long? Witnesses,
    [property: JsonPropertyName("from_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FromId = null,
    [property: JsonPropertyName("to_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ToId = null);

public sealed record ResponseFieldEntry(
    [property: JsonPropertyName("round")] int Round,
    [property: JsonPropertyName("occurrence")] int Occurrence,
    [property: JsonPropertyName("anchor_id")] string? AnchorId,
    [property: JsonPropertyName("anchor")] string? Anchor,
    [property: JsonPropertyName("entity_id")] string EntityId,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("route")] string Route,
    [property: JsonPropertyName("claim_id")] string? ClaimId,
    [property: JsonPropertyName("relation_id")] string? RelationId,
    [property: JsonPropertyName("relation")] string? Relation,
    [property: JsonPropertyName("rating")] double? Rating,
    [property: JsonPropertyName("deviation")] double? Deviation,
    [property: JsonPropertyName("volatility")] double? Volatility,
    [property: JsonPropertyName("usage")] long? Usage,
    [property: JsonPropertyName("witnesses")] long? Witnesses,
    [property: JsonPropertyName("distance")] double? Distance,
    [property: JsonPropertyName("outbound")] bool? Outbound);
