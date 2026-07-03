using System.Collections.Concurrent;
using Xunit;

namespace Forge.Agent.Tests;

/// <summary>
/// The box-side <see cref="SlackSink"/>: inert (no HTTP) when no transport is configured, enabled by either a
/// Web-API token or a webhook, routing structured error/success events to the right concern channel, validating
/// channels at startup, and always best-effort (a failing post never throws).
/// </summary>
public sealed class SlackSinkTests
{
    // ---- enable / disable detection ----------------------------------------------------------------

    [Fact]
    public void NoTransport_IsDisabled()
    {
        WithEnv(token: null, webhook: null, () =>
        {
            var sink = new SlackSink("agent-1");
            Assert.False(sink.Enabled);
            Assert.False(sink.UsesWebApi);
        });
    }

    [Fact]
    public void Token_EnablesWebApiRouting()
    {
        WithEnv(token: "xoxb-test-123", webhook: null, () =>
        {
            var sink = new SlackSink("agent-1");
            Assert.True(sink.Enabled);
            Assert.True(sink.UsesWebApi);
        });
    }

    [Fact]
    public void Webhook_EnablesWithoutWebApi()
    {
        WithEnv(token: null, webhook: "https://hooks.slack.test/services/x", () =>
        {
            var sink = new SlackSink("agent-1");
            Assert.True(sink.Enabled);
            Assert.False(sink.UsesWebApi); // single-channel webhook => no per-channel routing
        });
    }

    [Fact]
    public async Task Disabled_ReportIsNoOp()
    {
        WithEnv(token: null, webhook: null, () => { });
        var sink = new SlackSink("agent-1");
        // Must complete promptly without throwing and without any HTTP.
        await sink.ReportAsync(SlackChannelKind.Forge, "anything");
    }

    [Fact]
    public async Task FailedWebhookPost_IsSwallowed()
    {
        // Point at a port that refuses fast; the best-effort sink must swallow the failure.
        WithEnv(token: null, webhook: "http://127.0.0.1:1/forge", () => { });
        try
        {
            var sink = new SlackSink("agent-1");
            await sink.ReportAsync(SlackChannelKind.Forge, "boom"); // should not throw
        }
        finally
        {
            ClearEnv();
        }
    }

    // ---- structured event routing (errors land in forge-errors, successes in server firehose) -------

    [Fact]
    public async Task GenerationFailure_RoutesToForgeChannel()
    {
        var captured = await CaptureAsync(s => s.GenerationFailed("job-1", "MyCoin", "missing template X"));
        var post = Assert.Single(captured);
        Assert.Equal("forge-errors", post.Channel);
        Assert.Contains("generation FAILED", post.Text);
        Assert.Contains("MyCoin", post.Text);
        Assert.Contains("missing template X", post.Text);
        Assert.Contains("[forge-agent agent-1]", post.Text); // agent prefix preserved
    }

    [Fact]
    public async Task BuildFailure_RoutesToForgeChannel()
    {
        var captured = await CaptureAsync(s => s.BuildFailed("job-2", "MyCoin", 7, "linker error"));
        var post = Assert.Single(captured);
        Assert.Equal("forge-errors", post.Channel);
        Assert.Contains("build FAILED", post.Text);
        Assert.Contains("exit 7", post.Text);
    }

    [Fact]
    public async Task RegtestFailure_RoutesToForgeChannel()
    {
        var captured = await CaptureAsync(s => s.RegtestFailed("job-3", "MyCoin", "genesis rejected"));
        var post = Assert.Single(captured);
        Assert.Equal("forge-errors", post.Channel);
        Assert.Contains("regtest genesis FAILED", post.Text);
    }

    [Fact]
    public async Task GenerationSuccess_RoutesToServerFirehose()
    {
        var captured = await CaptureAsync(s => s.Generated("job-1", "MyCoin", 42));
        var post = Assert.Single(captured);
        Assert.Equal("server-messages", post.Channel);
        Assert.Contains("generated", post.Text);
        Assert.Contains("42 files", post.Text);
    }

