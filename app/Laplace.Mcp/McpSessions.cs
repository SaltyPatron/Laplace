using System.Collections.Concurrent;
using System.Security.Cryptography;
using Laplace.Engine.Core;

namespace Laplace.Mcp;

// Transport ownership is independent of the user/session names in tool arguments.
public sealed record McpSessionOwner(string Workspace, string Kind, string Subject)
{
    public string Participant => SubstrateCanonicalIds.OfVersioned("mcp", Workspace, Kind, Subject).ToHex();
}

public sealed class McpSession(IMcpTools tools, McpSessionOwner? owner = null)
{
    public string Id { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    internal McpSessionOwner? Owner { get; } = owner;
    internal SubstrateTools? Substrate => tools as SubstrateTools;
    public McpServer Server { get; } = new(tools);
    public SemaphoreSlim Gate { get; } = new(1, 1);
    public bool Closed { get; private set; }
    private long _lastUse = Environment.TickCount64;
    public long LastUseTicks => Interlocked.Read(ref _lastUse);
    public bool Expired(TimeSpan idle) => Environment.TickCount64 - Interlocked.Read(ref _lastUse) > idle.TotalMilliseconds;
    public void Touch() => Interlocked.Exchange(ref _lastUse, Environment.TickCount64);
    public async ValueTask CloseAsync()
    {
        if (Closed) return;
        Closed = true;
        await tools.DisposeAsync();
    }
}

public sealed class McpSessions(McpHttpOptions options, Func<McpSessionOwner?, IMcpTools> factory) : IAsyncDisposable
{
    public McpSessions(McpHttpOptions options, Func<IMcpTools> factory) : this(options, _ => factory()) { }
    private readonly ConcurrentDictionary<string, McpSession> _sessions = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _creation = new(1, 1);

    public McpSession? Find(string id, McpSessionOwner? owner = null) => _sessions.TryGetValue(id, out var session)
        && session.Owner == owner && !session.Closed
        && !(session.Gate.CurrentCount > 0 && session.Expired(TimeSpan.FromMinutes(options.IdleMinutes))) ? session : null;

    public async Task<McpSession?> CreateAsync(McpSessionOwner? owner = null, CancellationToken ct = default)
    {
        await _creation.WaitAsync(ct);
        try
        {
            foreach (var pair in _sessions)
                if (pair.Value.Expired(TimeSpan.FromMinutes(options.IdleMinutes)) && await pair.Value.Gate.WaitAsync(0, ct))
                {
                    try
                    {
                        if (pair.Value.Expired(TimeSpan.FromMinutes(options.IdleMinutes)) && _sessions.TryRemove(pair.Key, out _)) await pair.Value.CloseAsync();
                    }
                    finally { pair.Value.Gate.Release(); }
                }
            if (_sessions.Count >= options.MaxSessions) return null;
            var session = new McpSession(factory(owner), owner);
            _sessions[session.Id] = session;
            return session;
        }
        finally { _creation.Release(); }
    }

    public async Task<bool> RemoveAsync(string id, CancellationToken ct, McpSessionOwner? owner = null)
    {
        if (!_sessions.TryGetValue(id, out var session) || session.Owner != owner) return false;
        await session.Gate.WaitAsync(ct);
        try
        {
            if (!_sessions.TryRemove(id, out _)) return false;
            await session.CloseAsync();
            return true;
        }
        finally { session.Gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var pair in _sessions) await RemoveAsync(pair.Key, CancellationToken.None, pair.Value.Owner);
        _creation.Dispose();
    }
}
