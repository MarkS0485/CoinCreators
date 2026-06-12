using System.ComponentModel.DataAnnotations;
using Foundry.Core.Models.WhiteLabel;

namespace Foundry.Core.Models.Orders;

/// <summary>
/// The guided JACK PRE-ORDER form. The JACK suite is in development; orders are taken now as pre-orders
/// shipping on <see cref="Models.Pricing.JackExpectedDelivery"/>, secured by a non-refundable 10% deposit
/// at checkout with the balance due on delivery. The customer picks either the bundled full Suite or one or
/// more individual platforms, the with/without-updates tier, and (optionally) an existing open coin order to
/// ship together as a single package. Display/price fields are filled by the controller.
/// </summary>
public sealed class JackPreOrderViewModel
{
    /// <summary>True to pre-order the bundled full Suite (every platform); false to pick individual platforms.</summary>
    [Display(Name = "Pre-order the full Suite")]
    public bool Suite { get; set; }

    /// <summary>The selected platform names (when <see cref="Suite"/> is false); must match <see cref="Models.Pricing.AddonProducts"/> names.</summary>
    [Display(Name = "Platforms")]
    public List<string> PlatformNames { get; set; } = [];

    /// <summary>With our regular patch-file updates plan (true) or the one-off setup price (false).</summary>
    [Display(Name = "Include updates plan")]
    public bool WithUpdates { get; set; }

    /// <summary>The cryptocurrency to settle the deposit in (retail).</summary>
    [Display(Name = "Pay deposit with")]
    public PaymentCoin Coin { get; set; } = PaymentCoin.Bitcoin;

    /// <summary>An optional existing open coin order to ship together with this pre-order (a single package).</summary>
    [Display(Name = "Ship with my coin order")]
    public int? LinkCoinOrderId { get; set; }

    // ---- Filled by the controller for display ----

    /// <summary>The individual platforms offered (name + both price tiers).</summary>
    public IReadOnlyList<AddonProduct> Platforms { get; set; } = [];

    public IReadOnlyList<PaymentCoin> AvailableCoins { get; set; } = [];

    /// <summary>The customer's open coin orders that can be bundled to ship together (id + label).</summary>
    public IReadOnlyList<LinkableOrder> LinkableCoinOrders { get; set; } = [];

    public bool IsWhitelabel { get; set; }
    public int DiscountPercent { get; set; }

    public decimal SuiteNoUpdatesGbp { get; set; }
    public decimal SuiteWithUpdatesGbp { get; set; }

    /// <summary>The non-refundable deposit percentage taken at checkout (10).</summary>
    public int DepositPercent { get; set; }

    public string ExpectedDeliveryLabel { get; set; } = string.Empty;
    public string PreOrderNote { get; set; } = string.Empty;
}

/// <summary>A coin order the customer can bundle with a JACK pre-order to ship as a single package.</summary>
public sealed record LinkableOrder(int Id, string Label);

/// <summary>
/// The confirm page for a JACK pre-order. Shows the itemised total, the non-refundable 10% deposit due now,
/// the balance due on delivery, and (retail) the approximate crypto deposit amount at the live rate.
/// </summary>
public sealed record PreOrderConfirmViewModel
{
    public required Order Order { get; init; }

    /// <summary>The deposit due now (10%, non-refundable).</summary>
    public decimal DepositGbp { get; init; }

    /// <summary>The balance due on delivery (90%).</summary>
    public decimal BalanceGbp { get; init; }

    public string ExpectedDeliveryLabel { get; init; } = string.Empty;

    /// <summary>A label for the linked coin order shipping in the same package, if any.</summary>
    public string? LinkedCoinOrderLabel { get; init; }

    // ---- Retail crypto display ----

    public decimal RateGbpPerCoin { get; init; }

    /// <summary>The approximate deposit amount in the chosen coin (deposit GBP at the live rate).</summary>
    public decimal DepositCoin { get; init; }
}