    [Fact]
    public async Task BuildSuccess_RoutesToServerFirehose()
    {
        var captured = await CaptureAsync(s => s.Built("job-2", "MyCoin"));
        var post = Assert.Single(captured);
        Assert.Equal("server-messages", post.Channel);
        Assert.Contains("built daemon", post.Text);
    }

    [Fact]
    public async Task RegtestAccepted_RoutesToServerFirehose_WithGenesisHash()
    {
        var captured = await CaptureAsync(s => s.RegtestAccepted("job-3", "MyCoin", "00abcdef"));
        var post = Assert.Single(captured);
        Assert.Equal("server-messages", post.Channel);
        Assert.Contains("regtest genesis accepted", post.Text);
        Assert.Contains("00abcdef", post.Text);
    }

    [Fact]
    public async Task StartupAborted_RoutesToSystemsChannel()
    {
        var captured = await CaptureAsync(s => s.StartupAbortedAsync("FORGE_PORTAL_URL not set").GetAwaiter().GetResult());
        var post = Assert.Single(captured);
        Assert.Equal("systems-monitor", post.Channel);
        Assert.Contains("startup aborted", post.Text);
    }

    [Fact]
    public async Task PortalUnreachable_RoutesToSystemsChannel()
    {
        var captured = await CaptureAsync(s => s.PortalUnreachableAsync("wss://portal: refused").GetAwaiter().GetResult());
        var post = Assert.Single(captured);
        Assert.Equal("systems-monitor", post.Channel);
        Assert.Contains("portal unreachable", post.Text);
    }

    [Fact]
    public async Task BootBanner_RoutesToServerFirehose()
    {
        var captured = await CaptureAsync(s => s.BootBannerAsync("connected").GetAwaiter().GetResult());
        var post = Assert.Single(captured);
        Assert.Equal("server-messages", post.Channel);
        Assert.Contains("agent online", post.Text);
    }

    // ---- custom channel names (Foundry operator renamed a channel) ---------------------------------

    [Fact]
    public async Task CustomChannelNames_AreHonoured()
    {
        var channels = new SlackChannels { Forge = "fx-errs", Server = "fx-feed", Systems = "fx-sys", Stack = "fx-stack" };
        var captured = new ConcurrentBag<(string Channel, string Text, string? Thread)>();
        var sink = new SlackSink("agent-1", channels,
            (ch, text, thread, ct) => { captured.Add((ch, text, thread)); return Task.FromResult(true); });

        await sink.ReportAsync(SlackChannelKind.Forge, "x");
        Assert.Equal("fx-errs", Assert.Single(captured).Channel);
    }

    // ---- channel initialization / validation -------------------------------------------------------

    [Fact]
    public async Task Initialize_Disabled_ReportsDisabled()
    {
        WithEnv(token: null, webhook: null, () => { });
        var sink = new SlackSink("agent-1");
        var result = await sink.InitializeAsync();
        Assert.False(result.Enabled);
        Assert.True(result.AllResolved); // nothing to resolve
    }

    [Fact]
    public async Task Initialize_Webhook_NeedsNoResolution()
    {
        WithEnv(token: null, webhook: "https://hooks.slack.test/services/x", () => { });
        try
        {
            var sink = new SlackSink("agent-1");
            var result = await sink.InitializeAsync();
            Assert.True(result.Enabled);
            Assert.False(result.UsesWebApi);
            Assert.True(result.AllResolved);
        }
        finally
        {
            ClearEnv();
        }
    }

    [Fact]
    public async Task Initialize_WebApi_ResolvesAllConfiguredChannels()
    {
        // Stub Slack Web API: conversations.create returns name_taken, conversations.list returns the channels
        // with synthetic ids, chat.postMessage ok. The sink must resolve all four routes.
        using var slackApi = new StubSlackApi(
            knownChannels: new() { ["forge-errors"] = "C1", ["stack-errors"] = "C2", ["systems-monitor"] = "C3", ["server-messages"] = "C4" });
        await slackApi.StartAsync();

        WithApiEnv(slackApi.BaseUrl, () => { });
        try
        {
            var sink = new SlackSink("agent-1");
            var result = await sink.InitializeAsync();
            Assert.True(result.Enabled);
            Assert.True(result.UsesWebApi);
            Assert.Equal(4, result.Total);
            Assert.Equal(4, result.Resolved);
            Assert.True(result.AllResolved);
        }
        finally
        {
            ClearEnv();
        }
    }

