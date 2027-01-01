using System.Text;
using Laplace.Engine.Core;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed class CodeToolchainTests
{
    [Fact]
    public async Task CancellationTerminatesCompilerBeforeReturningCancellation()
    {
        var work = Path.Combine(Path.GetTempPath(), "laplace-tool-cancel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        using var cancel = new CancellationTokenSource();
        int pid = 0;
        try
        {
            string tool = OperatingSystem.IsWindows() ? "pwsh" : "/bin/sh";
            string[] args = OperatingSystem.IsWindows()
                ? ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", "[IO.File]::WriteAllText('child.pid', [string]$PID); Start-Sleep -Seconds 60"]
                : ["-c", "echo $$ > child.pid; sleep 60"];
            var running = CodeToolchain.RunAsync(tool, args, work, cancel.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var pidFile = Path.Combine(work, "child.pid");
            while (!File.Exists(pidFile)) await Task.Delay(20, deadline.Token);
            pid = int.Parse(await File.ReadAllTextAsync(pidFile, deadline.Token));
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await running.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.True(Exited(pid), "Compiler was left alive after request cancellation.");
        }
        finally
        {
            if (pid > 0 && !Exited(pid))
            {
                using var leaked = System.Diagnostics.Process.GetProcessById(pid);
                leaked.Kill(entireProcessTree: true);
                leaked.WaitForExit(5000);
            }
            Directory.Delete(work, true);
        }
    }

    [Fact]
    public async Task CompilerTimeoutReturnsFailureWithCapturedDiagnostic()
    {
        var result = await CodeToolchain.RunAsync(
            OperatingSystem.IsWindows() ? "pwsh" : "/bin/sh",
            OperatingSystem.IsWindows()
                ? ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", "[Console]::Error.WriteLine('compile-fixture'); Start-Sleep -Seconds 60"]
                : ["-c", "echo compile-fixture >&2; sleep 60"],
            Path.GetTempPath(), CancellationToken.None, TimeSpan.FromSeconds(2));
        Assert.True(result.TimedOut);
        Assert.Equal(124, result.ExitCode);
        Assert.Contains("compile-fixture", result.Stderr);
    }

    private static bool Exited(int pid)
    {
        try { using var process = System.Diagnostics.Process.GetProcessById(pid); return process.HasExited; }
        catch (ArgumentException) { return true; }
    }

    [Fact]
    public async Task JsonVerificationProducesTreeAndToolchainReceipts()
    {
        const string valid = "{\"value\":1}";
        using var validAst = LaplaceEngineAbi.ParseAst(Encoding.UTF8.GetBytes(valid), "json");
        var accepted = await CodeToolchain.VerifyAsync(
            valid, "json", validAst.Diagnostics, CancellationToken.None);
        Assert.True(accepted.ToolAvailable);
        Assert.True(accepted.SyntaxComplete);
        Assert.True(accepted.Verified);
        Assert.Equal(0, accepted.ExitCode);
        Assert.Contains("laplace.code-toolchain/v2", accepted.CanonicalJson, StringComparison.Ordinal);

        const string invalid = "{\"value\":}";
        using var invalidAst = LaplaceEngineAbi.ParseAst(Encoding.UTF8.GetBytes(invalid), "json");
        var rejected = await CodeToolchain.VerifyAsync(
            invalid, "json", invalidAst.Diagnostics, CancellationToken.None);
        Assert.True(rejected.ToolAvailable);
        Assert.False(rejected.Verified);
        Assert.NotEqual(0, rejected.ExitCode);
        Assert.NotEmpty(rejected.Stderr);
    }

    [Theory]
    [InlineData("py", "python")]
    [InlineData("c#", "c-sharp")]
    [InlineData("rs", "rust")]
    [InlineData("ts", "typescript")]
    public void CodeConstructionUsesNativeGrammarRegistry(string requested, string expected)
    {
        Assert.True(CodePlayerService.TryNormalizeModality(requested, out var modality));
        Assert.Equal(expected, modality);
    }

    [Fact]
    public void CodeCompatibilitySelectorHasGovernedIdAndModelCatalogPromotion()
    {
        Assert.True(ModelCatalog.IsCode("laplace-code-001"));
        Assert.Contains(ModelCatalog.All, model => model.Id == ModelCatalog.Code);
    }

    [Fact]
    public async Task SymbolContextPagesPastEightHitsAndIsInvariantToTransportPageSize()
    {
        var allHits = Enumerable.Range(0, 12).Select(i => new CodeSymbolHit(
            FileIdHex: $"{i:x32}",
            FilePath: $"src/mod_{i}.c",
            Kind: "tier-3",
            Name: $"sym_{i}",
            UnitIdHex: $"{100 + i:x32}",
            MatchedKeyCount: 2,
            Snippet: $"int fn_{i}(void) {{ return {i}; }}",
            Language: "c")).ToArray();

        var substrate = new FakeSubstrateClient
        {
            SearchCodeSymbolsOverride = (_, _, limit, offset, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult<IReadOnlyList<CodeSymbolHit>>(allHits.Skip(offset).Take(limit).ToArray());
            }
        };
        var player = new CodePlayerService(new EngineRuntimeService(), substrate);

        var (promptSmallPage, receiptSmallPage) = await player.EnrichWithCodeSymbolsAsync(
            "find fn_11", "src/", CancellationToken.None, pageSize: 3, maxSymbols: 32);
        var (promptLargePage, receiptLargePage) = await player.EnrichWithCodeSymbolsAsync(
            "find fn_11", "src/", CancellationToken.None, pageSize: 16, maxSymbols: 32);

        Assert.Equal("complete", receiptSmallPage.Status);
        Assert.False(receiptSmallPage.Truncated);
        Assert.Null(receiptSmallPage.NextOffset);
        Assert.Equal(12, receiptSmallPage.Loaded);
        Assert.Equal(promptSmallPage, promptLargePage);
        Assert.Equal(receiptSmallPage.Symbols, receiptLargePage.Symbols);
        Assert.Contains($"unit={111:x32}", promptSmallPage, StringComparison.Ordinal);
        Assert.Contains("int fn_11(void)", promptSmallPage, StringComparison.Ordinal);

        // Explicit budget cap discloses truncation and continuation offset instead of silently dropping hits.
        var (_, truncatedReceipt) = await player.EnrichWithCodeSymbolsAsync(
            "find fn_11", "src/", CancellationToken.None, pageSize: 4, maxSymbols: 10);
        Assert.Equal("truncated", truncatedReceipt.Status);
        Assert.True(truncatedReceipt.Truncated);
        Assert.Equal(10, truncatedReceipt.Loaded);
        Assert.Equal(10, truncatedReceipt.NextOffset);
    }

    [Fact]
    public async Task SymbolContextDistinguishesNoPathZeroHitsReaderErrorAndPreservesCancellation()
    {
        var emptySubstrate = new FakeSubstrateClient();
        var emptyPlayer = new CodePlayerService(new EngineRuntimeService(), emptySubstrate);

        var (noPathPrompt, noPathReceipt) = await emptyPlayer.EnrichWithCodeSymbolsAsync(
            "hello", null, CancellationToken.None);
        Assert.Equal("hello", noPathPrompt);
        Assert.Equal("skipped_no_path", noPathReceipt.Status);

        var (zeroPrompt, zeroReceipt) = await emptyPlayer.EnrichWithCodeSymbolsAsync(
            "hello", "src/", CancellationToken.None);
        Assert.Equal("hello", zeroPrompt);
        Assert.Equal("no_matches", zeroReceipt.Status);
        Assert.False(zeroReceipt.Truncated);

        var failingSubstrate = new FakeSubstrateClient
        {
            SearchCodeSymbolsOverride = (_, _, _, _, _) =>
                throw new InvalidOperationException("engine code index offline")
        };
        var failingPlayer = new CodePlayerService(new EngineRuntimeService(), failingSubstrate);
        var (errPrompt, errReceipt) = await failingPlayer.EnrichWithCodeSymbolsAsync(
            "hello", "src/", CancellationToken.None);
        Assert.Equal("hello", errPrompt);
        Assert.Equal("reader_error", errReceipt.Status);
        Assert.True(errReceipt.Truncated);
        Assert.Contains("engine code index offline", errReceipt.Error, StringComparison.Ordinal);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            emptyPlayer.EnrichWithCodeSymbolsAsync("hello", "src/", cts.Token));
    }

    private sealed class StubCodeEngine(Func<EngineTurnRequest, EngineTurnResponse> handler) : ILaplaceEngineRuntime
    {
        public EngineTurnResponse Turn(EngineTurnRequest request) => handler(request);
        public Task<EngineTurnResponse> TurnAsync(EngineTurnRequest request, CancellationToken ct = default) => Task.FromResult(handler(request));
        public EngineChessResponse ChessPlay(EngineChessRequest request) => throw new NotImplementedException();
        public EngineMoldResponse MoldCheckpoint(EngineMoldRequest request) => throw new NotImplementedException();
        public void Dispose() { }
    }

    private static EngineTurnResponse MakeTurnResponse(
        int statusCode,
        bool oodaVerified,
        bool oodaUnverified,
        int oodaRoundsRun,
        string text,
        string? patchedCode,
        string disposition,
        string error = "",
        int exhaustedReason = 0) =>
        new(
            StatusCode: statusCode,
            OodaVerified: oodaVerified,
            OodaUnverified: oodaUnverified,
            OodaRoundsRun: oodaRoundsRun,
            FirmwareId: Hash128.Zero,
            ProgramId: Hash128.Zero,
            DecisionId: Hash128.Zero,
            PromptId: Hash128.Zero,
            ResponseId: Hash128.FromBytes(Convert.FromHexString("0123456789abcdef0123456789abcdef")),
            TurnId: Hash128.Zero,
            CulpritId: Hash128.Zero,
            CulpritContrast: 0,
            TopSalience: 0,
            MeanConfidence: 0,
            Work: new Laplace.Native.lp_work_counters { exhausted_reason = exhaustedReason },
            Text: text,
            PatchedCode: patchedCode,
            Disposition: disposition,
            Error: error,
            Shares: []);

    [Fact]
    public async Task SyntaxOnlyPassKeepsBehaviorUntestedAndNeverInfersRuntimeCorrectness()
    {
        const string wrongLogicButValidSyntax = "int smaller(int a, int b) { return a > b ? a : b; }\n";
        using var engine = new StubCodeEngine(_ => MakeTurnResponse(
            statusCode: 0, oodaVerified: true, oodaUnverified: false, oodaRoundsRun: 1,
            text: wrongLogicButValidSyntax, patchedCode: wrongLogicButValidSyntax,
            disposition: "verified: toolchain passed (WIN)"));
        var player = new CodePlayerService(engine, new FakeSubstrateClient());

        var res = await player.GenerateAsync(
            "return the smaller argument", "c", maxAttempts: 2, CancellationToken.None,
            codeText: wrongLogicButValidSyntax);

        Assert.True(res.Verified);
        Assert.NotNull(res.Checks);
        var syntax = Assert.Single(res.Checks, c => c.Kind == "syntax");
        var behavior = Assert.Single(res.Checks, c => c.Kind == "behavior");
        Assert.Equal("passed", syntax.Status);
        Assert.Equal("untested", behavior.Status);
        Assert.Contains("does not establish runtime behavior", behavior.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("untested", res.Attempts[0].BehaviorStatus);
    }

    [Fact]
    public async Task FailingBehaviorVerifyCmdShowsSyntaxPassedAndBehaviorFailed()
    {
        const string wrongLogic = "int smaller(int a, int b) { return a > b ? a : b; }\n";
        using var engine = new StubCodeEngine(_ => MakeTurnResponse(
            statusCode: 1, oodaVerified: false, oodaUnverified: false, oodaRoundsRun: 1,
            text: "", patchedCode: wrongLogic,
            disposition: "WHY_NOT: verifier exited 1 after 1 rounds (culprit 0..10)",
            error: "assertion failed: smaller(2, 5) == 5"));
        var player = new CodePlayerService(engine, new FakeSubstrateClient());

        var res = await player.GenerateAsync(
            "return the smaller argument", "c", maxAttempts: 1, CancellationToken.None,
            codeText: wrongLogic, verifyCmd: "ctest --output-on-failure");

        Assert.False(res.Verified);
        Assert.NotNull(res.Checks);
        var syntax = Assert.Single(res.Checks, c => c.Kind == "syntax");
        var behavior = Assert.Single(res.Checks, c => c.Kind == "behavior");
        Assert.Equal("passed", syntax.Status);
        Assert.Equal("failed", behavior.Status);
        Assert.Equal("completed", behavior.TransportStatus);
        Assert.Equal(1, behavior.ExitCode);
        Assert.Equal("failed", res.Attempts[0].BehaviorStatus);
        Assert.True(res.Attempts[0].SyntaxPassed);
    }

    [Fact]
    public async Task MultiRoundNativeRepairPreservesEveryRoundAndDetectsTimeoutsAndAbstentions()
    {
        const string repaired = "int smaller(int a, int b) { return a < b ? a : b; }\n";
        using var repairEngine = new StubCodeEngine(_ => MakeTurnResponse(
            statusCode: 0, oodaVerified: true, oodaUnverified: false, oodaRoundsRun: 2,
            text: repaired, patchedCode: repaired,
            disposition: "verified: toolchain passed (WIN)"));
        var repairPlayer = new CodePlayerService(repairEngine, new FakeSubstrateClient());
        var repairedRes = await repairPlayer.GenerateAsync(
            "fix typo", "c", maxAttempts: 3, CancellationToken.None,
            codeText: "int smaller(int a, int b) { return a < b ? a : b }\n",
            verifyCmd: "ctest");
        Assert.True(repairedRes.Verified);
        Assert.Equal(2, repairedRes.Attempts.Count);
        Assert.False(repairedRes.Attempts[0].Verified);
        Assert.True(repairedRes.Attempts[1].Verified);

        using var timeoutEngine = new StubCodeEngine(_ => MakeTurnResponse(
            statusCode: 1, oodaVerified: false, oodaUnverified: true, oodaRoundsRun: 1,
            text: "", patchedCode: repaired,
            disposition: "WHY_NOT: verifier exited 124 after 1 rounds (culprit 0..0)"));
        var timeoutRes = await new CodePlayerService(timeoutEngine, new FakeSubstrateClient()).GenerateAsync(
            "timeout check", "c", maxAttempts: 1, CancellationToken.None,
            codeText: repaired, verifyCmd: "sleep 99");
        Assert.False(timeoutRes.Verified);
        Assert.Equal("verifier_timed_out", timeoutRes.FailureKind);
        Assert.True(timeoutRes.Attempts[0].TimedOut);
        Assert.Equal("timed_out", timeoutRes.Attempts[0].TransportStatus);

        using var abstainEngine = new StubCodeEngine(_ => MakeTurnResponse(
            statusCode: 0, oodaVerified: false, oodaUnverified: false, oodaRoundsRun: 0,
            text: "", patchedCode: null,
            disposition: "abstained: no grounded code candidate"));
        var abstainRes = await new CodePlayerService(abstainEngine, new FakeSubstrateClient()).GenerateAsync(
            "unknown spec", "c", maxAttempts: 1, CancellationToken.None);
        Assert.False(abstainRes.Verified);
        Assert.Equal("abstained: no grounded code candidate", abstainRes.Disposition);
        Assert.NotNull(abstainRes.Checks);
        Assert.All(abstainRes.Checks, c => Assert.Equal("untested", c.Status));
    }
}
