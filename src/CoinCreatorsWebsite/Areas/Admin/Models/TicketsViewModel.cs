using CoinCreatorsWebsite.Models;
using CoinCreatorsWebsite.Models.Support;

namespace CoinCreatorsWebsite.Areas.Admin.Models;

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
