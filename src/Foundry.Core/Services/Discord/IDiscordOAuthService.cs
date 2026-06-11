namespace Foundry.Core.Services.Discord;

/// <summary>The verified identity obtained from a completed OAuth2 "Connect Discord" round-trip.</summary>
/// <param name="AccessToken">The user's OAuth2 access token — used ONCE to join them to the guild (guilds.join), not stored.</param>
/// <param name="DiscordUserId">The user's verified Discord snowflake (from <c>users/@me</c>).</param>
/// <param name="Username">The user's Discord username, for display only.</param>
public sealed record DiscordOAuthResult(string AccessToken, string DiscordUserId, string? Username);

/// <summary>
/// The OAuth2 "Connect Discord" dance (scopes <c>identify</c> + <c>guilds.join</c>): build the authorize
/// URL the user is sent to, then exchange the returned code for an access token and read their verified
/// identity. This is how a user proves they own a Discord account before we grant them channel access —
/// preferable to trusting a pasted id. Uses the OAuth client id/secret (NOT the bot token).
/// </summary>
public interface IDiscordOAuthService
{
    /// <summary>True when Discord is enabled AND a client id + client secret resolve — i.e. the connect flow is usable.</summary>
    bool Enabled { get; }

    /// <summary>Build the Discord authorize URL to redirect the user to, carrying the anti-forgery <paramref name="state"/>.</summary>
    string BuildAuthorizeUrl(string state, string redirectUri);

    /// <summary>
    /// Exchange an authorization <paramref name="code"/> for an access token and read the user's verified
    /// identity. Returns null on any failure (logged) — the caller surfaces a friendly "couldn't connect".
    /// </summary>
    Task<DiscordOAuthResult?> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct);
}
