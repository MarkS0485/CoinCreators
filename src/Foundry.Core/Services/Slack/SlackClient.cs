using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Foundry.Core.Services.Settings;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Slack;

/// <summary>
/// <see cref="ISlackClient"/> over a named <c>HttpClient</c> ("slack-api"). The token is read from the
/// environment at call time (never stored/logged) and sent as <c>Authorization: Bearer ...</c>. Every Slack
/// response is inspected for the <c>ok</c> field  -  a Slack logical error (e.g. <c>name_taken</c>,
/// <c>missing_scope</c>) returns HTTP 200, so status code alone is not enough.
/// </summary>
public sealed class SlackClient : ISlackClient
{
    /// <summary>The named <see cref="HttpClient"/> registered in <c>Program.cs</c> for Slack Web API calls.</summary>
    public const string HttpClientName = "slack-api";

    private readonly IHttpClientFactory _httpFactory;
    private readonly IOptionsMonitor<SlackOptions> _options;
    private readonly ISecretResolver _secrets;
    private readonly ILogger<SlackClient> _log;

    public SlackClient(
        IHttpClientFactory httpFactory,
        IOptionsMonitor<SlackOptions> options,
        ISecretResolver secrets,
        ILogger<SlackClient> log)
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
            return opts.Enabled && _secrets.Resolve("Slack:Token", opts.TokenEnvVar) is not null;
        }
    }

    public async Task<string?> EnsureChannelAsync(string name, bool autoCreate, CancellationToken ct)
    {
        var opts = _options.CurrentValue;
        if (!Ready(opts, out var token)) return null;
        var normalized = SanitizeChannelName(name);

        if (autoCreate)
        {
            var created = await CreateChannelAsync(opts, token, normalized, ct);
            if (created.Id is not null) return created.Id;
            // name_taken (or already_in_channel) means it exists  -  fall through to lookup. Any other error logs.
            if (created.Error is not null and not "name_taken" and not "already_in_channel")
                _log.LogWarning("Slack: conversations.create '{Name}' failed: {Error}", normalized, created.Error);
        }

        return await LookupChannelAsync(opts, token, normalized, ct);
    }

    public async Task<bool> PostMessageAsync(string channelId, string text, CancellationToken ct)
    {
        var opts = _options.CurrentValue;
        if (!Ready(opts, out var token)) return false;

        var body = new Dictionary<string, object> { ["channel"] = channelId, ["text"] = text };
        var (ok, error, _) = await PostJsonAsync(opts, token, "chat.postMessage", body, ct);
        if (!ok) _log.LogWarning("Slack: chat.postMessage to {Channel} failed: {Error}", channelId, error ?? "unknown");
        return ok;
    }

    // ---- internals ----

    private async Task<(string? Id, string? Error)> CreateChannelAsync(
        SlackOptions opts, string token, string name, CancellationToken ct)
    {
        var body = new Dictionary<string, object> { ["name"] = name, ["is_private"] = opts.PrivateChannels };
        var (ok, error, root) = await PostJsonAsync(opts, token, "conversations.create", body, ct);
        if (ok && root.TryGetProperty("channel", out var ch) && ch.TryGetProperty("id", out var id))
            return (id.GetString(), null);
        return (null, error);
    }

    private async Task<string?> LookupChannelAsync(SlackOptions opts, string token, string name, CancellationToken ct)
    {
        string? cursor = null;
        for (var page = 0; page < 20; page++) // hard cap so a huge workspace can't loop forever
        {
            var relative = "conversations.list?exclude_archived=true&limit=1000&types=public_channel,private_channel"
                + (string.IsNullOrEmpty(cursor) ? "" : $"&cursor={Uri.EscapeDataString(cursor)}");
            var (ok, error, root) = await GetAsync(opts, token, relative, ct);
            if (!ok)
            {
                _log.LogWarning("Slack: conversations.list failed while resolving '{Name}': {Error}", name, error ?? "unknown");
                return null;
            }

            if (root.TryGetProperty("channels", out var channels) && channels.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in channels.EnumerateArray())
                {
                    if (c.TryGetProperty("name", out var n) && string.Equals(n.GetString(), name, StringComparison.OrdinalIgnoreCase)
                        && c.TryGetProperty("id", out var id))
                        return id.GetString();
                }
            }

            cursor = root.TryGetProperty("response_metadata", out var meta)
                && meta.TryGetProperty("next_cursor", out var nc) ? nc.GetString() : null;
            if (string.IsNullOrEmpty(cursor)) break;
        }
        _log.LogWarning("Slack: channel '{Name}' not found (and not auto-created).", name);
        return null;
    }

    private bool Ready(SlackOptions opts, out string token)
    {
        token = string.Empty;
        if (!opts.Enabled) return false;
        if (!_secrets.TryResolve("Slack:Token", opts.TokenEnvVar, out var resolved, out var error))
        {
            _log.LogWarning("Slack: integration enabled but {Error}.", error);
            return false;
        }
        token = resolved.Trim();
        return true;
    }

    private async Task<(bool Ok, string? Error, JsonElement Root)> PostJsonAsync(
        SlackOptions opts, string token, string method, Dictionary<string, object> body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, Combine(opts.ApiBaseUrl, method));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        return await SendAndParseAsync(req, method, ct);
    }

    private async Task<(bool Ok, string? Error, JsonElement Root)> GetAsync(
        SlackOptions opts, string token, string relative, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Combine(opts.ApiBaseUrl, relative));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await SendAndParseAsync(req, relative, ct);
    }

    private async Task<(bool Ok, string? Error, JsonElement Root)> SendAndParseAsync(
        HttpRequestMessage req, string label, CancellationToken ct)
    {
        var client = _httpFactory.CreateClient(HttpClientName);
        try
        {
            using var resp = await client.SendAsync(req, ct);
            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            // Clone the root so it survives the using-dispose of the JsonDocument.
            var root = doc.RootElement.Clone();
            var ok = root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
            string? error = !ok && root.TryGetProperty("error", out var errEl) ? errEl.GetString() : null;
            return (ok, error, root);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _log.LogWarning(ex, "Slack: transport error calling {Label}.", label);
            return (false, "transport_error", default);
        }
        catch (JsonException ex)
        {
            _log.LogWarning(ex, "Slack: malformed response from {Label}.", label);
            return (false, "bad_response", default);
        }
    }

    private static string Combine(string baseUrl, string relative) =>
        baseUrl.TrimEnd('/') + "/" + relative.TrimStart('/');

    /// <summary>Slack channel names: lower-case, <=80 chars, no spaces/periods; hyphenate the rest.</summary>
    private static string SanitizeChannelName(string name)
    {
        var lowered = (name ?? string.Empty).Trim().ToLowerInvariant();
        var sb = new StringBuilder(lowered.Length);
        foreach (var c in lowered)
        {
            if (char.IsLetterOrDigit(c)) sb.Append(c);
            else if (c is '-' or '_') sb.Append(c);
            else if (char.IsWhiteSpace(c) || c == '.') sb.Append('-');
        }
        var result = sb.ToString().Trim('-');
        if (result.Length == 0) result = "channel";
        return result.Length > 80 ? result[..80] : result;
    }
}