    [Fact]
    public async Task Initialize_WebApi_FlagsMissingChannel()
    {
        // Only three of four channels exist in the workspace; init must surface the missing one (not silently no-op).
        using var slackApi = new StubSlackApi(
            knownChannels: new() { ["forge-errors"] = "C1", ["stack-errors"] = "C2", ["server-messages"] = "C4" });
        await slackApi.StartAsync();

        WithApiEnv(slackApi.BaseUrl, () => { });
        try
        {
            var sink = new SlackSink("agent-1");
            var result = await sink.InitializeAsync();
            Assert.True(result.Enabled);
            Assert.Equal(3, result.Resolved);
            Assert.False(result.AllResolved);
            Assert.Contains("systems-monitor", result.Missing);
        }
        finally
        {
            ClearEnv();
        }
    }

    [Fact]
    public async Task WebApi_PostMessage_HitsResolvedChannelId()
    {
        using var slackApi = new StubSlackApi(
            knownChannels: new() { ["forge-errors"] = "C1", ["stack-errors"] = "C2", ["systems-monitor"] = "C3", ["server-messages"] = "C4" });
        await slackApi.StartAsync();

        WithApiEnv(slackApi.BaseUrl, () => { });
        try
        {
            var sink = new SlackSink("agent-1");
            await sink.InitializeAsync();
            await sink.ReportAsync(SlackChannelKind.Forge, "boom");

            var posted = Assert.Single(slackApi.PostedMessages);
            Assert.Equal("C1", posted.Channel); // forge-errors resolved id
            Assert.Contains("boom", posted.Text);
        }
        finally
        {
            ClearEnv();
        }
    }

    // ---- helpers -----------------------------------------------------------------------------------

    private static async Task<List<(string Channel, string Text, string? Thread)>> CaptureAsync(Action<SlackSink> act)
    {
        var captured = new ConcurrentBag<(string, string, string?)>();
        var sink = new SlackSink("agent-1", new SlackChannels(),
            (ch, text, thread, ct) => { captured.Add((ch, text, thread)); return Task.FromResult(true); });
        act(sink);
        // Fire-and-forget events post on a background task; give them a beat to land deterministically.
        for (int i = 0; i < 50 && captured.IsEmpty; i++)
        {
            await Task.Delay(10);
        }
        return [.. captured.Select(c => (c.Item1, c.Item2, c.Item3))];
    }

    private static void WithEnv(string? token, string? webhook, Action body)
    {
        Environment.SetEnvironmentVariable(SlackSink.TokenEnvVar, token);
        Environment.SetEnvironmentVariable(SlackSink.WebhookEnvVar, webhook);
        Environment.SetEnvironmentVariable(SlackSink.ApiBaseEnvVar, null);
        Environment.SetEnvironmentVariable(SlackSink.AutoCreateEnvVar, null);
        body();
    }

    private static void WithApiEnv(string apiBase, Action body)
    {
        Environment.SetEnvironmentVariable(SlackSink.TokenEnvVar, "xoxb-test-token");
        Environment.SetEnvironmentVariable(SlackSink.WebhookEnvVar, null);
        Environment.SetEnvironmentVariable(SlackSink.ApiBaseEnvVar, apiBase);
        Environment.SetEnvironmentVariable(SlackSink.AutoCreateEnvVar, null);
        body();
    }

    private static void ClearEnv()
    {
        Environment.SetEnvironmentVariable(SlackSink.TokenEnvVar, null);
        Environment.SetEnvironmentVariable(SlackSink.WebhookEnvVar, null);
        Environment.SetEnvironmentVariable(SlackSink.ApiBaseEnvVar, null);
        Environment.SetEnvironmentVariable(SlackSink.AutoCreateEnvVar, null);
    }
}
