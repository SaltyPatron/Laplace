using Laplace.Chess.Service;
using Laplace.Data;
using Laplace.Endpoints.Lichess;
using Laplace.Engine.Core;
using Laplace.Hosting;
using Laplace.Ops;

return await LaplaceHost.RunAsync("lichess", args, async remainingArgs =>
{
    var logging = LaplaceLogging.Start("lichess");
    try
    {
        Npgsql.NpgsqlLoggingConfiguration.InitializeLogging(logging, parameterLoggingEnabled: false);
        if (remainingArgs.Length is 2 or 4 && remainingArgs[0] == "--verify-routing")
            return VerifyRouting(remainingArgs);
        if (remainingArgs.Length != 0)
            throw new ArgumentException("Usage: --verify-routing <configuration> [--selection <state>], or no arguments to run the installed service.");

        await using var app = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_LICHESS_CONTROL_CONFIG") is { Length: > 0 } control
            ? ControlledLichessHost.Build(control)
            : LichessServiceHost.Build(LichessOptions.FromEnvironment());
        await app.RunAsync();
        return Environment.ExitCode;
    }
    finally
    {
        logging.Dispose();
    }
});

static int VerifyRouting(string[] args)
{
    var configuration = LichessControlConfiguration.Read(args[1]);
    var routing = configuration.Routing ?? throw new InvalidDataException("Independent routing is not declared.");
    if (args.Length == 4)
    {
        if (args[2] != "--selection") throw new ArgumentException("Expected --selection <installed state file>.");
        var selection = System.Text.Json.JsonSerializer.Deserialize<LichessSelection>(
            File.ReadAllText(args[3]), LichessControlConfiguration.Json)
            ?? throw new InvalidDataException("Empty selection.");
        selection = routing.Restore(selection);
        if (selection.Profile is not null) _ = configuration.Resolve(selection.Profile, selection.ReadSource, selection.RecordingTarget);
    }
    foreach (var (executorId, executor) in routing.Executors)
        foreach (var (sourceId, route) in executor.Sources)
        {
            var activation = routing.Resolve(executorId, sourceId, route.RecordingTargets[0]);
            using (configuration.Engine(activation, activation.ReadIdentity!).Open()) { }
            Console.WriteLine($"Engine verified: {executorId}, read source {sourceId}");
        }
    foreach (var (id, target) in routing.RecordingTargets)
    {
        var connection = ManagedServiceDatabase.Resolve(File.ReadAllText(target.ConnectionFile).Trim());
        using var source = LaplaceDataSource.Create(SubstrateAccess.Serving, connection);
        if (ChessDatabaseIdentity.Read(source) != target.Identity)
            throw new InvalidOperationException($"Recording destination {id} does not match its declared identity.");
        Console.WriteLine($"Recording destination verified: {id}");
    }
    return 0;
}
