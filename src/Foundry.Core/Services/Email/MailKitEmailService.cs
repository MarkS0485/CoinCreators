using Foundry.Core.Models.Business;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Settings;
using Foundry.Core.Services.Slack;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Foundry.Core.Services.Email;

// MailKit-backed SMTP sender (copied from TSGBWebsite, renamespaced).
// Implements:
//   IEmailService  -  application code (controllers, jobs) calls SendAsync.
//   IEmailSender   -  ASP.NET Identity calls SendEmailAsync (registered separately in DI).
//
// Wired for ProtonMail SMTP submission. The Bridge is NOT required.
public class MailKitEmailService : IEmailService, IEmailSender
{
    private readonly IOptionsMonitor<EmailSettings> _options;
    private readonly IOptionsMonitor<BusinessOptions> _business;
    private readonly ISecretResolver _secrets;
    private readonly NotificationDispatcher _notifications;
    private readonly ILogger<MailKitEmailService> _logger;

    // IOptionsMonitor (not IOptions) so runtime edits from /Admin/Settings apply without a restart:
    // each send reads .CurrentValue, which re-binds when the settings change token fires. The SMTP password
    // is a SECRET, so it is no longer carried in EmailSettings via config (the config provider excludes
    // secrets)  -  it is resolved at send time through ISecretResolver (DB-encrypted-first -> env), falling
    // back to any appsettings-bound EmailSettings.Password so an appsettings-configured dev still works.
    public MailKitEmailService(
        IOptionsMonitor<EmailSettings> options,
        IOptionsMonitor<BusinessOptions> business,
        ISecretResolver secrets,
        NotificationDispatcher notifications,
        ILogger<MailKitEmailService> logger)
    {
        _options = options;
        _business = business;
        _secrets = secrets;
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

        using var message = BuildMessage(msg, recipients, settings);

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
            {
                // Resolve the SMTP token DB-first (operator-edited, encrypted) -> env, then fall back to any
                // appsettings-bound value so a dev box with the token in appsettings still authenticates.
                var password = _secrets.Resolve("Email:Password", "Email__Password") ?? settings.Password;
                await client.AuthenticateAsync(settings.Username, password, ct);
            }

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

    // Identity bridge  -  IEmailSender.SendEmailAsync(...).
    // ASP.NET Identity hands us a tiny HTML fragment containing a single confirm/reset link.
    // Re-render it through the shared template so confirmation / reset / change-email mails
    // match every other platform email (branded shell + a clear CTA button). If we can't find a
    // link we fall back to sending the fragment verbatim (still branded by the template shell).
    public Task SendEmailAsync(string email, string subject, string htmlMessage)
    {
        var rendered = EmailTemplate.Render(BuildIdentityContent(subject, htmlMessage), _business.CurrentValue);
        return SendAsync(new EmailMessage
        {
            To = new[] { email },
            Subject = subject,
            HtmlBody = rendered.Html,
            PlainText = rendered.Text,
        });
    }

    /// <summary>
    /// Turns Identity's tiny confirm/reset link fragment into structured <see cref="EmailContent"/>
    /// with a clear CTA button (and a paste-able fallback link). The subject decides confirm vs reset
    /// copy. Falls back to the stripped text if no link is found. Internal for tests.
    /// </summary>
    internal static EmailContent BuildIdentityContent(string subject, string htmlMessage)
    {
        try
        {
            var link = ExtractFirstHref(htmlMessage);
            var isReset = subject.Contains("password", StringComparison.OrdinalIgnoreCase);
            var ctaLabel = isReset ? "Reset your password" : "Confirm your email";
            var lead = isReset
                ? "We received a request to reset the password for your account. Use the button below to choose a new password."
                : "Please confirm your email address to finish setting up your account.";

            return new EmailContent
            {
                Title = subject,
                Heading = subject,
                Paragraphs = [lead],
                Cta = link is null ? null : new EmailCta(ctaLabel, link),
                Outro =
                [
                    new EmailParagraph(
                        "If the button doesn't work, copy and paste this link into your browser:",
                        link, link),
                    "If you didn't request this, you can safely ignore this email.",
                ],
            };
        }
        catch
        {
            // Never let template construction break an Identity flow  -  send the raw fragment.
            return new EmailContent
            {
                Title = subject,
                Heading = subject,
                Paragraphs = [StripHtml(htmlMessage).Trim()],
            };
        }
    }

    /// <summary>
    /// Builds the MIME message: always an HTML body PLUS a plaintext alternative (so clients that
    /// can't render HTML still get readable text), any attachments, and any extra RFC headers.
    /// Pure and side-effect-free so it can be unit-tested. Internal for tests.
    /// </summary>
    internal static MimeMessage BuildMessage(EmailMessage msg, IReadOnlyList<string> recipients, EmailSettings settings)
    {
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

        return message;
    }

    private static string? ExtractFirstHref(string html)
    {
        if (string.IsNullOrEmpty(html)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(
            html, "href\\s*=\\s*['\"]([^'\"]+)['\"]",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        // Identity HTML-encodes the URL (HtmlEncoder); decode so the anchor href is the real link.
        return System.Net.WebUtility.HtmlDecode(m.Groups[1].Value);
    }

    private static string StripHtml(string html)
        => string.IsNullOrEmpty(html)
            ? string.Empty
            : System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", " ");
}
