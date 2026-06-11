using Xunit;

namespace Forge.Agent.Tests;

/// <summary>
/// The optional box-side <see cref="SlackSink"/>: inert (and does no HTTP) when the webhook env var is
/// unset, enabled when it is set, and always best-effort (a failing post never throws).
/// </summary>
public sealed class SlackSinkTests
{
    [Fact]
    public void Unset_WebhookEnvVar_IsDisabled()
    {
        Environment.SetEnvironmentVariable(SlackSink.WebhookEnvVar, null);
        var sink = new SlackSink("agent-1");
        Assert.False(sink.Enabled);
    }

    [Fact]
    public async Task Disabled_ReportIsNoOp()
    {
        Environment.SetEnvironmentVariable(SlackSink.WebhookEnvVar, null);
        var sink = new SlackSink("agent-1");
        // Must complete promptly without throwing and without any HTTP.
        await sink.ReportAsync("anything");
    }

    [Fact]
    public void Set_WebhookEnvVar_IsEnabled()
    {
        Environment.SetEnvironmentVariable(SlackSink.WebhookEnvVar, "https://hooks.slack.test/services/x");
        try
        {
            var sink = new SlackSink("agent-1");
            Assert.True(sink.Enabled);
        }
        finally
        {
            Environment.SetEnvironmentVariable(SlackSink.WebhookEnvVar, null);
        }
    }

    [Fact]
    public async Task FailedPost_IsSwallowed()
    {
        // Point at a port that refuses fast; the best-effort sink must swallow the failure.
        Environment.SetEnvironmentVariable(SlackSink.WebhookEnvVar, "http://127.0.0.1:1/forge");
        try
        {
            var sink = new SlackSink("agent-1");
            await sink.ReportAsync("boom"); // should not throw
        }
        finally
        {
            Environment.SetEnvironmentVariable(SlackSink.WebhookEnvVar, null);
        }
    }
}
