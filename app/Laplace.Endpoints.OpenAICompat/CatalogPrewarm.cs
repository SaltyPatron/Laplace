namespace Laplace.Endpoints.OpenAICompat;

/// <summary>
/// Loads the explore catalog once at startup so the first request finds it cached. On
/// failure the first request loads it instead.
/// </summary>
internal sealed class CatalogPrewarmService : BackgroundService
{
    private readonly ISubstrateClient _substrate;
    private readonly ArenaService _arena;
    private readonly NativeChessReaderService _chess;
    private readonly ILogger<CatalogPrewarmService> _logger;

    public CatalogPrewarmService(
        ISubstrateClient substrate,
        ArenaService arena,
        NativeChessReaderService chess,
        ILogger<CatalogPrewarmService> logger)
    {
        _substrate = substrate;
        _arena = arena;
        _chess = chess;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await WarmAsync("explore catalog",
            () => _substrate.ExploreCatalogAsync(stoppingToken), stoppingToken);
        await WarmAsync("substrate readiness",
            () => _substrate.ReadinessAsync(stoppingToken), stoppingToken);
        await WarmAsync("Arena candidate catalog",
            () => _arena.LoadCatalogAsync(stoppingToken), stoppingToken);
        if (_substrate is SubstrateClient)
        {
            await WarmAsync("explore home leaders",
                () => _substrate.LeadersAsync([1, 2, 4, 5], 5, stoppingToken), stoppingToken);
            await WarmAsync("chess player roster",
                () => _chess.ReadAsync("chess_players", new { search = "", limit = 1, offset = 0 }, stoppingToken), stoppingToken);
        }
    }

    private async Task WarmAsync(string what, Func<Task> load, CancellationToken ct)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await load();
            _logger.LogInformation("{What} prewarmed in {ElapsedMs} ms", what, timer.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "{What} prewarm failed after {ElapsedMs} ms; first request will load it", what, timer.ElapsedMilliseconds);
        }
    }
}
