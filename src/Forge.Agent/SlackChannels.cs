namespace Forge.Agent;

/// <summary>
/// The Slack channel a box-side agent message is routed to. Deliberately mirrors Foundry.Core's
/// <c>SlackChannelKind</c> (forge / stack / systems / server) so the agent posts into the SAME channels the
/// portal already created and watches  -  generation/build/regtest failures land in the forge-errors channel,
/// infra/connection signals in systems-monitor, and successful coin-lifecycle events in the server firehose.
/// </summary>
public enum SlackChannelKind
{
    /// <summary>Forge failures: generation, compile/build, and regtest-genesis failures (with diagnostics).</summary>
    Forge,

    /// <summary>Website / application-stack errors. The agent rarely uses this; kept for parity with Foundry.</summary>
    Stack,

    /// <summary>Systems / infrastructure monitoring: startup-config aborts, portal-unreachable, job timeouts.</summary>
    Systems,

    /// <summary>The general firehose: agent boot banner + successful coin lifecycle events (generated, built, genesis accepted).</summary>
    Server,
}

/// <summary>
/// Channel-name configuration for the box-side Slack sink, read from the environment. Defaults are identical
/// to Foundry.Core's <c>SlackOptions</c> defaults (<c>forge-errors</c>, <c>stack-errors</c>,
/// <c>systems-monitor</c>, <c>server-messages</c>) so the agent and the portal converge on the same channels
/// with no extra config. Each name can be overridden per box with an env var if Foundry's operator renamed a
/// channel.
/// </summary>
public sealed class SlackChannels
{
    /// <summary>Env var holding the forge-errors channel name. Default <c>forge-errors</c> (matches Foundry).</summary>
    public const string ForgeEnvVar = "FORGE_SLACK_CHANNEL_FORGE";

    /// <summary>Env var holding the stack-errors channel name. Default <c>stack-errors</c>.</summary>
    public const string StackEnvVar = "FORGE_SLACK_CHANNEL_STACK";

    /// <summary>Env var holding the systems-monitor channel name. Default <c>systems-monitor</c>.</summary>
    public const string SystemsEnvVar = "FORGE_SLACK_CHANNEL_SYSTEMS";

    /// <summary>Env var holding the server firehose channel name. Default <c>server-messages</c>.</summary>
    public const string ServerEnvVar = "FORGE_SLACK_CHANNEL_SERVER";

    public string Forge { get; init; } = "forge-errors";
    public string Stack { get; init; } = "stack-errors";
    public string Systems { get; init; } = "systems-monitor";
    public string Server { get; init; } = "server-messages";

    /// <summary>Builds the channel set from the environment, falling back to the Foundry-aligned defaults.</summary>
    public static SlackChannels FromEnvironment() => new()
    {
        Forge = NonEmpty(Environment.GetEnvironmentVariable(ForgeEnvVar)) ?? "forge-errors",
        Stack = NonEmpty(Environment.GetEnvironmentVariable(StackEnvVar)) ?? "stack-errors",
        Systems = NonEmpty(Environment.GetEnvironmentVariable(SystemsEnvVar)) ?? "systems-monitor",
        Server = NonEmpty(Environment.GetEnvironmentVariable(ServerEnvVar)) ?? "server-messages",
    };

    /// <summary>The configured channel name for a routing kind.</summary>
    public string NameFor(SlackChannelKind kind) => kind switch
    {
        SlackChannelKind.Forge => Forge,
        SlackChannelKind.Stack => Stack,
        SlackChannelKind.Systems => Systems,
        SlackChannelKind.Server => Server,
        _ => Stack,
    };

    /// <summary>The distinct (kind, name) routes the sink resolves/validates on startup.</summary>
    public IEnumerable<(SlackChannelKind Kind, string Name)> Routes()
    {
        yield return (SlackChannelKind.Forge, Forge);
        yield return (SlackChannelKind.Stack, Stack);
        yield return (SlackChannelKind.Systems, Systems);
        yield return (SlackChannelKind.Server, Server);
    }

    private static string? NonEmpty(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
}
