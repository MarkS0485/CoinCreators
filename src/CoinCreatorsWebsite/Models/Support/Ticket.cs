using System.ComponentModel.DataAnnotations;

namespace CoinCreatorsWebsite.Models.Support;

/// <summary>Why a <see cref="Ticket"/> was raised.</summary>
public enum TicketType
{
    /// <summary>A pre-build availability question (e.g. "can you build base X with mod Y?").</summary>
    AvailabilityQuery,

    /// <summary>A request for a refund against an order (admin-approved; refund paid off-site).</summary>
    RefundRequest,

    /// <summary>Any other support request.</summary>
    General,
}

/// <summary>The lifecycle state of a <see cref="Ticket"/>.</summary>
public enum TicketStatus
{
    /// <summary>Open and awaiting staff action.</summary>
    Open,

    /// <summary>Staff have replied; awaiting a response from the customer.</summary>
    AwaitingCustomer,

    /// <summary>Resolved (a resolution was provided); may be reopened by a further reply.</summary>
    Resolved,

    /// <summary>Closed — no further action.</summary>
    Closed,
}

/// <summary>
/// A customer support ticket — the spine entity for the support/refund flow. A ticket optionally
/// references an <see cref="Order"/> (e.g. a refund request) and/or a <see cref="CoinRequest"/>
/// (e.g. a failed build), carries a typed reason and a status, and threads one or more
/// <see cref="TicketMessage"/> rows. The customer-facing UI and the admin queue (built by another
/// agent) code against these fields; the schema/spine is owned here.
/// </summary>
public class Ticket
{
    public int Id { get; set; }

    /// <summary>ASP.NET Identity user id of the customer who owns this ticket.</summary>
    [Required]
    public string OwnerUserId { get; set; } = string.Empty;

    /// <summary>The order this ticket relates to (e.g. a refund request), if any.</summary>
    public int? OrderId { get; set; }

    /// <summary>The coin build this ticket relates to (e.g. a failed build), if any.</summary>
    public int? CoinRequestId { get; set; }

    public TicketType Type { get; set; } = TicketType.General;

    public TicketStatus Status { get; set; } = TicketStatus.Open;

    [Required]
    [StringLength(200)]
    public string Subject { get; set; } = string.Empty;

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>When the ticket was marked <see cref="TicketStatus.Resolved"/>, if it has been.</summary>
    public DateTime? ResolvedUtc { get; set; }

    /// <summary>The threaded conversation on this ticket (oldest first).</summary>
    public ICollection<TicketMessage> Messages { get; set; } = new List<TicketMessage>();
}
