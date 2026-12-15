using System.Diagnostics;
using Laplace.Engine.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using OpenTelemetry.Logs;
using OpenTelemetry.Resources;

namespace Laplace.Ops;

/// <summary>
/// The one logging implementation for every Laplace process, built on Microsoft.Extensions.Logging.
///
///   Output    one event per line on stderr: JSON when stderr is captured (systemd/journald, IIS, CI),
///             readable single-line text at an interactive terminal. stdout is never written, so it stays
///             free for command output and wire protocols (MCP stdio, UCI).
///   Export    OpenTelemetry OTLP when OTEL_EXPORTER_OTLP_ENDPOINT is declared (standard OTEL_* variables).
///   Context   W3C trace/span IDs on every event; scopes (correlation, operation, run) via <see cref="Scope"/>.
///   Level     Information; LAPLACE_LOG_LEVEL overrides (Trace..Critical). LAPLACE_INGEST_CONSOLE=ci|quiet,
///             or GITHUB_ACTIONS with it unset, raises the console to Warning.
///
/// No files, no rotation, no retention: the platform's collector owns persistence.
/// </summary>
public static class LaplaceLogging
{
    private static ILoggerFactory _factory = Create("laplace");
    private static ILoggerFactory? _started;
    private static string _role = "laplace";
    private static int _failureHandlers;
    private static readonly object Gate = new();

    /// <summary>The process's logger factory: the one every static caller and every host container uses.</summary>
    public static ILoggerFactory Factory => Volatile.Read(ref _factory);

