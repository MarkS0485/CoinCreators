using System.Threading.Channels;
using Foundry.Core.Services.Discord;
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
    /// <summary>A build STAGE milestone (genesis mined, source generated, a platform wallet compiled). Progress, not terminal.</summary>
    BuildProgress,
    BuildSucceeded,
    BuildFailed,
    /// <summary>The coin was delivered to the customer (e.g. private GitHub repo provisioned + access granted).</summary>
    Delivered,
    UpdateCompleted,
    UpdateFailed,
}

/// <summary>
/// A queued Discord notification. Two shapes:
/// <list type="bullet">
/// <item><b>Per-coin</b> (<see cref="StandingChannel"/> null): the writer resolves
/// <see cref="CoinRequestId"/> -> owner -> channel (creating it lazily if the owner is now linked) on its own
/// thread, inside a DB scope, so producers never touch Discord or the DB.</item>
/// <item><b>Standing/ops</b> (<see cref="StandingChannel"/> set): delivered to the standing ops channel for
/// that <see cref="SlackChannelKind"/> (the Discord mirror of the Slack ops channels). No coin/DB lookup.</item>
/// </list>
/// </summary>
public sealed record DiscordNotification(int CoinRequestId, DiscordEvent Event, string Text, SlackChannelKind? StandingChannel = null);

/// <summary>A queued Slack notification: which concern-channel to route to, the rendered text, and its severity.</summary>
public sealed record SlackNotification(SlackChannelKind Kind, string Text, NotificationSeverity Severity = NotificationSeverity.Info);

/// <summary>
/// Singleton fan-in point for all outbound notifications. Producers (controllers, the build worker, the
/// payment settler, background loops) call the O(1), never-throwing <c>Enqueue*</c> methods; the
/// <see cref="NotificationWriter"/> drains the bounded channels and does the actual Discord/Slack HTTP.
///
/// The channels are bounded with <see cref="BoundedChannelFullMode.DropOldest"/> (capacity
/// <see cref="ChannelCapacity"/>)  -  exactly the analytics precedent  -  so a notification storm degrades
/// gracefully (drops + warns) instead of blocking a build or payment thread or running the process out of
/// memory. Delivery is best-effort: the persisted row is always the source of truth.
/// </summary>
public sealed class NotificationDispatcher
{
    private const int ChannelCapacity = 10_000;

    private readonly ILogger<NotificationDispatcher> _log;
    private readonly IOptionsMonitor<SlackOptions> _slackOptions;
    private readonly IOptionsMonitor<DiscordOptions> _discordOptions;
    private readonly IOptionsMonitor<NotificationOptions> _policy;

    public Channel<DiscordNotification> Discord { get; } = MakeChannel<DiscordNotification>();
    public Channel<SlackNotification> Slack { get; } = MakeChannel<SlackNotification>();

    public NotificationDispatcher(
        ILogger<NotificationDispatcher> log,
        IOptionsMonitor<SlackOptions> slackOptions,
        IOptionsMonitor<DiscordOptions> discordOptions,
        IOptionsMonitor<NotificationOptions> policy)
    {
        _log = log;
        _slackOptions = slackOptions;
        _discordOptions = discordOptions;
        _policy = policy;
    }

    // ---- The central policy gate ----------------------------------------------------------------
    // Every Enqueue* runs through this. In ErrorsOnly mode (the current default) only Error severity and
    // the success allowlist get out; everything else is dropped at the source. Flip Notifications:Mode to
    // Firehose to restore the original "log everything" behaviour with no call-site changes.

    /// <summary>The severity of a per-coin Discord event  -  also drives the success allowlist.</summary>
    internal static NotificationSeverity SeverityOf(DiscordEvent ev) => ev switch
    {
        DiscordEvent.BuildFailed or DiscordEvent.UpdateFailed => NotificationSeverity.Error,
        // The success allowlist Mark asked to keep visible: order placed (CoinCreated), payment complete,
        // queued, processing started, build-stage progress, processing completed.
        DiscordEvent.CoinCreated or DiscordEvent.PaymentSettled or DiscordEvent.BuildQueued
            or DiscordEvent.BuildStarted or DiscordEvent.BuildProgress or DiscordEvent.BuildSucceeded
            or DiscordEvent.Delivered => NotificationSeverity.Success,
        _ => NotificationSeverity.Info, // UpdateCompleted (already-up-to-date / republished)
    };

    private bool AllowSlack(SlackChannelKind kind, NotificationSeverity severity)
    {
        if (_policy.CurrentValue.Mode == NotificationMode.Firehose) return true;
        return severity switch
        {
            NotificationSeverity.Error => true,
            // Successes stay OUT of the error channels (the poller reads those)  -  narrative only, on Server.
            NotificationSeverity.Success => kind == SlackChannelKind.Server,
            _ => false,
        };
    }

