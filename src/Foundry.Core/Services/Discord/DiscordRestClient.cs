using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Foundry.Core.Services.Settings;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Discord;

/// <summary>
/// <see cref="IDiscordClient"/> over a named <c>HttpClient</c> ("discord-api") and raw System.Text.Json.
/// The bot token is read from the environment at call time (never stored/logged) and sent as
/// <c>Authorization: Bot …</c>. Discord rate limits (HTTP 429) are honoured with a single bounded wait on
/// the returned <c>retry_after</c>, then one retry — there is no tight retry loop (the single-reader
/// notification writer already serialises calls, keeping us well under the per-route buckets).
/// </summary>
public sealed class DiscordRestClient : IDiscordClient
{
    /// <summary>The named <see cref="HttpClient"/> registered in <c>Program.cs</c> for Discord REST calls.</summary>
    public const string HttpClientName = "discord-api";

    // Discord permission bitfield (sent as decimal strings). VIEW_CHANNEL is what makes a channel
    // visible/hidden; the order/dev roles also get read-history + send so members can talk in the channel.
    private const long ViewChannel        = 1L << 10; // 1024
    private const long SendMessages       = 1L << 11; // 2048
    private const long ReadMessageHistory = 1L << 16; // 65536
    private static readonly string RoleAllow = (ViewChannel | SendMessages | ReadMessageHistory).ToString();
    private static readonly string ViewDeny  = ViewChannel.ToString();

    private const int OverwriteTypeRole   = 0;
    private const int OverwriteTypeMember = 1;
    private const int ChannelTypeText     = 0;
    private const int MaxMessageLength    = 2000;

    private static readonly TimeSpan MaxRetryWait = TimeSpan.FromSeconds(5);

    private readonly IHttpClientFactory _httpFactory;
    private readonly IOptionsMonitor<DiscordOptions> _options;
    private readonly ISecretResolver _secrets;
    private readonly ILogger<DiscordRestClient> _log;

