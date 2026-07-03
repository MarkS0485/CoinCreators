namespace Foundry.Core.Services.Notifications;

/// <summary>
/// The class of an outbound notification, used by the central policy gate in
/// <see cref="NotificationDispatcher"/> to decide what actually goes out under the current
/// <see cref="NotificationMode"/>.
///
/// <list type="bullet">
/// <item><b>Error</b>  -  a failure/exception an operator (or the error-poller) must see. Always emitted.</item>
/// <item><b>Success</b>  -  a happy-path milestone we deliberately keep visible (order placed, payment
/// complete, processing started/finished). Emitted, but kept OUT of the Slack error channels.</item>
/// <item><b>Info</b>  -  lifecycle/audit/heartbeat/ops chatter. Suppressed in <see cref="NotificationMode.ErrorsOnly"/>.</item>
/// </list>
/// </summary>
public enum NotificationSeverity
{
    Error,
    Success,
    Info,
}
