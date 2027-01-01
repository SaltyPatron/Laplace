using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Laplace.Api.Contracts;
using Laplace.Engine.Core;
using Laplace.Native;

namespace Laplace.Endpoints.OpenAICompat;

/// <summary>
/// Unified OODA code construction and repair player: binds target Tree-sitter modality +
/// <c>public.laplace_code_symbols</c> + in-process <see cref="ILaplaceEngineRuntime.Turn"/>
/// (<c>lp_engine_turn</c> with <c>coding.firmware</c>, <c>InternalMonologue</c> 0.10, and
/// <c>ToolchainVerification</c> 0.90) + external <see cref="CodeToolchain"/> fallback verification.
/// </summary>
internal sealed class CodePlayerService
{
    private const string CodePlayer = "CodePlayer";
    private const int DefaultAttempts = 4;
    private const int MaxAttempts = 8;
    private const int MaxCandidateBytes = 2 * 1024 * 1024;
    internal const int DefaultSymbolPageSize = 16;
    internal const int DefaultMaxSymbolHits = 64;
    private const int MaxSnippetChars = 160;

    private readonly EngineRuntimeService _runtime;
    private readonly ISubstrateClient? _substrate;

    public CodePlayerService() : this(new EngineRuntimeService(), null) { }

    public CodePlayerService(ILaplaceEngineRuntime engine, ISubstrateClient? substrate = null)
        : this(new EngineRuntimeService(engine), substrate) { }

    public CodePlayerService(EngineRuntimeService runtime, ISubstrateClient? substrate = null)
    {
        _runtime = runtime;
        _substrate = substrate;
    }

    internal sealed record AttemptReceipt(
        int Attempt,
        string CandidateId,
        bool Verified,
        string Tool,
        bool ToolAvailable,
        bool TimedOut,
        int ExitCode,
        string Stdout,
        string Stderr,
        string CheckKind = "syntax",
        string TransportStatus = "completed",
        long ElapsedMs = 0,
        bool? SyntaxPassed = null,
        string BehaviorStatus = "untested");

    internal sealed record Result(
        string Modality,
        string Code,
        string? CandidateId,
        bool Verified,
        string? FailureKind,
        IReadOnlyList<AttemptReceipt> Attempts,
        EngineTurnResponse? AbiResult = null,
        string? EnvelopePreset = null,
        CodeSymbolContextReceipt? SymbolContext = null,
        string? Disposition = null,
        IReadOnlyList<CodeCheckStageReceipt>? Checks = null);

    private static readonly Regex VerifierExitPattern =
        new(@"verifier exited (-?\d+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static int? TryExtractVerifierExitCode(string? disposition)
    {
        if (string.IsNullOrWhiteSpace(disposition)) return null;
        var m = VerifierExitPattern.Match(disposition);
        return m.Success && int.TryParse(m.Groups[1].Value, out int code) ? code : null;
    }

    private static bool? CheckTreeSitterSyntax(string source, string modality)
    {
        if (string.IsNullOrWhiteSpace(source)) return null;
        try
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(source);
            using var ast = LaplaceEngineAbi.ParseAst(utf8, modality);
            return GrammarSourceSupport.RequireNativeSourceAst(ast).SyntaxComplete;
        }
        catch
        {
            return null;
        }
    }

