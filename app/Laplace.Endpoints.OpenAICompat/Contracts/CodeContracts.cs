using System.Text.Json.Serialization;

namespace Laplace.Api.Contracts;

public sealed record CodeCompletionRequest(
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("prompt")] string? Prompt,
    [property: JsonPropertyName("code_language")] string? CodeLanguage,
    [property: JsonPropertyName("max_tokens")] int? MaxTokens = null,
    [property: JsonPropertyName("window")] int? Window = null,
    [property: JsonPropertyName("temperature")] double? Temperature = null,
    [property: JsonPropertyName("top_k")] int? TopK = null,
    [property: JsonPropertyName("max_attempts")] int? MaxAttempts = null,
    [property: JsonPropertyName("code_path")] string? CodePath = null,
    [property: JsonPropertyName("code_text")] string? CodeText = null,
    [property: JsonPropertyName("verify_cmd")] string? VerifyCmd = null,
    [property: JsonPropertyName("scope")] string? Scope = null,
    [property: JsonPropertyName("witnesses")] IReadOnlyList<string>? Witnesses = null,
    [property: JsonPropertyName("envelope")] string? Envelope = null);

public sealed record CodeCheckStageReceipt(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("tool"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tool = null,
    [property: JsonPropertyName("transport_status"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TransportStatus = null,
    [property: JsonPropertyName("exit_code"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ExitCode = null,
    [property: JsonPropertyName("elapsed_ms"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? ElapsedMs = null,
    [property: JsonPropertyName("candidate_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CandidateId = null,
    [property: JsonPropertyName("reason"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null);

public sealed record CodeAttemptReceipt(
    [property: JsonPropertyName("attempt")] int Attempt,
    [property: JsonPropertyName("candidate_id")] string CandidateId,
    [property: JsonPropertyName("verified")] bool Verified,
    [property: JsonPropertyName("tool")] string Tool,
    [property: JsonPropertyName("tool_available")] bool ToolAvailable,
    [property: JsonPropertyName("timed_out")] bool TimedOut,
    [property: JsonPropertyName("exit_code")] int ExitCode,
    [property: JsonPropertyName("stdout")] string Stdout,
    [property: JsonPropertyName("stderr")] string Stderr,
    [property: JsonPropertyName("check_kind"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CheckKind = null,
    [property: JsonPropertyName("transport_status"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TransportStatus = null,
    [property: JsonPropertyName("elapsed_ms"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? ElapsedMs = null,
    [property: JsonPropertyName("syntax_passed"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? SyntaxPassed = null,
    [property: JsonPropertyName("behavior_status"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BehaviorStatus = null);

public sealed record CodeSymbolContextItem(
    [property: JsonPropertyName("file_id_hex")] string FileIdHex,
    [property: JsonPropertyName("unit_id_hex")] string UnitIdHex,
    [property: JsonPropertyName("file_path")] string FilePath,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("matched_key_count")] int MatchedKeyCount);

public sealed record CodeSymbolContextReceipt(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("code_path"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CodePath,
    [property: JsonPropertyName("loaded")] int Loaded,
    [property: JsonPropertyName("truncated")] bool Truncated,
    [property: JsonPropertyName("next_offset"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? NextOffset,
    [property: JsonPropertyName("page_size")] int PageSize,
    [property: JsonPropertyName("max_symbols")] int MaxSymbols,
    [property: JsonPropertyName("symbols")] IReadOnlyList<CodeSymbolContextItem> Symbols,
    [property: JsonPropertyName("error"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null);

public sealed record CodeCompletionResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("created")] long Created,
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("code_language")] string CodeLanguage,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("candidate_id")] string? CandidateId,
    [property: JsonPropertyName("verified")] bool Verified,
    [property: JsonPropertyName("failure_kind"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FailureKind,
    [property: JsonPropertyName("attempts")] IReadOnlyList<CodeAttemptReceipt> Attempts,
    [property: JsonPropertyName("billing")] BillingReceipt? Billing,
    [property: JsonPropertyName("ooda"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OodaProofReceipt? Ooda = null,
    [property: JsonPropertyName("work"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorkReceipt? Work = null,
    [property: JsonPropertyName("witness_shares"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WitnessShareReceipt>? WitnessShares = null,
    [property: JsonPropertyName("symbol_context"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CodeSymbolContextReceipt? SymbolContext = null,
    [property: JsonPropertyName("disposition"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Disposition = null,
    [property: JsonPropertyName("checks"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CodeCheckStageReceipt>? Checks = null);
