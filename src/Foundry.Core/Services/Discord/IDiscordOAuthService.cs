namespace Foundry.Core.Services.Discord;

/// <summary>The verified identity obtained from a completed OAuth2 "Connect Discord" round-trip.</summary>
/// <param name="AccessToken">The user's OAuth2 access token  -  used ONCE to join them to the guild (guilds.join), not stored.</param>
/// <param name="DiscordUserId">The user's verified Discord snowflake (from <c>users/@me</c>).</param>
/// <param name="Username">The user's Discord username, for display only.</param>
public sealed record DiscordOAuthResult(string AccessToken, string DiscordUserId, string? Username);

/// <summary>
/// Why a Connect-Discord exchange failed  -  drives a CLEAR user message and a precise admin/log diagnostic
/// (Task 4). <see cref="None"/> means success. Each value maps to a distinct, actionable cause so an
/// operator reading the log knows exactly which knob is wrong (vs a single opaque "couldn't connect").
/// </summary>
public enum DiscordOAuthError
{
    /// <summary>No failure  -  the exchange succeeded.</summary>
    None = 0,
    /// <summary>The OAuth client secret env var is unset/blank  -  the app can't authenticate the code exchange.</summary>
    MissingClientSecret,
    /// <summary>Discord rejected the token exchange. Most commonly the <c>redirect_uri</c> does not match a
    /// redirect registered in the developer portal, or the client id/secret is wrong.</summary>
    TokenExchangeFailed,
    /// <summary>The token response was malformed (no <c>access_token</c>)  -  unexpected Discord response.</summary>
    TokenResponseInvalid,
    /// <summary>Reading the verified identity (<c>users/@me</c>) failed  -  the access token was rejected.</summary>
    IdentityLookupFailed,
    /// <summary>A network/transport error reached Discord (DNS/TLS/timeout). Transient  -  retry.</summary>
    Transport,
}

/// <summary>
/// The outcome of an OAuth code exchange: on success <see cref="Result"/> is set and <see cref="Error"/> is
/// <see cref="DiscordOAuthError.None"/>; on failure <see cref="Result"/> is null and <see cref="Error"/>
/// names the precise cause (with <see cref="Diagnostic"/> carrying admin-facing detail, never logged secrets).
/// </summary>
public sealed record DiscordOAuthExchange(DiscordOAuthResult? Result, DiscordOAuthError Error, string? Diagnostic)
{
    public static DiscordOAuthExchange Ok(DiscordOAuthResult result) => new(result, DiscordOAuthError.None, null);
    public static DiscordOAuthExchange Fail(DiscordOAuthError error, string diagnostic) => new(null, error, diagnostic);
}

/// <summary>
/// The OAuth2 "Connect Discord" dance (scopes <c>identify</c> + <c>guilds.join</c>): build the authorize
/// URL the user is sent to, then exchange the returned code for an access token and read their verified
/// identity. This is how a user proves they own a Discord account before we grant them channel access  -
/// preferable to trusting a pasted id. Uses the OAuth client id/secret (NOT the bot token).
/// </summary>
public interface IDiscordOAuthService
{
    /// <summary>True when Discord is enabled AND a client id + client secret resolve  -  i.e. the connect flow is usable.</summary>
    bool Enabled { get; }

    /// <summary>Build the Discord authorize URL to redirect the user to, carrying the anti-forgery <paramref name="state"/>.</summary>
    string BuildAuthorizeUrl(string state, string redirectUri);

    /// <summary>
    /// Exchange an authorization <paramref name="code"/> for an access token and read the user's verified
    /// identity. Never throws; always returns a <see cref="DiscordOAuthExchange"/> whose <c>Error</c> names the
    /// precise cause on failure (so the caller can surface a clear user message and a precise admin diagnostic).
    /// </summary>
    Task<DiscordOAuthExchange> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct);
}
