using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Forge.Agent;

/// <summary>
/// The box-side Slack alert sink for the build agent. It surfaces both <b>failures</b> (generation, build,
/// regtest-genesis) and <b>successes</b> (coin generated, daemon built, regtest genesis accepted) plus the
/// infra signals only the box can see  -  a portal that is unreachable, a bad startup configuration, and a
/// job that fails/times out locally.
///
/// Messages are routed by <see cref="SlackChannelKind"/> to the SAME channels Foundry.Core's notifier uses
/// (<c>forge-errors</c> / <c>stack-errors</c> / <c>systems-monitor</c> / <c>server-messages</c>), so the
/// agent's box-side posts sit alongside the portal's forwards. All agent posts are prefixed
/// <c>[forge-agent ...]</c> to distinguish them from the portal's <c>[portal]</c> forwards.
///
/// BCL-only (no DI, no packages), off by default. Two transports, chosen by environment:
/// <list type="bullet">
/// <item><b>Web API token</b> (preferred, matches Foundry)  -  <c>FORGE_SLACK_TOKEN</c> holds a
///   <c>xoxb-</c>/<c>xoxp-</c> token; the sink resolves each channel name to an id once on startup and posts
///   via <c>chat.postMessage</c>, so per-concern routing actually lands in the right channel.</item>
/// <item><b>Incoming webhook</b> (legacy fallback)  -  <c>FORGE_SLACK_WEBHOOK_URL</c> holds a single
///   incoming-webhook URL. A webhook is bound to ONE channel, so every kind collapses to that one channel
///   (the per-kind prefix still tells ops which concern it was).</item>
/// </list>
/// With neither set every call is a no-op (no HTTP). All sends are best-effort  -  a Slack hiccup never
/// affects the agent. See <c>Trust/README.md</c> for the full list of <c>FORGE_SLACK_*</c> settings.
/// </summary>
[SuppressMessage("Reliability", "CA1001",
    Justification = "_initLock is a SemaphoreSlim used only as an async init-serialization gate; its " +
        "AvailableWaitHandle is never accessed, so it holds no unmanaged resource and needs no disposal. " +
        "The sink is a long-lived process-singleton (one per agent), so making it IDisposable buys nothing. " +
        "Mirrors the same suppression on PortalConnection's _sendLock.")]
public sealed class SlackSink
{
    /// <summary>Env var holding a Slack Web API token (<c>xoxb-</c>/<c>xoxp-</c>). Preferred transport; enables per-channel routing.</summary>
    public const string TokenEnvVar = "FORGE_SLACK_TOKEN";

    /// <summary>Env var holding a single Slack incoming-webhook URL. Legacy fallback; collapses every channel to one.</summary>
    public const string WebhookEnvVar = "FORGE_SLACK_WEBHOOK_URL";

    /// <summary>Env var overriding the Slack Web API base (trailing-slash tolerant). For tests only.</summary>
    public const string ApiBaseEnvVar = "FORGE_SLACK_API_BASE";

    /// <summary>Env var: when set truthy, the sink auto-creates any missing channel (conversations.create). Default off  -  Foundry owns creation.</summary>
    public const string AutoCreateEnvVar = "FORGE_SLACK_AUTOCREATE";

    private const string DefaultApiBase = "https://slack.com/api/";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    private readonly string _agentId;
    private readonly SlackChannels _channels;
    private readonly string? _token;
    private readonly string? _webhook;
    private readonly string _apiBase;
    private readonly bool _autoCreate;
    private readonly Func<string, string, string?, CancellationToken, Task<bool>>? _postOverride;

    private readonly ConcurrentDictionary<SlackChannelKind, string> _channelIds = new();
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    /// <summary>Creates the sink for <paramref name="agentId"/>, reading transport + channel config from the environment.</summary>
    public SlackSink(string agentId)
        : this(agentId, SlackChannels.FromEnvironment(), postOverride: null)
    {
    }

