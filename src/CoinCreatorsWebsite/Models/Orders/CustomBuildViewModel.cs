using System.ComponentModel.DataAnnotations;
using CoinCreatorsWebsite.Models.WhiteLabel;
using CoinCreatorsWebsite.Services.Pricing;

namespace CoinCreatorsWebsite.Models.Orders;

/// <summary>
/// The guided custom-build REQUEST form (WS4). The customer picks a flavour (Custom Wallet £1,000 /
/// Custom Full Suite £2,000), optionally adds code-pack add-ons, names the coin and writes a free-text
/// spec. Submitting creates a manual-fulfilment <see cref="Order"/> (<see cref="Order.IsCustom"/> = true)
/// and runs it through the existing checkout → pay flow. The list/price fields are filled by the controller.
/// </summary>
public sealed class CustomBuildViewModel
{
    [Display(Name = "Coin name")]
    [Required(ErrorMessage = "Give your coin a working name.")]
    [StringLength(64)]
    public string CoinName { get; set; } = string.Empty;

    [Display(Name = "Ticker")]
    [Required(ErrorMessage = "Choose a ticker.")]
    [StringLength(12)]
    public string CoinTicker { get; set; } = string.Empty;

    /// <summary>Custom Wallet (£1,000) or Full Suite (£2,000).</summary>
    [Display(Name = "Build flavour")]
    public CustomFlavour Flavour { get; set; } = CustomFlavour.WalletOnly;

    /// <summary>
    /// The selected code-pack add-on names (must match <see cref="Models.Pricing.AddonProducts"/> names).
    /// Each adds its "no updates" price to the order total.
    /// </summary>
    [Display(Name = "Code-pack add-ons")]
    public List<string> AddonNames { get; set; } = [];

    [Display(Name = "Spec / notes")]
    [StringLength(2000, ErrorMessage = "Please keep the spec & notes under 2000 characters.")]
    public string? SpecNotes { get; set; }

    /// <summary>The cryptocurrency to settle in (retail). Ignored for white-label token billing.</summary>
    [Display(Name = "Pay with")]
    public PaymentCoin Coin { get; set; } = PaymentCoin.Bitcoin;

    // ---- Filled by the controller for display ----

    /// <summary>The code-pack options offered (Web Wallet / Exchange / Masternode / Stake Pool style).</summary>
    public IReadOnlyList<AddonProduct> Addons { get; set; } = [];

    public IReadOnlyList<PaymentCoin> AvailableCoins { get; set; } = [];

    /// <summary>True when the current account is a white-label reseller (drives the token-billing preview).</summary>
    public bool IsWhitelabel { get; set; }

    /// <summary>The white-label discount % (0 for retail).</summary>
    public int DiscountPercent { get; set; }

    /// <summary>The reseller's current token balance (white-label only).</summary>
    public int TokenBalance { get; set; }

    public decimal WalletGbp { get; set; }
    public decimal FullSuiteGbp { get; set; }

    public string UpdateSessionNote { get; set; } = string.Empty;
}

/// <summary>
/// The confirm page for a custom order. Retail accounts settle in crypto (the usual Pay flow);
/// white-label accounts are billed in WHOLE BUILD TOKENS (WS5): the £ reference, the 30% discount,
/// and the token cost are shown, and confirming deducts tokens from the balance (no crypto).
/// </summary>
public sealed record CustomConfirmViewModel
{
    public required Order Order { get; init; }

    /// <summary>The coin name captured on the spec (for display).</summary>
    public string CoinName { get; init; } = string.Empty;
    public string CoinTicker { get; init; } = string.Empty;

    // ---- White-label token billing (when IsWhitelabel) ----

    public bool IsWhitelabel { get; init; }
    public int DiscountPercent { get; init; }
    public int TokenBalance { get; init; }

    /// <summary>The full (pre-discount) GBP reference.</summary>
    public decimal ListGbp { get; init; }

    /// <summary>The discounted GBP reference (after the white-label discount).</summary>
    public decimal DiscountedGbp { get; init; }

    /// <summary>The whole tokens the white-label account is billed (rounded per WS5).</summary>
    public int TokenCost { get; init; }

    /// <summary>The unrounded token figure (for "rounded from N.NN" copy).</summary>
    public decimal RawTokens { get; init; }

    /// <summary>True when the balance is too low to cover <see cref="TokenCost"/>.</summary>
    public bool InsufficientTokens => IsWhitelabel && TokenBalance < TokenCost;

    // ---- Retail crypto display (when not whitelabel) ----

    public decimal RateGbpPerCoin { get; init; }
    public decimal TotalCoin { get; init; }
}
