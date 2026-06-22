using System.Collections.Concurrent;

namespace Foundry.Core.Services.Forge;

/// <summary>
/// Default <see cref="IForgeAgentRegistry"/> (singleton, thread-safe). Tracks live agent connections
/// keyed by <c>agentId</c>; a reconnecting agent atomically replaces (and disposes) its prior socket.
///
/// Under <c>FORGE_LIB</c> the stored handle is a real <see cref="ForgeAgentConnection"/>; the registry
/// also retains a lightweight "last-seen" record for agents that have since disconnected, so the admin
/// view can show recently-active agents. No secret material is ever surfaced.
/// </summary>
public sealed class ForgeAgentRegistry : IForgeAgentRegistry
{
#if FORGE_LIB
    private readonly ConcurrentDictionary<string, ForgeAgentConnection> _live = new(StringComparer.Ordinal);
#endif

    // Last-seen records survive a disconnect so the admin view shows "recently connected" agents.
    private readonly ConcurrentDictionary<string, ForgeAgentSnapshot> _seen = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> ConnectedAgentIds =>
#if FORGE_LIB
        _live.Keys.ToList();
#else
        Array.Empty<string>();
#endif

    public IReadOnlyList<ForgeAgentSnapshot> Snapshot()
    {
        // Connected agents first (live state authoritative), then recently-seen-but-disconnected.
        return _seen.Values
            .OrderByDescending(s => s.Connected)
            .ThenByDescending(s => s.LastSeenUtc)
            .ToList();
    }

#if FORGE_LIB
    /// <summary>
    /// Registers a freshly authenticated connection, replacing (and disposing) any prior live socket for
    /// the same agent (reconnect). Returns the registered connection.
    /// </summary>
    internal ForgeAgentConnection Register(ForgeAgentConnection connection)
    {
        // CA2000: 'prior' is an existing live connection pulled from the map, not created here. It is
        // disposed below ONLY when it is a different instance (a genuine reconnect); disposing the same
        // instance we are re-registering would kill the live socket. Ownership is deliberate.
#pragma warning disable CA2000
        if (_live.TryRemove(connection.AgentId, out var prior) && !ReferenceEquals(prior, connection))
        {
            prior.Dispose();
        }
#pragma warning restore CA2000

        _live[connection.AgentId] = connection;
        _seen[connection.AgentId] = ToSnapshot(connection, connected: true);
        return connection;
    }

    /// <summary>Removes a connection (only if it is still the live one for its agent) and records last-seen.</summary>
    internal void Remove(ForgeAgentConnection connection)
    {
        // Only remove if this exact connection is still the registered one (avoid clobbering a reconnect).
        if (_live.TryGetValue(connection.AgentId, out var current) && ReferenceEquals(current, connection))
        {
            _live.TryRemove(connection.AgentId, out _);
        }

        _seen[connection.AgentId] = ToSnapshot(connection, connected: false);
    }

    /// <summary>The live connection for an agent, or null if it is not currently connected.</summary>
    internal ForgeAgentConnection? Get(string agentId)
        => _live.TryGetValue(agentId, out var c) ? c : null;

    /// <summary>All live connections (snapshot copy).</summary>
    internal IReadOnlyList<ForgeAgentConnection> Live() => _live.Values.ToList();

    /// <summary>Refreshes the last-seen timestamp in the snapshot store for a still-connected agent.</summary>
    internal void TouchSnapshot(ForgeAgentConnection connection)
        => _seen[connection.AgentId] = ToSnapshot(connection, connected: true);

    private static ForgeAgentSnapshot ToSnapshot(ForgeAgentConnection c, bool connected)
        => new(c.AgentId, c.Verbs, c.ConnectedUtc, c.LastSeenUtc, connected);
#endif
}
