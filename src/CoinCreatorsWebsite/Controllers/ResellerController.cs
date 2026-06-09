using System.Security.Claims;
using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models;
using CoinCreatorsWebsite.Models.WhiteLabel;
using CoinCreatorsWebsite.Services.Api;
using CoinCreatorsWebsite.Services.Payments;
using CoinCreatorsWebsite.Services.Pricing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoinCreatorsWebsite.Controllers;

/// <summary>
/// The white-label reseller portal (cookie-auth, themed). Available to a logged-in user whose
/// account is flagged Whitelabel: dashboard (balance/ledger/builds), Buy Credits (priced from the
/// tier table, settled via the existing crypto flow), API key + HMAC signing docs.
/// </summary>
[Authorize]
public class ResellerController(
    AppDbContext db,
    ResellerService resellers,
    IOptions<WhiteLabelOptions> wlOptions,
    PricingService pricing,
    ICryptoRateService cryptoRate,
    OrderNumberService orderNumbers,
    PaymentService paymentService) : Controller
{
    private readonly WhiteLabelOptions _wl = wlOptions.Value;

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    /// <summary>Resolves the active reseller, or null (the caller redirects to the not-a-reseller page).</summary>
    private Task<Reseller?> CurrentResellerAsync() => resellers.GetByUserAsync(UserId);

    public async Task<IActionResult> Index()
    {
        var reseller = await CurrentResellerAsync();
        if (reseller is null)
        {
            return View("NotAReseller");
        }

        var ledger = await db.CreditLedgerEntries
            .Where(l => l.ResellerId == reseller.Id)
            .OrderByDescending(l => l.CreatedUtc)
            .Take(15)
            .ToListAsync();

        var builds = await db.CoinRequests
            .Where(r => r.OwnerUserId == reseller.OwnerUserId)
            .OrderByDescending(r => r.CreatedUtc)
            .Take(10)
            .ToListAsync();

        return View(new ResellerDashboardViewModel
        {
            Reseller = reseller,
            RecentLedger = ledger,
            RecentBuilds = builds,
        });
    }

    // ---- Buy credits ----
    [HttpGet]
    public async Task<IActionResult> BuyCredits()
    {
        var reseller = await CurrentResellerAsync();
        if (reseller is null)
        {
            return View("NotAReseller");
        }
        var vm = new BuyCreditsViewModel { Quantity = 10 };
        PopulateBuyCredits(vm, reseller);
        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BuyCredits(BuyCreditsViewModel vm)
    {
        var reseller = await CurrentResellerAsync();
        if (reseller is null)
        {
            return View("NotAReseller");
        }

        var available = paymentService.EnabledCoins();
        if (available.Count > 0 && !available.Contains(vm.Coin))
        {
            vm.Coin = available[0];
        }
        if (vm.Quantity < _wl.MinTokens || vm.Quantity > _wl.MaxTokens)
        {
            ModelState.AddModelError(nameof(vm.Quantity),
                $"Choose between {_wl.MinTokens} and {_wl.MaxTokens} tokens per order.");
        }
        if (!ModelState.IsValid || !paymentService.IsCoinConfigured(vm.Coin))
        {
            if (!paymentService.IsCoinConfigured(vm.Coin))
            {
                TempData["Error"] = $"{Services.Payments.CoinMeta.Name(vm.Coin)} payments are not configured.";
            }
            PopulateBuyCredits(vm, reseller);
            return View(vm);
        }

        // Clamp to the Min..Max-per-order range and quote from the volume tiers (tokens are not discounted).
        var tokenQuote = pricing.QuoteTokenOrder(_wl, vm.Quantity);
        vm.Quantity = tokenQuote.Quantity;
        var quote = tokenQuote.Quote;

        var order = new Order
        {
            OrderNumber = await orderNumbers.NextOrderNumberAsync(),
            OwnerUserId = reseller.OwnerUserId,
            CoinRequestId = null,
            CreatedUtc = DateTime.UtcNow,
            ProductCode = ProductCode.CreditPack,
            TokenQuantity = vm.Quantity,
            ResellerId = reseller.Id,
            MaintenancePlan = MaintenancePlan.None,
            Coin = vm.Coin,
        };
        order.InvoiceNumber = OrderNumberService.InvoiceNumber(order);
        order.SetLines(quote.Lines);
        order.SubtotalGbp = quote.SubtotalGbp;
        order.TotalGbp = quote.TotalGbp;
        order.BtcGbpRateUsed = cryptoRate.GbpPer(order.Coin);
        order.ExpectedSatoshis = cryptoRate.ToSmallestUnit(order.Coin, order.TotalGbp);
        order.Status = OrderStatus.AwaitingPayment;
        order.Flags = order.BuildFlags();
        db.Orders.Add(order);
        await db.SaveChangesAsync();

        var allocation = await paymentService.AllocateForOrderAsync(order, order.Coin);
        if (allocation.Outcome != AllocationOutcome.Allocated)
        {
            TempData["Error"] = allocation.Outcome == AllocationOutcome.NoAddressAvailable
                ? "All payment slots are currently in use. Please try again shortly."
                : $"{Services.Payments.CoinMeta.Name(order.Coin)} payments are not configured.";
            PopulateBuyCredits(vm, reseller);
            return View(vm);
        }

        return RedirectToAction(nameof(Pay), new { orderId = order.Id });
    }

    // ---- Pay (credit-pack order) ----
    [HttpGet]
    public async Task<IActionResult> Pay(int orderId)
    {
        var reseller = await CurrentResellerAsync();
        if (reseller is null)
        {
            return View("NotAReseller");
        }
        var order = await GetOwnedCreditOrder(orderId, reseller);
        if (order is null)
        {
            return NotFound();
        }

        var intent = await paymentService.GetActiveIntentForOrderAsync(order.Id);
        return View(new CreditPayViewModel
        {
            Order = order,
            Intent = intent,
            Coin = order.Coin,
            ExpectedSatoshis = intent?.ExpectedSatoshis ?? order.ExpectedSatoshis,
            Paid = order.Status == OrderStatus.Paid,
            Configured = paymentService.IsCoinConfigured(order.Coin),
        });
    }

    /// <summary>JSON status poll for the credit Pay page.</summary>
    [HttpGet]
    public async Task<IActionResult> PayStatus(int orderId)
    {
        var reseller = await CurrentResellerAsync();
        if (reseller is null)
        {
            return NotFound();
        }
        var order = await GetOwnedCreditOrder(orderId, reseller);
        if (order is null)
        {
            return NotFound();
        }
        var intent = await paymentService.GetActiveIntentForOrderAsync(order.Id);
        return Json(new
        {
            orderStatus = order.Status.ToString(),
            paid = order.Status == OrderStatus.Paid,
            received = intent?.ReceivedSatoshis ?? 0,
            expected = intent?.ExpectedSatoshis ?? order.ExpectedSatoshis,
            balance = (await CurrentResellerAsync())?.TokenBalance ?? reseller.TokenBalance,
        });
    }

    // ---- API key + signing docs ----
    [HttpGet]
    public async Task<IActionResult> ApiKey()
    {
        var reseller = await CurrentResellerAsync();
        if (reseller is null)
        {
            return View("NotAReseller");
        }
        return View(reseller);
    }

    [HttpGet]
    public IActionResult SigningGuide() => View();

    private async Task<Order?> GetOwnedCreditOrder(int orderId, Reseller reseller)
        => await db.Orders.FirstOrDefaultAsync(o =>
            o.Id == orderId
            && o.OwnerUserId == reseller.OwnerUserId
            && o.ProductCode == ProductCode.CreditPack);

    private void PopulateBuyCredits(BuyCreditsViewModel vm, Reseller reseller)
    {
        vm.Tiers = _wl.SortedTiers();
        vm.AvailableCoins = paymentService.EnabledCoins();
        if (vm.AvailableCoins.Count > 0 && !vm.AvailableCoins.Contains(vm.Coin))
        {
            vm.Coin = vm.AvailableCoins[0];
        }
        vm.DiscountPercent = reseller.DiscountPercent;
        // Clamp to Min..Max and quote from the tiers (tokens themselves are not discounted).
        var tokenQuote = pricing.QuoteTokenOrder(_wl, vm.Quantity);
        vm.Quantity = tokenQuote.Quantity;
        vm.MinTokens = _wl.MinTokens;
        vm.MaxTokens = _wl.MaxTokens;
        vm.UnitPriceGbp = tokenQuote.UnitPriceGbp;
        vm.SubtotalGbp = tokenQuote.Quote.SubtotalGbp;
        vm.TotalGbp = tokenQuote.Quote.TotalGbp;
        vm.RateGbpPerCoin = cryptoRate.GbpPer(vm.Coin);
        vm.TotalCoin = cryptoRate.GbpToCoin(vm.Coin, vm.TotalGbp);
    }
}