    /// <summary>
    /// Full constructor. <paramref name="channels"/> supplies the channel names; <paramref name="postOverride"/>,
    /// when non-null, replaces the real Slack HTTP with a (channel-name, text, threadTs?, ct) -> ok delegate so
    /// tests can assert routing without a network. With an override the sink is considered enabled and skips the
    /// token/webhook transport entirely.
    /// </summary>
    public SlackSink(
        string agentId,
        SlackChannels channels,
        Func<string, string, string?, CancellationToken, Task<bool>>? postOverride)
    {
        _agentId = !string.IsNullOrWhiteSpace(agentId) ? agentId : throw new ArgumentNullException(nameof(agentId));
        _channels = channels ?? throw new ArgumentNullException(nameof(channels));
        _postOverride = postOverride;

        _token = Clean(Environment.GetEnvironmentVariable(TokenEnvVar));
        _webhook = Clean(Environment.GetEnvironmentVariable(WebhookEnvVar));
        string? apiBase = Clean(Environment.GetEnvironmentVariable(ApiBaseEnvVar));
        _apiBase = (apiBase ?? DefaultApiBase).TrimEnd('/') + "/";
        _autoCreate = IsTruthy(Environment.GetEnvironmentVariable(AutoCreateEnvVar));
    }

    /// <summary>True when a transport is configured  -  i.e. reports will do real work.</summary>
    public bool Enabled => _postOverride is not null || _token is not null || _webhook is not null;

    /// <summary>True when the per-channel Web API token transport is in use (the only one that routes per concern).</summary>
    public bool UsesWebApi => _postOverride is not null || _token is not null;

    /// <summary>
    /// Resolves/validates every configured channel up front and reports the outcome LOUDLY to the console, so a
    /// missing channel or credential is obvious at boot rather than a silent drop later. No-op when the sink is
    /// disabled or uses the single-channel webhook (which needs no resolution). Best-effort: a Slack hiccup here
    /// never stops the agent.
    /// </summary>
    public async Task<SlackInitResult> InitializeAsync(CancellationToken ct = default)
    {
        if (!Enabled)
        {
            Console.Error.WriteLine(
                $"forge-agent: Slack disabled  -  set {TokenEnvVar} (xoxb-... token, per-channel routing) or " +
                $"{WebhookEnvVar} (single-channel webhook) to enable ops alerts.");
            return SlackInitResult.Disabled;
        }

        if (!UsesWebApi)
        {
            // Webhook transport: one channel, nothing to resolve. State it clearly so ops know routing is collapsed.
            Console.WriteLine(
                $"forge-agent: Slack enabled via webhook ({WebhookEnvVar})  -  all concerns post to the webhook's " +
                "single channel; set " + TokenEnvVar + " for per-channel (forge/systems/server) routing.");
            return new SlackInitResult(Enabled: true, UsesWebApi: false, Resolved: 0, Total: 0, Missing: []);
        }

        await _initLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_initialized)
            {
                return new SlackInitResult(true, true, _channelIds.Count, _channels.Routes().Count(), MissingNames());
            }

            var routes = _channels.Routes().ToList();
            var missing = new List<string>();
            foreach (var (kind, name) in routes)
            {
                string? id = await ResolveChannelAsync(name, ct).ConfigureAwait(false);
                if (id is not null)
                {
                    _channelIds[kind] = id;
                }
                else
                {
                    missing.Add(name);
                }
            }

            _initialized = true;
            int resolved = _channelIds.Count;
            if (missing.Count == 0)
            {
                Console.WriteLine($"forge-agent: Slack initialized  -  {resolved}/{routes.Count} channels resolved ({string.Join(", ", routes.Select(r => r.Name))}).");
            }
            else
            {
                // Loud, non-fatal: name the channels that did not resolve so the operator can create them /
                // grant the bot scope. Posts to a missing channel are dropped (and warned) until then.
                Console.Error.WriteLine(
                    $"forge-agent: Slack initialized with MISSING channels  -  {resolved}/{routes.Count} resolved; " +
                    $"could not resolve: {string.Join(", ", missing)}. Create them in the workspace (or grant the " +
                    $"bot channels:read / channels:manage, or set {AutoCreateEnvVar}=1). Alerts to those concerns will be dropped.");
            }

