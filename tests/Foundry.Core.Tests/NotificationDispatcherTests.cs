using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>The <see cref="NotificationDispatcher"/> fan-in: enqueued records are readable from the channels.</summary>
public class NotificationDispatcherTests
{
    private static NotificationDispatcher New() => new(NullLogger<NotificationDispatcher>.Instance);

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
    public void EnqueueSlack_IsReadable()
    {
        var d = New();
        d.EnqueueSlack(SlackChannelKind.Forge, "ops");

        Assert.True(d.Slack.Reader.TryRead(out var item));
        Assert.Equal(SlackChannelKind.Forge, item!.Kind);
        Assert.Equal("ops", item.Text);
    }
}
