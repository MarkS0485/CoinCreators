namespace Foundry.Core.Services.Slack;

/// <summary>
/// The Slack channel a message is routed to. Separation of concerns: forge errors, website/stack errors,
/// and systems/infra monitoring each land in their own channel so ops can mute/watch them independently.
/// </summary>
public enum SlackChannelKind
{
    /// <summary>Every error from the Forge (build failures forwarded from the agent, plus internal build failures).</summary>
    Forge,

    /// <summary>Website / application stack errors (background-loop failures, unexpected exceptions).</summary>
    Stack,

    /// <summary>Systems / infrastructure monitoring (build farm, cloud provisioner, payment loop).</summary>
    Systems,

    /// <summary>The general firehose: startup banner/heartbeat + every coin lifecycle event + ops signals.</summary>
    Server,
}

/// <summary>
/// Bound from the <c>Slack</c> config section. Configures the ops-facing Slack integration: a Web-API token
/// posts to per-concern channels via <c>chat.postMessage</c>, and (when <see cref="AutoCreateChannels"/> is
/// set) the channels are created/verified once on startup. DISABLED BY DEFAULT — with <see cref="Enabled"/>
/// false nothing is posted and the startup initializer is a no-op.
///
/// NO SECRET IS STORED IN CONFIG: only the NAME of the env var holding the Slack token
/// (<see cref="TokenEnvVar"/>) is configured; the token (a <c>xoxb-</c>/<c>xoxp-</c> value) is read from the
/// environment at call time and never logged. The token needs <c>chat:write</c>, and for auto-create
/// <c>channels:manage</c> (+ <c>channels:read</c>) / <c>groups:write</c> scopes.
/// </summary>
public sealed class SlackOptions
{
    public const string SectionName = "Slack";

    /// <summary>The Slack Web API base (trailing slash so method names append cleanly).</summary>
    public const string DefaultApiBaseUrl = "https://slack.com/api/";

    /// <summary>Master switch. Default <c>false</c> — inert (no HTTP) until an operator turns it on.</summary>
    public bool Enabled { get; set; }

    /// <summary>Name of the env var holding the Slack Web API token. NEVER stored in config; read at call time.</summary>
    public string TokenEnvVar { get; set; } = "SLACK_TOKEN";

    /// <summary>The Slack Web API base. Defaults to <see cref="DefaultApiBaseUrl"/>; override only for testing.</summary>
    public string ApiBaseUrl { get; set; } = DefaultApiBaseUrl;

    /// <summary>
    /// When true (default) the startup initializer creates any missing channels via <c>conversations.create</c>
    /// (idempotent — a taken name falls back to a <c>conversations.list</c> lookup). When false it only LOOKS UP
    /// the ids of channels the operator created by hand.
    /// </summary>
    public bool AutoCreateChannels { get; set; } = true;

    /// <summary>Create the channels as PRIVATE (<c>is_private:true</c>) rather than public. Default public.</summary>
    public bool PrivateChannels { get; set; }

    /// <summary>
    /// When true (default), every per-coin lifecycle event (created, payment, build start/success/failure,
    /// updates) is ALSO mirrored to the <see cref="SlackChannelKind.Server"/> firehose channel — independent
    /// of whether Discord is enabled. Turn off to keep Slack to errors + heartbeat only.
    /// </summary>
    public bool MirrorCoinEventsToServer { get; set; } = true;

    /// <summary>
    /// Minutes between periodic "server is up" heartbeat/status posts to <see cref="SlackChannelKind.Server"/>.
    /// The boot banner always posts on startup; this controls the recurring status line. 0 disables the
    /// recurring beat (boot banner still posts). Default 360 (every 6h).
    /// </summary>
    public int HeartbeatIntervalMinutes { get; set; } = 360;

    /// <summary>Channel name for forge errors (no leading <c>#</c>; lower-case, hyphenated).</summary>
    public string ForgeChannel { get; set; } = "forge-errors";

    /// <summary>Channel name for website / application stack errors.</summary>
    public string StackChannel { get; set; } = "stack-errors";

    /// <summary>Channel name for systems / infrastructure monitoring.</summary>
    public string SystemsChannel { get; set; } = "systems-monitor";

    /// <summary>Channel name for the general server firehose (startup/heartbeat + all coin lifecycle + ops signals).</summary>
    public string ServerChannel { get; set; } = "server-messages";

    /// <summary>The configured channel name for a routing kind.</summary>
    public string ChannelFor(SlackChannelKind kind) => kind switch
    {
        SlackChannelKind.Forge => ForgeChannel,
        SlackChannelKind.Stack => StackChannel,
        SlackChannelKind.Systems => SystemsChannel,
        SlackChannelKind.Server => ServerChannel,
        _ => StackChannel,
    };

    /// <summary>The distinct set of (kind, channel-name) routes to initialize on startup.</summary>
    public IEnumerable<(SlackChannelKind Kind, string Name)> Routes()
    {
        yield return (SlackChannelKind.Forge, ForgeChannel);
        yield return (SlackChannelKind.Stack, StackChannel);
        yield return (SlackChannelKind.Systems, SystemsChannel);
        yield return (SlackChannelKind.Server, ServerChannel);
    }

    /// <summary>Resolves the Slack token from the environment. Null (with <paramref name="error"/> set) if unset.</summary>
    public string? ResolveToken(out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(TokenEnvVar))
        {
            error = "no TokenEnvVar configured";
            return null;
        }
        var raw = Environment.GetEnvironmentVariable(TokenEnvVar);
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = $"Slack token env var '{TokenEnvVar}' is not set";
            return null;
        }
        return raw.Trim();
    }
}
