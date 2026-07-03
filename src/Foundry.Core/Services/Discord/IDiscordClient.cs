namespace Foundry.Core.Services.Discord;

/// <summary>
/// The bot-side Discord REST surface the notification system needs. The per-order access model is
/// ROLE-BASED (Task 12): each order gets its own Discord ROLE; the order's private channel grants that role
/// (plus the standing <c>CoinCreatorsDev</c> staff role) VIEW/SEND/READ_HISTORY; and a user gains access by
/// being ASSIGNED the role (membership IS the access) rather than by a per-user channel permission overwrite.
/// This scales cleanly (one overwrite per channel regardless of how many people need access) and lets staff
/// see every order channel via a single role.
///
/// Every method is BEST-EFFORT: when the integration is disabled (or a call fails) it returns a
/// null/false sentinel and logs  -  it never throws into the caller (the notification writer / OAuth callback),
/// so a Discord outage can never break a build or a payment. All HTTP is raw <c>HttpClient</c> +
/// System.Text.Json (no SDK), matching the rest of the codebase.
///
/// REQUIRED BOT PERMISSIONS (note for the operator): MANAGE_ROLES (create the order role + assign it to
/// members), MANAGE_CHANNELS (create the per-order channel + its overwrites), and CREATE_INSTANT_INVITE
/// (the permanent server invite). The BOT's own role must sit ABOVE every order role in the guild's role
/// list, or role create/assign calls 403.
/// </summary>
public interface IDiscordClient
{
    /// <summary>True when <c>Discord:Enabled</c> is set and a bot token resolves  -  i.e. calls will do real HTTP.</summary>
    bool Enabled { get; }

    /// <summary>
    /// Create a Discord ROLE named <paramref name="roleName"/> for an order (permissions 0, not hoisted, not
    /// mentionable)  -  the unit of access for that order's private channel. Returns the new role snowflake, or
    /// null when disabled / on failure. Needs the bot's MANAGE_ROLES (and the bot role above the new role).
    /// </summary>
    Task<string?> CreateRoleAsync(string roleName, CancellationToken ct);

    /// <summary>
    /// Resolve-or-create a guild role BY NAME (idempotent across restarts): GET the guild's roles, return the
    /// existing role's id if one already has this name, else create it via <see cref="CreateRoleAsync"/>. Used
    /// for the standing <c>CoinCreatorsDev</c> staff role. Returns the role snowflake, or null on failure.
    /// </summary>
    Task<string?> EnsureRoleAsync(string roleName, CancellationToken ct);

    /// <summary>
    /// Create a private text channel named <paramref name="channelName"/> hidden from <c>@everyone</c> and
    /// visible to <paramref name="orderRoleId"/> (the order's role) and the staff/dev role(s)  -  the deny/allow
    /// overwrites are sent IN the create call so the channel is never briefly public. Access is granted by
    /// putting users INTO <paramref name="orderRoleId"/>, not by per-user overwrites. Returns the new channel
    /// snowflake, or null when disabled / on failure.
    /// </summary>
    Task<string?> CreateCoinChannelAsync(string channelName, string? orderRoleId, CancellationToken ct);

    /// <summary>
    /// Find-or-create a STANDING (non-coin) text channel by name in the guild  -  used for the ops channels that
    /// mirror Slack. Lists the guild's channels and returns the existing channel's id if one already has this
    /// name (idempotent across restarts), otherwise creates it. Hidden from <c>@everyone</c> and visible to the
    /// staff role when one is configured. Returns the channel snowflake, or null when disabled / on failure.
    /// </summary>
    Task<string?> EnsureStandingChannelAsync(string channelName, CancellationToken ct);

    /// <summary>
    /// Assign a guild member a role (PUT /guilds/{guild}/members/{user}/roles/{role}). Idempotent: true when
    /// the role is assigned OR already held. This is how a linked user gains access to their order channels.
    /// False when disabled / on failure. Needs the bot's MANAGE_ROLES (and the bot role above the order role).
    /// </summary>
    Task<bool> AddMemberRoleAsync(string discordUserId, string roleId, CancellationToken ct);

    /// <summary>
    /// Remove a role from a guild member (DELETE /guilds/{guild}/members/{user}/roles/{role})  -  used on
    /// disconnect to revoke a user's order-channel access. Idempotent: true when removed OR not held. False
    /// when disabled / on failure.
    /// </summary>
    Task<bool> RemoveMemberRoleAsync(string discordUserId, string roleId, CancellationToken ct);

    /// <summary>
    /// Create a PERMANENT, unlimited public invite to a channel (max_age 0, max_uses 0, not temporary) and
    /// return the full <c>https://discord.gg/{code}</c> URL  -  used for the server-invite link surfaced on the
    /// site. Returns null when disabled / on failure. Needs the bot's CREATE_INSTANT_INVITE on the channel.
    /// </summary>
    Task<string?> CreatePermanentInviteAsync(string channelId, CancellationToken ct);

    /// <summary>Post a plain-text message to a channel (content is truncated to Discord's 2000-char limit). False when disabled / on failure.</summary>
    Task<bool> PostMessageAsync(string channelId, string content, CancellationToken ct);

    /// <summary>
    /// Add a user to the guild using their OAuth2 access token (the <c>guilds.join</c> grant). Idempotent:
    /// true if the user was added OR is already a member. False when disabled / on failure.
    /// </summary>
    Task<bool> AddGuildMemberAsync(string discordUserId, string oauthAccessToken, CancellationToken ct);
}
