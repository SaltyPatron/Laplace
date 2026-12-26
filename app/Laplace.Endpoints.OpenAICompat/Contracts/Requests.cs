using System.Text.Json;
using System.Text.Json.Serialization;

namespace Laplace.Api.Contracts;




public sealed record ChatCompletionsRequest(
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("messages")] IReadOnlyList<ChatMessage>? Messages,
    [property: JsonPropertyName("stream")] bool Stream = false,
    [property: JsonPropertyName("max_tokens")] int? MaxTokens = null,
    [property: JsonPropertyName("max_completion_tokens")] int? MaxCompletionTokens = null,
    [property: JsonPropertyName("temperature")] double? Temperature = null,
    [property: JsonPropertyName("top_p")] double? TopP = null,
    [property: JsonPropertyName("top_k")] int? TopK = null,
    [property: JsonPropertyName("window")] int? Window = null,
    [property: JsonPropertyName("topic_boost")] double? TopicBoost = null,
    [property: JsonPropertyName("stop")] JsonElement? Stop = null,
    [property: JsonPropertyName("web_search")] bool WebSearch = false,
    [property: JsonPropertyName("web_search_results")] int? WebSearchResults = null,
    [property: JsonPropertyName("user")] string? User = null,
    [property: JsonPropertyName("session")] string? Session = null,
    [property: JsonPropertyName("scope")] string? Scope = null,
    [property: JsonPropertyName("shape")] string? Shape = null,
    [property: JsonPropertyName("bands")] int[]? Bands = null,
    [property: JsonPropertyName("elaborate")] bool Elaborate = false,
    [property: JsonPropertyName("language")] string? Language = null,
    [property: JsonPropertyName("seed")] long? Seed = null,
    [property: JsonPropertyName("system")] string? System = null,
    [property: JsonPropertyName("envelope")] string? Envelope = null,
    [property: JsonPropertyName("max_wall_us")] ulong? MaxWallUs = null,
    [property: JsonPropertyName("max_db_probes")] ulong? MaxDbProbes = null,
    [property: JsonPropertyName("max_rows_scanned")] ulong? MaxRowsScanned = null,
    [property: JsonPropertyName("max_tokens_out")] uint? MaxTokensOut = null,
    [property: JsonPropertyName("witnesses")] IReadOnlyList<string>? Witnesses = null,
    [property: JsonPropertyName("firmware")] string? Firmware = null,
    [property: JsonPropertyName("read_only")] bool ReadOnly = false);

public sealed record ChatMessage(
    [property: JsonPropertyName("role")] string? Role,
    [property: JsonPropertyName("content")] string? Content);

public sealed record CompletionsRequest(
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("prompt")] string? Prompt,
    [property: JsonPropertyName("stream")] bool Stream = false,
    [property: JsonPropertyName("max_tokens")] int? MaxTokens = null,
    [property: JsonPropertyName("temperature")] double? Temperature = null,
    [property: JsonPropertyName("top_p")] double? TopP = null,
    [property: JsonPropertyName("top_k")] int? TopK = null,
    [property: JsonPropertyName("window")] int? Window = null,
    [property: JsonPropertyName("topic_boost")] double? TopicBoost = null,
    [property: JsonPropertyName("stop")] JsonElement? Stop = null,
    [property: JsonPropertyName("echo")] bool Echo = false,
    [property: JsonPropertyName("logprobs")] int? Logprobs = null,
    [property: JsonPropertyName("user")] string? User = null,
    [property: JsonPropertyName("session")] string? Session = null,
    [property: JsonPropertyName("seed")] long? Seed = null,
    [property: JsonPropertyName("scope")] string? Scope = null,
    [property: JsonPropertyName("envelope")] string? Envelope = null,
    [property: JsonPropertyName("max_wall_us")] ulong? MaxWallUs = null,
    [property: JsonPropertyName("max_db_probes")] ulong? MaxDbProbes = null,
    [property: JsonPropertyName("max_rows_scanned")] ulong? MaxRowsScanned = null,
    [property: JsonPropertyName("max_tokens_out")] uint? MaxTokensOut = null,
    [property: JsonPropertyName("witnesses")] IReadOnlyList<string>? Witnesses = null,
    [property: JsonPropertyName("firmware")] string? Firmware = null,
    [property: JsonPropertyName("read_only")] bool ReadOnly = false);

public sealed record EmbeddingsRequest(
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("input")] JsonElement? Input);

public sealed record RerankRequest(
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("query")] string? Query,
    [property: JsonPropertyName("documents")] JsonElement? Documents,
    [property: JsonPropertyName("top_n")] int? TopN = null,
    [property: JsonPropertyName("return_documents")] bool ReturnDocuments = true);

public sealed record CodeSearchRequest(
    [property: JsonPropertyName("query")] string? Query,
    [property: JsonPropertyName("path")] string? Path = null,
    [property: JsonPropertyName("limit")] int? Limit = null,
    [property: JsonPropertyName("offset")] int? Offset = null,
    [property: JsonPropertyName("reindex")] bool Reindex = false);

public sealed record SearchRequest(
    [property: JsonPropertyName("query")] string? Query,
    [property: JsonPropertyName("count")] int? Count);

public sealed record BillingPreflightRequest(
    [property: JsonPropertyName("service_id")] string? ServiceId,
    [property: JsonPropertyName("units")] int Units,
    [property: JsonPropertyName("tenant")] string? Tenant);

public sealed record PlanSubscribeRequest(
    [property: JsonPropertyName("tenant")] string? Tenant);

public sealed record CreditConsumeRequest(
    [property: JsonPropertyName("tenant")] string? Tenant,
    [property: JsonPropertyName("service_id")] string? ServiceId,
    [property: JsonPropertyName("units")] int Units = 1);

