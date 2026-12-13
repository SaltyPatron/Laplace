using System.Text.Json.Serialization;

namespace Laplace.Api.Contracts;

/// <summary>Unmeasured fields are null. A zero represents a measured zero.</summary>
public sealed record PulseResponse(
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("at")] long At,
    [property: JsonPropertyName("entities")] long? Entities,
    [property: JsonPropertyName("attestations")] long? Attestations,
    [property: JsonPropertyName("consensus")] long? Consensus,
    [property: JsonPropertyName("physicalities")] long? Physicalities,
    // Flushes are working-set applies; recent ones mean a source is being folded.
    [property: JsonPropertyName("last_flush_at")] long? LastFlushAt,
    [property: JsonPropertyName("flushes_last_min")] long? FlushesLastMin,
    [property: JsonPropertyName("folding")] bool? Folding);