    // NOTE (Task 13): there is deliberately NO AllowDiscord gate on the per-ORDER user channel. That channel
    // is the customer's private order thread and must carry the FULL happy-path lifecycle (placed -> paid ->
    // queued -> started -> progress -> succeeded/failed -> updates -> delivery) regardless of the ErrorsOnly ops
    // policy. The ErrorsOnly/Firehose policy governs the OPS surfaces only: the Slack ops channels and the
    // standing Discord ops-channel mirror (see AllowSlack). So EnqueueDiscord always enqueues the user-channel
    // delivery; only its optional Slack ops mirror is policy-gated.

    private static Channel<T> MakeChannel<T>() =>
        Channel.CreateBounded<T>(new BoundedChannelOptions(ChannelCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest, // never block the producer thread
            SingleReader = true,
            SingleWriter = false,
        });

    /// <summary>
    /// Enqueue a per-ORDER Discord notification destined for the customer's private order channel. O(1); never
    /// throws. ALWAYS enqueued  -  the user's order channel carries the full lifecycle independent of the
    /// ErrorsOnly ops policy (Task 13); only the optional Slack ops mirror below is policy-gated. When
    /// <see cref="SlackOptions.MirrorCoinEventsToServer"/> is set, the event is ALSO mirrored to the Slack
    /// <see cref="SlackChannelKind.Server"/> firehose (subject to <see cref="AllowSlack"/>), so ops sees coin
    /// events even before Discord channels are configured.
    /// </summary>
    public void EnqueueDiscord(int coinRequestId, DiscordEvent ev, string text)
    {
        // User order channel: full lifecycle, no policy suppression.
        Try(Discord.Writer, new DiscordNotification(coinRequestId, ev, text), "Discord");

        // Slack ops mirror: still policy-gated inside EnqueueSlack (ErrorsOnly keeps non-error/non-success out).
        if (_slackOptions.CurrentValue.MirrorCoinEventsToServer)
            EnqueueSlack(SlackChannelKind.Server, FormatCoinEventForSlack(coinRequestId, ev, text), SeverityOf(ev));
    }

    /// <summary>Render a coin event as an ops firehose line: tag + coin id + the message (Discord bold normalised to Slack bold).</summary>
    private static string FormatCoinEventForSlack(int coinRequestId, DiscordEvent ev, string text) =>
        $"*{ev}* (coin #{coinRequestId})  -  {text.Replace("**", "*")}";

    /// <summary>Enqueue an ops Slack notification routed by concern, defaulting to <see cref="NotificationSeverity.Info"/>. O(1); never throws.</summary>
    public void EnqueueSlack(SlackChannelKind kind, string text) =>
        EnqueueSlack(kind, text, NotificationSeverity.Info);

    /// <summary>
    /// Enqueue an ops Slack notification with an explicit severity. Subject to the policy gate; when it
    /// passes AND standing Discord ops channels are enabled, the same line is also mirrored into the matching
    /// Discord ops channel (so the firehose reaches Discord with zero per-call-site changes).
    /// </summary>
    public void EnqueueSlack(SlackChannelKind kind, string text, NotificationSeverity severity)
    {
        if (!AllowSlack(kind, severity)) return;
        Try(Slack.Writer, new SlackNotification(kind, text, severity), "Slack");

        if (_discordOptions.CurrentValue is { Enabled: true, OpsChannelsEnabled: true })
            Try(Discord.Writer, new DiscordNotification(0, DiscordEvent.CoinCreated, text, StandingChannel: kind), "Discord");
    }

    // ---- Ops convenience helpers (consistent emoji + shape across the many call sites) ----
    // These keep the "log everything ops to Slack" firehose uniform. They are pure routing sugar over
    // EnqueueSlack  -  same O(1), never-throw guarantee  -  so producers stay one-liners.

    /// <summary>An ops ERROR/exception line (e.g. a background-loop cycle failure). Routes to the given
    /// concern channel. The full <paramref name="ex"/> message is included  -  Slack is the ops firehose,
    /// not a user surface, so raw detail belongs here.</summary>
    public void OpsError(SlackChannelKind kind, string context, Exception ex) =>
        EnqueueSlack(kind, $":x: {context}: {ex.Message}", NotificationSeverity.Error);

    /// <summary>An ops ERROR line from an already-rendered message (no exception object).</summary>
    public void OpsError(SlackChannelKind kind, string text) =>
        EnqueueSlack(kind, $":x: {text}", NotificationSeverity.Error);

    /// <summary>A non-error ops signal (lifecycle / health / informational)  -  suppressed in ErrorsOnly mode.</summary>
    public void OpsInfo(SlackChannelKind kind, string text) =>
        EnqueueSlack(kind, text, NotificationSeverity.Info);

    /// <summary>An audit line for a manual/admin action, to the Server narrative channel  -  suppressed in ErrorsOnly mode.</summary>
    public void OpsAudit(string actor, string action) =>
        EnqueueSlack(SlackChannelKind.Server, $":lock: {actor} {action}", NotificationSeverity.Info);

    private void Try<T>(ChannelWriter<T> writer, T item, string label)
    {
        if (!writer.TryWrite(item))
            _log.LogWarning("{Label} notification channel is full  -  dropping a notification.", label);
    }
}
