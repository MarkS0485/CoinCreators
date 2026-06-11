using System.Threading.Channels;
using Foundry.Core.Services.Slack;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Notifications;

/// <summary>The coin-lifecycle event a Discord notification represents (used for the message prefix + logging).</summary>
public enum DiscordEvent
{
    CoinCreated,
    PaymentSettled,
    BuildQueued,
    BuildStarted,
    BuildSucceeded,
    BuildFailed,
    UpdateCompleted,
    UpdateFailed,
}

/// <summary>
/// A queued Discord notification: the intent (which coin, which event, the rendered text) — NOT a resolved
/// channel id. The writer resolves <see cref="CoinRequestId"/> → owner → channel (creating it lazily if the
/// owner is now linked) on its own thread, inside a DB scope, so producers never touch Discord or the DB.
/// </summary>
public sealed record DiscordNotification(int CoinRequestId, DiscordEvent Event, string Text);

/// <summary>A queued Slack notification: which concern-channel to route to and the rendered text.</summary>
public sealed record SlackNotification(SlackChannelKind Kind, string Text);

/// <summary>
/// Singleton fan-in point for all outbound notifications. Producers (controllers, the build worker, the
/// payment settler, background loops) call the O(1), never-throwing <c>Enqueue*</c> methods; the
/// <see cref="NotificationWriter"/> drains the bounded channels and does the actual Discord/Slack HTTP.
///
/// The channels are bounded with <see cref="BoundedChannelFullMode.DropOldest"/> (capacity
/// <see cref="ChannelCapacity"/>) — exactly the analytics precedent — so a notification storm degrades
/// gracefully (drops + warns) instead of blocking a build or payment thread or running the process out of
/// memory. Delivery is best-effort: the persisted row is always the source of truth.
/// </summary>
public sealed class NotificationDispatcher
{
    private const int ChannelCapacity = 10_000;

    private readonly ILogger<NotificationDispatcher> _log;
    private readonly IOptionsMonitor<SlackOptions> _slackOptions;

    public Channel<DiscordNotification> Discord { get; } = MakeChannel<DiscordNotification>();
    public Channel<SlackNotification> Slack { get; } = MakeChannel<SlackNotification>();

    public NotificationDispatcher(ILogger<NotificationDispatcher> log, IOptionsMonitor<SlackOptions> slackOptions)
    {
        _log = log;
        _slackOptions = slackOptions;
    }

    private static Channel<T> MakeChannel<T>() =>
        Channel.CreateBounded<T>(new BoundedChannelOptions(ChannelCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest, // never block the producer thread
            SingleReader = true,
            SingleWriter = false,
        });

    /// <summary>
    /// Enqueue a per-coin Discord notification. O(1); never throws. When
    /// <see cref="SlackOptions.MirrorCoinEventsToServer"/> is set, the same event is ALSO mirrored to the
    /// Slack <see cref="SlackChannelKind.Server"/> firehose — independent of whether Discord is enabled, so
    /// ops still sees every coin event even before Discord channels are configured.
    /// </summary>
    public void EnqueueDiscord(int coinRequestId, DiscordEvent ev, string text)
    {
        Try(Discord.Writer, new DiscordNotification(coinRequestId, ev, text), "Discord");

        if (_slackOptions.CurrentValue.MirrorCoinEventsToServer)
            EnqueueSlack(SlackChannelKind.Server, FormatCoinEventForSlack(coinRequestId, ev, text));
    }

    /// <summary>Render a coin event as an ops firehose line: tag + coin id + the message (Discord bold normalised to Slack bold).</summary>
    private static string FormatCoinEventForSlack(int coinRequestId, DiscordEvent ev, string text) =>
        $"*{ev}* (coin #{coinRequestId}) — {text.Replace("**", "*")}";

    /// <summary>Enqueue an ops Slack notification routed by concern. O(1); never throws.</summary>
    public void EnqueueSlack(SlackChannelKind kind, string text) =>
        Try(Slack.Writer, new SlackNotification(kind, text), "Slack");

    // ---- Ops convenience helpers (consistent emoji + shape across the many call sites) ----
    // These keep the "log everything ops to Slack" firehose uniform. They are pure routing sugar over
    // EnqueueSlack — same O(1), never-throw guarantee — so producers stay one-liners.

    /// <summary>An ops ERROR/exception line (e.g. a background-loop cycle failure). Routes to the given
    /// concern channel. The full <paramref name="ex"/> message is included — Slack is the ops firehose,
    /// not a user surface, so raw detail belongs here.</summary>
    public void OpsError(SlackChannelKind kind, string context, Exception ex) =>
        EnqueueSlack(kind, $":x: {context}: {ex.Message}");

    /// <summary>An ops ERROR line from an already-rendered message (no exception object).</summary>
    public void OpsError(SlackChannelKind kind, string text) =>
        EnqueueSlack(kind, $":x: {text}");

    /// <summary>A non-error ops signal (lifecycle / health / informational).</summary>
    public void OpsInfo(SlackChannelKind kind, string text) =>
        EnqueueSlack(kind, text);

    /// <summary>An audit line for a manual/admin action, to the Server narrative channel.</summary>
    public void OpsAudit(string actor, string action) =>
        EnqueueSlack(SlackChannelKind.Server, $":lock: {actor} {action}");

    private void Try<T>(ChannelWriter<T> writer, T item, string label)
    {
        if (!writer.TryWrite(item))
            _log.LogWarning("{Label} notification channel is full — dropping a notification.", label);
    }
}
