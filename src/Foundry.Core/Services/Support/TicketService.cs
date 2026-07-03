using Foundry.Core.Models.Business;
using Foundry.Core.Models.Support;
using Foundry.Core.Services.Email;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Support;

/// <summary>
/// Email notifications for the support-ticket workflow. Both the customer and the business
/// are notified on every ticket create/reply, and on a refund approval, via the same MailKit
/// <see cref="IEmailService"/> used elsewhere. All sends are best-effort: a failure is logged
/// but never blocks the ticket/refund write (the data is the source of truth, the email is a
/// courtesy). The server holds no keys and performs no coin movement  -  refund mail merely tells
/// the customer the refund has been recorded and is owed.
/// </summary>
public sealed class TicketService(
    UserManager<IdentityUser> userManager,
    IEmailService email,
    IOptions<BusinessOptions> businessOptions,
    NotificationDispatcher notifications,
    ILogger<TicketService> logger)
{
    private readonly BusinessOptions _business = businessOptions.Value;

    /// <summary>Resolve a user's email by id (null when unknown / no email on file).</summary>
    public async Task<string?> ResolveEmailAsync(string userId)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return null;
        }

        var user = await userManager.FindByIdAsync(userId);
        return user?.Email;
    }

    /// <summary>Notify the business + the ticket owner that a new ticket was raised.</summary>
    public Task NotifyTicketCreatedAsync(Ticket ticket, string firstMessageBody, CancellationToken ct = default)
    {
        var subject = $"[Ticket #{ticket.Id}] {ticket.Type}  -  {ticket.Subject}";
        var details = new List<(string, string)>
        {
            ("Ticket", $"#{ticket.Id}"),
            ("Type", ticket.Type.ToString()),
            ("Subject", ticket.Subject),
        };
        AddContext(details, ticket);

        var content = new EmailContent
        {
            Title = subject,
            Heading = "New support ticket",
            Preheader = $"#{ticket.Id}  -  {ticket.Subject}",
            Paragraphs = [$"A new {ticket.Type} support ticket has been raised."],
            Details = details,
            Outro = SplitParagraphs(firstMessageBody),
        };
        return FanOutAsync(ticket.OwnerUserId, subject, content, ct);
    }

    /// <summary>Notify the business + the owner that a reply was posted to a ticket.</summary>
    public Task NotifyReplyAsync(Ticket ticket, string body, bool fromStaff, CancellationToken ct = default)
    {
        var who = fromStaff ? "Our support team" : "The customer";
        var subject = $"[Ticket #{ticket.Id}] New reply  -  {ticket.Subject}";
        var content = new EmailContent
        {
            Title = subject,
            Heading = "New reply on your ticket",
            Preheader = $"#{ticket.Id}  -  {ticket.Subject}",
            Paragraphs = [$"{who} replied to ticket #{ticket.Id} ({ticket.Subject})."],
            Details =
            [
                ("Ticket", $"#{ticket.Id}"),
                ("Status", ticket.Status.ToString()),
            ],
            Outro = SplitParagraphs(body),
        };
        return FanOutAsync(ticket.OwnerUserId, subject, content, ct);
    }

    /// <summary>
    /// Notify the business + the owner that a refund has been APPROVED. The amount is the
    /// ORIGINAL crypto smallest-units the customer paid; GBP is reference only. No coin is moved
    /// on the server  -  payout is performed off-site by the operator.
    /// </summary>
    public Task NotifyRefundApprovedAsync(
        Ticket ticket, string orderNumber, string coinName, long amountSmallestUnits, string smallestUnitName,
        CancellationToken ct = default)
    {
        var subject = $"[Ticket #{ticket.Id}] Refund approved  -  order {orderNumber}";
        var content = new EmailContent
        {
            Title = subject,
            Heading = "Refund approved",
            Preheader = $"Refund approved for order {orderNumber}",
            Paragraphs =
            [
                $"A refund has been approved for order {orderNumber}.",
                $"The refund will be paid as the original crypto amount you paid: " +
                $"{amountSmallestUnits:N0} {smallestUnitName} ({coinName}).",
            ],
            Details =
            [
                ("Order", orderNumber),
                ("Refund", $"{amountSmallestUnits:N0} {smallestUnitName} ({coinName})"),
            ],
            Outro =
            [
                "Payout is processed manually and will be sent to your nominated address; " +
                "you'll be notified again once it has been sent.",
            ],
        };
        return FanOutAsync(ticket.OwnerUserId, subject, content, ct);
    }

    private async Task FanOutAsync(string ownerUserId, string subject, EmailContent content, CancellationToken ct)
    {
        var recipients = new List<string> { _business.Email };
        var ownerEmail = await ResolveEmailAsync(ownerUserId);
        if (!string.IsNullOrWhiteSpace(ownerEmail) &&
            !ownerEmail.Equals(_business.Email, StringComparison.OrdinalIgnoreCase))
        {
            recipients.Add(ownerEmail);
        }

        try
        {
            var rendered = EmailTemplate.Render(content, _business);
            await email.SendAsync(recipients, subject, rendered.Html, rendered.Text, ct);
        }
        catch (Exception ex)
        {
            // Best-effort: the ticket/refund is already persisted; never fail the request on mail.
            logger.LogError(ex, "Support notification send failed: {Subject}", subject);
            notifications.OpsError(SlackChannelKind.Stack, $"Support notification send failed: {subject}", ex);
        }
    }

    private static void AddContext(List<(string, string)> details, Ticket ticket)
    {
        var parts = new List<string>();
        if (ticket.OrderId is { } oid)
        {
            parts.Add($"Order #{oid}");
        }
        if (ticket.CoinRequestId is { } crid)
        {
            parts.Add($"Coin request #{crid}");
        }
        if (parts.Count > 0)
        {
            details.Add(("Linked to", string.Join(", ", parts)));
        }
    }

    private static IReadOnlyList<EmailParagraph> SplitParagraphs(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }
        return text
            .Replace("\r\n", "\n")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => new EmailParagraph(line))
            .ToList();
    }
}
