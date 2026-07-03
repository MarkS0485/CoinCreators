using Foundry.Core.Areas.Admin.Models;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Support;
using Foundry.Core.Services.Payments;
using Foundry.Core.Services.Support;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Areas.Admin.Controllers;

/// <summary>
/// Admin support queue: triage tickets, reply as staff, set status, and approve refunds. Refunds
/// are MANUAL  -  the server holds no keys and moves no coin. Approving a refund records the amount
/// OWED in the ORIGINAL crypto smallest-units the customer paid (GBP is reference only), flips the
/// order to <see cref="RefundStatus.Approved"/>, and emails both parties. The operator pays it
/// off-site and later marks it Paid with the on-chain txid.
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
public class TicketsController(
    AppDbContext db,
    UserManager<IdentityUser> userManager,
    TicketService tickets,
    ILogger<TicketsController> logger) : Controller
{
    private const int PageSize = 10;

    public async Task<IActionResult> Index(TicketStatus? status, TicketType? type, int page = 1)
    {
        if (page < 1)
        {
            page = 1;
        }

        var query = db.Tickets.AsNoTracking().AsQueryable();

        if (status is { } s)
        {
            query = query.Where(t => t.Status == s);
        }

        if (type is { } ty)
        {
            query = query.Where(t => t.Type == ty);
        }

        var total = await query.CountAsync();

        var page1 = await query
            .OrderByDescending(t => t.UpdatedUtc)
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .ToListAsync();

        var emails = await ResolveEmailsAsync(page1.Select(t => t.OwnerUserId));

        var ids = page1.Select(t => t.Id).ToList();
        var counts = await db.TicketMessages
            .Where(m => ids.Contains(m.TicketId))
            .GroupBy(m => m.TicketId)
            .Select(g => new { TicketId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.TicketId, x => x.Count);

        var rows = page1
            .Select(t => new TicketRow(
                t.Id, t.Subject, t.Type, t.Status, t.CreatedUtc, t.UpdatedUtc,
                emails.GetValueOrDefault(t.OwnerUserId, "(unknown)"),
                t.OrderId, t.CoinRequestId, counts.GetValueOrDefault(t.Id, 0)))
            .ToList();

        var vm = new TicketsIndexViewModel
        {
            Tickets = rows,
            Status = status,
            Type = type,
            Page = page,
            PageSize = PageSize,
            TotalCount = total,
        };

        return View(vm);
    }

    public async Task<IActionResult> Details(int id)
    {
        var ticket = await db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id);
        if (ticket is null)
        {
            return NotFound();
        }

        var messages = await db.TicketMessages
            .AsNoTracking()
            .Where(m => m.TicketId == id)
            .OrderBy(m => m.CreatedUtc)
            .ToListAsync();

        var ownerEmail = (await userManager.FindByIdAsync(ticket.OwnerUserId))?.Email ?? "(unknown)";

        var vm = new TicketDetailsViewModel
        {
            Ticket = ticket,
            OwnerEmail = ownerEmail,
            Messages = messages,
        };

        if (ticket.OrderId is { } oid)
        {
            vm.Order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == oid);
            if (vm.Order is { } order)
            {
                vm.RefundCoin = order.Coin;
                vm.RefundableSmallestUnits = await ResolveOriginalPaidAmountAsync(order);
            }
        }

        return View(vm);
    }

    // ---- Staff-initiated ticket (admin opens a ticket addressed to a customer) ----

    [HttpGet]
    public async Task<IActionResult> Open(string? ownerUserId, int? orderId, int? coinRequestId, CancellationToken ct)
    {
        var vm = new OpenTicketViewModel
        {
            OwnerUserId = ownerUserId ?? string.Empty,
            OrderId = orderId,
            CoinRequestId = coinRequestId,
            Customers = await LoadCustomersAsync(ct),
        };
        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Open(OpenTicketViewModel vm, CancellationToken ct)
    {
        // Validate the chosen customer actually exists before trusting the posted id.
        if (!string.IsNullOrWhiteSpace(vm.OwnerUserId) && await userManager.FindByIdAsync(vm.OwnerUserId) is null)
        {
            ModelState.AddModelError(nameof(vm.OwnerUserId), "That customer no longer exists.");
        }

        if (!ModelState.IsValid)
        {
            vm.Customers = await LoadCustomersAsync(ct);
            return View(vm);
        }

        var now = DateTime.UtcNow;
        var ticket = new Ticket
        {
            OwnerUserId = vm.OwnerUserId,
            Type = vm.Type,
            // A staff-opened ticket starts with the ball in the customer's court by default.
            Status = vm.Status,
            Subject = vm.Subject.Trim(),
            OrderId = vm.OrderId,
            CoinRequestId = vm.CoinRequestId,
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        if (ticket.Status == TicketStatus.Resolved)
        {
            ticket.ResolvedUtc = now;
        }
        db.Tickets.Add(ticket);
        await db.SaveChangesAsync(ct);

        // First message is authored by staff (mirrors the staff-author shape used in Reply/ApproveRefund).
        db.TicketMessages.Add(new TicketMessage
        {
            TicketId = ticket.Id,
            AuthorUserId = userManager.GetUserId(User) ?? string.Empty,
            AuthorIsStaff = true,
            Body = vm.Body.Trim(),
            CreatedUtc = now,
        });
        await db.SaveChangesAsync(ct);

        // Same notification path Reply uses (TicketService -> IEmailService), so the customer is emailed.
        await tickets.NotifyReplyAsync(ticket, vm.Body.Trim(), fromStaff: true, ct);

        logger.LogInformation(
            "Admin {Admin} opened staff ticket {TicketId} ({Type}) for customer {Owner}",
            User.Identity?.Name, ticket.Id, ticket.Type, ticket.OwnerUserId);

        TempData["Message"] = $"Ticket #{ticket.Id} opened and the customer has been notified.";
        return RedirectToAction(nameof(Details), new { id = ticket.Id });
    }

    /// <summary>All customers with an email on file, for the staff-ticket picker (sorted by email).</summary>
    private async Task<IReadOnlyList<CustomerOption>> LoadCustomersAsync(CancellationToken ct)
        => await userManager.Users
            .Where(u => u.Email != null)
            .OrderBy(u => u.Email)
            .Select(u => new CustomerOption(u.Id, u.Email!))
            .ToListAsync(ct);

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reply(int id, string body, TicketStatus? newStatus, CancellationToken ct)
    {
        var ticket = await db.Tickets.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (ticket is null)
        {
            return NotFound();
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            TempData["Error"] = "Please type a reply before sending.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var now = DateTime.UtcNow;
        db.TicketMessages.Add(new TicketMessage
        {
            TicketId = ticket.Id,
            AuthorUserId = userManager.GetUserId(User) ?? string.Empty,
            AuthorIsStaff = true,
            Body = body.Trim(),
            CreatedUtc = now,
        });

        // A staff reply by default puts the ball in the customer's court.
        ticket.Status = newStatus ?? TicketStatus.AwaitingCustomer;
        if (ticket.Status == TicketStatus.Resolved)
        {
            ticket.ResolvedUtc = now;
        }
        ticket.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);

        await tickets.NotifyReplyAsync(ticket, body.Trim(), fromStaff: true, ct);

        TempData["Message"] = $"Reply sent on ticket #{ticket.Id}.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetStatus(int id, TicketStatus status, CancellationToken ct)
    {
        var ticket = await db.Tickets.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (ticket is null)
        {
            return NotFound();
        }

        var now = DateTime.UtcNow;
        ticket.Status = status;
        if (status == TicketStatus.Resolved && ticket.ResolvedUtc is null)
        {
            ticket.ResolvedUtc = now;
        }
        ticket.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);

        TempData["Message"] = $"Ticket #{ticket.Id} set to {status}.";
        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>
    /// Approve the refund for a RefundRequest ticket. Records the refund OWED in the original crypto
    /// smallest-units (no on-server coin movement), flips the order to Approved, resolves the ticket,
    /// and emails both parties. The operator pays off-site and later records the txid (mark Paid).
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApproveRefund(int id, CancellationToken ct)
    {
        var ticket = await db.Tickets.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (ticket is null)
        {
            return NotFound();
        }

        if (ticket.Type != TicketType.RefundRequest || ticket.OrderId is not { } orderId)
        {
            TempData["Error"] = "This ticket is not a refund request linked to an order.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
        {
            TempData["Error"] = "The linked order no longer exists.";
            return RedirectToAction(nameof(Details), new { id });
        }

        if (order.Status != OrderStatus.Paid)
        {
            TempData["Error"] = "Only a paid order can be refunded.";
            return RedirectToAction(nameof(Details), new { id });
        }

        if (order.RefundStatus is RefundStatus.Approved or RefundStatus.Paid)
        {
            TempData["Error"] = "This order's refund has already been approved.";
            return RedirectToAction(nameof(Details), new { id });
        }

        // The refund is the ORIGINAL CRYPTO AMOUNT paid (sat/litoshi). GBP is reference only.
        // No keys, no spend  -  we only record the debt. Prefer the entity's canonical snapshot
        // (Order.SetRefundFromIntent) when a settling intent exists, so coin + amount stay single-sourced.
        var paidIntent = await GetPaidIntentAsync(order.Id);
        if (paidIntent is not null)
        {
            order.SetRefundFromIntent(paidIntent);
        }
        else
        {
            order.RefundCoin = order.Coin;
            order.RefundAmountSatoshis = order.ExpectedSatoshis;
        }
        var amount = order.RefundAmountSatoshis;
        var now = DateTime.UtcNow;

        order.RefundStatus = RefundStatus.Approved;
        order.RefundedUtc = now;

        ticket.Status = TicketStatus.Resolved;
        ticket.ResolvedUtc = now;
        ticket.UpdatedUtc = now;

        // Audit note in the thread so the customer + operators see the decision in context.
        db.TicketMessages.Add(new TicketMessage
        {
            TicketId = ticket.Id,
            AuthorUserId = userManager.GetUserId(User) ?? string.Empty,
            AuthorIsStaff = true,
            Body = $"Refund approved for order {order.OrderNumber}: {amount:N0} " +
                   $"{CoinMeta.SmallestUnitName(order.Coin)} ({CoinMeta.Name(order.Coin)})  -  the original crypto amount paid. " +
                   "Payout is processed manually off-site.",
            CreatedUtc = now,
        });

        await db.SaveChangesAsync(ct);

        await tickets.NotifyRefundApprovedAsync(
            ticket, order.OrderNumber, CoinMeta.Name(order.Coin), amount,
            CoinMeta.SmallestUnitName(order.Coin), ct);

        logger.LogInformation(
            "Admin {Admin} approved refund on ticket {TicketId} order {OrderNumber}: {Amount} {Unit}",
            User.Identity?.Name, ticket.Id, order.OrderNumber, amount, CoinMeta.SmallestUnitName(order.Coin));

        TempData["Message"] =
            $"Refund approved: {amount:N0} {CoinMeta.SmallestUnitName(order.Coin)} owed on {order.OrderNumber}. " +
            "Pay it off-site, then mark it Paid with the txid.";
        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>
    /// Record an off-site refund payout: mark the order's refund Paid and stamp the on-chain txid.
    /// Still no server coin movement  -  this just records what the operator already sent.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkRefundPaid(int id, string? txId, CancellationToken ct)
    {
        var ticket = await db.Tickets.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (ticket is null)
        {
            return NotFound();
        }

        if (ticket.OrderId is not { } orderId)
        {
            TempData["Error"] = "This ticket is not linked to an order.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null || order.RefundStatus != RefundStatus.Approved)
        {
            TempData["Error"] = "There is no approved refund to mark paid on this order.";
            return RedirectToAction(nameof(Details), new { id });
        }

        order.RefundStatus = RefundStatus.Paid;
        order.RefundTxId = string.IsNullOrWhiteSpace(txId) ? null : txId.Trim();
        order.RefundedUtc = DateTime.UtcNow;
        ticket.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        logger.LogInformation(
            "Admin {Admin} marked refund PAID on order {OrderNumber} (tx {Tx})",
            User.Identity?.Name, order.OrderNumber, order.RefundTxId ?? "(none)");

        TempData["Message"] = $"Refund on {order.OrderNumber} marked Paid.";
        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>
    /// The settling payment intent for an order (the latest confirmed/created one), or null. Used
    /// both to preview the refundable amount and to stamp the canonical refund snapshot on approval.
    /// </summary>
    private Task<PaymentIntent?> GetPaidIntentAsync(int orderId)
        => db.PaymentIntents
            .AsNoTracking()
            .Where(i => i.OrderId == orderId)
            .OrderByDescending(i => i.ConfirmedUtc ?? i.CreatedUtc)
            .FirstOrDefaultAsync();

    /// <summary>
    /// The original crypto amount the customer paid, in integer smallest-units. Prefers the paid
    /// payment intent's received amount; falls back to its expected amount, then the order's expected
    /// snapshot. All are integer sat/litoshi  -  never reconverted from GBP (fiat varies).
    /// </summary>
    private async Task<long> ResolveOriginalPaidAmountAsync(Order order)
    {
        var intent = await GetPaidIntentAsync(order.Id);
        if (intent is not null)
        {
            return intent.ReceivedSatoshis > 0 ? intent.ReceivedSatoshis : intent.ExpectedSatoshis;
        }

        return order.ExpectedSatoshis;
    }

    private async Task<Dictionary<string, string>> ResolveEmailsAsync(IEnumerable<string> userIds)
    {
        var ids = userIds.Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<string, string>();
        }

        return await userManager.Users
            .Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.Email })
            .ToDictionaryAsync(u => u.Id, u => u.Email ?? "(no email)");
    }
}
