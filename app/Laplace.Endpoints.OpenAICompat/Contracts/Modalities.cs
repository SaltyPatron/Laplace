using System.Text.Json.Serialization;

namespace Laplace.Api.Contracts;

/// <summary>Unmeasured fields are null. A zero represents a measured zero.</summary>
public sealed record ModalitiesResponse(
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("text")] long? Text,
    [property: JsonPropertyName("chess")] long? Chess,
    [property: JsonPropertyName("models")] long? Models,
    [property: JsonPropertyName("multilingual")] long? Multilingual,
    [property: JsonPropertyName("documents")] long? Documents = null);
