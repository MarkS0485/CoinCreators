using System.Collections.Concurrent;
using Foundry.Core.Services.Slack;

namespace Foundry.Core.Services.Discord;

/// <summary>
/// Singleton holding the resolved snowflake ids of the STANDING (non-coin) Discord channels that mirror the
/// Slack ops channels (one per <see cref="SlackChannelKind"/>). Populated once at startup by
/// <see cref="DiscordChannelInitializer"/> and read by the notification writer when delivering an ops-scoped
/// Discord message. Empty until the initializer runs (or when ops channels are disabled), in which case
/// ops-Discord deliveries are simply dropped  -  best-effort, like the rest of the integration.
/// </summary>
public sealed class DiscordOpsChannels
{
    private readonly ConcurrentDictionary<SlackChannelKind, string> _map = new();

    /// <summary>Record the resolved channel id for a routing kind (idempotent overwrite).</summary>
    public void Set(SlackChannelKind kind, string channelId) => _map[kind] = channelId;

    /// <summary>The resolved channel id for a kind, or null if it hasn't been initialized.</summary>
    public string? Get(SlackChannelKind kind) => _map.TryGetValue(kind, out var id) ? id : null;

    /// <summary>True once at least one standing channel has been resolved.</summary>
    public bool Ready => !_map.IsEmpty;
}