    /// <summary>Configure logging for this process once (a second call with the same role returns the same factory).
    /// Console processes dispose the result at exit; hosts get it through <see cref="AddLaplace"/>.</summary>
    public static ILoggerFactory Start(string role)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        lock (Gate)
        {
            if (_started is not null && _role == role) return _started;
            var factory = Create(role);
            _started = factory;
            Use(factory, role);
            return factory;
        }
    }

    /// <summary>Make a host's container log through the process factory: one pipeline, one set of providers.</summary>
    public static ILoggingBuilder AddLaplace(this ILoggingBuilder builder, string role)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ClearProviders();
        builder.Services.AddSingleton<ILoggerFactory>(new ProcessOwned(Start(role)));
        return builder;
    }

    public static ILogger CreateLogger(string category) => Factory.CreateLogger(category);
    public static ILogger For<T>() => Factory.CreateLogger(typeof(T).FullName ?? typeof(T).Name);
    public static ILogger For(Type type) => Factory.CreateLogger(type.FullName ?? type.Name);

    public static void LogWarning(Type source, Exception exception, string message, params object?[] values)
        => For(source).LogWarning(exception, message, values);

    /// <summary>Attach a named value to every event logged in the current async flow until disposed.</summary>
    public static IDisposable Scope(string name, object? value)
        => CreateLogger("Laplace.Scope").BeginScope(new Dictionary<string, object?> { [name] = value }) ?? NoScope.Instance;

    /// <summary>Log a process-ending failure. Falls back to a raw stderr line if logging itself fails.</summary>
    public static void ReportProcessFailure(string component, Exception failure)
    {
        try { CreateLogger("Laplace.Process").LogCritical(failure, "{Component} failed (pid {ProcessId})", component, Environment.ProcessId); }
        catch (Exception loggingFailure)
        {
            TryStderr($"{component}: pid={Environment.ProcessId} {failure}\nlogging failed: {loggingFailure}");
        }
    }

    /// <summary>Return the operation's exit code. The process factory flushes once, at process exit; any other
    /// factory passed here is disposed now.</summary>
    public static int CompleteProcess(IDisposable? logging, string component, int operationExitCode)
    {
        try
        {
            if (logging is not null && !ReferenceEquals(logging, Volatile.Read(ref _started)) && !ReferenceEquals(logging, Factory))
                logging.Dispose();
        }
        catch (Exception failure)
        {
            TryStderr($"{component}: pid={Environment.ProcessId} logging shutdown failed: {failure}");
        }
        return operationExitCode;
    }

    public static string CorrelationId(string? value) => !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
            ? value : Guid.NewGuid().ToString("N");

    /// <summary>Replace the process factory and return the previous one (<see cref="LogCapture"/>).</summary>
    internal static ILoggerFactory Swap(ILoggerFactory factory) => Interlocked.Exchange(ref _factory, factory);

    private static void Use(ILoggerFactory factory, string role)
    {
        Volatile.Write(ref _factory, factory);
        Volatile.Write(ref _role, role);
        if (Interlocked.Exchange(ref _failureHandlers, 1) != 0) return;
        // The console provider writes from a background queue: drain it once, when the process ends.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Factory.Dispose(); } catch (Exception) { } };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var failure = args.ExceptionObject as Exception ?? new InvalidOperationException(
                $"CLR reported a non-Exception failure object of type {args.ExceptionObject?.GetType().FullName ?? "null"}.");
            CreateLogger("Laplace.Process").LogCritical(failure,
                "Unhandled exception in {Application} (terminating {IsTerminating})", Volatile.Read(ref _role), args.IsTerminating);
            if (args.IsTerminating) Factory.Dispose();
        };
        TaskScheduler.UnobservedTaskException += (sender, args) =>
            CreateLogger("Laplace.Process").LogError(args.Exception,
                "Unobserved task failure in {Application} (task {TaskId})", Volatile.Read(ref _role), (sender as Task)?.Id);
    }

    private static ILoggerFactory Create(string role) => LoggerFactory.Create(builder => Configure(builder, role));

    private static void Configure(ILoggingBuilder builder, string role)
    {
        var level = Enum.TryParse<LogLevel>(LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_LOG_LEVEL"), ignoreCase: true, out var declared)
            ? declared : LogLevel.Information;
        builder.SetMinimumLevel(level);
        builder.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);
        // Npgsql logs every command's full SQL text at Information: errors and slow-path warnings only.
        builder.AddFilter("Npgsql", LogLevel.Warning);
        builder.Configure(o => o.ActivityTrackingOptions =
            ActivityTrackingOptions.TraceId | ActivityTrackingOptions.SpanId | ActivityTrackingOptions.ParentId);

        string? mode = LaplaceInstall.TryGetProcessOrMachineSetting("LAPLACE_INGEST_CONSOLE");
        bool quiet = mode is not null && (mode.Equals("ci", StringComparison.OrdinalIgnoreCase) || mode.Equals("quiet", StringComparison.OrdinalIgnoreCase))
            || mode is null && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"));
        if (quiet) builder.AddFilter<ConsoleLoggerProvider>(null, LogLevel.Warning);

        if (Console.IsErrorRedirected)
            builder.AddJsonConsole(o => { o.IncludeScopes = true; o.UseUtcTimestamp = true; o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ"; });
        else
            builder.AddSimpleConsole(o => { o.SingleLine = true; o.IncludeScopes = false; o.TimestampFormat = "HH:mm:ss.fff "; });
        builder.Services.Configure<ConsoleLoggerOptions>(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

        if (!string.IsNullOrWhiteSpace(LaplaceInstall.TryGetProcessOrMachineSetting("OTEL_EXPORTER_OTLP_ENDPOINT")))
            builder.AddOpenTelemetry(o =>
            {
                o.SetResourceBuilder(ResourceBuilder.CreateDefault().AddService($"laplace-{role}"));
                o.IncludeScopes = true;
                o.IncludeFormattedMessage = true;
                o.AddOtlpExporter();
            });
    }

    private static void TryStderr(string message)
    {
        try { Console.Error.WriteLine(message); }
        catch (Exception) { /* stderr itself is gone; nothing else can carry this. */ }
    }

    private sealed class NoScope : IDisposable
    {
        public static readonly NoScope Instance = new();
        public void Dispose() { }
    }

    /// <summary>The process factory as a host container sees it: the process, not the container, ends it.</summary>
    private sealed class ProcessOwned(ILoggerFactory factory) : ILoggerFactory
    {
        public ILogger CreateLogger(string categoryName) => factory.CreateLogger(categoryName);
        public void AddProvider(ILoggerProvider provider) => factory.AddProvider(provider);
        public void Dispose() { }
    }
}