    public DiscordRestClient(
        IHttpClientFactory httpFactory,
        IOptionsMonitor<DiscordOptions> options,
        ISecretResolver secrets,
        ILogger<DiscordRestClient> log)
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
            return opts.Enabled && _secrets.Resolve("Discord:BotToken", opts.BotTokenEnvVar) is not null;
        }
    }

    public async Task<string?> CreateRoleAsync(string roleName, CancellationToken ct)
    {
        var opts = _options.CurrentValue;
        if (!Ready(opts, out var token)) return null;
        if (string.IsNullOrWhiteSpace(opts.GuildId))
        {
            _log.LogWarning("Discord: cannot create role — no GuildId configured.");
            return null;
        }

        // permissions "0": the role grants NO guild-wide powers; access is granted per-channel via the
        // channel overwrite for this role. Not hoisted / not mentionable keeps the member list tidy.
        var body = new Dictionary<string, object>
        {
            ["name"] = SanitizeRoleName(roleName),
            ["permissions"] = "0",
            ["mentionable"] = false,
            ["hoist"] = false,
        };

        using var resp = await SendAsync(opts, token, HttpMethod.Post, $"guilds/{opts.GuildId}/roles", body, ct);
        if (resp is null || !resp.IsSuccessStatusCode)
        {
            await LogFailureAsync("create role", resp, ct);
            return null;
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        if (doc.RootElement.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
            return idEl.GetString();

        _log.LogWarning("Discord: role created but response had no id.");
        return null;
    }

    public async Task<string?> EnsureRoleAsync(string roleName, CancellationToken ct)
    {
        var opts = _options.CurrentValue;
        if (!Ready(opts, out var token)) return null;
        if (string.IsNullOrWhiteSpace(opts.GuildId))
        {
            _log.LogWarning("Discord: cannot ensure role — no GuildId configured.");
            return null;
        }

        var wanted = SanitizeRoleName(roleName);

        // Find existing (idempotent across restarts): list the guild's roles and match by name.
        using (var list = await SendAsync(opts, token, HttpMethod.Get, $"guilds/{opts.GuildId}/roles", body: null, ct))
        {
            if (list is not null && list.IsSuccessStatusCode)
            {
                await using var stream = await list.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var role in doc.RootElement.EnumerateArray())
                    {
                        if (role.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                            && string.Equals(n.GetString(), wanted, StringComparison.OrdinalIgnoreCase)
                            && role.TryGetProperty("id", out var existingId) && existingId.ValueKind == JsonValueKind.String)
                        {
                            return existingId.GetString();
                        }
                    }
                }
            }
            else
            {
                await LogFailureAsync("list guild roles", list, ct);
            }
        }

        // Not found — create it.
        return await CreateRoleAsync(wanted, ct);
    }

    public async Task<string?> CreateCoinChannelAsync(string channelName, string? orderRoleId, CancellationToken ct)
    {
        var opts = _options.CurrentValue;
        if (!Ready(opts, out var token)) return null;
        if (string.IsNullOrWhiteSpace(opts.GuildId))
        {
            _log.LogWarning("Discord: cannot create channel — no GuildId configured.");
            return null;
        }

        // Born private: deny VIEW to @everyone (role id == guild id); allow the ORDER ROLE (members of it
        // see/use the channel); allow the standing CoinCreatorsDev role so staff see every order channel; and
        // allow the optional legacy StaffRoleId if one is still configured. NO per-user overwrite: access is
        // membership in the order role. The overwrites go in the create call so the channel is never public.
        var overwrites = new List<Dictionary<string, object>>
        {
            new() { ["id"] = opts.GuildId, ["type"] = OverwriteTypeRole, ["deny"] = ViewDeny },
        };
        if (!string.IsNullOrWhiteSpace(orderRoleId))
            overwrites.Add(new() { ["id"] = orderRoleId!, ["type"] = OverwriteTypeRole, ["allow"] = RoleAllow });

        // Resolve-or-create the CoinCreatorsDev role and add it so devs/support see all order channels.
        var devRoleId = await EnsureRoleAsync(opts.DevRoleName, ct);
        if (!string.IsNullOrWhiteSpace(devRoleId))
            overwrites.Add(new() { ["id"] = devRoleId!, ["type"] = OverwriteTypeRole, ["allow"] = RoleAllow });

        if (!string.IsNullOrWhiteSpace(opts.StaffRoleId))
            overwrites.Add(new() { ["id"] = opts.StaffRoleId!, ["type"] = OverwriteTypeRole, ["allow"] = RoleAllow });

        var body = new Dictionary<string, object>
        {
            ["name"] = SanitizeChannelName(channelName),
            ["type"] = ChannelTypeText,
            ["permission_overwrites"] = overwrites,
        };
        if (!string.IsNullOrWhiteSpace(opts.CategoryId))
            body["parent_id"] = opts.CategoryId!;

        using var resp = await SendAsync(opts, token, HttpMethod.Post, $"guilds/{opts.GuildId}/channels", body, ct);
        if (resp is null || !resp.IsSuccessStatusCode)
        {
            await LogFailureAsync("create channel", resp, ct);
            return null;
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        if (doc.RootElement.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
            return idEl.GetString();

        _log.LogWarning("Discord: channel created but response had no id.");
        return null;
    }

    public async Task<string?> EnsureStandingChannelAsync(string channelName, CancellationToken ct)
    {
        var opts = _options.CurrentValue;
        if (!Ready(opts, out var token)) return null;
        if (string.IsNullOrWhiteSpace(opts.GuildId))
        {
            _log.LogWarning("Discord: cannot ensure standing channel — no GuildId configured.");
            return null;
        }

        var wanted = SanitizeChannelName(channelName);

        // Find existing (idempotent across restarts): list the guild's channels and match name + text type.
        using (var list = await SendAsync(opts, token, HttpMethod.Get, $"guilds/{opts.GuildId}/channels", body: null, ct))
        {
            if (list is not null && list.IsSuccessStatusCode)
            {
                await using var stream = await list.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var ch in doc.RootElement.EnumerateArray())
                    {
                        if (ch.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.Number && t.GetInt32() != ChannelTypeText)
                            continue;
                        if (ch.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                            && string.Equals(n.GetString(), wanted, StringComparison.OrdinalIgnoreCase)
                            && ch.TryGetProperty("id", out var existingId) && existingId.ValueKind == JsonValueKind.String)
                        {
                            return existingId.GetString();
                        }
                    }
                }
            }
            else
            {
                await LogFailureAsync("list guild channels", list, ct);
            }
        }

        // Create it: hidden from @everyone, visible to the staff role if one is configured.
        var overwrites = new List<Dictionary<string, object>>
        {
            new() { ["id"] = opts.GuildId, ["type"] = OverwriteTypeRole, ["deny"] = ViewDeny },
        };
        if (!string.IsNullOrWhiteSpace(opts.StaffRoleId))
            overwrites.Add(new() { ["id"] = opts.StaffRoleId!, ["type"] = OverwriteTypeRole, ["allow"] = RoleAllow });

        var body = new Dictionary<string, object>
        {
            ["name"] = wanted,
            ["type"] = ChannelTypeText,
            ["permission_overwrites"] = overwrites,
        };
        var parent = string.IsNullOrWhiteSpace(opts.OpsCategoryId) ? opts.CategoryId : opts.OpsCategoryId;
        if (!string.IsNullOrWhiteSpace(parent))
            body["parent_id"] = parent!;

        using var resp = await SendAsync(opts, token, HttpMethod.Post, $"guilds/{opts.GuildId}/channels", body, ct);
        if (resp is null || !resp.IsSuccessStatusCode)
        {
            await LogFailureAsync("ensure standing channel", resp, ct);
            return null;
        }

        await using var createStream = await resp.Content.ReadAsStreamAsync(ct);
        using var created = await JsonDocument.ParseAsync(createStream, cancellationToken: ct);
        if (created.RootElement.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
            return idEl.GetString();

        _log.LogWarning("Discord: standing channel created but response had no id.");
        return null;
    }

    public async Task<bool> AddMemberRoleAsync(string discordUserId, string roleId, CancellationToken ct)
    {
        var opts = _options.CurrentValue;
        if (!Ready(opts, out var token)) return false;
        if (string.IsNullOrWhiteSpace(opts.GuildId) || string.IsNullOrWhiteSpace(roleId)) return false;

        // PUT with no body: idempotent — Discord returns 204 whether it just added the role or the member
        // already had it. The member must already be in the guild (the OAuth guilds.join handles that).
        using var resp = await SendAsync(opts, token, HttpMethod.Put,
            $"guilds/{opts.GuildId}/members/{discordUserId}/roles/{roleId}", body: null, ct);
        if (resp is null || !(resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.NoContent))
        {
            await LogFailureAsync("assign member role", resp, ct);
            return false;
        }
        return true;
    }

    public async Task<bool> RemoveMemberRoleAsync(string discordUserId, string roleId, CancellationToken ct)
    {
        var opts = _options.CurrentValue;
        if (!Ready(opts, out var token)) return false;
        if (string.IsNullOrWhiteSpace(opts.GuildId) || string.IsNullOrWhiteSpace(roleId)) return false;

        using var resp = await SendAsync(opts, token, HttpMethod.Delete,
            $"guilds/{opts.GuildId}/members/{discordUserId}/roles/{roleId}", body: null, ct);
        // 204 (removed) and 404 (member gone / role not held) are both acceptable outcomes for a revoke.
        if (resp is null || !(resp.IsSuccessStatusCode || resp.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound))
        {
            await LogFailureAsync("remove member role", resp, ct);
            return false;
        }
        return true;
    }

    public async Task<string?> CreatePermanentInviteAsync(string channelId, CancellationToken ct)
    {
        var opts = _options.CurrentValue;
        if (!Ready(opts, out var token)) return null;
        if (string.IsNullOrWhiteSpace(channelId)) return null;

        // Permanent + unlimited: max_age 0 (never expires), max_uses 0 (unlimited), not temporary (joiners stay).
        var body = new Dictionary<string, object>
        {
            ["max_age"] = 0,
            ["max_uses"] = 0,
            ["temporary"] = false,
        };

        using var resp = await SendAsync(opts, token, HttpMethod.Post, $"channels/{channelId}/invites", body, ct);
        if (resp is null || !resp.IsSuccessStatusCode)
        {
            await LogFailureAsync("create permanent invite", resp, ct);
            return null;
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        if (doc.RootElement.TryGetProperty("code", out var codeEl) && codeEl.ValueKind == JsonValueKind.String)
        {
            var code = codeEl.GetString();
            return string.IsNullOrWhiteSpace(code) ? null : $"https://discord.gg/{code}";
        }

        _log.LogWarning("Discord: invite created but response had no code.");
        return null;
    }

    public async Task<bool> PostMessageAsync(string channelId, string content, CancellationToken ct)
    {
        var opts = _options.CurrentValue;
        if (!Ready(opts, out var token)) return false;

        var text = string.IsNullOrEmpty(content) ? " "
            : content.Length > MaxMessageLength ? content[..MaxMessageLength] : content;
        var body = new Dictionary<string, object> { ["content"] = text };

        using var resp = await SendAsync(opts, token, HttpMethod.Post, $"channels/{channelId}/messages", body, ct);
        if (resp is null || !resp.IsSuccessStatusCode)
        {
            await LogFailureAsync("post message", resp, ct);
            return false;
        }
        return true;
    }

    public async Task<bool> AddGuildMemberAsync(string discordUserId, string oauthAccessToken, CancellationToken ct)
    {
        var opts = _options.CurrentValue;
        if (!Ready(opts, out var token)) return false;
        if (string.IsNullOrWhiteSpace(opts.GuildId)) return false;

        var body = new Dictionary<string, object> { ["access_token"] = oauthAccessToken };
        using var resp = await SendAsync(opts, token, HttpMethod.Put,
            $"guilds/{opts.GuildId}/members/{discordUserId}", body, ct);

        // 201 Created (added) and 204 No Content (already a member) are both success.
        if (resp is not null && (resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.NoContent))
            return true;

        await LogFailureAsync("add guild member", resp, ct);
        return false;
    }

    // ---- transport ----

    private bool Ready(DiscordOptions opts, out string token)
    {
        token = string.Empty;
        if (!opts.Enabled) return false;
        if (!_secrets.TryResolve("Discord:BotToken", opts.BotTokenEnvVar, out var resolved, out var error))
        {
            _log.LogWarning("Discord: integration enabled but {Error}.", error);
            return false;
        }
        token = resolved.Trim();
        return true;
    }

    /// <summary>Send a request with the bot auth header and a single bounded 429 retry. Null on transport error.</summary>
    private async Task<HttpResponseMessage?> SendAsync(
        DiscordOptions opts, string token, HttpMethod method, string relative,
        Dictionary<string, object>? body, CancellationToken ct)
    {
        var url = Combine(opts.ApiBaseUrl, relative);
        var client = _httpFactory.CreateClient(HttpClientName);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var req = new HttpRequestMessage(method, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bot", token);
            if (body is not null)
            {
                var json = JsonSerializer.Serialize(body);
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }

            HttpResponseMessage resp;
            try
            {
                resp = await client.SendAsync(req, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                _log.LogWarning(ex, "Discord: transport error calling {Method} {Relative}.", method, relative);
                return null;
            }

            if (resp.StatusCode == HttpStatusCode.TooManyRequests && attempt == 0)
            {
                var wait = ResolveRetryAfter(resp);
                resp.Dispose();
                _log.LogWarning("Discord: rate limited on {Relative}; waiting {Seconds:0.##}s then retrying once.",
                    relative, wait.TotalSeconds);
                try { await Task.Delay(wait, ct); } catch (OperationCanceledException) { return null; }
                continue;
            }

            return resp;
        }
        return null;
    }

    private static TimeSpan ResolveRetryAfter(HttpResponseMessage resp)
    {
        // Prefer the Retry-After header; Discord also returns retry_after (seconds) in the JSON body, but the
        // header is sufficient and avoids buffering the body. Clamp so a bad value can't stall the writer.
        if (resp.Headers.RetryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
            return delta < MaxRetryWait ? delta : MaxRetryWait;
        return TimeSpan.FromSeconds(1);
    }

    private async Task LogFailureAsync(string action, HttpResponseMessage? resp, CancellationToken ct)
    {
        if (resp is null)
        {
            _log.LogWarning("Discord: {Action} failed (no response).", action);
            return;
        }
        string detail;
        try { detail = await resp.Content.ReadAsStringAsync(ct); }
        catch { detail = "<unreadable>"; }
        if (detail.Length > 500) detail = detail[..500];
        _log.LogWarning("Discord: {Action} failed ({Status}): {Detail}", action, (int)resp.StatusCode, detail);
    }

    private static string Combine(string baseUrl, string relative) =>
        baseUrl.TrimEnd('/') + "/" + relative.TrimStart('/');

    /// <summary>
    /// Discord channel names must be lower-case, ≤100 chars, with no spaces (they get hyphenated). Normalise
    /// defensively even though callers already slugify, so a stray value can never 400 the create call.
    /// </summary>
    private static string SanitizeChannelName(string name)
    {
        var lowered = (name ?? string.Empty).Trim().ToLowerInvariant();
        var sb = new StringBuilder(lowered.Length);
        foreach (var c in lowered)
        {
            if (char.IsLetterOrDigit(c)) sb.Append(c);
            else if (c is '-' or '_') sb.Append(c);
            else if (char.IsWhiteSpace(c)) sb.Append('-');
        }
        var result = sb.ToString().Trim('-');
        if (result.Length == 0) result = "coin";
        return result.Length > 100 ? result[..100] : result;
    }

    /// <summary>
    /// Discord role names allow spaces/mixed case but are capped at 100 chars. Trim + clamp defensively so a
    /// stray long value can never 400 the create call. (Unlike channel names, roles aren't slugified.)
    /// </summary>
    private static string SanitizeRoleName(string name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0) trimmed = "order";
        return trimmed.Length > 100 ? trimmed[..100] : trimmed;
    }
}
