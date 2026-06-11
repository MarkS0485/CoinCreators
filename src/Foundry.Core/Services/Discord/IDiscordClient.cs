namespace Foundry.Core.Services.Discord;

/// <summary>
/// The bot-side Discord REST surface the notification system needs: create a private per-coin channel,
/// grant/revoke a single user's access to it, post a message into it, and (for the OAuth connect flow)
/// force a user into the guild so a per-user permission overwrite actually makes their channel visible.
///
/// Every method is BEST-EFFORT: when the integration is disabled (or a call fails) it returns a
/// null/false sentinel and logs — it never throws into the caller (the notification writer), so a Discord
/// outage can never break a build or a payment. All HTTP is raw <c>HttpClient</c> + System.Text.Json
/// (no SDK), matching the rest of the codebase.
/// </summary>
public interface IDiscordClient
{
    /// <summary>True when <c>Discord:Enabled</c> is set and a bot token resolves — i.e. calls will do real HTTP.</summary>
    bool Enabled { get; }

    /// <summary>
    /// Create a private text channel named <paramref name="channelName"/> hidden from <c>@everyone</c> and
    /// visible to <paramref name="ownerDiscordUserId"/> (and the staff role, if configured) — the deny/allow
    /// overwrites are sent IN the create call so the channel is never briefly public. Returns the new channel
    /// snowflake, or null when disabled / on failure.
    /// </summary>
    Task<string?> CreateCoinChannelAsync(string channelName, string? ownerDiscordUserId, CancellationToken ct);

    /// <summary>
    /// Find-or-create a STANDING (non-coin) text channel by name in the guild — used for the ops channels that
    /// mirror Slack. Lists the guild's channels and returns the existing channel's id if one already has this
    /// name (idempotent across restarts), otherwise creates it. Hidden from <c>@everyone</c> and visible to the
    /// staff role when one is configured. Returns the channel snowflake, or null when disabled / on failure.
    /// </summary>
    Task<string?> EnsureStandingChannelAsync(string channelName, CancellationToken ct);

    /// <summary>Grant a single user <c>VIEW_CHANNEL</c> (+read history/send) on a channel. False when disabled / on failure.</summary>
    Task<bool> GrantUserChannelAccessAsync(string channelId, string discordUserId, CancellationToken ct);

    /// <summary>Remove a single user's permission overwrite from a channel. False when disabled / on failure.</summary>
    Task<bool> RevokeUserChannelAccessAsync(string channelId, string discordUserId, CancellationToken ct);

    /// <summary>Post a plain-text message to a channel (content is truncated to Discord's 2000-char limit). False when disabled / on failure.</summary>
    Task<bool> PostMessageAsync(string channelId, string content, CancellationToken ct);

    /// <summary>
    /// Add a user to the guild using their OAuth2 access token (the <c>guilds.join</c> grant). Idempotent:
    /// true if the user was added OR is already a member. False when disabled / on failure.
    /// </summary>
    Task<bool> AddGuildMemberAsync(string discordUserId, string oauthAccessToken, CancellationToken ct);
}
