using System.Security.Claims;
using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models;
using CoinCreatorsWebsite.Models.Orders;
using CoinCreatorsWebsite.Services.Api;
using CoinCreatorsWebsite.Services.Payments;
using CoinCreatorsWebsite.Services.Pricing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CoinCreatorsWebsite.Controllers;

/// <summary>
/// The guided BESPOKE custom-coin request flow (WS4): pick a flavour (Custom Wallet £1,000 / Custom
/// Full Suite £2,000), optionally add code packs, name the coin and write a free-text spec. Submitting
/// creates a manual-fulfilment <see cref="Order"/> (<see cref="Order.IsCustom"/> = true) with the
/// entitlement recorded (update sessions + 90-day support window) and hands off to the existing
/// checkout → pay flow on <see cref="OrdersController"/> (<c>CustomConfirm</c>). Custom builds are NOT
/// auto-queued to the automated BuildWorker — the order carries no buildable <see cref="CoinRequest"/>
/// link, so payment settlement never enqueues a build; fulfilment is done by hand.
/// </summary>
[Authorize]
public class CustomController(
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
        var vm = new CustomBuildViewModel { Flavour = CustomFlavour.WalletOnly };
        await PopulateAsync(vm);
        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Index(CustomBuildViewModel vm)
    {
        // Only WalletOnly / FullSuite are valid flavours here.
        if (vm.Flavour is not (CustomFlavour.WalletOnly or CustomFlavour.FullSuite))
        {
            vm.Flavour = CustomFlavour.WalletOnly;
        }

        // Keep only add-on names that are real catalogue items.
        var addons = PricingService.ResolveAddons(vm.AddonNames);
        vm.AddonNames = addons.Select(a => a.Name).ToList();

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
        var quote = pricing.BuildCustomQuote(vm.Flavour, vm.AddonNames, discount);

        // Persist the spec as a CoinRequest record for the customer's My Coins list. It is NOT linked
        // to the order (Order.CoinRequestId stays null) so the automated BuildWorker never claims it —
        // custom builds are dev-fulfilled by hand. Status stays Submitted (the worker only builds Queued).
        var spec = new CoinRequest
        {
            OwnerUserId = UserId,
            CreatedUtc = DateTime.UtcNow,
            Status = CoinRequestStatus.Submitted,
            Name = vm.CoinName.Trim(),
            Ticker = vm.CoinTicker.Trim(),
            Tier = CoinTier.Paid,
            ExtraSpecNotes = vm.SpecNotes,
        };
        db.CoinRequests.Add(spec);

        var now = DateTime.UtcNow;
        var order = new Order
        {
            OrderNumber = await orderNumbers.NextOrderNumberAsync(),
            OwnerUserId = UserId,
            CoinRequestId = null, // manual fulfilment: never auto-queued on payment
            CreatedUtc = now,
            ProductCode = PricingService.CustomProductCode(vm.Flavour),
            ResellerId = reseller?.Id,
            MaintenancePlan = MaintenancePlan.None,
            Coin = vm.Coin,
            Status = OrderStatus.Draft,
            IsCustom = true,
            CustomFlavour = vm.Flavour,
            // Entitlement: Wallet = 3 monthly update sessions; Full Suite = 12 (annual software updates).
            UpdateSessionsTotal = vm.Flavour == CustomFlavour.FullSuite ? 12 : Models.Pricing.CustomWalletUpdateSessions,
            UpdateSessionsUsed = 0,
            // Support / updates window starts now (the 90-day wallet window); stamped again on payment.
            SupportUntilUtc = now.AddDays(Models.Pricing.CustomSupportDays),
        };
        order.InvoiceNumber = OrderNumberService.InvoiceNumber(order);
        order.SetLines(quote.Lines);
        order.SubtotalGbp = quote.SubtotalGbp;
        order.TotalGbp = quote.TotalGbp;
        order.Flags = order.BuildFlags(vm.AddonNames.Count > 0
            ? vm.AddonNames.Select(n => n.Replace(' ', '_').ToLowerInvariant()).ToList()
            : null);
        db.Orders.Add(order);

        await db.SaveChangesAsync();

        return RedirectToAction("CustomConfirm", "Orders", new { id = order.Id });
    }

    private async Task PopulateAsync(CustomBuildViewModel vm)
    {
        vm.Addons = Models.Pricing.AddonProducts;
        vm.AvailableCoins = paymentService.EnabledCoins();
        if (vm.AvailableCoins.Count > 0 && !vm.AvailableCoins.Contains(vm.Coin))
        {
            vm.Coin = vm.AvailableCoins[0];
        }
        vm.WalletGbp = Models.Pricing.CustomWalletGbp;
        vm.FullSuiteGbp = Models.Pricing.CustomFullSuiteGbp;
        vm.UpdateSessionNote = Models.Pricing.UpdateSessionNote;

        var reseller = await resellers.GetByUserAsync(UserId);
        vm.IsWhitelabel = reseller is not null;
        vm.DiscountPercent = reseller?.DiscountPercent ?? 0;
        vm.TokenBalance = reseller?.TokenBalance ?? 0;
    }
}
