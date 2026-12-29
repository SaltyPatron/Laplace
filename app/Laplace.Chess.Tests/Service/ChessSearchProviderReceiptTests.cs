using System.Globalization;
using System.Text.Json;
using Laplace.Data;
using Laplace.Engine.Core;
using Laplace.Modality.Chess;
using Xunit;

namespace Laplace.Chess.Service.Tests;

[Trait("Tier", "fast")]
public sealed class ChessSearchProviderReceiptTests
{
    [Fact]
    public void ReadOnlyAnalysisReportsOnlyConsumedProviders()
    {
        using var runtime = new LaplaceEngineRuntime();
        var state = new ChessModality().Initial();
        var local = NativeAnalysis.Analyze(runtime, state, 1, false);
        Assert.Equal(0UL, local.DbProbes);
        Assert.Contains(local.BestUci, MoveGen.Legal(state.Board).Select(m => m.ToUci()));
        Assert.False(local.FromSyzygy);
    }

    [Fact]
    public void ConfigurationUsesReplayedHistory()
    {
        using var runtime = new LaplaceEngineRuntime();
        var m = new ChessModality();
        var state = m.Initial();
        state = m.Apply(state, MoveGen.Legal(state.Board).Single(x => x.ToUci() == "e2e4"));
        var configuration = new ChessSearchConfiguration(false, null);
        var move = configuration.BuildSearch(runtime, 2)(state, new Random(0));
        var expected = runtime.ChessPlay(new EngineChessRequest(ChessModality.StartFen,
            UciMoves: ["e2e4"], MaxDepth: 2, MaxWallUs: ulong.MaxValue, ReadSubstrate: false));
        Assert.Equal(0, expected.StatusCode);
        Assert.Equal(expected.BestUci, move.ToUci());
    }

    [Fact]
    public void ClassicalReceiptDoesNotClaimProviders()
    {
        var receipt = ChessSearchProviderReceipt.Classical;
        Assert.False(receipt.SubstrateSelected);
        Assert.Equal(0, receipt.RootSteerReads);
        Assert.Equal(0, receipt.SyzygyProbes);
        Assert.Equal("classical-only", receipt.Summary);
    }
    [Fact]
    public void SerialSearchConfigurationsReportColdHitAndExpiredProviderDeltas()
    {
        long clock = 0;
        int reads = 0;
        var bias = new SubstrateRootBias(_ =>
        {
            reads++;
            return Empty();
        }, clock: () => clock);
        var board = Board.FromFen(ChessModality.StartFen);
        var moves = MoveGen.Legal(board);
        var first = Configuration(bias);
        Assert.Equal(0, first.Receipt().RootBackendReads);
        _ = first.RootBias!.Bonus(board, moves);
        var cold = first.Receipt();
        Assert.Equal("provider-instance-deltas", cold.RootWorkScope);
        Assert.Equal(1, cold.RootBackendReads);
        Assert.Equal(0, cold.RootEvidenceCacheHits);
        Assert.Equal(1, cold.RootFrontierBuilds);
        Assert.True(cold.RootFrontierMilliseconds > 0);
        Assert.True(cold.RootEvidenceReadMilliseconds > 0);
        Assert.True(cold.RootInclusiveMilliseconds >=
            cold.RootFrontierMilliseconds + cold.RootEvidenceReadMilliseconds);

        var second = Configuration(bias);
        Assert.Equal(0, second.Receipt().RootSteerReads);
        _ = second.RootBias!.Bonus(board, moves);
        var hit = second.Receipt();
        Assert.Equal(1, hit.RootSteerReads);
        Assert.Equal(0, hit.RootBackendReads);
        Assert.Equal(1, hit.RootEvidenceCacheHits);
        Assert.Equal(0, hit.RootFrontierBuilds);
        Assert.Equal(0, hit.RootFrontierMilliseconds);
        Assert.Equal(0, hit.RootEvidenceReadMilliseconds);

        clock = 2_001;
        var third = Configuration(bias);
        _ = third.RootBias!.Bonus(board, moves);
        var expired = third.Receipt();
        Assert.Equal(1, expired.RootBackendReads);
        Assert.Equal(0, expired.RootEvidenceCacheHits);
        Assert.Equal(0, expired.RootFrontierBuilds);
        Assert.Equal(0, expired.RootFrontierMilliseconds);
        Assert.Equal(2, reads);
        Assert.Equal(cold, first.Receipt());
        Assert.Equal(hit, second.Receipt());
        Assert.Contains("root-backend=1", cold.Summary);
        Assert.Contains("root-work-scope=provider-instance-deltas", cold.Summary);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(cold));
        Assert.Equal(1, json.RootElement.GetProperty(nameof(cold.RootBackendReads)).GetInt64());
        Assert.Equal("provider-instance-deltas",
            json.RootElement.GetProperty(nameof(cold.RootWorkScope)).GetString());
    }

    [Fact]
    public void FailedEvidenceReadRemainsInItsConfigurationAndRetryStartsAtZero()
    {
        int reads = 0;
        var bias = new SubstrateRootBias(_ =>
        {
            if (++reads == 1) throw new InvalidOperationException("controlled backend failure");
            return Empty();
        });
        var board = Board.FromFen(ChessModality.StartFen);
        var moves = MoveGen.Legal(board);
        var first = Configuration(bias);
        Assert.Throws<InvalidOperationException>(() => first.RootBias!.Bonus(board, moves));
        var failed = first.Receipt();
        Assert.Equal(1, failed.RootBackendReads);
        Assert.Equal(1, failed.RootFrontierBuilds);
        Assert.True(failed.RootEvidenceReadMilliseconds > 0);
        Assert.True(failed.RootInclusiveMilliseconds >= failed.RootEvidenceReadMilliseconds);
        var retry = Configuration(bias);
        Assert.Equal(0, retry.Receipt().RootBackendReads);
        _ = retry.RootBias!.Bonus(board, moves);
        Assert.Equal(1, retry.Receipt().RootBackendReads);
        Assert.Equal(2, bias.BackendReads);
        Assert.Equal(failed, first.Receipt());
    }

    [Fact]
    public void ProfilingSummaryUsesInvariantMilliseconds()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var receipt = ChessSearchProviderReceipt.Classical with
            {
                SubstrateSelected = true, RootInclusiveMilliseconds = 1.25, RootEvidenceReadMilliseconds = 2.5,
            };
            Assert.Contains("root-ms-inclusive=1.250", receipt.Summary);
            Assert.Contains("evidence-read-ms=2.500", receipt.Summary);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    private static ChessSearchConfiguration Configuration(IRootBias? bias) => new(true, bias);

    private static IReadOnlyDictionary<Hash128, NpgsqlChessTransitionStandings.Row> Empty()
        => new Dictionary<Hash128, NpgsqlChessTransitionStandings.Row>();

}
