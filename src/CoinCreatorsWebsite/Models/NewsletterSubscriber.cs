using System.ComponentModel.DataAnnotations;

namespace CoinCreatorsWebsite.Models;

/// <summary>
/// One email address that opted in to the newsletter from the public site. The footer
/// form inserts these; a unique index on the normalised (lower-case) email keeps the
/// same address from double-subscribing, so re-subscribing is idempotent.
/// </summary>
public class NewsletterSubscriber
{
    public int Id { get; set; }

    /// <summary>Subscriber email, stored normalised to lower-case (the unique key).</summary>
    [Required]
    [MaxLength(256)]
    public string Email { get; set; } = string.Empty;

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Soft-unsubscribe flag; subscribers default to active.</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>The page the visitor subscribed from, when known (e.g. "/Home/Pricing").</summary>
    public string? SourcePage { get; set; }
}
