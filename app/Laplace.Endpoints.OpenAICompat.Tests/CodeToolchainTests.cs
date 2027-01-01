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
}