            return new SlackInitResult(true, true, resolved, routes.Count, missing);
        }
        finally
        {
            _ = _initLock.Release();
        }
    }

    // ---- structured event API (errors + successes) -------------------------------------------------

    /// <summary>Generation (recipe -> source) failed. Routes the diagnostics to the forge-errors channel.</summary>
    public void GenerationFailed(string jobId, string coin, string diagnostics) =>
        Report(SlackChannelKind.Forge, $":x: generation FAILED  -  {coin} (job {jobId}): {Trim(diagnostics)}");

    /// <summary>Coin source generated successfully. Routes a success line to the server firehose.</summary>
    public void Generated(string jobId, string coin, int fileCount) =>
        Report(SlackChannelKind.Server, $":white_check_mark: generated *{coin}*  -  {fileCount} files (job {jobId}).");

    /// <summary>The compile/build hook failed. Routes the exit code + diagnostics to the forge-errors channel.</summary>
    public void BuildFailed(string jobId, string coin, int exitCode, string diagnostics) =>
        Report(SlackChannelKind.Forge, $":x: build FAILED  -  {coin} (job {jobId}, exit {exitCode}): {Trim(diagnostics)}");

    /// <summary>The daemon built successfully. Routes a success line to the server firehose.</summary>
    public void Built(string jobId, string coin) =>
        Report(SlackChannelKind.Server, $":white_check_mark: built daemon for *{coin}* (job {jobId}).");

    /// <summary>Regtest genesis mining/acceptance failed. Routes to the forge-errors channel.</summary>
    public void RegtestFailed(string jobId, string coin, string diagnostics) =>
        Report(SlackChannelKind.Forge, $":x: regtest genesis FAILED  -  {coin} (job {jobId}): {Trim(diagnostics)}");

    /// <summary>Regtest genesis accepted by the freshly-built daemon. Routes a success line to the server firehose.</summary>
    public void RegtestAccepted(string jobId, string coin, string? genesisHash) =>
        Report(SlackChannelKind.Server, genesisHash is null
            ? $":white_check_mark: regtest genesis accepted  -  *{coin}* (job {jobId})."
            : $":white_check_mark: regtest genesis accepted  -  *{coin}* (job {jobId}); genesis `{Trim(genesisHash, 80)}`.");

    /// <summary>A job ended in a non-success terminal state (covers verbs without a more specific event). forge-errors.</summary>
    public void JobFailed(string jobId, string verb, string status, int exitCode, string? message) =>
        Report(SlackChannelKind.Forge, $":x: job {jobId} ({verb}) ended *{status}* (exit {exitCode}): {Trim(message ?? "(no message)")}");

    /// <summary>A startup-config abort (bad/missing env): the agent will exit before connecting. systems-monitor.</summary>
    public Task StartupAbortedAsync(string reason, CancellationToken ct = default) =>
        ReportAsync(SlackChannelKind.Systems, $":warning: startup aborted  -  {Trim(reason)}", ct);

    /// <summary>The portal is unreachable (so it cannot forward this itself). systems-monitor.</summary>
    public Task PortalUnreachableAsync(string detail, CancellationToken ct = default) =>
        ReportAsync(SlackChannelKind.Systems, $":warning: portal unreachable  -  {Trim(detail)}", ct);

    /// <summary>The agent has connected and is serving. A boot banner to the server firehose.</summary>
    public Task BootBannerAsync(string detail, CancellationToken ct = default) =>
        ReportAsync(SlackChannelKind.Server, $":robot_face: agent online  -  {Trim(detail)}", ct);

    // ---- transport ---------------------------------------------------------------------------------

    /// <summary>Post a best-effort message to a concern channel. No-op (no HTTP) when unconfigured.</summary>
    public async Task ReportAsync(SlackChannelKind kind, string text, CancellationToken ct = default)
    {
        if (!Enabled)
        {
            return;
        }

        string body = $"[forge-agent {_agentId}] {text}";
        try
        {
            if (_postOverride is not null)
            {
                _ = await _postOverride(_channels.NameFor(kind), body, null, ct).ConfigureAwait(false);
                return;
            }

            if (_token is not null)
            {
                await PostViaApiAsync(kind, body, ct).ConfigureAwait(false);
                return;
            }

            await PostViaWebhookAsync(body, ct).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort: an ops alert failing must never affect the agent.
        }
    }

    /// <summary>Fire-and-forget variant for hot paths (job failures) where awaiting Slack would be wrong.</summary>
    public void Report(SlackChannelKind kind, string text) => _ = ReportAsync(kind, text);

    // ---- back-compat shims (legacy single-arg API used by older call sites) -----------------------

    /// <summary>Back-compat: post to the systems channel (the old default concern for box-side infra alerts).</summary>
    public Task ReportAsync(string text) => ReportAsync(SlackChannelKind.Systems, text);

    /// <summary>Back-compat fire-and-forget to the forge-errors channel (old default for job failures).</summary>
    public void Report(string text) => Report(SlackChannelKind.Forge, text);

    private async Task PostViaApiAsync(SlackChannelKind kind, string text, CancellationToken ct)
    {
        if (!_channelIds.TryGetValue(kind, out string? channelId))
        {
            // Lazily resolve a channel that wasn't resolved at init (or was added since) so a late post still lands.
            channelId = await ResolveChannelAsync(_channels.NameFor(kind), ct).ConfigureAwait(false);
            if (channelId is null)
            {
                return; // already warned by ResolveChannelAsync / InitializeAsync
            }

            _channelIds[kind] = channelId;
        }

        var payload = new Dictionary<string, object> { ["channel"] = channelId, ["text"] = text };
        _ = await SlackApiPostAsync("chat.postMessage", payload, ct).ConfigureAwait(false);
    }

    private async Task PostViaWebhookAsync(string text, CancellationToken ct)
    {
        string payload = JsonSerializer.Serialize(new { text });
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var resp = await Http.PostAsync(_webhook, content, ct).ConfigureAwait(false);
    }

    /// <summary>Resolves a channel NAME to its id (optionally creating it), or null with a warning logged.</summary>
    private async Task<string?> ResolveChannelAsync(string name, CancellationToken ct)
    {
        string normalized = SanitizeChannelName(name);

        if (_autoCreate)
        {
            var create = new Dictionary<string, object> { ["name"] = normalized };
            (bool ok, string? error, JsonElement root) = await SlackApiPostAsync("conversations.create", create, ct).ConfigureAwait(false);
            if (ok && root.TryGetProperty("channel", out var ch) && ch.TryGetProperty("id", out var cid))
            {
                return cid.GetString();
            }

            if (error is not null and not "name_taken" and not "already_in_channel")
            {
                Console.Error.WriteLine($"forge-agent: Slack conversations.create '{normalized}' failed: {error}");
            }
            // name_taken => it exists; fall through to lookup.
        }

        return await LookupChannelAsync(normalized, ct).ConfigureAwait(false);
    }

    private async Task<string?> LookupChannelAsync(string name, CancellationToken ct)
    {
        string? cursor = null;
        for (int page = 0; page < 20; page++) // hard cap so a huge workspace can't loop forever
        {
            string relative = "conversations.list?exclude_archived=true&limit=1000&types=public_channel,private_channel"
                + (string.IsNullOrEmpty(cursor) ? "" : $"&cursor={Uri.EscapeDataString(cursor)}");
            (bool ok, string? error, JsonElement root) = await SlackApiGetAsync(relative, ct).ConfigureAwait(false);
            if (!ok)
            {
                Console.Error.WriteLine($"forge-agent: Slack conversations.list failed resolving '{name}': {error ?? "unknown"}");
                return null;
            }

            if (root.TryGetProperty("channels", out var channels) && channels.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in channels.EnumerateArray())
                {
                    if (c.TryGetProperty("name", out var n)
                        && string.Equals(n.GetString(), name, StringComparison.OrdinalIgnoreCase)
                        && c.TryGetProperty("id", out var id))
                    {
                        return id.GetString();
                    }
                }
            }

            cursor = root.TryGetProperty("response_metadata", out var meta)
                && meta.TryGetProperty("next_cursor", out var nc) ? nc.GetString() : null;
            if (string.IsNullOrEmpty(cursor))
            {
                break;
            }
        }

        Console.Error.WriteLine($"forge-agent: Slack channel '{name}' not found (not created  -  set {AutoCreateEnvVar}=1 or create it in the workspace).");
        return null;
    }

    private async Task<(bool Ok, string? Error, JsonElement Root)> SlackApiPostAsync(
        string method, Dictionary<string, object> body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, _apiBase + method);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        return await SendAndParseAsync(req, ct).ConfigureAwait(false);
    }

    private async Task<(bool Ok, string? Error, JsonElement Root)> SlackApiGetAsync(string relative, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, _apiBase + relative);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        return await SendAndParseAsync(req, ct).ConfigureAwait(false);
    }

    private static async Task<(bool Ok, string? Error, JsonElement Root)> SendAndParseAsync(
        HttpRequestMessage req, CancellationToken ct)
    {
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement.Clone(); // survive the using-dispose
        bool ok = root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
        string? error = !ok && root.TryGetProperty("error", out var errEl) ? errEl.GetString() : null;
        return (ok, error, root);
    }

    private IReadOnlyList<string> MissingNames() =>
        [.. _channels.Routes().Where(r => !_channelIds.ContainsKey(r.Kind)).Select(r => r.Name)];

    private static string? Clean(string? raw) => string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();

    private static bool IsTruthy(string? v) =>
        v is not null && (v.Equals("1", StringComparison.Ordinal)
            || v.Equals("true", StringComparison.OrdinalIgnoreCase)
            || v.Equals("yes", StringComparison.OrdinalIgnoreCase));

    private static string Trim(string s, int max = 600) =>
        s.Length <= max ? s : string.Concat(s.AsSpan(0, max), " ...");

    /// <summary>Slack channel names: lower-case, <=80 chars, no spaces/periods; hyphenate the rest. Mirrors Foundry.</summary>
    private static string SanitizeChannelName(string name)
    {
        string lowered = (name ?? string.Empty).Trim().ToLowerInvariant();
        var sb = new StringBuilder(lowered.Length);
        foreach (char c in lowered)
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_')
            {
                sb.Append(c);
            }
            else if (char.IsWhiteSpace(c) || c == '.')
            {
                sb.Append('-');
            }
        }

        string result = sb.ToString().Trim('-');
        if (result.Length == 0)
        {
            result = "channel";
        }

        return result.Length > 80 ? result[..80] : result;
    }
}

/// <summary>The outcome of <see cref="SlackSink.InitializeAsync"/>: whether Slack is on, the transport, and which channels resolved.</summary>
public sealed record SlackInitResult(
    bool Enabled, bool UsesWebApi, int Resolved, int Total, IReadOnlyList<string> Missing)
{
    /// <summary>A disabled sink: nothing configured.</summary>
    public static readonly SlackInitResult Disabled = new(false, false, 0, 0, []);

    /// <summary>True when every configured channel resolved (or the webhook transport, which needs none).</summary>
    public bool AllResolved => Missing.Count == 0;
}
