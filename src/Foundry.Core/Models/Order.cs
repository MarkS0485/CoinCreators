using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Foundry.Core.Models;

/// <summary>
/// One commercial order: the customer's purchase of a coin build (plus optional maintenance).
/// Money is held as GBP <see cref="decimal"/> (never float) and, for payment, as integer
/// satoshis snapshotted at the live rate. An order usually maps 1:1 to a <see cref="CoinRequest"/>
/// but the FK is nullable so non-coin orders can exist later.
/// </summary>
public class Order
{
    public int Id { get; set; }

    /// <summary>Human-friendly reference, e.g. <c>CG-2026-0007</c> (per-year sequence).</summary>
    public string OrderNumber { get; set; } = string.Empty;

    /// <summary>ASP.NET Identity user id of the owner.</summary>
    public string OwnerUserId { get; set; } = string.Empty;

    /// <summary>The coin spec this order pays for (nullable for future non-coin orders).</summary>
    public int? CoinRequestId { get; set; }
    public CoinRequest? CoinRequest { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    // ---- What was bought ----

    public ProductCode ProductCode { get; set; } = ProductCode.Demo;

    /// <summary>Number of modifications when <see cref="ProductCode"/> is <see cref="ProductCode.Custom"/>.</summary>
    public int ModificationCount { get; set; }

    /// <summary>
    /// Number of build tokens purchased when <see cref="ProductCode"/> is
    /// <see cref="ProductCode.CreditPack"/> (a white-label credit-pack order). Null for coin orders.
    /// On payment the <see cref="Services.Payments.PaymentMonitor"/> grants this many tokens.
    /// </summary>
    public int? TokenQuantity { get; set; }

    /// <summary>The reseller this order belongs to, when it is a Whitelabel order (for token grants/discount audit).</summary>
    public int? ResellerId { get; set; }

    public MaintenancePlan MaintenancePlan { get; set; } = MaintenancePlan.None;

    /// <summary>
    /// JSON array of itemised <see cref="OrderLine"/> records for invoice/receipt rendering.
    /// Stored rather than recomputed so an invoice always shows what was actually charged.
    /// </summary>
    public string LinesJson { get; set; } = "[]";

    public decimal SubtotalGbp { get; set; }
    public decimal TotalGbp { get; set; }
    public string Currency { get; set; } = "GBP";

    public OrderStatus Status { get; set; } = OrderStatus.Draft;

    // ---- Payment snapshot ----

    /// <summary>
    /// The cryptocurrency the customer chose to settle this order in. Defaults to Bitcoin so all
    /// existing rows keep their meaning. The GBP total is unaffected by this choice — only the
    /// crypto amount/address/explorer differ.
    /// </summary>
    public PaymentCoin Coin { get; set; } = PaymentCoin.Bitcoin;

    /// <summary>
    /// The GBP/coin rate at the moment payment was created (0 for free orders). For a Bitcoin
    /// order this is £/BTC; for a Litecoin order it is £/LTC. Named historically for BTC.
    /// </summary>
    public decimal BtcGbpRateUsed { get; set; }

    /// <summary>The expected deposit in integer satoshis (0 for free orders).</summary>
    public long ExpectedSatoshis { get; set; }

    public DateTime? PaidUtc { get; set; }
    public string? TxId { get; set; }

    public string InvoiceNumber { get; set; } = string.Empty;
    public string? ReceiptNumber { get; set; }

    // ---- Refund (crypto-denominated; manual, admin-approved) ----

    /// <summary>Where this order is in the manual refund lifecycle (defaults to <see cref="RefundStatus.None"/>).</summary>
    public RefundStatus RefundStatus { get; set; } = RefundStatus.None;

    /// <summary>
    /// The cryptocurrency the refund is owed in (defaults to the order's <see cref="Coin"/>). Refunds
    /// are paid in the ORIGINAL crypto, not GBP — fiat varies, so GBP is reference only.
    /// </summary>
    public PaymentCoin RefundCoin { get; set; } = PaymentCoin.Bitcoin;

    /// <summary>
    /// The refund amount in the ORIGINAL crypto smallest-units (satoshis / litoshi, both 1e8) — the
    /// amount the customer actually paid. GBP is reference only. 0 until a refund is recorded.
    /// </summary>
    public long RefundAmountSatoshis { get; set; }

    /// <summary>The off-site payout transaction id, recorded by the operator once the refund is paid.</summary>
    public string? RefundTxId { get; set; }

    /// <summary>When the refund was paid out (off-site), recorded by the operator.</summary>
    public DateTime? RefundedUtc { get; set; }

    // ---- Custom-build entitlement (for the later custom-coin flow) ----

    /// <summary>True when this is a bespoke custom-coin order (Custom Wallet / Full Suite).</summary>
    public bool IsCustom { get; set; }

    /// <summary>The custom-build flavour (drives the entitlement recorded on payment).</summary>
    public CustomFlavour CustomFlavour { get; set; } = CustomFlavour.None;

    /// <summary>Total update sessions the custom order is entitled to (e.g. 3 monthly sessions for a Wallet).</summary>
    public int UpdateSessionsTotal { get; set; }

    /// <summary>How many of the entitled update sessions have been consumed.</summary>
    public int UpdateSessionsUsed { get; set; }

    /// <summary>The end of the support / updates window for a custom order (e.g. +90 days from payment).</summary>
    public DateTime? SupportUntilUtc { get; set; }

    // ---- Pre-order (JACK suite: non-refundable deposit now, balance on delivery) ----

    /// <summary>
    /// True when this is a JACK pre-order: the customer pays a non-refundable <see cref="DepositGbp"/>
    /// (10%) at checkout and the <see cref="BalanceGbp"/> on delivery. The software is in development and
    /// ships on <see cref="ExpectedDeliveryUtc"/>.
    /// </summary>
    public bool IsPreOrder { get; set; }

    /// <summary>Expected delivery date for a pre-order (UTC); seeded from <see cref="Pricing.JackExpectedDelivery"/>.</summary>
    public DateTime? ExpectedDeliveryUtc { get; set; }

    /// <summary>The non-refundable deposit (10% of <see cref="TotalGbp"/>) taken at checkout on a pre-order.</summary>
    public decimal DepositGbp { get; set; }

    /// <summary>The balance (90% of <see cref="TotalGbp"/>) due on delivery; the refundable portion if cancelled.</summary>
    public decimal BalanceGbp { get; set; }

    /// <summary>True once the pre-order deposit has cleared (order moves to <see cref="OrderStatus.AwaitingBalance"/>).</summary>
    public bool DepositPaid { get; set; }

    /// <summary>True once the pre-order balance has cleared on delivery (order moves to <see cref="OrderStatus.Paid"/>).</summary>
    public bool BalancePaid { get; set; }

    /// <summary>
    /// The <see cref="PaymentIntent.Id"/> of the intent that settled the DEPOSIT. Recorded so the later
    /// balance settlement can unambiguously identify the balance intent (any other Paid intent on the order),
    /// independent of timing. Null until the deposit clears.
    /// </summary>
    public int? DepositIntentId { get; set; }

    /// <summary>
    /// When a coin build is ordered at the same time as a JACK pre-order, the two orders are linked so they
    /// ship together as a single package. This is the id of the OTHER order (the coin order on a JACK
    /// pre-order, or the JACK pre-order on the coin order). Null when the order ships on its own.
    /// </summary>
    public int? LinkedCoinOrderId { get; set; }

    // ---- Continuous update schedule (CoinUpdateScheduler, task #35) ----

    /// <summary>
    /// When the scheduled "continuous update" job for this order is next due (UTC). Seeded on the
    /// first paid build to the next clockwork slot for the <see cref="MaintenancePlan"/> cadence
    /// (anchored to the paid time-of-day) and advanced one cadence each successful run, so updates
    /// fire at the same time each period. Null when the plan is <see cref="MaintenancePlan.None"/>
    /// (never scheduled) or before the first paid build has seeded it.
    /// </summary>
    public DateTime? NextUpdateDueUtc { get; set; }

    /// <summary>When the most recent scheduled update run finished (Updated/UpToDate/blocked/failed), UTC.</summary>
    public DateTime? LastUpdateUtc { get; set; }

    /// <summary>
    /// The classified outcome of the most recent scheduled update run — the engine status
    /// (<c>updated</c>|<c>uptodate</c>|<c>blocked-on-upstream</c>|<c>failed</c>), or a short
    /// portal-side reason (e.g. <c>no-agent</c>, <c>disabled</c>). Surfaced in the admin Updates view.
    /// </summary>
    [StringLength(64)]
    public string? LastUpdateStatus { get; set; }

    /// <summary>
    /// The upstream base ref the coin was last (re)built against — the <c>PreviousBaseRef</c> the next
    /// Update job hands the engine to distinguish <c>updated</c> from <c>uptodate</c>. Seeded from the
    /// catalog's pinned commit on the first paid build; advanced to the resolved current ref on each
    /// successful update.
    /// </summary>
    [StringLength(128)]
    public string? LastUpdateBaseRef { get; set; }

    /// <summary>
    /// Optimistic claim/lock: when the scheduler claims this order for an update run it stamps the
    /// claim time here and clears it when the run finishes. A non-null value older than the claim
    /// timeout means a crashed run that may be reclaimed; this stops two scans double-running one order.
    /// </summary>
    public DateTime? UpdateClaimedUtc { get; set; }

    // ---- Delivery / GitHub (a later wave) ----

    /// <summary>The private GitHub repo provisioned for this order, once created (<c>{OrderNumber}-{CoinName}</c>).</summary>
    public string? RepoUrl { get; set; }

    /// <summary>True once the customer has been granted access to <see cref="RepoUrl"/>.</summary>
    public bool RepoAccessGranted { get; set; }

    /// <summary>
    /// Compact, machine-readable key=value;… string for OTHER SYSTEMS (the "flags at the end of
    /// the data"). Built by <see cref="BuildFlags"/>. Stable, documented format — see that method.
    /// </summary>
    public string Flags { get; set; } = string.Empty;

    // ---- Helpers ----

    private static readonly JsonSerializerOptions LinesJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    /// <summary>Deserialise <see cref="LinesJson"/> into the itemised lines (empty list on any error).</summary>
    public IReadOnlyList<OrderLine> GetLines()
    {
        if (string.IsNullOrWhiteSpace(LinesJson))
        {
            return [];
        }
        try
        {
            return JsonSerializer.Deserialize<List<OrderLine>>(LinesJson, LinesJsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Store the itemised lines into <see cref="LinesJson"/>.</summary>
    public void SetLines(IEnumerable<OrderLine> lines)
        => LinesJson = JsonSerializer.Serialize(lines.ToList(), LinesJsonOptions);

    /// <summary>
    /// Records that this order's refund should be the ORIGINAL crypto amount the customer paid,
    /// taken from the settling <paramref name="paidIntent"/> (its coin + the satoshis actually
    /// received, falling back to the expected amount). GBP is reference only — the refund is
    /// denominated in the original crypto. Sets <see cref="RefundCoin"/> and
    /// <see cref="RefundAmountSatoshis"/> but leaves <see cref="RefundStatus"/> for the admin flow to set.
    /// </summary>
    public void SetRefundFromIntent(PaymentIntent paidIntent)
    {
        ArgumentNullException.ThrowIfNull(paidIntent);
        RefundCoin = paidIntent.Coin;
        var paidSats = paidIntent.ReceivedSatoshis > 0 ? paidIntent.ReceivedSatoshis : paidIntent.ExpectedSatoshis;
        RefundAmountSatoshis = paidSats > 0 ? paidSats : ExpectedSatoshis;
    }

    /// <summary>
    /// Builds the canonical machine-readable <see cref="Flags"/> string. Format is a stable,
    /// semicolon-separated list of <c>key=value</c> pairs (no spaces), keys in this fixed order:
    /// <code>
    /// order=CG-2026-0007;product=custom;mods=2;maintenance=weekly;currency=gbp;
    /// subtotal_gbp=108.00;total_gbp=108.00;coin=litecoin;sats=270000000;rate_gbp_btc=60.00;
    /// status=paid;paid=1;txid=&lt;hex or empty&gt;
    /// </code>
    /// Values are invariant-culture; GBP amounts are 2dp; <c>paid</c> is 1/0. <c>coin</c> is
    /// <c>bitcoin</c>|<c>litecoin</c>; <c>sats</c> is the integer smallest-units (sat/litoshi, both
    /// 1e8) and <c>rate_gbp_btc</c> is the £/coin rate snapshotted for the chosen coin (key kept
    /// historically). Add-ons are listed (unpriced) as <c>addons=web_wallet,exchange</c> only when
    /// present. Downstream systems parse by splitting on ';' then '='. Single producer of that string.
    /// </summary>
    public string BuildFlags(IReadOnlyList<string>? addons = null)
    {
        var sb = new StringBuilder();
        void Add(string key, string value) => sb.Append(key).Append('=').Append(value).Append(';');

        Add("order", OrderNumber);
        Add("product", ProductCode.ToString().ToLowerInvariant());
        Add("mods", ModificationCount.ToString(CultureInfo.InvariantCulture));
        if (TokenQuantity is { } tq)
        {
            Add("tokens", tq.ToString(CultureInfo.InvariantCulture));
        }
        Add("maintenance", MaintenancePlan.ToString().ToLowerInvariant());
        Add("currency", Currency.ToLowerInvariant());
        Add("subtotal_gbp", SubtotalGbp.ToString("0.00", CultureInfo.InvariantCulture));
        Add("total_gbp", TotalGbp.ToString("0.00", CultureInfo.InvariantCulture));
        Add("coin", Coin.ToString().ToLowerInvariant());
        Add("sats", ExpectedSatoshis.ToString(CultureInfo.InvariantCulture));
        Add("rate_gbp_btc", BtcGbpRateUsed.ToString("0.00", CultureInfo.InvariantCulture));
        Add("status", Status.ToString().ToLowerInvariant());
        Add("paid", Status == OrderStatus.Paid ? "1" : "0");
        Add("txid", TxId ?? string.Empty);

        if (addons is { Count: > 0 })
        {
            Add("addons", string.Join(',', addons));
        }

        // Trim trailing ';' for a clean, canonical string.
        if (sb.Length > 0 && sb[^1] == ';')
        {
            sb.Length--;
        }
        return sb.ToString();
    }
}

/// <summary>One itemised line on an invoice/receipt. All money is GBP decimal.</summary>
public sealed class OrderLine
{
    public string Description { get; set; } = string.Empty;
    public decimal UnitGbp { get; set; }
    public int Qty { get; set; } = 1;
    public decimal LineGbp { get; set; }
}
