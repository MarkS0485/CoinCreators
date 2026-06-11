using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>The <see cref="NotificationDispatcher"/> fan-in: enqueued records are readable from the channels.</summary>
public class NotificationDispatcherTests
{
    private static NotificationDispatcher New(SlackOptions? opts = null) =>
        new(NullLogger<NotificationDispatcher>.Instance, new StaticOptionsMonitor<SlackOptions>(opts ?? new SlackOptions()));

    [Fact]
    public void EnqueueDiscord_IsReadable()
    {
        var d = New();
        d.EnqueueDiscord(42, DiscordEvent.BuildFailed, "boom");

        Assert.True(d.Discord.Reader.TryRead(out var item));
        Assert.Equal(42, item!.CoinRequestId);
        Assert.Equal(DiscordEvent.BuildFailed, item.Event);
        Assert.Equal("boom", item.Text);
    }

    [Fact]
    public void EnqueueDiscord_MirrorsToSlackServer_WhenEnabled()
    {
        var d = New(new SlackOptions { MirrorCoinEventsToServer = true });
        d.EnqueueDiscord(7, DiscordEvent.BuildSucceeded, "done");

        Assert.True(d.Slack.Reader.TryRead(out var slack));
        Assert.Equal(SlackChannelKind.Server, slack!.Kind);
        Assert.Contains("coin #7", slack.Text);
    }

    [Fact]
    public void EnqueueDiscord_NoMirror_WhenDisabled()
    {
        var d = New(new SlackOptions { MirrorCoinEventsToServer = false });
        d.EnqueueDiscord(7, DiscordEvent.BuildSucceeded, "done");

        Assert.False(d.Slack.Reader.TryRead(out _));
    }

    [Fact]
    public void EnqueueSlack_IsReadable()
    {
        var d = New();
        d.EnqueueSlack(SlackChannelKind.Forge, "ops");

        Assert.True(d.Slack.Reader.TryRead(out var item));
        Assert.Equal(SlackChannelKind.Forge, item!.Kind);
        Assert.Equal("ops", item.Text);
    }
}