public sealed record ApiKeyIssueRequest(
    [property: JsonPropertyName("tenant")] string? Tenant,
    [property: JsonPropertyName("label")] string? Label);

public sealed record ApiKeyRevokeRequest(
    [property: JsonPropertyName("tenant")] string? Tenant,
    [property: JsonPropertyName("key_prefix")] string? KeyPrefix);

public sealed record ApiKeyRedeemRequest(
    [property: JsonPropertyName("session_id")] string? SessionId,
    [property: JsonPropertyName("label")] string? Label);

public sealed record SynthesisQuoteRequest(
    [property: JsonPropertyName("tenant")] string? Tenant,
    [property: JsonPropertyName("vocab_size")] long VocabSize,
    [property: JsonPropertyName("hidden_size")] long HiddenSize,
    [property: JsonPropertyName("num_layers")] int NumLayers,
    [property: JsonPropertyName("num_heads")] int NumHeads,
    [property: JsonPropertyName("num_kv_heads")] int? NumKvHeads = null,
    [property: JsonPropertyName("intermediate_size")] long IntermediateSize = 0,
    [property: JsonPropertyName("tied_embeddings")] bool TiedEmbeddings = false,
    [property: JsonPropertyName("format")] string? Format = null);

public sealed record ExplainQuoteRequest(
    [property: JsonPropertyName("tenant")] string? Tenant,
    [property: JsonPropertyName("prompt")] string? Prompt,
    [property: JsonPropertyName("depth")] int Depth,
    [property: JsonPropertyName("beam")] int Beam,
    [property: JsonPropertyName("academic")] bool Academic = false);

public sealed record AuditQuoteRequest(
    [property: JsonPropertyName("tenant")] string? Tenant,
    [property: JsonPropertyName("scope")] string? Scope = null,
    [property: JsonPropertyName("include_evidence")] bool IncludeEvidence = true,
    [property: JsonPropertyName("include_consensus")] bool IncludeConsensus = true,
    [property: JsonPropertyName("include_convergence")] bool IncludeConvergence = true,
    [property: JsonPropertyName("academic")] bool Academic = false);

public sealed record VisualizationQuoteRequest(
    [property: JsonPropertyName("tenant")] string? Tenant,
    [property: JsonPropertyName("nodes")] int Nodes,
    [property: JsonPropertyName("edges")] int Edges = 0,
    [property: JsonPropertyName("include_geometry")] bool IncludeGeometry = true,
    [property: JsonPropertyName("include_evidence")] bool IncludeEvidence = false,
    [property: JsonPropertyName("interactive")] bool Interactive = false,
    [property: JsonPropertyName("format")] string? Format = null);

public sealed record RecipeQuoteRequest(
    [property: JsonPropertyName("tenant")] string? Tenant,
    [property: JsonPropertyName("action")] string? Action,
    [property: JsonPropertyName("content_items")] int ContentItems = 1,
    [property: JsonPropertyName("commercial")] bool Commercial = false,
    [property: JsonPropertyName("private_export")] bool PrivateExport = false);

public sealed record RecipeCompileRequest(
    [property: JsonPropertyName("recipe")] string? Recipe);

public sealed record SynthesisExportRequest(
    [property: JsonPropertyName("recipe")] string? Recipe,
    [property: JsonPropertyName("recipe_id_prefix")] string? RecipeIdPrefix = null,
    [property: JsonPropertyName("tokenizer_dir")] string? TokenizerDir = null,
    [property: JsonPropertyName("format")] string? Format = null,
    [property: JsonPropertyName("filename")] string? Filename = null,
    [property: JsonPropertyName("model_name")] string? ModelName = null,
    [property: JsonPropertyName("max_vocab")] uint? MaxVocab = null,
    [property: JsonPropertyName("hidden_dim")] uint? HiddenDim = null,
    [property: JsonPropertyName("num_layers")] uint? NumLayers = null,
    [property: JsonPropertyName("num_heads")] uint? NumHeads = null,
    [property: JsonPropertyName("f16_weights")] bool? F16Weights = null,
    [property: JsonPropertyName("scope")] string? Scope = null,
    [property: JsonPropertyName("witnesses")] IReadOnlyList<string>? Witnesses = null,
    [property: JsonPropertyName("envelope")] string? Envelope = null);

public sealed record AuditReportRequest(
    [property: JsonPropertyName("scope")] string? Scope = null,
    [property: JsonPropertyName("include_evidence")] bool IncludeEvidence = true,
    [property: JsonPropertyName("include_consensus")] bool IncludeConsensus = true,
    [property: JsonPropertyName("include_convergence")] bool IncludeConvergence = true,
    [property: JsonPropertyName("academic")] bool Academic = false);

public sealed record VisualizationExecuteRequest(
    [property: JsonPropertyName("limit")] int? Limit = null,
    [property: JsonPropertyName("include_geometry")] bool IncludeGeometry = true,
    [property: JsonPropertyName("include_evidence")] bool IncludeEvidence = false,
    [property: JsonPropertyName("format")] string? Format = null);

public sealed record ExplainReportRequest(
    [property: JsonPropertyName("prompt")] string? Prompt,
    [property: JsonPropertyName("depth")] int Depth,
    [property: JsonPropertyName("beam")] int Beam,
    [property: JsonPropertyName("academic")] bool Academic = false,
    [property: JsonPropertyName("steps")] int Steps = 128,
    [property: JsonPropertyName("max_stride")] int MaxStride = 5,
    [property: JsonPropertyName("spread")] double Spread = 0.0,
    [property: JsonPropertyName("top_k")] int TopK = 10);
