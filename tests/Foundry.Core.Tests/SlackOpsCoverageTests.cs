using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Foundry.Core.Tests;

/// <summary>
/// Covers the ops-firehose plumbing added so Slack captures platform/ops/debug: the
/// <see cref="NotificationDispatcher"/> Ops* helpers (channel routing) and the user-facing
/// <see cref="UserMessage.Sanitize"/> guard that keeps raw internals out of Discord.
/// </summary>
public class SlackOpsCoverageTests
{
    private static NotificationDispatcher NewDispatcher() =>
        new(NullLogger<NotificationDispatcher>.Instance,
            new StaticOptionsMonitor<SlackOptions>(new SlackOptions()));

    private static List<SlackNotification> Drain(NotificationDispatcher d)
    {
        var items = new List<SlackNotification>();
        while (d.Slack.Reader.TryRead(out var item))
            items.Add(item);
        return items;
    }

    [Fact]
    public void OpsError_with_exception_routes_to_given_channel_with_x_prefix()
    {
        var d = NewDispatcher();
        d.OpsError(SlackChannelKind.Systems, "FarmScaler cycle failed", new InvalidOperationException("boom"));

        var msgs = Drain(d);
        Assert.Single(msgs);
        Assert.Equal(SlackChannelKind.Systems, msgs[0].Kind);
        Assert.Contains("FarmScaler cycle failed", msgs[0].Text, StringComparison.Ordinal);
        Assert.Contains("boom", msgs[0].Text, StringComparison.Ordinal);
        Assert.StartsWith(":x:", msgs[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void OpsAudit_routes_to_server()
    {
        var d = NewDispatcher();
        d.OpsAudit("admin@x", "re-queued req-7");

        var msgs = Drain(d);
        Assert.Single(msgs);
        Assert.Equal(SlackChannelKind.Server, msgs[0].Kind);
        Assert.Contains("admin@x", msgs[0].Text, StringComparison.Ordinal);
        Assert.Contains("re-queued req-7", msgs[0].Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("System.NullReferenceException: Object reference not set to an instance of an object.")]
    [InlineData("could not open /home/ubuntu/foundry-work/req-123/recipe.json")]
    [InlineData("C:\\src\\Foundry\\build\\x.cpp: error")]
    [InlineData("stored recipe is not valid JSON: '$' line 1 position 42")]
    [InlineData("   at Foundry.Core.Services.Build.BuildWorker.Run()")]
    [InlineData("request has no stored recipe (RecipeJson is empty)")]
    [InlineData("")]
    [InlineData("   ")]
    public void Sanitize_replaces_internal_text_with_generic(string raw)
    {
        Assert.Equal(UserMessage.Generic, UserMessage.Sanitize(raw));
    }

    [Theory]
    [InlineData("recipe rejected by validator: ticker must be 3-5 uppercase letters")]
    [InlineData("automated build for base 'Foo' is not yet available — check back soon")]
    [InlineData("payment is incomplete; please complete your deposit")]
    public void Sanitize_keeps_intentional_user_messages(string raw)
    {
        Assert.Equal(raw, UserMessage.Sanitize(raw));
    }

    [Fact]
    public void Sanitize_takes_only_the_first_line()
    {
        Assert.Equal("a short user notice", UserMessage.Sanitize("a short user notice\nat Foo.Bar() in /src/x.cs:line 9"));
    }
}
