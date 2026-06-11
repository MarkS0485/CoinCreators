using Foundry.Core.Services.Discord;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>
/// Test factory for a <see cref="NotificationDispatcher"/>. Defaults to <see cref="NotificationMode.Firehose"/>
/// so behaviour-focused tests see every enqueue; pass <see cref="NotificationMode.ErrorsOnly"/> to exercise
/// the policy gate.
/// </summary>
internal static class TestNotifications
{
    public static NotificationDispatcher Dispatcher(
        SlackOptions? slack = null,
        NotificationMode mode = NotificationMode.Firehose,
        DiscordOptions? discord = null) =>
        new(NullLogger<NotificationDispatcher>.Instance,
            new StaticOptionsMonitor<SlackOptions>(slack ?? new SlackOptions()),
            new StaticOptionsMonitor<DiscordOptions>(discord ?? new DiscordOptions()),
            new StaticOptionsMonitor<NotificationOptions>(new NotificationOptions { Mode = mode }));
}
