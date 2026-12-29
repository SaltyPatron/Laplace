using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public class ChessReadPolicyTests
{
    [Theory]
    [InlineData(null, null, null, true)]
    [InlineData(1, 0, 0, true)]
    [InlineData(200, int.MaxValue, 200, true)]
    [InlineData(0, 0, null, false)]
    [InlineData(201, 0, null, false)]
    [InlineData(25, -1, 0, false)]
    [InlineData(25, 0, -1, false)]
    [InlineData(25, 0, 201, false)]
    public void PagingRejectsUnsupportedWindows(int? limit, int? offset, int? opponents, bool expected) =>
        Assert.Equal(expected, ChessEndpoints.ValidChessPage(limit, offset, opponents));

    [Theory]
    [InlineData(null, true)]
    [InlineData(1, true)]
    [InlineData(100, true)]
    [InlineData(101, false)]
    [InlineData(0, false)]
    public void RankedOutputMatchesReader(int? limit, bool expected) =>
        Assert.Equal(expected, ChessEndpoints.ValidAuditLimit(limit));

    [Fact]
    public async Task AllNativeChessReadsUseRequestLifetime()
    {
        using var engine = new EngineRuntimeService();
        var reader = new NativeChessReaderService(engine);
        using var caller = new CancellationTokenSource();
        caller.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            reader.ReadAsync("chess_players", new { limit = 1 }, caller.Token));
        Assert.Equal(caller.Token, error.CancellationToken);
    }
}
