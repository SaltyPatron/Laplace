using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace Laplace.Endpoints.OpenAICompat.Tests;

[Trait("Tier", "live"), Trait("Category", "RequiresNetwork")]
public sealed class LiveChessCareerTests(ITestOutputHelper output)
{
    [SkippableFact]
    public async Task SingleRankedResultStillReadsRecordedCareer()
    {
        var name = Environment.GetEnvironmentVariable("LAPLACE_TEST_CHESS_PLAYER");
        Skip.If(string.IsNullOrWhiteSpace(name), "Supply a recorded player from the configured substrate.");
        using var engine = new EngineRuntimeService();
        var reader = new NativeChessReaderService(engine);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var timer = Stopwatch.StartNew();
        var pageResult = await reader.ReadAsync("chess_player", new { name, limit = 1, offset = 0 }, timeout.Token);
        Assert.Equal(200, pageResult.Status);
        var page = pageResult.Body;
        output.WriteLine("Profile {0} ms", timer.ElapsedMilliseconds);
        var record = page.GetProperty("overall");
        var count = record.GetProperty("games").GetInt32();
        Assert.True(count > 0);
        Assert.Equal(1, page.GetProperty("games").GetArrayLength());
        timer.Restart();
        timeout.CancelAfter(TimeSpan.FromSeconds(55));
        var auditResult = await reader.ReadAsync("chess_player_audit", new { name, limit = 1 }, timeout.Token);
        Assert.Equal(200, auditResult.Status);
        var audit = auditResult.Body;
        var scope = audit.GetProperty("coverage");
        var stats = audit.GetProperty("corpus_profile");
        output.WriteLine("Analysis {0} ms for {1} games", timer.ElapsedMilliseconds, count);
        Assert.Equal(count, scope.GetProperty("recorded").GetInt32());
        Assert.Equal(count, stats.GetProperty("total_games").GetInt32());
        foreach (var result in new[] { "wins", "draws", "losses" })
            Assert.Equal(record.GetProperty(result).GetInt32(), stats.GetProperty(result).GetInt32());
        Assert.Equal(record.GetProperty("unscored").GetInt32(), scope.GetProperty("unscored").GetInt32());
        Assert.Equal(count, scope.GetProperty("evaluated").GetInt32() + scope.GetProperty("invalid_ids").GetInt32()
            + scope.GetProperty("missing_path_games").GetArrayLength());
        Assert.Equal(Math.Min(1, scope.GetProperty("eligible").GetInt32()), audit.GetProperty("candidates").GetArrayLength());
        Assert.Equal(Math.Min(1, scope.GetProperty("frontier").GetInt32()), audit.GetProperty("pareto_frontier").GetArrayLength());
    }
}
