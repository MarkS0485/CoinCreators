using System.Text;
using System.Text.Json;

namespace Forge.Agent;

/// <summary>
/// An OPTIONAL, box-side Slack alert sink for the build agent. It covers exactly the failures the portal
/// can NOT forward on the agent's behalf: a portal that is unreachable (so no <c>JobResult</c> ever gets
/// back), a bad startup configuration (the agent exits before connecting), and a job that fails/times out
/// locally. Foundry.Core already forwards every forge <c>JobResult</c> it receives to ops Slack, so this is
/// purely the gap-filler — messages are prefixed <c>[forge-agent …]</c> to distinguish them from the
/// portal's <c>[portal]</c> forwards.
///
/// BCL-only (no DI, no packages), off by default: it posts to a Slack INCOMING WEBHOOK whose URL is read
/// from <c>FORGE_SLACK_WEBHOOK_URL</c>. With the env var unset every call is a no-op (no HTTP). All sends
/// are best-effort — a Slack hiccup never affects the agent.
/// </summary>
public sealed class SlackSink
{
    /// <summary>The env var holding the Slack incoming-webhook URL. Unset ⇒ the sink is inert.</summary>
    public const string WebhookEnvVar = "FORGE_SLACK_WEBHOOK_URL";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    private readonly string? _webhook;
    private readonly string _agentId;

    public SlackSink(string agentId)
    {
        _agentId = agentId;
        var raw = Environment.GetEnvironmentVariable(WebhookEnvVar);
        _webhook = string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
    }

    /// <summary>True when a webhook URL is configured — i.e. reports will do real HTTP.</summary>
    public bool Enabled => _webhook is not null;

    /// <summary>Post a best-effort message to the webhook. No-op (and no HTTP) when unconfigured.</summary>
    public async Task ReportAsync(string text)
    {
        if (_webhook is null)
        {
            return;
        }

        try
        {
            string payload = JsonSerializer.Serialize(new { text = $"[forge-agent {_agentId}] {text}" });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(_webhook, content).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort: an ops alert failing must never affect the agent.
        }
    }

    /// <summary>Fire-and-forget variant for hot paths (job failures) where awaiting Slack would be wrong.</summary>
    public void Report(string text) => _ = ReportAsync(text);
}
