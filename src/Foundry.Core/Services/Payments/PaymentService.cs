using Foundry.Core.Data;
using Foundry.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Payments;

/// <summary>Outcome of trying to allocate a payment intent for a paid order.</summary>
public enum AllocationOutcome
{
    /// <summary>An intent was created (or reused) and is awaiting deposit.</summary>
    Allocated,

    /// <summary>The chosen coin is disabled or has no valid (non-placeholder) addresses configured.</summary>
    NotConfigured,

    /// <summary>Every pool address for the chosen coin is currently locked by an active order; retry shortly.</summary>
    NoAddressAvailable,
}

/// <summary>The result of an allocation attempt.</summary>
public record AllocationResult(AllocationOutcome Outcome, PaymentIntent? Intent);

/// <summary>
/// Allocation + locking logic for the receive-only, per-coin pools. An address is LOCKED to one
/// order while that order has an active (AwaitingDeposit &amp; not-expired) intent. When an
/// intent becomes Paid/Expired/Cancelled, its address returns to the pool. Allocation is scoped
/// to a single <see cref="PaymentCoin"/>: it only ever hands out an address from THAT coin's pool.
/// </summary>
public sealed class PaymentService(
    AppDbContext db,
    PaymentPoolProvider pools,
    IOptions<PaymentsOptions> options,
    ILogger<PaymentService> logger)
{
    private readonly PaymentsOptions _opts = options.Value;

    /// <summary>True if at least one coin is enabled with a usable address pool.</summary>
    public bool IsConfigured => _opts.AutoSettle || pools.EnabledCoins().Count > 0;

    /// <summary>True if the specific coin is enabled and has a usable address pool.</summary>
    public bool IsCoinConfigured(PaymentCoin coin) => _opts.AutoSettle || pools.IsConfigured(coin);

    /// <summary>The coins offered at checkout (enabled + non-empty pool).</summary>
    public IReadOnlyList<PaymentCoin> EnabledCoins()
    {
        var coins = pools.EnabledCoins();
        // AutoSettle (test): even with no pool configured, still offer a coin so checkout has an
        // option  -  allocation hands out a synthetic address and the monitor settles it.
        return coins.Count == 0 && _opts.AutoSettle ? [PaymentCoin.Bitcoin] : coins;
    }

    /// <summary>
    /// Returns the existing active intent for an order, or allocates a new one from the chosen
    /// coin's pool. The intent's expected amount is the order's snapshotted
    /// <see cref="Order.ExpectedSatoshis"/> (GBP total x live rate, integer smallest-units).
    /// </summary>
    public async Task<AllocationResult> AllocateAsync(
        CoinRequest request, PaymentCoin coin, Order? order = null, CancellationToken ct = default)
    {
        if (!pools.IsConfigured(coin) && !_opts.AutoSettle)
        {
            return new AllocationResult(AllocationOutcome.NotConfigured, null);
        }

        // The amount to charge: the order's snapshot if present and positive (free orders never reach here).
        var expected = order is { ExpectedSatoshis: > 0 } ? order.ExpectedSatoshis : 0L;
        if (expected <= 0L && !_opts.AutoSettle)
        {
            // Defensive: never allocate a watch address for a zero/unknown amount.
            return new AllocationResult(AllocationOutcome.NotConfigured, null);
        }

        // Reuse a still-active intent for this order rather than allocating a second address  -
        // but only if it is for the SAME coin (a coin switch must get a fresh address).
        var now = DateTime.UtcNow;
        var existing = await db.PaymentIntents
            .Where(i => i.CoinRequestId == request.Id
                        && i.Status == PaymentStatus.AwaitingDeposit
                        && i.Coin == coin)
            .OrderByDescending(i => i.CreatedUtc)
            .FirstOrDefaultAsync(ct);

        if (existing is not null && existing.ExpiresUtc > now)
        {
            // Keep the existing intent in sync with the order amount/link if it drifted.
            var changed = false;
            if (order is not null && existing.OrderId != order.Id)
            {
                existing.OrderId = order.Id;
                changed = true;
            }
            if (existing.ExpectedSatoshis != expected)
            {
                existing.ExpectedSatoshis = expected;
                changed = true;
            }
            if (changed)
            {
                await db.SaveChangesAsync(ct);
            }
            return new AllocationResult(AllocationOutcome.Allocated, existing);
        }

        var intent = await InsertIntentWithFreshAddressAsync(coin, now, addr => new PaymentIntent
        {
            CoinRequestId = request.Id,
            OrderId = order?.Id,
            OwnerUserId = request.OwnerUserId,
            Coin = coin,
            Address = addr,
            ExpectedSatoshis = expected,
            ReceivedSatoshis = 0,
            Status = PaymentStatus.AwaitingDeposit,
            CreatedUtc = now,
            ExpiresUtc = now.AddMinutes(_opts.PaymentWindowMinutes),
        }, ct);

        if (intent is null)
        {
            return new AllocationResult(AllocationOutcome.NoAddressAvailable, null);
        }

        logger.LogInformation("Allocated {Coin} address {Address} to request {RequestId} (intent {IntentId})",
            coin, intent.Address, request.Id, intent.Id);

        return new AllocationResult(AllocationOutcome.Allocated, intent);
    }

    /// <summary>
    /// Allocates a payment intent for a CREDIT-PACK <see cref="Order"/> (a white-label token
    /// purchase). Unlike <see cref="AllocateAsync"/> there is no <see cref="CoinRequest"/>: the
    /// intent is keyed by <see cref="Order.Id"/> only. Reuses any still-active intent for the order.
    /// </summary>
    public async Task<AllocationResult> AllocateForOrderAsync(
        Order order, PaymentCoin coin, CancellationToken ct = default)
    {
        if (!pools.IsConfigured(coin) && !_opts.AutoSettle)
        {
            return new AllocationResult(AllocationOutcome.NotConfigured, null);
        }

        var expected = order.ExpectedSatoshis;
        if (expected <= 0L && !_opts.AutoSettle)
        {
            return new AllocationResult(AllocationOutcome.NotConfigured, null);
        }

        var now = DateTime.UtcNow;
        var existing = await db.PaymentIntents
            .Where(i => i.OrderId == order.Id
                        && i.Status == PaymentStatus.AwaitingDeposit
                        && i.Coin == coin)
            .OrderByDescending(i => i.CreatedUtc)
            .FirstOrDefaultAsync(ct);

        if (existing is not null && existing.ExpiresUtc > now)
        {
            if (existing.ExpectedSatoshis != expected)
            {
                existing.ExpectedSatoshis = expected;
                await db.SaveChangesAsync(ct);
            }
            return new AllocationResult(AllocationOutcome.Allocated, existing);
        }

        var intent = await InsertIntentWithFreshAddressAsync(coin, now, addr => new PaymentIntent
        {
            CoinRequestId = null,
            OrderId = order.Id,
            OwnerUserId = order.OwnerUserId,
            Coin = coin,
            Address = addr,
            ExpectedSatoshis = expected,
            ReceivedSatoshis = 0,
            Status = PaymentStatus.AwaitingDeposit,
            CreatedUtc = now,
            ExpiresUtc = now.AddMinutes(_opts.PaymentWindowMinutes),
        }, ct);

        if (intent is null)
        {
            return new AllocationResult(AllocationOutcome.NoAddressAvailable, null);
        }

        logger.LogInformation("Allocated {Coin} address {Address} to credit-pack order {OrderId} (intent {IntentId})",
            coin, intent.Address, order.Id, intent.Id);

        return new AllocationResult(AllocationOutcome.Allocated, intent);
    }

    /// <summary>The active (AwaitingDeposit) intent for an order id, if any.</summary>
    public Task<PaymentIntent?> GetActiveIntentForOrderAsync(int orderId, CancellationToken ct = default)
        => db.PaymentIntents
            .Where(i => i.OrderId == orderId && i.Status == PaymentStatus.AwaitingDeposit)
            .OrderByDescending(i => i.CreatedUtc)
            .FirstOrDefaultAsync(ct);

    /// <summary>
    /// Cancels the order's active intents (freeing their addresses) and allocates a fresh one for
    /// the chosen coin.
    /// </summary>
    public async Task<AllocationResult> RestartAsync(
        CoinRequest request, PaymentCoin coin, Order? order = null, CancellationToken ct = default)
    {
        var actives = await db.PaymentIntents
            .Where(i => i.CoinRequestId == request.Id && i.Status == PaymentStatus.AwaitingDeposit)
            .ToListAsync(ct);

        foreach (var i in actives)
        {
            i.Status = PaymentStatus.Cancelled;
        }

        if (actives.Count > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        return await AllocateAsync(request, coin, order, ct);
    }

    /// <summary>The active (AwaitingDeposit) intent for a coin request, if any.</summary>
    public Task<PaymentIntent?> GetActiveIntentAsync(int coinRequestId, CancellationToken ct = default)
        => db.PaymentIntents
            .Where(i => i.CoinRequestId == coinRequestId && i.Status == PaymentStatus.AwaitingDeposit)
            .OrderByDescending(i => i.CreatedUtc)
            .FirstOrDefaultAsync(ct);

    /// <summary>
    /// Picks a free pool address and inserts a new AwaitingDeposit intent built by <paramref name="build"/>.
    /// A unique filtered index (one active intent per address) makes this race-safe: if a concurrent
    /// checkout grabbed the same address between our pick and the insert, the save throws a unique
    /// violation, so we detach the conflicting row and re-pick a different free address. Returns the
    /// persisted intent, or null when none is free after a few attempts.
    /// </summary>
    private async Task<PaymentIntent?> InsertIntentWithFreshAddressAsync(
        PaymentCoin coin, DateTime now, Func<string, PaymentIntent> build, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var address = await PickFreeAddressAsync(coin, now, ct);
            if (address is null)
            {
                return null;
            }

            var intent = build(address);
            db.PaymentIntents.Add(intent);
            try
            {
                await db.SaveChangesAsync(ct);
                return intent;
            }
            catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
            {
                // Another checkout locked this address between the pick and the insert. Detach the
                // failed row so the shared context stays clean, then try a different free address.
                db.Entry(intent).State = EntityState.Detached;
                logger.LogWarning("Payment address {Address} ({Coin}) was taken concurrently; re-picking (attempt {Attempt}).",
                    address, coin, attempt + 1);
            }
        }

        logger.LogWarning("Could not allocate a free {Coin} address after retries (high contention).", coin);
        return null;
    }

    private async Task<string?> PickFreeAddressAsync(PaymentCoin coin, DateTime now, CancellationToken ct)
    {
        var pool = pools.Pool(coin);
        if (pool.Count == 0)
        {
            // AutoSettle (test): no real pool  -  hand out a unique synthetic placeholder so checkout
            // can proceed. The monitor settles it without ever watching a chain.
            return _opts.AutoSettle ? $"auto-settle-{Guid.NewGuid():N}" : null;
        }

        // Addresses held by an active, not-yet-expired intent are locked (any coin  -  addresses are
        // distinct across coins, so scoping the lock query by coin is an optimisation, not required).
        var locked = await db.PaymentIntents
            .Where(i => i.Status == PaymentStatus.AwaitingDeposit && i.ExpiresUtc > now && i.Coin == coin)
            .Select(i => i.Address)
            .ToListAsync(ct);

        var lockedSet = new HashSet<string>(locked, StringComparer.Ordinal);
        return pool.FirstOrDefault(a => !lockedSet.Contains(a));
    }
}
