using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;

namespace Foundry.Core.Services.Web;

/// <summary>
/// Surfaces unhandled web-request exceptions to the ops <c>#stack-errors</c> Slack channel, then
/// RE-THROWS so the normal error pipeline (developer page in Development / <c>/Home/Error</c> in
/// production) still renders the user response. Implemented as a re-throwing middleware (rather than an
/// <c>IExceptionHandler</c>) so it fires in EVERY environment  -  including the Development-deployed
/// instance, where the framework's developer exception page would otherwise short-circuit an
/// <c>IExceptionHandler</c>. Register it DOWNSTREAM of the exception-page middleware so the re-thrown
/// exception is caught and rendered as before.
///
/// Posts a SANITIZED one-line summary with the request trace id (never a stack trace), and logs the
/// trace id so the terse Slack alert ties back to the full logged exception. Best-effort: the Slack
/// enqueue is O(1) and never throws.
/// </summary>
public sealed class SlackExceptionMiddleware(RequestDelegate next, NotificationDispatcher notifications, ILogger<SlackExceptionMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception ex)
        {
            string traceId = context.TraceIdentifier;
            logger.LogError(ex, "Unhandled request exception [{TraceId}] {Method} {Path}",
                traceId, context.Request.Method, context.Request.Path);

            string msg = ex.Message;
            int nl = msg.IndexOfAny(['\r', '\n']);
            if (nl >= 0)
            {
                msg = msg[..nl];
            }
            if (msg.Length > 200)
            {
                msg = msg[..200] + "...";
            }

            notifications.OpsError(SlackChannelKind.Stack,
                $"[{traceId}] {context.Request.Method} {context.Request.Path} -> {ex.GetType().Name}: {msg}");

            throw; // let the configured exception-page middleware render the user response
        }
    }
}
