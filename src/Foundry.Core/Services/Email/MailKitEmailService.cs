using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Foundry.Core.Services.Email;

// MailKit-backed SMTP sender (copied from TSGBWebsite, renamespaced).
// Implements:
//   IEmailService — application code (controllers, jobs) calls SendAsync.
//   IEmailSender  — ASP.NET Identity calls SendEmailAsync (registered separately in DI).
//
// Wired for ProtonMail SMTP submission. The Bridge is NOT required.
public class MailKitEmailService : IEmailService, IEmailSender
{
    private readonly IOptionsMonitor<EmailSettings> _options;
    private readonly NotificationDispatcher _notifications;
    private readonly ILogger<MailKitEmailService> _logger;

    // IOptionsMonitor (not IOptions) so runtime edits from /Admin/Settings apply without a restart:
    // each send reads .CurrentValue, which re-binds when the DB overlay's change token fires.
    public MailKitEmailService(
        IOptionsMonitor<EmailSettings> options,
        NotificationDispatcher notifications,
        ILogger<MailKitEmailService> logger)
    {
        _options = options;
        _notifications = notifications;
        _logger  = logger;
    }

    public Task SendAsync(string to, string subject, string htmlBody, string? plainText = null, CancellationToken ct = default)
        => SendAsync(new[] { to }, subject, htmlBody, plainText, ct);

    public Task SendAsync(IEnumerable<string> to, string subject, string htmlBody, string? plainText = null, CancellationToken ct = default)
        => SendAsync(new EmailMessage
        {
            To        = to,
            Subject   = subject,
            HtmlBody  = htmlBody,
            PlainText = plainText,
        }, ct);

    public async Task SendAsync(EmailMessage msg, CancellationToken ct = default)
    {
        // Snapshot the live settings once so a mid-send config edit can't split this send.
        var settings = _options.CurrentValue;
        var recipients = msg.To.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct().ToList();
        if (recipients.Count == 0)
        {
            _logger.LogWarning("SendAsync called with no recipients (subject={Subject})", msg.Subject);
            return;
        }

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(settings.FromName, settings.FromAddress));
        foreach (var addr in recipients) message.To.Add(MailboxAddress.Parse(addr));
        message.Subject = msg.Subject;

        var bodyBuilder = new BodyBuilder
        {
            HtmlBody = msg.HtmlBody,
            TextBody = msg.PlainText ?? StripHtml(msg.HtmlBody),
        };

        if (msg.Attachments is { Count: > 0 } attachments)
        {
            foreach (var a in attachments)
            {
                if (a.Data.Length == 0) continue;
                if (!ContentType.TryParse(a.ContentType, out var ctParsed))
                    ctParsed = new ContentType("application", "octet-stream");
                bodyBuilder.Attachments.Add(a.FileName, a.Data, ctParsed);
            }
        }

        message.Body = bodyBuilder.ToMessageBody();

        if (msg.Headers is { Count: > 0 } headers)
        {
            foreach (var (k, v) in headers)
            {
                if (string.IsNullOrWhiteSpace(k) || string.IsNullOrWhiteSpace(v)) continue;
                // Replace any existing same-named header to keep the message
                // single-valued for the predictable cases we use.
                message.Headers.Remove(k);
                message.Headers.Add(k, v);
            }
        }

        if (settings.LogOnly)
        {
            _logger.LogInformation("[LogOnly] would send to {Recipients} subject={Subject}",
                string.Join(",", recipients), msg.Subject);
            return;
        }

        using var client = new SmtpClient();
        try
        {
            var socketOpts = settings.UseStartTls
                ? SecureSocketOptions.StartTls
                : SecureSocketOptions.SslOnConnect;

            await client.ConnectAsync(settings.Host, settings.Port, socketOpts, ct);

            if (!string.IsNullOrEmpty(settings.Username))
                await client.AuthenticateAsync(settings.Username, settings.Password, ct);

            await client.SendAsync(message, ct);
            await client.DisconnectAsync(true, ct);

            _logger.LogInformation("Email sent to {Recipients} subject={Subject}",
                string.Join(",", recipients), msg.Subject);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send email to {Recipients} via {Host}:{Port}",
                string.Join(",", recipients), settings.Host, settings.Port);
            _notifications.OpsError(SlackChannelKind.Stack, $"Failed to send email to {string.Join(",", recipients)}", ex);
            throw;
        }
    }

    // Identity bridge — IEmailSender.SendEmailAsync(...)
    public Task SendEmailAsync(string email, string subject, string htmlMessage)
        => SendAsync(email, subject, htmlMessage);

    private static string StripHtml(string html)
        => string.IsNullOrEmpty(html)
            ? string.Empty
            : System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", " ");
}