    private static IReadOnlyList<CodeCheckStageReceipt> BuildStageChecks(
        string checkKind,
        string tool,
        bool toolAvailable,
        bool timedOut,
        string transportStatus,
        int exitCode,
        long elapsedMs,
        string? candidateId,
        bool? syntaxPassed,
        bool primaryVerified,
        string? reason = null)
    {
        var stages = new List<CodeCheckStageReceipt>(3);
        string primaryStatus = !toolAvailable
            ? "unavailable"
            : timedOut
                ? "timed_out"
                : primaryVerified
                    ? "passed"
                    : "failed";

        if (string.Equals(checkKind, "behavior", StringComparison.Ordinal))
        {
            stages.Add(new CodeCheckStageReceipt(
                Kind: "syntax",
                Status: syntaxPassed is null ? "untested" : syntaxPassed.Value ? "passed" : "failed",
                Tool: syntaxPassed is null ? null : "tree-sitter",
                TransportStatus: syntaxPassed is null ? "not_run" : "completed",
                CandidateId: candidateId,
                Reason: syntaxPassed is null ? "No candidate source available for syntax check." : null));
            stages.Add(new CodeCheckStageReceipt(
                Kind: "behavior",
                Status: primaryStatus,
                Tool: tool,
                TransportStatus: transportStatus,
                ExitCode: exitCode,
                ElapsedMs: elapsedMs,
                CandidateId: candidateId,
                Reason: reason));
            return stages;
        }

        if (string.Equals(checkKind, "build", StringComparison.Ordinal))
        {
            stages.Add(new CodeCheckStageReceipt(
                Kind: "syntax",
                Status: syntaxPassed is null ? "untested" : syntaxPassed.Value ? "passed" : "failed",
                Tool: syntaxPassed is null ? null : "tree-sitter",
                TransportStatus: syntaxPassed is null ? "not_run" : "completed",
                CandidateId: candidateId));
            stages.Add(new CodeCheckStageReceipt(
                Kind: "build",
                Status: primaryStatus,
                Tool: tool,
                TransportStatus: transportStatus,
                ExitCode: exitCode,
                ElapsedMs: elapsedMs,
                CandidateId: candidateId,
                Reason: reason));
        }
        else
        {
            stages.Add(new CodeCheckStageReceipt(
                Kind: "syntax",
                Status: primaryStatus,
                Tool: tool,
                TransportStatus: transportStatus,
                ExitCode: exitCode,
                ElapsedMs: elapsedMs,
                CandidateId: candidateId,
                Reason: reason));
        }

        stages.Add(new CodeCheckStageReceipt(
            Kind: "behavior",
            Status: "untested",
            TransportStatus: "not_run",
            CandidateId: candidateId,
            Reason: "No behavior test command (verify_cmd) was executed; syntax/build verification does not establish runtime behavior."));
        return stages;
    }

    public static bool TryNormalizeModality(string value, out string modality)
    {
        value = (value ?? string.Empty).Trim().ToLowerInvariant();
        modality = value switch
        {
            "py" => "python",
            "c++" or "cxx" or "cc" => "cpp",
            "js" => "javascript",
            "ts" or "tsx" => "typescript",
            "cs" or "c#" or "csharp" => "c-sharp",
            "rs" => "rust",
            "golang" => "go",
            "sh" => "bash",
            "rb" => "ruby",
            "jl" => "julia",
            "kt" => "kotlin",
            "cu" => "cuda",
            "f90" => "fortran",
            "ll" => "llvm",
            _ => value,
        };
        return modality.Length > 0 && LaplaceEngineAbi.HasGrammar(modality);
    }

