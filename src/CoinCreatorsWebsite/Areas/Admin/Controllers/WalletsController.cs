using CoinCreatorsWebsite.Areas.Admin.Models;
using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models;
using CoinCreatorsWebsite.Services.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoinCreatorsWebsite.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = "Admin")]
public class WalletsController(
    AppDbContext db,
    PaymentPoolProvider pools,
    IOptions<PaymentsOptions> paymentsOptions) : Controller
{
    private readonly PaymentsOptions _payments = paymentsOptions.Value;

    public async Task<IActionResult> Index()
    {
        var now = DateTime.UtcNow;

        // Per-address intent rollups in a single grouped query (addresses are distinct across coins).
        var stats = await db.PaymentIntents
            .GroupBy(i => i.Address)
            .Select(g => new
            {
                Address = g.Key,
                Lifetime = g.Sum(i => (long?)i.ReceivedSatoshis) ?? 0L,
                Count = g.Count(),
                LastUsed = (DateTime?)g.Max(i => i.CreatedUtc),
            })
            .ToDictionaryAsync(x => x.Address, x => x);

        // Active (locked) intents map address -> coin request, for the in-use column.
        var active = await db.PaymentIntents
            .Where(i => i.Status == PaymentStatus.AwaitingDeposit && i.ExpiresUtc > now)
            .Select(i => new { i.Address, i.CoinRequestId })
            .ToListAsync();
        var activeByAddress = active
            .GroupBy(a => a.Address, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().CoinRequestId, StringComparer.Ordinal);

        var coinPools = new List<CoinPoolViewModel>();
        foreach (var coin in Enum.GetValues<PaymentCoin>())
        {
            var coinOpts = _payments.For(coin);
            var pool = pools.Pool(coin);

            var rows = new List<WalletRow>(pool.Count);
            foreach (var address in pool)
            {
                var inUse = activeByAddress.TryGetValue(address, out var orderId);
                stats.TryGetValue(address, out var s);
                rows.Add(new WalletRow(
                    Address: address,
                    IsValid: true, // pool addresses are pre-validated by the provider
                    InUse: inUse,
                    InUseOrderId: inUse ? orderId : null,
                    LifetimeReceivedSatoshis: s?.Lifetime ?? 0L,
                    IntentCount: s?.Count ?? 0,
                    LastUsedUtc: s?.LastUsed));
            }

            coinPools.Add(new CoinPoolViewModel
            {
                Coin = coin,
                CoinName = CoinMeta.Name(coin),
                Ticker = CoinMeta.Ticker(coin),
                Enabled = coinOpts?.Enabled ?? false,
                AddressesFile = coinOpts?.AddressesFile ?? "(not configured)",
                Wallets = rows,
                Total = rows.Count,
                InUse = rows.Count(r => r.InUse),
            });
        }

        return View(new WalletsViewModel { Pools = coinPools });
    }
}
