using System.Security.Claims;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Orders;
using Foundry.Core.Services.Api;
using Foundry.Core.Services.Payments;
using Foundry.Core.Services.Pricing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Controllers;

/// <summary>
/// The guided JACK PRE-ORDER flow. The JACK suite is in development; this takes pre-orders now —
/// either the bundled full Suite or individual platforms — shipping on
/// <see cref="Models.Pricing.JackExpectedDelivery"/>. Submitting creates an <see cref="Order"/> with
/// <see cref="Order.IsPreOrder"/> = true, the 10% non-refundable deposit and 90% balance split recorded,
/// and (optionally) links an existing open coin order so the two ship together as a single package. The
/// order is then handed to the deposit checkout on <see cref="OrdersController"/> (<c>PreOrderConfirm</c>).
/// </summary>
[Authorize]
public class JackController(
    AppDbContext db,
    PricingService pricing,
    OrderNumberService orderNumbers,
    PaymentService paymentService,
    ResellerService resellers) : Controller
{
    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var vm = new JackPreOrderViewModel { Suite = true, WithUpdates = false };
        await PopulateAsync(vm);
        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Index(JackPreOrderViewModel vm)
    {
        // Keep only platform names that are real catalogue items.
        var platforms = PricingService.ResolveAddons(vm.PlatformNames);
        vm.PlatformNames = platforms.Select(p => p.Name).ToList();

        if (!vm.Suite && vm.PlatformNames.Count == 0)
        {
            ModelState.AddModelError(nameof(vm.PlatformNames), "Pick at least one platform, or choose the full Suite.");
        }

        var available = paymentService.EnabledCoins();
        if (available.Count > 0 && !available.Contains(vm.Coin))
        {
            vm.Coin = available[0];
        }

        if (!ModelState.IsValid)
        {
            await PopulateAsync(vm);
            return View(vm);
        }

        var reseller = await resellers.GetByUserAsync(UserId);
        var discount = reseller?.DiscountPercent ?? 0;
        var quote = pricing.BuildJackPreOrderQuote(vm.Suite, vm.PlatformNames, vm.WithUpdates, discount);

        var now = DateTime.UtcNow;
        var order = new Order
        {
            OrderNumber = await orderNumbers.NextOrderNumberAsync(),
            OwnerUserId = UserId,
            CoinRequestId = null, // software pre-order; no automated build is enqueued
            CreatedUtc = now,
            ProductCode = PricingService.JackProductCode(vm.Suite),
            ResellerId = reseller?.Id,
            MaintenancePlan = MaintenancePlan.None,
            Coin = vm.Coin,
            Status = OrderStatus.Draft,
            IsPreOrder = true,
            ExpectedDeliveryUtc = DateTime.SpecifyKind(
                Models.Pricing.JackExpectedDelivery.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc),
        };
        order.InvoiceNumber = OrderNumberService.InvoiceNumber(order);
        order.SetLines(quote.Lines);
        order.SubtotalGbp = quote.SubtotalGbp;
        order.TotalGbp = quote.TotalGbp;
        order.DepositGbp = Models.Pricing.DepositGbp(quote.TotalGbp);
        order.BalanceGbp = Models.Pricing.BalanceGbp(quote.TotalGbp);
        order.Flags = order.BuildFlags(vm.Suite ? null : vm.PlatformNames);
        db.Orders.Add(order);
        await db.SaveChangesAsync();

        // Optional bundle: link an existing open coin order so the two ship together as one package.
        if (vm.LinkCoinOrderId is { } linkId)
        {
            var coinOrder = await db.Orders.FirstOrDefaultAsync(o =>
                o.Id == linkId && o.OwnerUserId == UserId && !o.IsPreOrder && o.LinkedCoinOrderId == null);
            if (coinOrder is not null)
            {
                order.LinkedCoinOrderId = coinOrder.Id;
                coinOrder.LinkedCoinOrderId = order.Id;
                await db.SaveChangesAsync();
            }
        }

        return RedirectToAction("PreOrderConfirm", "Orders", new { id = order.Id });
    }

    private async Task PopulateAsync(JackPreOrderViewModel vm)
    {
        vm.Platforms = Models.Pricing.AddonProducts;
        vm.AvailableCoins = paymentService.EnabledCoins();
        if (vm.AvailableCoins.Count > 0 && !vm.AvailableCoins.Contains(vm.Coin))
        {
            vm.Coin = vm.AvailableCoins[0];
        }
        vm.SuiteNoUpdatesGbp = Models.Pricing.JackSuiteNoUpdatesGbp;
        vm.SuiteWithUpdatesGbp = Models.Pricing.JackSuiteWithUpdatesGbp;
        vm.DepositPercent = (int)(Models.Pricing.JackPreOrderDepositPercent * 100m);
        vm.ExpectedDeliveryLabel = Models.Pricing.JackExpectedDeliveryLabel;
        vm.PreOrderNote = Models.Pricing.JackPreOrderNote;

        var reseller = await resellers.GetByUserAsync(UserId);
        vm.IsWhitelabel = reseller is not null;
        vm.DiscountPercent = reseller?.DiscountPercent ?? 0;

        // Open coin orders (not pre-orders, not already bundled) the customer can ship together with.
        vm.LinkableCoinOrders = await db.Orders
            .Where(o => o.OwnerUserId == UserId
                        && !o.IsPreOrder
                        && o.LinkedCoinOrderId == null
                        && (o.CoinRequestId != null || o.IsCustom)
                        && (o.Status == OrderStatus.Draft || o.Status == OrderStatus.AwaitingPayment))
            .OrderByDescending(o => o.CreatedUtc)
            .Select(o => new LinkableOrder(o.Id, o.OrderNumber + " — " + o.ProductCode.ToString()))
            .ToListAsync();
    }
}
