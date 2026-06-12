using System.Security.Claims;
using System.Text.Json;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Business;
using Foundry.Core.Models.Orders;
using Foundry.Core.Models.Recipe;
using Foundry.Core.Services;
using Foundry.Core.Services.Api;
using Foundry.Core.Services.Payments;
using Foundry.Core.Services.Pricing;
using Foundry.Core.Services.Recipe;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Controllers;

/// <summary>
/// The commercial order pipeline: Checkout (pick product/maintenance, see GBP + live BTC) →
/// Confirm (finalise; free £0 settles instantly, paid snapshots the rate and goes to Pay) →
/// order history, invoices and receipts.
/// </summary>
[Authorize]
public class OrdersController(
    AppDbContext db,
    PricingService pricing,
    IBtcRateService rate,
    ICryptoRateService cryptoRate,
    OrderNumberService orderNumbers,
    PaymentService paymentService,
    IBuildHandoff handoff,
    IRecipeValidationService recipeValidation,
    RecipeAssembler recipeAssembler,
    UserManager<IdentityUser> userManager,
    ResellerService resellers,
    Foundry.Core.Services.Email.IEmailService email,
    IOptions<BusinessOptions> businessOptions,
    ILogger<OrdersController> logger) : Controller
{
    private readonly BusinessOptions _business = businessOptions.Value;

    private static readonly JsonSerializerOptions RecipeFormJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    // ---- Order history ----
    public async Task<IActionResult> Index()
    {
        var orders = await db.Orders
            .Where(o => o.OwnerUserId == UserId)
            .OrderByDescending(o => o.CreatedUtc)
            .ToListAsync();

        return View(orders);
    }

    // ---- Checkout: choose product + maintenance ----
    [HttpGet]
    public async Task<IActionResult> Checkout(int coinRequestId)
    {
        var request = await GetOwnedRequest(coinRequestId);
        if (request is null)
        {
            return NotFound();
        }

        // Seed the product from the spec's tier so the demo/paid choice is sensible by default.
        var available = paymentService.EnabledCoins();
        var vm = new CheckoutViewModel
        {
            CoinRequestId = request.Id,
            CoinName = request.Name,
            CoinTicker = request.Ticker,
            ProductCode = request.Tier == CoinTier.Demo ? ProductCode.Demo : ProductCode.Mirror,
            ModificationCount = 0,
            MaintenancePlan = MaintenancePlan.Monthly,
            Coin = available.Count > 0 ? available[0] : PaymentCoin.Bitcoin,
            // Authoritative unsafe-value count from the saved spec (server-side; never the client).
            UnsafeValueCount = request.UnsafeValueCount,
        };

        await PopulateQuoteAsync(vm);
        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Checkout(CheckoutViewModel vm)
    {
        var request = await GetOwnedRequest(vm.CoinRequestId);
        if (request is null)
        {
            return NotFound();
        }

        vm.CoinName = request.Name;
        vm.CoinTicker = request.Ticker;
        // Authoritative unsafe-value count comes from the saved spec, NOT the posted hidden field.
        vm.UnsafeValueCount = request.UnsafeValueCount;

        // Validate the chosen payment coin is actually offered; fall back to the first enabled coin.
        var available = paymentService.EnabledCoins();
        if (available.Count > 0 && !available.Contains(vm.Coin))
        {
            vm.Coin = available[0];
        }

        // Modification groups apply to the Base coin (Mirror). Demo is a fixed clone (no groups).
        if (vm.ProductCode == ProductCode.Demo)
        {
            vm.ModificationCount = 0;
            ModelState.Remove(nameof(vm.ModificationCount));
        }
        else
        {
            vm.ModificationCount = Math.Max(0, vm.ModificationCount);
        }

        if (!ModelState.IsValid)
        {
            await PopulateQuoteAsync(vm);
            return View(vm);
        }

        // Demo limit: at most DemoLimitPerYear free demos per user per rolling 365 days.
        if (vm.ProductCode == ProductCode.Demo)
        {
            var demos = await CountDemosThisYearAsync();
            if (demos >= Models.Pricing.DemoLimitPerYear)
            {
                vm.DemoLimitReached = true;
                vm.DemosThisYear = demos;
                await PopulateQuoteAsync(vm);
                ModelState.AddModelError(string.Empty,
                    $"Free demos are limited to {Models.Pricing.DemoLimitPerYear} per year. You have used {demos}. Choose a paid product instead.");
                return View(vm);
            }
        }

        var reseller = await resellers.GetByUserAsync(UserId);
        var discount = reseller?.DiscountPercent ?? 0;
        var quote = pricing.BuildQuote(vm.ProductCode, vm.ModificationCount, vm.MaintenancePlan, discount, request.UnsafeValueCount);

        // Reuse an existing Draft order for this request, else create one.
        var order = await db.Orders
            .Where(o => o.CoinRequestId == request.Id && o.OwnerUserId == UserId && o.Status == OrderStatus.Draft)
            .OrderByDescending(o => o.CreatedUtc)
            .FirstOrDefaultAsync();

        if (order is null)
        {
            order = new Order
            {
                OrderNumber = await orderNumbers.NextOrderNumberAsync(),
                OwnerUserId = UserId,
                CoinRequestId = request.Id,
                CreatedUtc = DateTime.UtcNow,
                Status = OrderStatus.Draft,
            };
            order.InvoiceNumber = OrderNumberService.InvoiceNumber(order);
            db.Orders.Add(order);
        }

        order.ProductCode = vm.ProductCode;
        order.ModificationCount = vm.ProductCode == ProductCode.Demo ? 0 : Math.Max(0, vm.ModificationCount);
        order.MaintenancePlan = vm.MaintenancePlan;
        order.Coin = vm.Coin;
        order.ResellerId = reseller?.Id;
        order.SetLines(quote.Lines);
        order.SubtotalGbp = quote.SubtotalGbp;
        order.TotalGbp = quote.TotalGbp;
        // ExpectedSatoshis/rate are snapshotted at Confirm (when the price locks), not here.
        order.Flags = order.BuildFlags();

        // Mirror the chosen tier back onto the spec (Demo vs Paid).
        request.Tier = vm.ProductCode == ProductCode.Demo ? CoinTier.Demo : CoinTier.Paid;

        await db.SaveChangesAsync();

        return RedirectToAction(nameof(Confirm), new { id = order.Id });
    }

    // ---- Live price preview (JSON) for the checkout page ----
    [HttpGet]
    public async Task<IActionResult> Quote(ProductCode productCode, int modificationCount, MaintenancePlan maintenancePlan, PaymentCoin coin = PaymentCoin.Bitcoin, int coinRequestId = 0)
    {
        var count = productCode == ProductCode.Demo ? 0 : Math.Max(0, modificationCount);
        var discount = (await resellers.GetByUserAsync(UserId))?.DiscountPercent ?? 0;
        // Authoritative unsafe-value count from the owned spec (server-side), so the live preview's
        // £10-per-override line matches what checkout will charge. 0 when no/owned request supplied.
        var unsafeCount = coinRequestId > 0
            ? (await GetOwnedRequest(coinRequestId))?.UnsafeValueCount ?? 0
            : 0;
        var quote = pricing.BuildQuote(productCode, count, maintenancePlan, discount, unsafeCount);
        return Json(new
        {
            lines = quote.Lines.Select(l => new { l.Description, unitGbp = l.UnitGbp, l.Qty, lineGbp = l.LineGbp }),
            subtotalGbp = quote.SubtotalGbp,
            totalGbp = quote.TotalGbp,
            totalGbpDisplay = Models.Pricing.Gbp(quote.TotalGbp),
            // Per-coin crypto equivalent + rate for the chosen coin.
            coin = coin.ToString(),
            coinTicker = Services.Payments.CoinMeta.Ticker(coin),
            totalCoin = cryptoRate.GbpToCoin(coin, quote.TotalGbp).ToString("0.########"),
            rateGbpPerCoin = cryptoRate.GbpPer(coin),
            // Retained BTC fields for any BTC-only consumer.
            totalBtc = rate.GbpToBtc(quote.TotalGbp).ToString("0.########"),
            rateGbpPerBtc = rate.GbpPerBtc,
        });
    }

    // ---- Confirm: finalise the order ----
    [HttpGet]
    public async Task<IActionResult> Confirm(int id)
    {
        var order = await GetOwnedOrderWithRequest(id);
        if (order is null)
        {
            return NotFound();
        }

        // Already-finalised orders just show their current state.
        if (order.Status == OrderStatus.AwaitingPayment && order.CoinRequestId is { } crid)
        {
            return RedirectToAction("Pay", "Coins", new { id = crid });
        }
        if (order.Status == OrderStatus.Paid)
        {
            return RedirectToAction(nameof(Receipt), new { id = order.Id });
        }

        ViewData["RateGbpPerCoin"] = cryptoRate.GbpPer(order.Coin);
        ViewData["TotalCoin"] = cryptoRate.GbpToCoin(order.Coin, order.TotalGbp);
        return View(order);
    }

    [HttpPost, ActionName("Confirm")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmPost(int id)
    {
        var order = await GetOwnedOrderWithRequest(id);
        if (order is null)
        {
            return NotFound();
        }

        if (order.Status != OrderStatus.Draft)
        {
            // Idempotent: route to the right place for an already-finalised order.
            if (order.Status == OrderStatus.AwaitingPayment && order.CoinRequestId is { } awid)
            {
                return RedirectToAction("Pay", "Coins", new { id = awid });
            }
            return RedirectToAction(nameof(Index));
        }

        var request = order.CoinRequest;
        if (request is null)
        {
            TempData["Error"] = "This order is not linked to a coin spec.";
            return RedirectToAction(nameof(Index));
        }

        // Re-validate the spec against the real engine before any commitment / build handoff.
        if (TryAssembleRecipe(request, out var recipeJson))
        {
            var result = recipeValidation.Validate(recipeJson);
            if (!result.IsValid)
            {
                logger.LogWarning("Order {OrderNumber} spec failed engine validation at confirm ({Count} error(s))",
                    order.OrderNumber, result.Errors.Count());
                TempData["Error"] = "This coin spec is no longer valid for the build engine: "
                    + string.Join("; ", result.Errors.Select(e => $"{e.Code}: {e.Message}"))
                    + ". Please submit a corrected spec.";
                return RedirectToAction(nameof(Confirm), new { id });
            }
        }

        // ---- Free path: £0 total settles instantly (free demo, no paid maintenance) ----
        if (order.TotalGbp <= 0m)
        {
            order.Status = OrderStatus.Paid;
            order.PaidUtc = DateTime.UtcNow;
            order.BtcGbpRateUsed = cryptoRate.GbpPer(order.Coin);
            order.ExpectedSatoshis = 0;
            order.ReceiptNumber = OrderNumberService.ReceiptNumber(order);
            order.Flags = order.BuildFlags();

            // Record a zero-amount payment for the ledger, mirroring the old free-demo path.
            db.PaymentRecords.Add(new PaymentRecord
            {
                CoinRequestId = request.Id,
                Provider = "FreeDemo",
                Amount = 0m,
                Status = "Succeeded",
                CreatedUtc = DateTime.UtcNow,
            });

            request.Status = CoinRequestStatus.Queued;
            await db.SaveChangesAsync();

            await handoff.QueueAsync(request);
            logger.LogInformation("Order {OrderNumber} settled free (£0); request {RequestId} queued",
                order.OrderNumber, request.Id);

            await SendReceiptEmailAsync(order);

            TempData["Message"] = $"Order {order.OrderNumber} confirmed (free). \"{request.Name}\" is queued for the next build.";
            return RedirectToAction(nameof(Receipt), new { id = order.Id });
        }

        // ---- Paid path: lock the crypto amount at the chosen coin's live rate and allocate an address ----
        order.BtcGbpRateUsed = cryptoRate.GbpPer(order.Coin);
        order.ExpectedSatoshis = cryptoRate.ToSmallestUnit(order.Coin, order.TotalGbp);
        order.Flags = order.BuildFlags();
        await db.SaveChangesAsync();

        var allocation = await paymentService.AllocateAsync(request, order.Coin, order);
        var coinName = Services.Payments.CoinMeta.Name(order.Coin);
        switch (allocation.Outcome)
        {
            case AllocationOutcome.NotConfigured:
                TempData["Error"] = $"{coinName} payments are not configured yet. Please try again later.";
                return RedirectToAction(nameof(Confirm), new { id });

            case AllocationOutcome.NoAddressAvailable:
                TempData["Error"] = "All payment slots are currently in use. Please try again in a few minutes.";
                return RedirectToAction(nameof(Confirm), new { id });

            default:
                order.Status = OrderStatus.AwaitingPayment;
                order.Flags = order.BuildFlags();
                request.Status = CoinRequestStatus.AwaitingPayment;
                await db.SaveChangesAsync();
                logger.LogInformation(
                    "Order {OrderNumber} awaiting {Coin} payment: £{Total} = {Units} {Unit} @ {Rate} £/{Ticker} (intent {IntentId}, address {Address})",
                    order.OrderNumber, order.Coin, order.TotalGbp, order.ExpectedSatoshis,
                    Services.Payments.CoinMeta.SmallestUnitName(order.Coin), order.BtcGbpRateUsed,
                    Services.Payments.CoinMeta.Ticker(order.Coin), allocation.Intent!.Id, allocation.Intent.Address);
                return RedirectToAction("Pay", "Coins", new { id = request.Id });
        }
    }

    // ---- Invoice (owner-only, printable) ----
    public async Task<IActionResult> Invoice(int id)
    {
        var order = await GetOwnedOrderWithRequest(id);
        if (order is null)
        {
            return NotFound();
        }

        string? depositAddress = null;
        if (order.Status == OrderStatus.AwaitingPayment && order.CoinRequestId is { } crid)
        {
            var intent = await paymentService.GetActiveIntentAsync(crid);
            depositAddress = intent?.Address;
        }

        return View(new OrderDocumentViewModel
        {
            Order = order,
            OwnerEmail = await OwnerEmailAsync(),
            DepositAddress = depositAddress,
            Business = _business,
        });
    }

    // ---- Receipt (owner-only, paid orders, printable) ----
    public async Task<IActionResult> Receipt(int id)
    {
        var order = await GetOwnedOrderWithRequest(id);
        if (order is null)
        {
            return NotFound();
        }

        // A fully-paid order, or a JACK pre-order whose deposit has cleared (the deposit receipt), can show
        // a receipt; anything else has nothing to receipt yet.
        var hasReceipt = order.Status == OrderStatus.Paid || (order.IsPreOrder && order.DepositPaid);
        if (!hasReceipt)
        {
            TempData["Message"] = "No receipt yet — this order has not been paid.";
            return RedirectToAction(nameof(Invoice), new { id });
        }

        return View(new OrderDocumentViewModel
        {
            Order = order,
            OwnerEmail = await OwnerEmailAsync(),
            Business = _business,
        });
    }

    // ---- Custom-coin confirm (bespoke £1,000 / £2,000 orders; manual fulfilment) ----

    /// <summary>
    /// Confirm a bespoke custom order (created by <see cref="CustomController"/>). White-label accounts
    /// see the token-billing breakdown (WS5); retail accounts see the crypto reference. The order has no
    /// <see cref="Order.CoinRequestId"/> so payment never enqueues an automated build.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> CustomConfirm(int id)
    {
        var order = await GetOwnedOrderAsync(id);
        if (order is null || !order.IsCustom)
        {
            return NotFound();
        }

        if (order.Status == OrderStatus.Paid)
        {
            return RedirectToAction(nameof(Receipt), new { id = order.Id });
        }
        if (order.Status == OrderStatus.AwaitingPayment)
        {
            return RedirectToAction(nameof(CustomPay), new { id = order.Id });
        }

        return View(await BuildCustomConfirmVmAsync(order));
    }

    [HttpPost, ActionName("CustomConfirm")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CustomConfirmPost(int id)
    {
        var order = await GetOwnedOrderAsync(id);
        if (order is null || !order.IsCustom)
        {
            return NotFound();
        }
        if (order.Status != OrderStatus.Draft)
        {
            // Idempotent: route an already-finalised order to the right place.
            return order.Status == OrderStatus.Paid
                ? RedirectToAction(nameof(Receipt), new { id = order.Id })
                : RedirectToAction(nameof(CustomPay), new { id = order.Id });
        }

        var reseller = await resellers.GetByUserAsync(UserId);

        // ---- White-label: bill in WHOLE BUILD TOKENS (WS5), no crypto. ----
        if (reseller is not null)
        {
            var cost = pricing.ToWholeTokens(order.SubtotalGbp, reseller.DiscountPercent);
            if (reseller.TokenBalance < cost.Tokens)
            {
                TempData["Error"] =
                    $"This order costs {cost.Tokens} build tokens but your balance is {reseller.TokenBalance}. Buy more credits and try again.";
                return RedirectToAction(nameof(CustomConfirm), new { id = order.Id });
            }

            // Deduct the whole-token cost as a Spend ledger entry carrying this order id, IDEMPOTENTLY:
            // a retry after the tokens were taken but before the order was marked Paid is a no-op (the
            // existing Spend for this order is detected), closing any double-deduct window.
            var spend = await resellers.SpendTokensForOrderAsync(
                reseller.Id, cost.Tokens, order.Id, order.OrderNumber,
                $"Custom order {order.OrderNumber} ({cost.Tokens} tokens; £{cost.DiscountedGbp:0.00} @ {reseller.DiscountPercent}% off)");
            if (spend == ResellerService.SpendOutcome.InsufficientBalance)
            {
                TempData["Error"] = "Your token balance changed; please review and confirm again.";
                return RedirectToAction(nameof(CustomConfirm), new { id = order.Id });
            }

            var now = DateTime.UtcNow;
            order.Status = OrderStatus.Paid;
            order.PaidUtc = now;
            order.Currency = "TOKENS";
            order.TokenQuantity = cost.Tokens;
            order.SupportUntilUtc = now.AddDays(Models.Pricing.CustomSupportDays);
            order.ReceiptNumber = OrderNumberService.ReceiptNumber(order);
            order.ExpectedSatoshis = 0;
            order.BtcGbpRateUsed = 0;
            order.Flags = order.BuildFlags();
            await db.SaveChangesAsync();

            logger.LogInformation(
                "Custom order {OrderNumber} settled in {Tokens} tokens for reseller {ResellerId} (manual fulfilment)",
                order.OrderNumber, cost.Tokens, reseller.Id);

            await SendReceiptEmailAsync(order);

            TempData["Message"] =
                $"Order {order.OrderNumber} confirmed — {cost.Tokens} build tokens deducted. Our team will be in touch to start your custom build.";
            return RedirectToAction(nameof(Receipt), new { id = order.Id });
        }

        // ---- Retail: settle in crypto via the credit-pack-style allocation (no CoinRequest). ----
        order.BtcGbpRateUsed = cryptoRate.GbpPer(order.Coin);
        order.ExpectedSatoshis = cryptoRate.ToSmallestUnit(order.Coin, order.TotalGbp);
        order.Flags = order.BuildFlags();
        await db.SaveChangesAsync();

        var allocation = await paymentService.AllocateForOrderAsync(order, order.Coin);
        switch (allocation.Outcome)
        {
            case AllocationOutcome.NotConfigured:
                TempData["Error"] = $"{Services.Payments.CoinMeta.Name(order.Coin)} payments are not configured yet. Please try again later.";
                return RedirectToAction(nameof(CustomConfirm), new { id = order.Id });
            case AllocationOutcome.NoAddressAvailable:
                TempData["Error"] = "All payment slots are currently in use. Please try again in a few minutes.";
                return RedirectToAction(nameof(CustomConfirm), new { id = order.Id });
            default:
                order.Status = OrderStatus.AwaitingPayment;
                order.Flags = order.BuildFlags();
                await db.SaveChangesAsync();
                return RedirectToAction(nameof(CustomPay), new { id = order.Id });
        }
    }

    // ---- Custom-coin Pay (retail crypto deposit for a CoinRequest-less custom order) ----
    [HttpGet]
    public async Task<IActionResult> CustomPay(int id)
    {
        var order = await GetOwnedOrderAsync(id);
        if (order is null || !order.IsCustom)
        {
            return NotFound();
        }
        if (order.Status == OrderStatus.Draft)
        {
            return RedirectToAction(nameof(CustomConfirm), new { id = order.Id });
        }

        // Reconcile: the PaymentMonitor marks the deposit's intent Paid but does not finalise a
        // non-credit-pack, CoinRequest-less order — so settle it here (idempotent) before rendering.
        await TryFinaliseCustomCryptoAsync(order);

        if (order.Status == OrderStatus.Paid)
        {
            return RedirectToAction(nameof(Receipt), new { id = order.Id });
        }

        var intent = await paymentService.GetActiveIntentForOrderAsync(order.Id);
        ViewData["Intent"] = intent;
        ViewData["CoinName"] = Services.Payments.CoinMeta.Name(order.Coin);
        ViewData["CoinTicker"] = Services.Payments.CoinMeta.Ticker(order.Coin);
        return View(order);
    }

    /// <summary>JSON status poll for the custom Pay page (mirrors the credit-pack poll).</summary>
    [HttpGet]
    public async Task<IActionResult> CustomPayStatus(int id)
    {
        var order = await GetOwnedOrderAsync(id);
        if (order is null || !order.IsCustom)
        {
            return NotFound();
        }

        await TryFinaliseCustomCryptoAsync(order);

        var intent = await paymentService.GetActiveIntentForOrderAsync(order.Id);
        return Json(new
        {
            orderStatus = order.Status.ToString(),
            paid = order.Status == OrderStatus.Paid,
            received = intent?.ReceivedSatoshis ?? 0,
            expected = intent?.ExpectedSatoshis ?? order.ExpectedSatoshis,
        });
    }

    /// <summary>
    /// Settles a retail (crypto) custom order once its deposit has cleared, IDEMPOTENTLY. The
    /// background <see cref="Services.Payments.PaymentMonitor"/> marks the deposit's
    /// <see cref="PaymentIntent"/> Paid, but it does not finalise a CoinRequest-less, non-credit-pack
    /// order — so this owned-side reconciliation flips the order to Paid, stamps the receipt + refund
    /// basis, and re-anchors the entitlement window from the payment date. Custom builds are
    /// manual-fulfilment, so nothing is enqueued. No-op for already-Paid or white-label (token) orders.
    /// </summary>
    private async Task TryFinaliseCustomCryptoAsync(Order order)
    {
        if (order.Status == OrderStatus.Paid || order.Currency == "TOKENS")
        {
            return;
        }

        var paidIntent = await db.PaymentIntents
            .Where(i => i.OrderId == order.Id && i.Status == PaymentStatus.Paid)
            .OrderByDescending(i => i.ConfirmedUtc)
            .FirstOrDefaultAsync();
        if (paidIntent is null)
        {
            return;
        }

        var now = DateTime.UtcNow;
        order.Status = OrderStatus.Paid;
        order.PaidUtc = paidIntent.ConfirmedUtc ?? now;
        order.TxId = paidIntent.ConfirmedTxId;
        order.ReceiptNumber ??= OrderNumberService.ReceiptNumber(order);
        order.SetRefundFromIntent(paidIntent);
        order.SupportUntilUtc = (paidIntent.ConfirmedUtc ?? now).AddDays(Models.Pricing.CustomSupportDays);
        order.Flags = order.BuildFlags();
        await db.SaveChangesAsync();

        logger.LogInformation(
            "Custom order {OrderNumber} finalised Paid from intent {IntentId} (manual fulfilment; no build enqueued)",
            order.OrderNumber, paidIntent.Id);

        await SendReceiptEmailAsync(order);
    }

    // ---- JACK pre-order: 10% non-refundable deposit now, 90% balance on delivery ----

    /// <summary>
    /// Confirm a JACK pre-order (created by <see cref="JackController"/>): shows the itemised total, the
    /// non-refundable 10% deposit due now and the 90% balance due on delivery. The order has no
    /// <see cref="Order.CoinRequestId"/>; only the deposit is charged here.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> PreOrderConfirm(int id)
    {
        var order = await GetOwnedOrderAsync(id);
        if (order is null || !order.IsPreOrder)
        {
            return NotFound();
        }
        if (order.Status != OrderStatus.Draft)
        {
            // Deposit already taken (or in progress): route to the deposit Pay page.
            return RedirectToAction(nameof(PreOrderPay), new { id = order.Id });
        }
        return View(await BuildPreOrderConfirmVmAsync(order));
    }

    [HttpPost, ActionName("PreOrderConfirm")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PreOrderConfirmPost(int id)
    {
        var order = await GetOwnedOrderAsync(id);
        if (order is null || !order.IsPreOrder)
        {
            return NotFound();
        }
        if (order.Status != OrderStatus.Draft)
        {
            return RedirectToAction(nameof(PreOrderPay), new { id = order.Id });
        }

        // Only the DEPOSIT is charged at checkout (the balance is taken on delivery). Snapshot the rate
        // and allocate a payment intent for the deposit amount only.
        order.BtcGbpRateUsed = cryptoRate.GbpPer(order.Coin);
        order.ExpectedSatoshis = cryptoRate.ToSmallestUnit(order.Coin, order.DepositGbp);
        order.Flags = order.BuildFlags();
        await db.SaveChangesAsync();

        var allocation = await paymentService.AllocateForOrderAsync(order, order.Coin);
        switch (allocation.Outcome)
        {
            case AllocationOutcome.NotConfigured:
                TempData["Error"] = $"{CoinMeta.Name(order.Coin)} payments are not configured yet. Please try again later.";
                return RedirectToAction(nameof(PreOrderConfirm), new { id = order.Id });
            case AllocationOutcome.NoAddressAvailable:
                TempData["Error"] = "All payment slots are currently in use. Please try again in a few minutes.";
                return RedirectToAction(nameof(PreOrderConfirm), new { id = order.Id });
            default:
                order.Status = OrderStatus.AwaitingPayment;
                order.Flags = order.BuildFlags();
                await db.SaveChangesAsync();
                return RedirectToAction(nameof(PreOrderPay), new { id = order.Id });
        }
    }

    /// <summary>The deposit Pay page for a JACK pre-order: shows the crypto deposit to send and polls for it.</summary>
    [HttpGet]
    public async Task<IActionResult> PreOrderPay(int id)
    {
        var order = await GetOwnedOrderAsync(id);
        if (order is null || !order.IsPreOrder)
        {
            return NotFound();
        }
        if (order.Status == OrderStatus.Draft)
        {
            return RedirectToAction(nameof(PreOrderConfirm), new { id = order.Id });
        }

        await TryFinalisePreOrderDepositAsync(order);

        var intent = await paymentService.GetActiveIntentForOrderAsync(order.Id);
        ViewData["Intent"] = intent;
        ViewData["CoinName"] = CoinMeta.Name(order.Coin);
        ViewData["CoinTicker"] = CoinMeta.Ticker(order.Coin);
        return View(order);
    }

    /// <summary>JSON status poll for the pre-order deposit Pay page.</summary>
    [HttpGet]
    public async Task<IActionResult> PreOrderPayStatus(int id)
    {
        var order = await GetOwnedOrderAsync(id);
        if (order is null || !order.IsPreOrder)
        {
            return NotFound();
        }

        await TryFinalisePreOrderDepositAsync(order);

        var intent = await paymentService.GetActiveIntentForOrderAsync(order.Id);
        return Json(new
        {
            orderStatus = order.Status.ToString(),
            depositPaid = order.DepositPaid,
            received = intent?.ReceivedSatoshis ?? 0,
            expected = intent?.ExpectedSatoshis ?? order.ExpectedSatoshis,
        });
    }

    /// <summary>
    /// Settles a JACK pre-order's DEPOSIT once it clears, IDEMPOTENTLY: flips the order to
    /// <see cref="OrderStatus.AwaitingBalance"/>, marks <see cref="Order.DepositPaid"/>, and stamps the
    /// deposit receipt. The deposit is NON-REFUNDABLE, so (unlike a normal order) no refund basis is
    /// recorded from the deposit intent. The 90% balance is taken on delivery (admin-driven). No-op once
    /// the deposit is already recorded.
    /// </summary>
    private async Task TryFinalisePreOrderDepositAsync(Order order)
    {
        if (!order.IsPreOrder || order.DepositPaid || order.Status == OrderStatus.Paid)
        {
            return;
        }

        var paidIntent = await db.PaymentIntents
            .Where(i => i.OrderId == order.Id && i.Status == PaymentStatus.Paid)
            .OrderByDescending(i => i.ConfirmedUtc)
            .FirstOrDefaultAsync();
        if (paidIntent is null)
        {
            return;
        }

        var now = DateTime.UtcNow;
        order.DepositPaid = true;
        order.DepositIntentId = paidIntent.Id; // remember which intent settled the deposit
        order.Status = OrderStatus.AwaitingBalance;
        order.PaidUtc = paidIntent.ConfirmedUtc ?? now; // deposit-cleared time
        order.TxId = paidIntent.ConfirmedTxId;
        order.ReceiptNumber ??= OrderNumberService.ReceiptNumber(order);
        // Deposit is non-refundable — deliberately do NOT call SetRefundFromIntent here.
        order.Flags = order.BuildFlags();
        await db.SaveChangesAsync();

        logger.LogInformation(
            "JACK pre-order {OrderNumber} deposit cleared (intent {IntentId}); awaiting balance, expected delivery {Delivery:yyyy-MM-dd}",
            order.OrderNumber, paidIntent.Id, order.ExpectedDeliveryUtc);

        await SendReceiptEmailAsync(order);
    }

    /// <summary>
    /// Pay the remaining balance of a JACK pre-order (the 90% due on delivery). Shows the crypto amount to
    /// send once a balance payment has been started, or a "pay balance" prompt otherwise. Settles the order
    /// to <see cref="OrderStatus.Paid"/> when the balance clears.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> PreOrderBalance(int id)
    {
        var order = await GetOwnedOrderAsync(id);
        if (order is null || !order.IsPreOrder)
        {
            return NotFound();
        }
        if (!order.DepositPaid && order.Status != OrderStatus.AwaitingBalance)
        {
            // Deposit not taken yet — send them through the deposit flow first.
            return RedirectToAction(nameof(PreOrderPay), new { id = order.Id });
        }

        await TryFinalisePreOrderBalanceAsync(order);
        if (order.Status == OrderStatus.Paid)
        {
            return RedirectToAction(nameof(Receipt), new { id = order.Id });
        }

        var intent = await paymentService.GetActiveIntentForOrderAsync(order.Id);
        ViewData["Intent"] = intent;
        ViewData["CoinName"] = CoinMeta.Name(order.Coin);
        ViewData["CoinTicker"] = CoinMeta.Ticker(order.Coin);
        return View(order);
    }

    [HttpPost, ActionName("PreOrderBalance")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PreOrderBalancePost(int id)
    {
        var order = await GetOwnedOrderAsync(id);
        if (order is null || !order.IsPreOrder || order.Status != OrderStatus.AwaitingBalance)
        {
            return NotFound();
        }

        // Allocate a fresh intent for the BALANCE amount. The deposit intent is already Paid, so the
        // allocator creates a new AwaitingDeposit intent for this order rather than reusing the deposit one.
        order.BtcGbpRateUsed = cryptoRate.GbpPer(order.Coin);
        order.ExpectedSatoshis = cryptoRate.ToSmallestUnit(order.Coin, order.BalanceGbp);
        await db.SaveChangesAsync();

        var allocation = await paymentService.AllocateForOrderAsync(order, order.Coin);
        if (allocation.Outcome != AllocationOutcome.Allocated)
        {
            TempData["Error"] = allocation.Outcome == AllocationOutcome.NoAddressAvailable
                ? "All payment slots are currently in use. Please try again in a few minutes."
                : $"{CoinMeta.Name(order.Coin)} payments are not configured yet. Please try again later.";
        }
        return RedirectToAction(nameof(PreOrderBalance), new { id = order.Id });
    }

    /// <summary>JSON status poll for the pre-order balance Pay page.</summary>
    [HttpGet]
    public async Task<IActionResult> PreOrderBalanceStatus(int id)
    {
        var order = await GetOwnedOrderAsync(id);
        if (order is null || !order.IsPreOrder)
        {
            return NotFound();
        }

        await TryFinalisePreOrderBalanceAsync(order);

        var intent = await paymentService.GetActiveIntentForOrderAsync(order.Id);
        return Json(new
        {
            orderStatus = order.Status.ToString(),
            paid = order.Status == OrderStatus.Paid,
            received = intent?.ReceivedSatoshis ?? 0,
            expected = intent?.ExpectedSatoshis ?? order.ExpectedSatoshis,
        });
    }

    /// <summary>
    /// Settles a JACK pre-order's BALANCE once it clears, IDEMPOTENTLY: flips
    /// <see cref="OrderStatus.AwaitingBalance"/> → <see cref="OrderStatus.Paid"/>, marks
    /// <see cref="Order.BalancePaid"/>, and records the refund basis from the BALANCE intent only (the
    /// deposit is non-refundable). The balance intent is identified as the Paid intent allocated AFTER the
    /// deposit cleared (<see cref="Order.PaidUtc"/> holds the deposit-cleared time until the balance settles),
    /// so the already-Paid deposit intent is never mistaken for the balance.
    /// </summary>
    private async Task TryFinalisePreOrderBalanceAsync(Order order)
    {
        if (!order.IsPreOrder || order.Status != OrderStatus.AwaitingBalance)
        {
            return;
        }

        // The balance intent is any Paid intent on this order that is NOT the one that settled the deposit.
        var balanceIntent = await db.PaymentIntents
            .Where(i => i.OrderId == order.Id && i.Status == PaymentStatus.Paid && i.Id != order.DepositIntentId)
            .OrderByDescending(i => i.ConfirmedUtc)
            .FirstOrDefaultAsync();
        if (balanceIntent is null)
        {
            return;
        }

        var now = DateTime.UtcNow;
        order.BalancePaid = true;
        order.Status = OrderStatus.Paid;
        order.PaidUtc = balanceIntent.ConfirmedUtc ?? now;
        order.TxId = balanceIntent.ConfirmedTxId;
        order.ReceiptNumber ??= OrderNumberService.ReceiptNumber(order);
        // Only the balance is refundable (deposit is non-refundable) — record the balance crypto as the basis.
        order.SetRefundFromIntent(balanceIntent);
        order.Flags = order.BuildFlags();
        await db.SaveChangesAsync();

        logger.LogInformation(
            "JACK pre-order {OrderNumber} balance cleared (intent {IntentId}); order fully paid",
            order.OrderNumber, balanceIntent.Id);

        await SendReceiptEmailAsync(order);
    }

    private async Task<PreOrderConfirmViewModel> BuildPreOrderConfirmVmAsync(Order order)
    {
        string? linkedLabel = null;
        if (order.LinkedCoinOrderId is { } lid)
        {
            var linked = await db.Orders.FirstOrDefaultAsync(o => o.Id == lid);
            if (linked is not null)
            {
                linkedLabel = linked.OrderNumber + " — " + linked.ProductCode;
            }
        }

        return new PreOrderConfirmViewModel
        {
            Order = order,
            DepositGbp = order.DepositGbp,
            BalanceGbp = order.BalanceGbp,
            ExpectedDeliveryLabel = Models.Pricing.JackExpectedDeliveryLabel,
            LinkedCoinOrderLabel = linkedLabel,
            RateGbpPerCoin = cryptoRate.GbpPer(order.Coin),
            DepositCoin = cryptoRate.GbpToCoin(order.Coin, order.DepositGbp),
        };
    }

    private async Task<CustomConfirmViewModel> BuildCustomConfirmVmAsync(Order order)
    {
        var reseller = await resellers.GetByUserAsync(UserId);
        // The custom order is deliberately not FK-linked to its spec (so it never auto-queues). For
        // display only, find the Submitted spec by this user created closest to the order (within a
        // short window) — never used for any commitment, just to show the coin name/ticker.
        var lo = order.CreatedUtc.AddSeconds(-30);
        var hi = order.CreatedUtc.AddSeconds(30);
        var spec = await db.CoinRequests
            .Where(r => r.OwnerUserId == UserId
                        && r.Status == CoinRequestStatus.Submitted
                        && r.CreatedUtc >= lo && r.CreatedUtc <= hi)
            .OrderByDescending(r => r.CreatedUtc)
            .FirstOrDefaultAsync();

        var vm = new CustomConfirmViewModel
        {
            Order = order,
            CoinName = spec?.Name ?? string.Empty,
            CoinTicker = spec?.Ticker ?? string.Empty,
            IsWhitelabel = reseller is not null,
            DiscountPercent = reseller?.DiscountPercent ?? 0,
            TokenBalance = reseller?.TokenBalance ?? 0,
            ListGbp = order.SubtotalGbp,
            RateGbpPerCoin = cryptoRate.GbpPer(order.Coin),
            TotalCoin = cryptoRate.GbpToCoin(order.Coin, order.TotalGbp),
        };

        if (reseller is not null)
        {
            var cost = pricing.ToWholeTokens(order.SubtotalGbp, reseller.DiscountPercent);
            vm = vm with { DiscountedGbp = cost.DiscountedGbp, TokenCost = cost.Tokens, RawTokens = cost.RawTokens };
        }
        return vm;
    }

    private Task<Order?> GetOwnedOrderAsync(int id)
        => db.Orders.FirstOrDefaultAsync(o => o.Id == id && o.OwnerUserId == UserId);

    // ---- Helpers ----

    private async Task PopulateQuoteAsync(CheckoutViewModel vm)
    {
        var count = vm.ProductCode == ProductCode.Demo ? 0 : Math.Max(0, vm.ModificationCount);
        var discount = (await resellers.GetByUserAsync(UserId))?.DiscountPercent ?? 0;
        var quote = pricing.BuildQuote(vm.ProductCode, count, vm.MaintenancePlan, discount, vm.UnsafeValueCount);
        vm.Lines = quote.Lines;
        vm.SubtotalGbp = quote.SubtotalGbp;
        vm.TotalGbp = quote.TotalGbp;

        vm.AvailableCoins = paymentService.EnabledCoins();
        if (vm.AvailableCoins.Count > 0 && !vm.AvailableCoins.Contains(vm.Coin))
        {
            vm.Coin = vm.AvailableCoins[0];
        }
        vm.RateGbpPerCoin = cryptoRate.GbpPer(vm.Coin);
        vm.TotalCoin = cryptoRate.GbpToCoin(vm.Coin, quote.TotalGbp);

        vm.RateGbpPerBtc = rate.GbpPerBtc;
        vm.TotalBtc = rate.GbpToBtc(quote.TotalGbp);
        vm.DemosThisYear = await CountDemosThisYearAsync();
        vm.DemoLimitReached = vm.ProductCode == ProductCode.Demo
            && vm.DemosThisYear >= Models.Pricing.DemoLimitPerYear;
    }

    /// <summary>Count this user's Demo orders in the last rolling 365 days (Draft excluded).</summary>
    private async Task<int> CountDemosThisYearAsync()
    {
        var since = DateTime.UtcNow.AddDays(-365);
        return await db.Orders.CountAsync(o =>
            o.OwnerUserId == UserId
            && o.ProductCode == ProductCode.Demo
            && o.Status != OrderStatus.Draft
            && o.Status != OrderStatus.Cancelled
            && o.CreatedUtc >= since);
    }

    private Task<CoinRequest?> GetOwnedRequest(int id)
        => db.CoinRequests.FirstOrDefaultAsync(r => r.Id == id && r.OwnerUserId == UserId);

    private Task<Order?> GetOwnedOrderWithRequest(int id)
        => db.Orders.Include(o => o.CoinRequest)
            .FirstOrDefaultAsync(o => o.Id == id && o.OwnerUserId == UserId);

    private async Task<string> OwnerEmailAsync()
        => (await userManager.FindByIdAsync(UserId))?.Email ?? "(your account)";

    /// <summary>
    /// Best-effort: email the customer their receipt once an order settles to Paid. Mirrors the
    /// on-site Receipt page (same lines/totals/numbers) via the shared template. A render or send
    /// failure is logged but never blocks the order flow — the order is already persisted Paid.
    /// </summary>
    private async Task SendReceiptEmailAsync(Order order)
    {
        try
        {
            var user = await userManager.FindByIdAsync(order.OwnerUserId);
            var to = user?.Email;
            if (string.IsNullOrWhiteSpace(to))
            {
                return;
            }

            var content = Foundry.Core.Services.Email.OrderEmail.Receipt(order, to);
            var rendered = Foundry.Core.Services.Email.EmailTemplate.Render(content, _business);
            await email.SendAsync(to, $"Your receipt — order {order.OrderNumber}", rendered.Html, rendered.Text);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Receipt email send failed for order {OrderNumber}", order.OrderNumber);
        }
    }

    private bool TryAssembleRecipe(CoinRequest request, out string recipeJson)
    {
        recipeJson = string.Empty;
        if (string.IsNullOrWhiteSpace(request.RecipeJson))
        {
            return false;
        }

        try
        {
            var form = JsonSerializer.Deserialize<CoinRecipeForm>(request.RecipeJson, RecipeFormJson);
            if (form is null)
            {
                return false;
            }
            recipeJson = recipeAssembler.BuildJson(form);
            return true;
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Could not re-assemble recipe for request {RequestId}", request.Id);
            return false;
        }
    }
}
