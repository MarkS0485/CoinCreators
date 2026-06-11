using System.Net.Http.Headers;
using System.Text.Json;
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
    private readonly ILogger<DiscordOAuthService> _log;

    public DiscordOAuthService(
        IHttpClientFactory httpFactory,
        IOptionsMonitor<DiscordOptions> options,
        ILogger<DiscordOAuthService> log)
    {
        _httpFactory = httpFactory;
        _options = options;
        _log = log;
    }

    public bool Enabled
    {
        get
        {
            var opts = _options.CurrentValue;
            return opts.Enabled
                && !string.IsNullOrWhiteSpace(opts.ClientId)
                && opts.ResolveClientSecret(out _) is not null;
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

    public async Task<DiscordOAuthResult?> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct)
    {
        var opts = _options.CurrentValue;
        var secret = opts.ResolveClientSecret(out var error);
        if (secret is null)
        {
            _log.LogWarning("Discord OAuth: {Error}.", error);
            return null;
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
                _log.LogWarning("Discord OAuth: token exchange failed ({Status}).", (int)tokenResp.StatusCode);
                return null;
            }
            await using var ts = await tokenResp.Content.ReadAsStreamAsync(ct);
            using var tokenDoc = await JsonDocument.ParseAsync(ts, cancellationToken: ct);
            if (!tokenDoc.RootElement.TryGetProperty("access_token", out var atEl) || atEl.ValueKind != JsonValueKind.String)
            {
                _log.LogWarning("Discord OAuth: token response had no access_token.");
                return null;
            }
            accessToken = atEl.GetString()!;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _log.LogWarning(ex, "Discord OAuth: transport error during token exchange.");
            return null;
        }

        // 2) Read the verified identity (users/@me with the user's bearer token).
        try
        {
            using var meReq = new HttpRequestMessage(HttpMethod.Get, Combine(opts.ApiBaseUrl, "users/@me"));
            meReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var meResp = await client.SendAsync(meReq, ct);
            if (!meResp.IsSuccessStatusCode)
            {
                _log.LogWarning("Discord OAuth: users/@me failed ({Status}).", (int)meResp.StatusCode);
                return null;
            }
            await using var ms = await meResp.Content.ReadAsStreamAsync(ct);
            using var meDoc = await JsonDocument.ParseAsync(ms, cancellationToken: ct);
            var root = meDoc.RootElement;
            if (!root.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String)
            {
                _log.LogWarning("Discord OAuth: users/@me response had no id.");
                return null;
            }
            var username = root.TryGetProperty("username", out var uEl) && uEl.ValueKind == JsonValueKind.String
                ? uEl.GetString() : null;
            return new DiscordOAuthResult(accessToken, idEl.GetString()!, username);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _log.LogWarning(ex, "Discord OAuth: transport error reading users/@me.");
            return null;
        }
    }

    private static string Combine(string baseUrl, string relative) =>
        baseUrl.TrimEnd('/') + "/" + relative.TrimStart('/');
}