    public async Task<Result> GenerateAsync(
        string prompt,
        string modality,
        int? maxAttempts,
        CancellationToken ct,
        EngineAuthorityScope? authority = null,
        lp_envelope? envelope = null,
        string? envelopePreset = null,
        string? codePath = null,
        string? codeText = null,
        string? verifyCmd = null,
        string? user = null,
        string? session = null)
    {
        if (!TryNormalizeModality(modality, out modality))
            return new Result(modality, "", null, false, "unsupported_code_language", []);

        var engine = _runtime.Runtime;
        if (engine is null)
            return new Result(modality, "", null, false, "engine_unavailable", []);

        int attempts = Math.Clamp(maxAttempts ?? DefaultAttempts, 1, MaxAttempts);
        string effUser = string.IsNullOrWhiteSpace(user) ? CodePlayer : user;
        string effSession = string.IsNullOrWhiteSpace(session) ? $"code-{Guid.NewGuid():N}" : session;

        // Consult admitted code symbols with explicit pagination, budget disclosure, and error separation (#2182).
        var (enrichedPrompt, symbolContext) = await EnrichWithCodeSymbolsAsync(prompt, codePath, ct).ConfigureAwait(false);

        // If caller provided code/path/verify_cmd directly, run native C OODA repair loop directly inside lp_engine_turn.
        if (!string.IsNullOrWhiteSpace(verifyCmd) || !string.IsNullOrWhiteSpace(codePath) || !string.IsNullOrWhiteSpace(codeText))
        {
            string? effectivePath = codePath;
            string? effectiveCodeText = codeText;
            string? effectiveVerify = verifyCmd;
            string? tempDir = null;
            bool writeFile = false;

            if (string.IsNullOrWhiteSpace(effectivePath) && !string.IsNullOrWhiteSpace(effectiveCodeText))
            {
                var laplaceOut = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_OUT");
                string workRoot = !string.IsNullOrWhiteSpace(laplaceOut) && Directory.Exists(laplaceOut)
                    ? Path.Combine(laplaceOut, "tmp")
                    : Path.GetTempPath();
                tempDir = Path.Combine(workRoot, "laplace-ooda", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                effectivePath = Path.Combine(tempDir, CodeToolchain.CandidateFileName(effectiveCodeText, modality) ?? "candidate.c");
                await File.WriteAllTextAsync(effectivePath, effectiveCodeText, new UTF8Encoding(false), ct).ConfigureAwait(false);
                effectiveCodeText = null;
                writeFile = true;
            }

            try
            {
                bool explicitVerify = !string.IsNullOrWhiteSpace(effectiveVerify);
                if (!explicitVerify
                    && !string.IsNullOrWhiteSpace(effectivePath)
                    && CodeToolchain.TryBuildOodaVerifyCommand(effectivePath, modality, out var autoCmd))
                {
                    effectiveVerify = autoCmd;
                }
                string checkKind = explicitVerify ? "behavior" : CodeToolchain.ClassifyBuiltinCheckKind(modality);

                var oodaReq = new EngineTurnRequest(
                    FirmwarePath: null,
                    ModelName: "coding",
                    Prompt: enrichedPrompt,
                    Messages: null,
                    SystemPrompt: null,
                    User: effUser,
                    Session: effSession,
                    ReadOnly: authority is { AllowWrite: false },
                    MaxTokens: (int)(envelope?.max_tokens_out ?? 0),
                    Temperature: 0.0,
                    StopSequences: null,
                    Seed: 0,
                    Authority: authority,
                    Envelope: envelope,
                    CodePath: effectivePath,
                    CodeText: effectiveCodeText,
                    CodeLang: modality,
                    VerifyCommand: effectiveVerify,
                    OodaRounds: attempts,
                    WriteFile: writeFile);

                var oodaSw = Stopwatch.StartNew();
                var abi = await Task.Run(() => engine.Turn(oodaReq), ct).ConfigureAwait(false);
                oodaSw.Stop();

                string codeOut = !string.IsNullOrWhiteSpace(abi.PatchedCode) ? abi.PatchedCode : (abi.Text ?? string.Empty);
                string? respId = abi.ResponseId == Hash128.Zero ? null : abi.ResponseId.ToHex();
                bool verified = abi.OodaVerified && abi.StatusCode == 0;
                int? parsedExit = TryExtractVerifierExitCode(abi.Disposition);
                bool timedOut = parsedExit == 124 || abi.Work.exhausted_reason == 1;
                bool toolAvailable = !abi.OodaUnverified || timedOut;
                int exitCode = verified ? 0 : (parsedExit ?? (timedOut ? 124 : abi.StatusCode));
                string transportStatus = timedOut
                    ? "timed_out"
                    : !toolAvailable
                        ? "tool_unavailable"
                        : abi.StatusCode != 0 && parsedExit is null
                            ? "engine_error"
                            : "completed";
                string toolLabel = string.IsNullOrWhiteSpace(effectiveVerify) ? "laplace-ooda" : effectiveVerify;
                bool? syntaxPassed = string.IsNullOrWhiteSpace(abi.PatchedCode)
                    ? null
                    : CheckTreeSitterSyntax(abi.PatchedCode, modality);
                string behaviorStatus = string.Equals(checkKind, "behavior", StringComparison.Ordinal)
                    ? (!toolAvailable ? "unavailable" : timedOut ? "timed_out" : verified ? "passed" : "failed")
                    : "untested";

                int roundsRun = Math.Max(1, abi.OodaRoundsRun);
                var oodaAttempts = new List<AttemptReceipt>(roundsRun);
                for (int r = 1; r < roundsRun; r++)
                {
                    oodaAttempts.Add(new AttemptReceipt(
                        Attempt: r,
                        CandidateId: "",
                        Verified: false,
                        Tool: toolLabel,
                        ToolAvailable: true,
                        TimedOut: false,
                        ExitCode: 1,
                        Stdout: string.Empty,
                        Stderr: $"Prior OODA repair round {r} failed before round {roundsRun}.",
                        CheckKind: checkKind,
                        TransportStatus: "completed",
                        ElapsedMs: 0,
                        SyntaxPassed: null,
                        BehaviorStatus: string.Equals(checkKind, "behavior", StringComparison.Ordinal) ? "failed" : "untested"));
                }
                oodaAttempts.Add(new AttemptReceipt(
                    Attempt: roundsRun,
                    CandidateId: respId ?? "",
                    Verified: verified,
                    Tool: toolLabel,
                    ToolAvailable: toolAvailable,
                    TimedOut: timedOut,
                    ExitCode: exitCode,
                    Stdout: verified ? (abi.Text ?? string.Empty) : string.Empty,
                    Stderr: verified ? string.Empty : (string.IsNullOrWhiteSpace(abi.Error) ? (abi.Text ?? string.Empty) : abi.Error),
                    CheckKind: checkKind,
                    TransportStatus: transportStatus,
                    ElapsedMs: oodaSw.ElapsedMilliseconds,
                    SyntaxPassed: syntaxPassed,
                    BehaviorStatus: behaviorStatus));

                var checks = BuildStageChecks(
                    checkKind, toolLabel, toolAvailable, timedOut, transportStatus, exitCode,
                    oodaSw.ElapsedMilliseconds, respId, syntaxPassed, verified,
                    reason: verified ? null : (string.IsNullOrWhiteSpace(abi.Disposition) ? abi.Error : abi.Disposition));

                string? failKind = verified
                    ? null
                    : timedOut
                        ? "verifier_timed_out"
                        : abi.OodaUnverified ? "toolchain_unavailable" : "code_verification_failed";

                return new Result(modality, codeOut, respId, verified, failKind, oodaAttempts, abi, envelopePreset,
                    symbolContext, Disposition: string.IsNullOrWhiteSpace(abi.Disposition) ? null : abi.Disposition, Checks: checks);
            }
            finally
            {
                if (tempDir is not null)
                {
                    try { Directory.Delete(tempDir, recursive: true); }
                    catch (Exception cleanupFailure) when (cleanupFailure is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        Laplace.Ops.LaplaceLogging.LogWarning(typeof(CodePlayerService), cleanupFailure, "OODA temp cleanup failed.");
                    }
                }
            }
        }

        // Standard iterative forward-pass + Tree-sitter + external toolchain verification loop.
        var receipts = new List<AttemptReceipt>(attempts);
        string lastCode = "";
        string? lastId = null;
        EngineTurnResponse? lastAbi = null;
        IReadOnlyList<CodeCheckStageReceipt>? lastChecks = null;

        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            var turnReq = new EngineTurnRequest(
                FirmwarePath: null,
                ModelName: "coding",
                Prompt: attempt == 1 ? enrichedPrompt : $"{prompt}\nFix verification failure:\n{receipts[^1].Stderr}",
                Messages: null,
                SystemPrompt: null,
                User: effUser,
                Session: effSession,
                ReadOnly: authority is { AllowWrite: false },
                MaxTokens: (int)(envelope?.max_tokens_out ?? 0),
                Temperature: 0.0,
                StopSequences: null,
                Seed: 0,
                Authority: authority,
                Envelope: envelope);

            var abi = await Task.Run(() => engine.Turn(turnReq), ct).ConfigureAwait(false);
            lastAbi = abi;
            string candidate = abi.Text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(candidate))
            {
                string? disp = string.IsNullOrWhiteSpace(abi.Disposition) ? null : abi.Disposition;
                var noCandidateChecks = lastChecks ?? [
                    new CodeCheckStageReceipt(
                        Kind: CodeToolchain.ClassifyBuiltinCheckKind(modality),
                        Status: "untested",
                        TransportStatus: "not_run",
                        Reason: disp ?? "No candidate code was emitted by the forward pass."),
                    new CodeCheckStageReceipt(
                        Kind: "behavior",
                        Status: "untested",
                        TransportStatus: "not_run",
                        Reason: "No candidate code and no behavior test command (verify_cmd) were executed.")
                ];
                return new Result(modality, lastCode, lastId, false,
                    receipts.Count == 0 ? "code_forward_unresolved" : "code_generation_exhausted",
                    receipts, abi, envelopePreset, symbolContext, Disposition: disp, Checks: noCandidateChecks);
            }

            lastCode = candidate;
            lastId = abi.ResponseId == Hash128.Zero ? null : Convert.ToHexStringLower(abi.ResponseId.ToBytes());
            byte[] utf8 = Encoding.UTF8.GetBytes(candidate);
            if (utf8.Length > MaxCandidateBytes)
                return new Result(modality, candidate, lastId, false, "candidate_too_large", receipts, abi,
                    envelopePreset, symbolContext, Disposition: abi.Disposition, Checks: lastChecks);

            using var syntaxAst = LaplaceEngineAbi.ParseAst(utf8, modality);
            var syntax = GrammarSourceSupport.RequireNativeSourceAst(syntaxAst);
            var tool = await CodeToolchain.VerifyAsync(candidate, modality, syntax, ct).ConfigureAwait(false);

            receipts.Add(new AttemptReceipt(
                attempt, lastId ?? "", tool.Verified, tool.Tool,
                tool.ToolAvailable, tool.TimedOut, tool.ExitCode, tool.Stdout, tool.Stderr,
                tool.CheckKind, tool.TransportStatus, tool.ElapsedMs, tool.SyntaxComplete, "untested"));

            lastChecks = BuildStageChecks(
                tool.CheckKind, tool.Tool, tool.ToolAvailable, tool.TimedOut, tool.TransportStatus,
                tool.ExitCode, tool.ElapsedMs, lastId, tool.SyntaxComplete, tool.Verified,
                reason: tool.Verified ? null : tool.Stderr);

            if (!tool.ToolAvailable)
                return new Result(modality, candidate, lastId, false, "toolchain_unavailable", receipts, abi,
                    envelopePreset, symbolContext, Disposition: abi.Disposition, Checks: lastChecks);
            if (tool.Verified)
                return new Result(modality, candidate, lastId, true, null, receipts, abi,
                    envelopePreset, symbolContext, Disposition: abi.Disposition, Checks: lastChecks);
        }

