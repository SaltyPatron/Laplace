using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Laplace.Ops;

/// <summary>One logged event as a test observes it: template arguments and active scopes flattened into Properties.</summary>
public sealed record CapturedLogEvent(string Category, LogLevel Level, string Message, Exception? Exception,
    IReadOnlyDictionary<string, object?> Properties);

/// <summary>
/// Routes <see cref="LaplaceLogging"/> to an in-memory list until disposed, then restores the previous factory.
/// For tests that assert what a component logged; production never constructs one.
/// </summary>
public sealed class LogCapture : IDisposable
{
    private readonly ConcurrentQueue<CapturedLogEvent> _events = new();
    private readonly ILoggerFactory _factory;
    private readonly ILoggerFactory _previous;

    private LogCapture()
    {
        _factory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(new Provider(_events)));
        _previous = LaplaceLogging.Swap(_factory);
    }

    public static LogCapture Start() => new();

    public IReadOnlyCollection<CapturedLogEvent> Events => _events.ToArray();

    public void Dispose()
    {
        LaplaceLogging.Swap(_previous);
        _factory.Dispose();
    }

    private sealed class Provider(ConcurrentQueue<CapturedLogEvent> events) : ILoggerProvider, ISupportExternalScope
    {
        private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();
        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;
        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, events, () => _scopes);
        public void Dispose() { }
    }

    private sealed class Logger(string category, ConcurrentQueue<CapturedLogEvent> events, Func<IExternalScopeProvider> scopes) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => scopes().Push(state);
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var properties = new Dictionary<string, object?>();
            scopes().ForEachScope((scope, bag) => Add(bag, scope), properties);
            Add(properties, state);
            events.Enqueue(new(category, logLevel, formatter(state, exception), exception, properties));
        }

        private static void Add(Dictionary<string, object?> bag, object? state)
        {
            if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
                foreach (var (key, value) in pairs)
                    if (key != "{OriginalFormat}") bag[key] = value;
        }
    }
}
