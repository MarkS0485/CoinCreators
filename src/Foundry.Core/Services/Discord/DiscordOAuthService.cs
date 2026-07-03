using System.Net.Http.Headers;
using System.Text.Json;
using Foundry.Core.Services.Settings;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Discord;

/// <summary>
/// <see cref="IDiscordOAuthService"/> over the same named "discord-api" <see cref="HttpClient"/>. The OAuth
/// client secret is read from the environment at call time (never stored/logged). The user's access token
/// is used only to join them to the guild and is never persisted.
/// </summary>
public sealed class DiscordOAuthService : IDiscordOAuthService
{
    private const string Scopes = "identify guilds.join";

    private readonly IHttpClientFactory _httpFactory;
    private readonly IOptionsMonitor<DiscordOptions> _options;
    private readonly ISecretResolver _secrets;
    private readonly ILogger<DiscordOAuthService> _log;

    public DiscordOAuthService(
        IHttpClientFactory httpFactory,
        IOptionsMonitor<DiscordOptions> options,
        ISecretResolver secrets,
        ILogger<DiscordOAuthService> log)
    {
        _httpFactory = httpFactory;
        _options = options;
        _secrets = secrets;
        _log = log;
    }

    public bool Enabled
    {
        get
        {
            var opts = _options.CurrentValue;
            return opts.Enabled
                && !string.IsNullOrWhiteSpace(opts.ClientId)
                && _secrets.Resolve("Discord:ClientSecret", opts.ClientSecretEnvVar) is not null;
        }
    }

    public string BuildAuthorizeUrl(string state, string redirectUri)
    {
        var opts = _options.CurrentValue;
        var query = new Dictionary<string, string?>
        {
            ["client_id"] = opts.ClientId,
            ["response_type"] = "code",
            ["scope"] = Scopes,
            ["redirect_uri"] = redirectUri,
            ["state"] = state,
            ["prompt"] = "consent",
        };
        var qs = string.Join("&", query
            .Where(kv => !string.IsNullOrEmpty(kv.Value))
            .Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value!)}"));
        return $"{opts.AuthorizeUrl}?{qs}";
    }

    public async Task<DiscordOAuthExchange> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct)
    {
        var opts = _options.CurrentValue;
        if (!_secrets.TryResolve("Discord:ClientSecret", opts.ClientSecretEnvVar, out var secret, out var error))
        {
            // Distinct from a token-exchange error: the secret (DB or env var) itself is missing/blank.
            _log.LogWarning("Discord OAuth: {Error}.", error);
            return DiscordOAuthExchange.Fail(DiscordOAuthError.MissingClientSecret, error!);
        }

        var client = _httpFactory.CreateClient(DiscordRestClient.HttpClientName);

        // 1) Exchange the code for an access token (form-encoded).
        string accessToken;
        try
        {
            using var tokenReq = new HttpRequestMessage(HttpMethod.Post, Combine(opts.ApiBaseUrl, "oauth2/token"))
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = opts.ClientId,
                    ["client_secret"] = secret,
                    ["grant_type"] = "authorization_code",
                    ["code"] = code,
                    ["redirect_uri"] = redirectUri,
                }),
            };
            using var tokenResp = await client.SendAsync(tokenReq, ct);
            if (!tokenResp.IsSuccessStatusCode)
            {
                // The single most common cause of a 400 here is a redirect_uri that doesn't match a
                // registered redirect in the Discord developer portal  -  surface that explicitly so the
                // operator doesn't chase the wrong knob. The body usually carries Discord's error code.
                var detail = await SafeReadAsync(tokenResp, ct);
                var diagnostic =
                    $"token exchange returned {(int)tokenResp.StatusCode}; sent redirect_uri='{redirectUri}'. " +
                    $"Verify this EXACT URI is registered under OAuth2 -> Redirects in the Discord developer portal, " +
                    $"and that ClientId/secret are correct. Discord said: {detail}";
                _log.LogWarning("Discord OAuth: {Diagnostic}", diagnostic);
                return DiscordOAuthExchange.Fail(DiscordOAuthError.TokenExchangeFailed, diagnostic);
            }
            await using var ts = await tokenResp.Content.ReadAsStreamAsync(ct);
            using var tokenDoc = await JsonDocument.ParseAsync(ts, cancellationToken: ct);
            if (!tokenDoc.RootElement.TryGetProperty("access_token", out var atEl) || atEl.ValueKind != JsonValueKind.String)
            {
                const string diagnostic = "token response had no access_token field.";
                _log.LogWarning("Discord OAuth: {Diagnostic}", diagnostic);
                return DiscordOAuthExchange.Fail(DiscordOAuthError.TokenResponseInvalid, diagnostic);
            }
            accessToken = atEl.GetString()!;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _log.LogWarning(ex, "Discord OAuth: transport error during token exchange.");
            return DiscordOAuthExchange.Fail(DiscordOAuthError.Transport, $"transport error during token exchange: {ex.Message}");
        }

        // 2) Read the verified identity (users/@me with the user's bearer token).
        try
        {
            using var meReq = new HttpRequestMessage(HttpMethod.Get, Combine(opts.ApiBaseUrl, "users/@me"));
            meReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var meResp = await client.SendAsync(meReq, ct);
            if (!meResp.IsSuccessStatusCode)
            {
                var diagnostic = $"users/@me returned {(int)meResp.StatusCode}  -  the access token was rejected.";
                _log.LogWarning("Discord OAuth: {Diagnostic}", diagnostic);
                return DiscordOAuthExchange.Fail(DiscordOAuthError.IdentityLookupFailed, diagnostic);
            }
            await using var ms = await meResp.Content.ReadAsStreamAsync(ct);
            using var meDoc = await JsonDocument.ParseAsync(ms, cancellationToken: ct);
            var root = meDoc.RootElement;
            if (!root.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String)
            {
                const string diagnostic = "users/@me response had no id field.";
                _log.LogWarning("Discord OAuth: {Diagnostic}", diagnostic);
                return DiscordOAuthExchange.Fail(DiscordOAuthError.IdentityLookupFailed, diagnostic);
            }
            var username = root.TryGetProperty("username", out var uEl) && uEl.ValueKind == JsonValueKind.String
                ? uEl.GetString() : null;
            return DiscordOAuthExchange.Ok(new DiscordOAuthResult(accessToken, idEl.GetString()!, username));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _log.LogWarning(ex, "Discord OAuth: transport error reading users/@me.");
            return DiscordOAuthExchange.Fail(DiscordOAuthError.Transport, $"transport error reading users/@me: {ex.Message}");
        }
    }

    /// <summary>Read a (bounded) response body for diagnostics; never throws. Discord error bodies are not secret.</summary>
    private static async Task<string> SafeReadAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            return body.Length > 300 ? body[..300] : body;
        }
        catch { return "<unreadable>"; }
    }

    private static string Combine(string baseUrl, string relative) =>
        baseUrl.TrimEnd('/') + "/" + relative.TrimStart('/');
}