        return new Result(modality, lastCode, lastId, false, "code_verification_failed", receipts, lastAbi,
            envelopePreset, symbolContext, Disposition: lastAbi?.Disposition, Checks: lastChecks);
    }

    internal async Task<(string EnrichedPrompt, CodeSymbolContextReceipt Receipt)> EnrichWithCodeSymbolsAsync(
        string prompt,
        string? codePath,
        CancellationToken ct,
        int pageSize = DefaultSymbolPageSize,
        int maxSymbols = DefaultMaxSymbolHits)
    {
        ct.ThrowIfCancellationRequested();
        int effectivePageSize = Math.Clamp(pageSize, 1, 128);
        int effectiveMaxSymbols = Math.Clamp(maxSymbols, 1, 512);
        string? trimmedPath = string.IsNullOrWhiteSpace(codePath) ? null : codePath.Trim();

        if (_substrate is null)
        {
            return (prompt, new CodeSymbolContextReceipt(
                Status: "reader_unavailable",
                CodePath: trimmedPath,
                Loaded: 0,
                Truncated: false,
                NextOffset: null,
                PageSize: effectivePageSize,
                MaxSymbols: effectiveMaxSymbols,
                Symbols: []));
        }
        if (trimmedPath is null)
        {
            return (prompt, new CodeSymbolContextReceipt(
                Status: "skipped_no_path",
                CodePath: null,
                Loaded: 0,
                Truncated: false,
                NextOffset: null,
                PageSize: effectivePageSize,
                MaxSymbols: effectiveMaxSymbols,
                Symbols: []));
        }

        var collected = new List<CodeSymbolHit>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool truncated = false;
        int offset = 0;

        try
        {
            while (collected.Count < effectiveMaxSymbols)
            {
                ct.ThrowIfCancellationRequested();
                int remaining = effectiveMaxSymbols - collected.Count;
                int batchTake = Math.Min(effectivePageSize, remaining);
                // Request one extra row to distinguish an exact budget fit from true continuation.
                var page = await _substrate.SearchCodeSymbolsAsync(
                    prompt, trimmedPath, limit: batchTake + 1, offset: offset, ct).ConfigureAwait(false);
                if (page.Count == 0)
                    break;

                bool pageHasMore = page.Count > batchTake;
                int toConsume = Math.Min(page.Count, batchTake);
                for (int i = 0; i < toConsume; i++)
                {
                    var sym = page[i];
                    string dedupKey = $"{sym.FileIdHex}:{sym.UnitIdHex}";
                    if (seen.Add(dedupKey))
                        collected.Add(sym);
                }

                offset += toConsume;
                if (!pageHasMore)
                    break;
                if (collected.Count >= effectiveMaxSymbols)
                {
                    truncated = true;
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (prompt, new CodeSymbolContextReceipt(
                Status: "reader_error",
                CodePath: trimmedPath,
                Loaded: collected.Count,
                Truncated: true,
                NextOffset: collected.Count > 0 ? offset : null,
                PageSize: effectivePageSize,
                MaxSymbols: effectiveMaxSymbols,
                Symbols: collected.Select(ToReceiptItem).ToArray(),
                Error: ex.Message));
        }

        if (collected.Count == 0)
        {
            return (prompt, new CodeSymbolContextReceipt(
                Status: "no_matches",
                CodePath: trimmedPath,
                Loaded: 0,
                Truncated: false,
                NextOffset: null,
                PageSize: effectivePageSize,
                MaxSymbols: effectiveMaxSymbols,
                Symbols: []));
        }

        var sb = new StringBuilder(prompt);
        sb.AppendLine();
        foreach (var sym in collected)
        {
            sb.Append($"// symbol: {sym.Kind} {sym.Name} ({sym.FilePath}) [file={sym.FileIdHex} unit={sym.UnitIdHex}]");
            if (!string.IsNullOrWhiteSpace(sym.Snippet))
            {
                string oneLine = sym.Snippet.Replace("\r", " ").Replace("\n", " ").Trim();
                if (oneLine.Length > MaxSnippetChars) oneLine = oneLine[..MaxSnippetChars];
                sb.Append($" :: {oneLine}");
            }
            sb.Append('\n');
        }

        return (sb.ToString(), new CodeSymbolContextReceipt(
            Status: truncated ? "truncated" : "complete",
            CodePath: trimmedPath,
            Loaded: collected.Count,
            Truncated: truncated,
            NextOffset: truncated ? offset : null,
            PageSize: effectivePageSize,
            MaxSymbols: effectiveMaxSymbols,
            Symbols: collected.Select(ToReceiptItem).ToArray()));
    }

    private static CodeSymbolContextItem ToReceiptItem(CodeSymbolHit sym) =>
        new(sym.FileIdHex, sym.UnitIdHex, sym.FilePath, sym.Kind, sym.Name, sym.MatchedKeyCount);
}
