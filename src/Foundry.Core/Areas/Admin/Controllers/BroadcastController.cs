using System.Net.Http.Headers;
using System.Text;
using Foundry.Core.Areas.Admin.Models;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Services.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Areas.Admin.Controllers;

/// <summary>
/// Admin <c>Broadcast</c> tool: lets the operator spend BTC/LTC from a private key THEY hold to
/// settle a manual refund (or any payout). The defining property is that the private key NEVER
/// leaves the browser  -  the WIF is pasted into the page, the address is derived and the transaction
/// is built + signed entirely client-side with bitcore-lib (see <c>Views/Broadcast/Index.cshtml</c>).
/// This controller only ever sees the FINISHED, already-signed raw transaction hex, which it relays
/// to a public Esplora broadcast endpoint. It stores no keys and moves no coin of its own  -  exactly
/// like the rest of the payment stack (the server holds no private keys).
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
public sealed class BroadcastController(
    AppDbContext db,
    IHttpClientFactory httpClientFactory,
    ILogger<BroadcastController> logger) : Controller
{
    // ---- Public Esplora broadcast bases (POST {base}/tx with the raw hex as the body) ----
    // These speak the same Esplora REST dialect the receive-side EsploraClient already uses.
    private const string BtcMainnetBase = "https://blockstream.info/api";
    private const string BtcTestnetBase = "https://blockstream.info/testnet/api";
    private const string LtcMainnetBase = "https://litecoinspace.org/api";
    // LTC has no widely-available public testnet Esplora; the UI disables LTC testnet and the
    // server refuses it defensively.

    /// <summary>
    /// Render the tool. When <paramref name="orderId"/> (or legacy <paramref name="ticketId"/>) points
    /// at a refund-APPROVED order, pre-fill the destination/amount/coin from the order's existing
    /// refund fields so the operator can settle that refund. The pre-fill is convenience only and
    /// never includes any key.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Index(int? orderId, int? ticketId, CancellationToken ct)
    {
        var coins = SupportedCoins();

        // A ticketId is accepted for convenience (a refund ticket links to an order); resolve it.
        if (orderId is null && ticketId is { } tid)
        {
            orderId = await db.Tickets.AsNoTracking()
                .Where(t => t.Id == tid)
                .Select(t => t.OrderId)
                .FirstOrDefaultAsync(ct);
        }

        if (orderId is { } oid)
        {
            var order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == oid, ct);
            // Only pre-fill from an order whose refund has been APPROVED (debt recorded, not yet paid).
            if (order is { RefundStatus: RefundStatus.Approved })
            {
                return View(new BroadcastViewModel
                {
                    Coins = coins,
                    SelectedCoin = order.RefundCoin,
                    // The customer's payout address is not stored server-side here; the operator
                    // pastes it from the ticket. Amount + coin ARE known, so pre-fill those.
                    PrefillAddress = null,
                    PrefillAmountSmallest = order.RefundAmountSatoshis,
                    PrefillAmountCoin = CoinMeta.ToCoinString(order.RefundAmountSatoshis),
                    OrderId = order.Id,
                    OrderNumber = order.OrderNumber,
                    RefundStatusText = order.RefundStatus.ToString(),
                });
            }
        }

        return View(new BroadcastViewModel { Coins = coins });
    }

    /// <summary>
    /// Relay-only broadcast. Validates that <paramref name="rawTxHex"/> is plausible signed-tx hex,
    /// then POSTs it verbatim to the public Esplora broadcast endpoint for the chosen coin/network.
    /// Returns the upstream txid (success) or the upstream error text. Never receives or stores a key.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Relay(string coin, string network, string rawTxHex, CancellationToken ct)
    {
        var hex = (rawTxHex ?? string.Empty).Trim();

        if (!TryResolveBroadcastBase(coin, network, out var baseUrl, out var resolveError))
        {
            return BadRequest(resolveError);
        }

        if (!IsPlausibleRawTxHex(hex))
        {
            return BadRequest("The raw transaction is not valid hex (or is too short to be a signed transaction).");
        }

        var client = httpClientFactory.CreateClient(nameof(BroadcastController));
        client.Timeout = TimeSpan.FromSeconds(30);

        try
        {
            using var content = new StringContent(hex, Encoding.ASCII);
            content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");

            using var response = await client.PostAsync($"{baseUrl}/tx", content, ct);
            var body = (await response.Content.ReadAsStringAsync(ct)).Trim();

            if (!response.IsSuccessStatusCode)
            {
                // Esplora returns the rejection reason as plain text  -  surface it to the operator.
                logger.LogWarning(
                    "Broadcast relay rejected by upstream ({Status}) for {Coin}/{Network}: {Body}",
                    (int)response.StatusCode, coin, network, body);
                return BadRequest($"Upstream rejected the transaction ({(int)response.StatusCode}): {Truncate(body, 400)}");
            }

            // On success Esplora returns the bare txid (64 hex chars).
            logger.LogInformation(
                "Admin {Admin} broadcast {Coin}/{Network} tx {TxId}",
                User.Identity?.Name, coin, network, body);

            return Ok(body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogError(ex, "Broadcast relay transport failure for {Coin}/{Network}", coin, network);
            return StatusCode(502, $"Could not reach the broadcast service: {ex.Message}");
        }
    }

    /// <summary>
    /// Optional: record an already-broadcast refund txid against the order, reusing the SAME order
    /// refund fields the Tickets flow uses (<see cref="Order.RefundTxId"/> + <see cref="RefundStatus.Paid"/>),
    /// so refund state stays single-sourced. This does NOT re-implement the refund state machine: it only
    /// performs the same terminal "mark paid + stamp txid" step <c>TicketsController.MarkRefundPaid</c> does,
    /// and only on an order that is already <see cref="RefundStatus.Approved"/>.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RecordRefundTx(int orderId, string? txId, CancellationToken ct)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null || order.RefundStatus != RefundStatus.Approved)
        {
            return BadRequest("There is no approved refund to mark paid on this order.");
        }

        // Same terminal transition as TicketsController.MarkRefundPaid  -  no duplicated state logic.
        order.RefundStatus = RefundStatus.Paid;
        order.RefundTxId = string.IsNullOrWhiteSpace(txId) ? null : txId.Trim();
        order.RefundedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        logger.LogInformation(
            "Admin {Admin} recorded broadcast refund tx {Tx} on order {OrderNumber} (via Broadcast tool)",
            User.Identity?.Name, order.RefundTxId ?? "(none)", order.OrderNumber);

        return Ok($"Refund on {order.OrderNumber} marked Paid.");
    }

    // ---- Helpers ----

    /// <summary>The coins the Broadcast tool offers, single-sourced from <see cref="CoinMeta"/>.</summary>
    private static IReadOnlyList<CoinOption> SupportedCoins() =>
    [
        ToOption(PaymentCoin.Bitcoin),
        ToOption(PaymentCoin.Litecoin),
    ];

    private static CoinOption ToOption(PaymentCoin coin) => new(
        coin,
        CoinMeta.Name(coin),
        CoinMeta.Ticker(coin),
        CoinMeta.SmallestUnitName(coin),
        CoinMeta.Hrp(coin));

    /// <summary>
    /// Resolves the Esplora broadcast base for a coin/network pair. <paramref name="coin"/> is
    /// <c>btc</c>|<c>ltc</c>; <paramref name="network"/> is <c>mainnet</c>|<c>testnet</c>. LTC testnet
    /// is unsupported and refused.
    /// </summary>
    private static bool TryResolveBroadcastBase(string? coin, string? network, out string baseUrl, out string error)
    {
        baseUrl = string.Empty;
        error = string.Empty;
        var c = (coin ?? string.Empty).Trim().ToLowerInvariant();
        var n = (network ?? "mainnet").Trim().ToLowerInvariant();
        var testnet = n is "testnet" or "test";

        switch (c)
        {
            case "btc" or "bitcoin":
                baseUrl = testnet ? BtcTestnetBase : BtcMainnetBase;
                return true;
            case "ltc" or "litecoin":
                if (testnet)
                {
                    error = "Litecoin testnet is not supported by the broadcast service.";
                    return false;
                }
                baseUrl = LtcMainnetBase;
                return true;
            default:
                error = "Unknown coin. Choose Bitcoin (btc) or Litecoin (ltc).";
                return false;
        }
    }

    /// <summary>
    /// True when <paramref name="hex"/> looks like a signed raw transaction: even-length, all hex,
    /// and long enough to be a real transaction (a minimal signed tx is well over 100 bytes). This is
    /// a sanity guard, not a consensus check  -  the upstream node does the authoritative validation.
    /// </summary>
    private static bool IsPlausibleRawTxHex(string hex)
    {
        if (string.IsNullOrEmpty(hex) || hex.Length % 2 != 0 || hex.Length < 100)
        {
            return false;
        }
        foreach (var ch in hex)
        {
            var isHex = ch is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';
            if (!isHex)
            {
                return false;
            }
        }
        return true;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "...";
}
