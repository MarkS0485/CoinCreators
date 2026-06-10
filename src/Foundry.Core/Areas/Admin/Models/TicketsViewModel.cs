using System.ComponentModel.DataAnnotations;
using Foundry.Core.Models;
using Foundry.Core.Models.Support;

namespace Foundry.Core.Areas.Admin.Models;

/// <summary>Filterable queue of all support tickets across all customers.</summary>
public sealed class TicketsIndexViewModel
{
    public IReadOnlyList<TicketRow> Tickets { get; set; } = [];

    // Active filters (echoed back into the form).
    public TicketStatus? Status { get; set; }
    public TicketType? Type { get; set; }

    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 25;
    public int TotalCount { get; set; }
    public int TotalPages => PageSize <= 0 ? 1 : (int)Math.Ceiling(TotalCount / (double)PageSize);
}

/// <summary>One row in the admin ticket queue.</summary>
public sealed record TicketRow(
    int Id, string Subject, TicketType Type, TicketStatus Status,
    DateTime CreatedUtc, DateTime UpdatedUtc, string OwnerEmail,
    int? OrderId, int? CoinRequestId, int MessageCount);

/// <summary>Full thread for one ticket, with staff actions and refund context.</summary>
public sealed class TicketDetailsViewModel
{
    public Ticket Ticket { get; set; } = null!;
    public string OwnerEmail { get; set; } = "(unknown)";
    public IReadOnlyList<TicketMessage> Messages { get; set; } = [];

    /// <summary>The linked commercial order, when this ticket references one (for refund handling).</summary>
    public Order? Order { get; set; }

    /// <summary>
    /// The original crypto amount paid for the linked order, in integer smallest-units
    /// (sat/litoshi), taken from the order's paid intent. This is what a refund would be paid as.
    /// </summary>
    public long RefundableSmallestUnits { get; set; }

    /// <summary>The coin the linked order was paid in (drives the smallest-unit name + label).</summary>
    public PaymentCoin RefundCoin { get; set; } = PaymentCoin.Bitcoin;

    /// <summary>True when this is a refund-type ticket on a paid order that has not yet been refunded.</summary>
    public bool CanApproveRefund =>
        Ticket.Type == TicketType.RefundRequest &&
        Order is { Status: OrderStatus.Paid } &&
        Order.RefundStatus is RefundStatus.None or RefundStatus.Requested;
}

/// <summary>
/// Staff-initiated ticket form: an admin opens a ticket ADDRESSED TO a customer, with an optional
/// linked order/coin-request, a subject and the first (staff-authored) message. Posting creates the
/// ticket owned by the chosen customer and emails them via the same notification path as a reply.
/// </summary>
public sealed class OpenTicketViewModel
{
    /// <summary>The customer's identity user id (selected from the picker, keyed by email).</summary>
    [Required(ErrorMessage = "Pick a customer to address this ticket to.")]
    [Display(Name = "Customer")]
    public string OwnerUserId { get; set; } = string.Empty;

    [Display(Name = "Ticket type")]
    public TicketType Type { get; set; } = TicketType.General;

    [Display(Name = "Initial status")]
    public TicketStatus Status { get; set; } = TicketStatus.AwaitingCustomer;

    [Required(ErrorMessage = "Enter a subject.")]
    [StringLength(200)]
    public string Subject { get; set; } = string.Empty;

    [Display(Name = "Linked order")]
    public int? OrderId { get; set; }

    [Display(Name = "Linked coin request")]
    public int? CoinRequestId { get; set; }

    [Required(ErrorMessage = "Write the first message to the customer.")]
    [StringLength(8000)]
    [Display(Name = "First message")]
    public string Body { get; set; } = string.Empty;

    /// <summary>Customer choices for the picker: (user id, email), sorted by email.</summary>
    public IReadOnlyList<CustomerOption> Customers { get; set; } = [];
}

/// <summary>One selectable customer in the staff-ticket picker.</summary>
public sealed record CustomerOption(string UserId, string Email);
