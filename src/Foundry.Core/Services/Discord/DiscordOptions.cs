namespace Foundry.Core.Services.Discord;

/// <summary>
/// Bound from the <c>Discord</c> config section. Configures the user-facing Discord integration: a bot
/// that owns one guild (server), creates a private channel per coin, grants the coin's owner access, and
/// posts that coin's lifecycle events into it. DISABLED BY DEFAULT — with <see cref="Enabled"/> false the
/// REST client makes no HTTP calls and every notification is drained-and-discarded, so the app behaves
/// exactly as today.
///
/// NO SECRET IS STORED IN CONFIG: only the NAMES of the environment variables holding the bot token
/// (<see cref="BotTokenEnvVar"/>) and the OAuth client secret (<see cref="ClientSecretEnvVar"/>) are
/// configured — the same out-of-band pattern as <c>HyperstackOptions.ApiKeyEnvVar</c>. The secrets are
/// read from the environment at call time and never logged. The OAuth <see cref="ClientId"/> is public.
/// </summary>
public sealed class DiscordOptions
{
    public const string SectionName = "Discord";

    /// <summary>The Discord REST API base (versioned, trailing slash so relative endpoints append cleanly).</summary>
    public const string DefaultApiBaseUrl = "https://discord.com/api/v10/";

    /// <summary>
    /// Master switch. Default <c>false</c> — even with everything else filled in, the client stays inert
    /// (no HTTP) until an operator turns it on.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Name of the environment variable holding the Discord BOT token (used for <c>Authorization: Bot …</c>
    /// on channel-create / permission / post / guild-member calls). NEVER stored in config; read at call time.
    /// </summary>
    public string BotTokenEnvVar { get; set; } = "DISCORD_BOT_TOKEN";

    /// <summary>The Discord REST API base. Defaults to <see cref="DefaultApiBaseUrl"/>; override only for testing.</summary>
    public string ApiBaseUrl { get; set; } = DefaultApiBaseUrl;

    /// <summary>
    /// The guild (server) id all per-coin channels live in. The guild id also IS the <c>@everyone</c> role id,
    /// so it doubles as the role we deny <c>VIEW_CHANNEL</c> to when creating a private channel.
    /// </summary>
    public string GuildId { get; set; } = string.Empty;

    /// <summary>
    /// Optional parent category (a channel of type 4) the per-coin channels are nested under, to keep the guild
    /// tidy. Blank ⇒ channels are created at the guild root.
    /// </summary>
    public string? CategoryId { get; set; }

    /// <summary>
    /// Optional staff/support role id that should also see EVERY coin channel (in addition to the owner). When
    /// set, channel creation adds an allow-VIEW overwrite for this role. Blank ⇒ owner + bot only.
    /// </summary>
    public string? StaffRoleId { get; set; }

    // ---- Standing ops channels (mirror the Slack ops channels into Discord) ----

    /// <summary>
    /// When true, <see cref="DiscordChannelInitializer"/> ensures a standing Discord channel exists for each
    /// Slack ops channel (forge-errors / stack-errors / systems-monitor / server-messages) at startup, posts a
    /// boot banner, and the errors-only firehose is mirrored into them. Default <c>false</c>. Bound from
    /// <c>Discord:OpsChannelsEnabled</c>.
    /// </summary>
    public bool OpsChannelsEnabled { get; set; }

    /// <summary>
    /// Optional parent category for the standing ops channels (defaults to <see cref="CategoryId"/> when blank).
    /// </summary>
    public string? OpsCategoryId { get; set; }

    // ---- OAuth2 "Connect Discord" (identify + guilds.join) ----

    /// <summary>The OAuth2 application/client id (public; safe in config). Required for the Connect-Discord flow.</summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>Name of the env var holding the OAuth2 client SECRET. NEVER stored in config; read at call time.</summary>
    public string ClientSecretEnvVar { get; set; } = "DISCORD_CLIENT_SECRET";

    /// <summary>
    /// The absolute redirect URI registered on the Discord application for the OAuth callback (e.g.
    /// <c>https://foundry.example/discord/callback</c>). Must EXACTLY match a redirect registered in the
    /// Discord developer portal. Blank ⇒ the controller derives it from the request, but an explicit value
    /// is strongly preferred so it survives reverse proxies.
    /// </summary>
    public string RedirectUri { get; set; } = string.Empty;

    /// <summary>The Discord OAuth2 authorize endpoint (un-versioned). Override only for testing.</summary>
    public string AuthorizeUrl { get; set; } = "https://discord.com/oauth2/authorize";

    /// <summary>Resolves the bot token from the environment. Null (with <paramref name="error"/> set) if unset.</summary>
    public string? ResolveBotToken(out string? error) => Resolve(BotTokenEnvVar, "bot token", out error);

    /// <summary>Resolves the OAuth client secret from the environment. Null (with <paramref name="error"/> set) if unset.</summary>
    public string? ResolveClientSecret(out string? error) => Resolve(ClientSecretEnvVar, "client secret", out error);

    private static string? Resolve(string envVar, string label, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(envVar))
        {
            error = $"no env var configured for the Discord {label}";
            return null;
        }
        var raw = Environment.GetEnvironmentVariable(envVar);
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = $"Discord {label} env var '{envVar}' is not set";
            return null;
        }
        return raw.Trim();
    }
}
