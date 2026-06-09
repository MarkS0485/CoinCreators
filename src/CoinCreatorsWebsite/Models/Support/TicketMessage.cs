using System.ComponentModel.DataAnnotations;

namespace CoinCreatorsWebsite.Models.Support;

/// <summary>
/// One threaded message on a <see cref="Ticket"/>. Authored by either the customer or a staff
/// member (<see cref="AuthorIsStaff"/>); ordered by <see cref="CreatedUtc"/>.
/// </summary>
public class TicketMessage
{
    public int Id { get; set; }

    public int TicketId { get; set; }
    public Ticket? Ticket { get; set; }

    /// <summary>ASP.NET Identity user id of the author (customer or staff).</summary>
    [Required]
    public string AuthorUserId { get; set; } = string.Empty;

    /// <summary>True when this message was written by a staff member, false for the customer.</summary>
    public bool AuthorIsStaff { get; set; }

    [Required]
    [StringLength(8000)]
    public string Body { get; set; } = string.Empty;

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
