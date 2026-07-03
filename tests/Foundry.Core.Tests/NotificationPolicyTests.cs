using Foundry.Core.Services.Discord;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;

namespace Foundry.Core.Tests;

/// <summary>
/// The central policy gate: in <see cref="NotificationMode.ErrorsOnly"/> only errors + the success
/// allowlist get out (and successes stay out of the error channels); <see cref="NotificationMode.Firehose"/>
/// lets everything through. Also covers the ops-Discord mirror added so the firehose reaches Discord.
/// </summary>
public class NotificationPolicyTests
{
    private static List<SlackNotification> DrainSlack(NotificationDispatcher d)
    {
        var items = new List<SlackNotification>();
        while (d.Slack.Reader.TryRead(out var i)) items.Add(i);
        return items;
    }

    private static List<DiscordNotification> DrainDiscord(NotificationDispatcher d)
    {
        var items = new List<DiscordNotification>();
        while (d.Discord.Reader.TryRead(out var i)) items.Add(i);
        return items;
    }

    [Fact]
    public void ErrorsOnly_suppresses_info_slack()
    {
        var d = TestNotifications.Dispatcher(mode: NotificationMode.ErrorsOnly);
        d.OpsInfo(SlackChannelKind.Server, "daily health");
        Assert.Empty(DrainSlack(d));
    }

    [Fact]
    public void ErrorsOnly_passes_error_to_its_channel()
    {
        var d = TestNotifications.Dispatcher(mode: NotificationMode.ErrorsOnly);
        d.OpsError(SlackChannelKind.Forge, "build req-1 threw");
        var msgs = DrainSlack(d);
        Assert.Single(msgs);
        Assert.Equal(SlackChannelKind.Forge, msgs[0].Kind);
        Assert.Equal(NotificationSeverity.Error, msgs[0].Severity);
    }

    [Fact]
    public void ErrorsOnly_keeps_success_out_of_error_channels_but_allows_server()
    {
        var d = TestNotifications.Dispatcher(mode: NotificationMode.ErrorsOnly);
        d.EnqueueSlack(SlackChannelKind.Forge, "yay", NotificationSeverity.Success);   // suppressed
        d.EnqueueSlack(SlackChannelKind.Server, "order placed", NotificationSeverity.Success); // allowed
        var msgs = DrainSlack(d);
        Assert.Single(msgs);
        Assert.Equal(SlackChannelKind.Server, msgs[0].Kind);
    }

    [Fact]
    public void Firehose_passes_everything()
    {
        var d = TestNotifications.Dispatcher(mode: NotificationMode.Firehose);
        d.OpsInfo(SlackChannelKind.Systems, "info");
        d.EnqueueSlack(SlackChannelKind.Forge, "success", NotificationSeverity.Success);
        d.OpsError(SlackChannelKind.Stack, "boom");
        Assert.Equal(3, DrainSlack(d).Count);
    }

    [Theory]
    // Task 13: the per-ORDER user channel gets the FULL lifecycle regardless of the ErrorsOnly OPS policy  -
    // EVERY DiscordEvent is enqueued to the user channel, including the Info-severity UpdateCompleted.
    [InlineData(DiscordEvent.BuildFailed)]
    [InlineData(DiscordEvent.UpdateFailed)]
    [InlineData(DiscordEvent.CoinCreated)]
    [InlineData(DiscordEvent.PaymentSettled)]
    [InlineData(DiscordEvent.BuildStarted)]
    [InlineData(DiscordEvent.BuildProgress)]
    [InlineData(DiscordEvent.BuildSucceeded)]
    [InlineData(DiscordEvent.BuildQueued)]
    [InlineData(DiscordEvent.Delivered)]
    [InlineData(DiscordEvent.UpdateCompleted)] // Info  -  STILL reaches the user channel (not suppressed)
    public void ErrorsOnly_user_order_channel_gets_full_lifecycle(DiscordEvent ev)
    {
        var d = TestNotifications.Dispatcher(mode: NotificationMode.ErrorsOnly,
            slack: new SlackOptions { MirrorCoinEventsToServer = false });
        d.EnqueueDiscord(1, ev, "msg");
        Assert.Single(DrainDiscord(d)); // always delivered to the customer's order channel
    }

    [Theory]
    // The Slack OPS mirror still respects the ErrorsOnly policy: only error + success-allowlist events mirror
    // to the Server firehose; the Info UpdateCompleted is suppressed there.
    [InlineData(DiscordEvent.BuildFailed, true)]
    [InlineData(DiscordEvent.CoinCreated, true)]
    [InlineData(DiscordEvent.BuildSucceeded, true)]
    [InlineData(DiscordEvent.Delivered, true)]
    [InlineData(DiscordEvent.UpdateCompleted, false)]
    public void ErrorsOnly_slack_ops_mirror_is_still_policy_gated(DiscordEvent ev, bool expectMirror)
    {
        var d = TestNotifications.Dispatcher(mode: NotificationMode.ErrorsOnly,
            slack: new SlackOptions { MirrorCoinEventsToServer = true });
        d.EnqueueDiscord(1, ev, "msg");
        Assert.Equal(expectMirror ? 1 : 0, DrainSlack(d).Count);
    }

    [Fact]
    public void ErrorsOnly_firehose_mirrors_passing_slack_into_discord_ops_channel()
    {
        var d = TestNotifications.Dispatcher(
            mode: NotificationMode.ErrorsOnly,
            discord: new DiscordOptions { Enabled = true, OpsChannelsEnabled = true });

        d.OpsError(SlackChannelKind.Forge, "boom");

        var slack = DrainSlack(d);
        Assert.Single(slack);
        var discord = DrainDiscord(d);
        Assert.Single(discord);
        Assert.Equal(SlackChannelKind.Forge, discord[0].StandingChannel);
    }

    [Fact]
    public void OpsDiscord_mirror_off_when_ops_channels_disabled()
    {
        var d = TestNotifications.Dispatcher(
            mode: NotificationMode.ErrorsOnly,
            discord: new DiscordOptions { Enabled = true, OpsChannelsEnabled = false });
        d.OpsError(SlackChannelKind.Forge, "boom");
        Assert.Empty(DrainDiscord(d));
    }
}
