using System.ComponentModel.DataAnnotations;

namespace CoinCreatorsWebsite.Models.WhiteLabel;

/// <summary>
/// A white-label reseller account. Created when an admin marks an existing ASP.NET Identity user
/// as Whitelabel (no self-serve). Holds the issued HMAC API credentials, the prepaid build-token
/// balance, and the per-account checkout discount. There is no funds custody here — credits are
/// purchased through the normal crypto order flow and spent via the HMAC API.
/// </summary>
public class Reseller
{
    public int Id { get; set; }

    /// <summary>The ASP.NET Identity user id this reseller account is tied to (1:1).</summary>
    [Required]
    public string OwnerUserId { get; set; } = string.Empty;

    /// <summary>The reseller's trading / business name (shown on the portal + admin).</summary>
    [StringLength(200)]
    public string BusinessName { get; set; } = string.Empty;

    /// <summary>The PUBLIC API key id sent in <c>X-CC-Key</c>. Unique; safe to display.</summary>
    [Required]
    [StringLength(64)]
    public string ApiKeyId { get; set; } = string.Empty;

    /// <summary>
    /// The API secret, DataProtection-encrypted at rest. The plaintext is shown to the reseller
    /// exactly ONCE at issue/rotation; thereafter only this protected form is stored. The HMAC
    /// validator unprotects it to verify signatures, so it cannot be a one-way hash.
    /// </summary>
    [Required]
    public string ApiSecretProtected { get; set; } = string.Empty;

    /// <summary>
    /// Percentage discount applied at checkout to the NON-token products this account buys (tokens
    /// themselves are sold at the volume-tier price). Seeded from
    /// <see cref="WhiteLabelOptions.DefaultDiscountPercent"/>. Default 30%.
    /// </summary>
    public int DiscountPercent { get; set; } = 30;

    /// <summary>Prepaid build-token balance. 1 token = 1 build of any complexity. Decremented per API build.</summary>
    public int TokenBalance { get; set; }

    /// <summary>When false, the reseller is unmarked: the API key stops authenticating and no discount applies.</summary>
    public bool Active { get; set; } = true;

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Last time a request authenticated with this key (telemetry only).</summary>
    public DateTime? LastSeenUtc { get; set; }

    /// <summary>The append-only credit ledger for this reseller.</summary>
    public ICollection<CreditLedgerEntry> Ledger { get; set; } = new List<CreditLedgerEntry>();
}
