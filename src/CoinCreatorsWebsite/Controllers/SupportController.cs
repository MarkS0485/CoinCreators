using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models.Support;
using CoinCreatorsWebsite.Services.Support;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace CoinCreatorsWebsite.Controllers;

/// <summary>
/// Customer-facing support tickets. A signed-in user can raise a ticket (optionally prefilled
/// from a failed build / order), list their own tickets, and reply on a thread. Every create/reply
/// notifies the business and the customer by email via <see cref="TicketService"/>. Ownership is
/// enforced on every read/write — a user only ever sees their own tickets.
/// </summary>
[Authorize]
public class SupportController(AppDbContext db, TicketService tickets) : Controller
{
    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    // ---- My tickets ----
    public async Task<IActionResult> Index()
    {
        var mine = await db.Tickets
            .AsNoTracking()
            .Where(t => t.OwnerUserId == UserId)
            .OrderByDescending(t => t.UpdatedUtc)
            .ToListAsync();

        return View(mine);
    }

    // ---- Raise a ticket ----
    [HttpGet]
    public IActionResult New(int? coinRequestId, int? orderId, TicketType? type)
    {
        var vm = new NewTicketViewModel
        {
            CoinRequestId = coinRequestId,
            OrderId = orderId,
            Type = type ?? (orderId is not null ? TicketType.RefundRequest : TicketType.AvailabilityQuery),
        };

        // A sensible prefilled subject when raised from a failed build / order context.
        if (orderId is not null)
        {
            vm.Subject = $"Refund request for order #{orderId}";
        }
        else if (coinRequestId is not null)
        {
            vm.Subject = $"Question about coin request #{coinRequestId}";
        }

        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> New(NewTicketViewModel vm, CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            return View(vm);
        }

        // Only link an order / coin request that genuinely belongs to this user.
        int? orderId = null;
        if (vm.OrderId is { } oid &&
            await db.Orders.AnyAsync(o => o.Id == oid && o.OwnerUserId == UserId, ct))
        {
            orderId = oid;
        }

        int? coinRequestId = null;
        if (vm.CoinRequestId is { } crid &&
            await db.CoinRequests.AnyAsync(r => r.Id == crid && r.OwnerUserId == UserId, ct))
        {
            coinRequestId = crid;
        }

        var now = DateTime.UtcNow;
        var ticket = new Ticket
        {
            OwnerUserId = UserId,
            OrderId = orderId,
            CoinRequestId = coinRequestId,
            Type = vm.Type,
            Status = TicketStatus.Open,
            Subject = vm.Subject.Trim(),
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        db.Tickets.Add(ticket);
        await db.SaveChangesAsync(ct);

        var message = new TicketMessage
        {
            TicketId = ticket.Id,
            AuthorUserId = UserId,
            AuthorIsStaff = false,
            Body = vm.Body.Trim(),
            CreatedUtc = now,
        };
        db.TicketMessages.Add(message);
        await db.SaveChangesAsync(ct);

        await tickets.NotifyTicketCreatedAsync(ticket, message.Body, ct);

        TempData["Message"] = $"Ticket #{ticket.Id} raised. We'll be in touch by email.";
        return RedirectToAction(nameof(Details), new { id = ticket.Id });
    }

    // ---- View + reply on a thread ----
    public async Task<IActionResult> Details(int id)
    {
        var ticket = await db.Tickets
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == id && t.OwnerUserId == UserId);

        if (ticket is null)
        {
            return NotFound();
        }

        var messages = await db.TicketMessages
            .AsNoTracking()
            .Where(m => m.TicketId == id)
            .OrderBy(m => m.CreatedUtc)
            .ToListAsync();

        return View(new TicketThreadViewModel { Ticket = ticket, Messages = messages });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reply(int id, string body, CancellationToken ct)
    {
        var ticket = await db.Tickets.FirstOrDefaultAsync(t => t.Id == id && t.OwnerUserId == UserId, ct);
        if (ticket is null)
        {
            return NotFound();
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            TempData["Error"] = "Please type a reply before sending.";
            return RedirectToAction(nameof(Details), new { id });
        }

        if (ticket.Status is TicketStatus.Closed)
        {
            TempData["Error"] = "This ticket is closed. Please raise a new ticket.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var now = DateTime.UtcNow;
        db.TicketMessages.Add(new TicketMessage
        {
            TicketId = ticket.Id,
            AuthorUserId = UserId,
            AuthorIsStaff = false,
            Body = body.Trim(),
            CreatedUtc = now,
        });

        // A customer reply re-opens the ball in our court: AwaitingCustomer -> Open.
        if (ticket.Status == TicketStatus.AwaitingCustomer)
        {
            ticket.Status = TicketStatus.Open;
        }
        ticket.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);

        await tickets.NotifyReplyAsync(ticket, body.Trim(), fromStaff: false, ct);

        TempData["Message"] = "Reply sent.";
        return RedirectToAction(nameof(Details), new { id });
    }
}

/// <summary>Form model for raising a new customer ticket.</summary>
public sealed class NewTicketViewModel
{
    public int? OrderId { get; set; }
    public int? CoinRequestId { get; set; }

    [Required]
    [Display(Name = "What do you need help with?")]
    public TicketType Type { get; set; } = TicketType.AvailabilityQuery;

    [Required(ErrorMessage = "Please give your ticket a short subject.")]
    [StringLength(120, MinimumLength = 3)]
    public string Subject { get; set; } = string.Empty;

    [Required(ErrorMessage = "Please describe what you need.")]
    [StringLength(4000, MinimumLength = 1)]
    [Display(Name = "Details")]
    public string Body { get; set; } = string.Empty;

    public IEnumerable<SelectListItem> TypeOptions { get; } =
    [
        new("Availability question", nameof(TicketType.AvailabilityQuery)),
        new("Refund request", nameof(TicketType.RefundRequest)),
        new("General", nameof(TicketType.General)),
    ];
}

/// <summary>A customer ticket plus its message thread.</summary>
public sealed class TicketThreadViewModel
{
    public Ticket Ticket { get; set; } = null!;
    public IReadOnlyList<TicketMessage> Messages { get; set; } = [];
}
