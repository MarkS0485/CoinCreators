namespace Foundry.Core.Services.Notifications;

/// <summary>How much of the notification firehose actually goes out.</summary>
public enum NotificationMode
{
    /// <summary>
    /// Only <see cref="NotificationSeverity.Error"/> plus the small success allowlist (order placed,
    /// payment complete, processing started, processing completed) are emitted; all info/lifecycle/audit/
    /// heartbeat chatter is suppressed. This is the current default while a poller harvests errors out of
    /// Slack for automated fixing.
    /// </summary>
    ErrorsOnly,

    /// <summary>Everything is emitted (the original behaviour). Flip back here once the test phase is done.</summary>
    Firehose,
}

/// <summary>
/// Bound from the <c>Notifications</c> config section. The single switch that decides what the central
/// policy gate in <see cref="NotificationDispatcher"/> lets through. Defaults to
/// <see cref="NotificationMode.ErrorsOnly"/>.
/// </summary>
public sealed class NotificationOptions
{
    public const string SectionName = "Notifications";

    /// <summary>Current emission policy. Default <see cref="NotificationMode.ErrorsOnly"/>.</summary>
    public NotificationMode Mode { get; set; } = NotificationMode.ErrorsOnly;
}
