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
    [InlineData(DiscordEvent.BuildFailed, true)]      // error
    [InlineData(DiscordEvent.UpdateFailed, true)]     // error
    [InlineData(DiscordEvent.CoinCreated, true)]      // success allowlist (order placed)
    [InlineData(DiscordEvent.PaymentSettled, true)]   // success allowlist
    [InlineData(DiscordEvent.BuildStarted, true)]     // success allowlist (processing started)
    [InlineData(DiscordEvent.BuildSucceeded, true)]   // success allowlist (processing completed)
    [InlineData(DiscordEvent.BuildQueued, true)]      // success allowlist
    [InlineData(DiscordEvent.UpdateCompleted, false)] // info → suppressed
    public void ErrorsOnly_discord_allows_errors_and_success_allowlist_only(DiscordEvent ev, bool expectEmit)
    {
        var d = TestNotifications.Dispatcher(mode: NotificationMode.ErrorsOnly,
            slack: new SlackOptions { MirrorCoinEventsToServer = false });
        d.EnqueueDiscord(1, ev, "msg");
        Assert.Equal(expectEmit ? 1 : 0, DrainDiscord(d).Count);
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
