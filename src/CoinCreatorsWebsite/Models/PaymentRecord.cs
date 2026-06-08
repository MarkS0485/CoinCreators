namespace CoinCreatorsWebsite.Models;

/// <summary>
/// A payment attempt recorded by the payment seam. Unused while everything is free,
/// but present so the schema does not need a migration when a real provider lands.
/// </summary>
public class PaymentRecord
{
    public int Id { get; set; }

    public int CoinRequestId { get; set; }
    public CoinRequest? CoinRequest { get; set; }

    /// <summary>Name of the provider that handled the charge (e.g. "FreeDemo", "Stripe").</summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>Amount charged, in the provider's smallest currency unit. Zero for the free demo.</summary>
    public decimal Amount { get; set; }

    /// <summary>Provider-reported status (e.g. "Succeeded", "Failed").</summary>
    public string Status { get; set; } = string.Empty;

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
