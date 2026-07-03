using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Payments;

/// <summary>
/// Hosted service that watches every <see cref="PaymentStatus.AwaitingDeposit"/> intent.
/// Each cycle: expire past-window intents (freeing their address), then for the rest query
/// the rotating explorer, sum FRESH deposits meeting the confirmation policy, and credit /
/// queue the build once the received amount clears the expected amount within the configured
/// underpayment tolerance (see <see cref="PaymentsOptions.MinAcceptableSatoshis"/>). The observed
/// amount is recorded so over/under-payments are visible. Receive-only  -  it never spends.
///
/// In the Development environment the on-chain poll is short-circuited: there is no real chain to
/// watch while debugging, so payments are driven forward by the admin "approve payment" action
/// (which runs the same <see cref="PaymentSettlementService"/>). The workflow stays intact; only the
/// chain-watching step is skipped.
/// </summary>
public sealed class PaymentMonitor(
    IServiceScopeFactory scopeFactory,
    IExplorerClientFactory explorers,
    IOptions<PaymentsOptions> options,
    IHostEnvironment environment,
    NotificationDispatcher notifications,
    Foundry.Core.Services.Diagnostics.IWorkerHeartbeatRegistry heartbeats,
    ILogger<PaymentMonitor> logger) : BackgroundService
{
    /// <summary>The worker name reported to the heartbeat registry (admin "Worker health" board).</summary>
    private const string HeartbeatName = "PaymentMonitor";

    private readonly PaymentsOptions _opts = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_opts.AutoSettle)
        {
            logger.LogWarning(
                "PaymentMonitor is in AUTO-SETTLE mode: every awaiting intent is settled immediately " +
                "as fully funded, with NO on-chain deposit. Test/internal boxes only  -  never production.");
        }
        else if (environment.IsDevelopment())
        {
            logger.LogWarning(
                "PaymentMonitor is INERT in Development: on-chain polling is skipped  -  use the admin " +
                "'Approve payment' action to settle intents while debugging.");
            heartbeats.Beat(HeartbeatName, "inert (Development: on-chain polling skipped)");
            return;
        }

        // Auto-settle wants to be snappy (orders should clear within a couple of seconds); the real
        // on-chain poll stays polite to free explorer APIs.
        var interval = _opts.AutoSettle
            ? TimeSpan.FromSeconds(3)
            : TimeSpan.FromSeconds(Math.Max(15, _opts.PollIntervalSeconds));
        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                heartbeats.Beat(HeartbeatName, "polling deposits");
                await PollAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Payment monitor cycle failed");
                heartbeats.Error(HeartbeatName, ex.Message);
                notifications.EnqueueSlack(SlackChannelKind.Systems, $"Payment monitor cycle failed: {ex.Message}", NotificationSeverity.Error);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task PollAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var sp = scope.ServiceProvider;

        var now = DateTime.UtcNow;

        var intents = await db.PaymentIntents
            .Where(i => i.Status == PaymentStatus.AwaitingDeposit)
            .ToListAsync(ct);

        foreach (var intent in intents)
        {
            // Each intent is processed and PERSISTED independently: a failure (explorer error,
            // settlement throw) on one intent must not roll back the expiries/credits already
            // decided for the others in this cycle. On error we reload the entity to drop any
            // half-applied in-memory edit so it can't leak into the next intent's save.
            try
            {
                // 1) Expire first  -  frees the address even if the explorer is down.
                if (intent.ExpiresUtc <= now)
                {
                    intent.Status = PaymentStatus.Expired;
                    logger.LogInformation("Intent {IntentId} expired (request {RequestId})",
                        intent.Id, intent.CoinRequestId);
                    await db.SaveChangesAsync(ct);
                    continue;
                }

                // 1b) AUTO-SETTLE (test): no chain to watch  -  treat the intent as fully funded and
                //     settle it now down the same path a real deposit would take.
                if (_opts.AutoSettle)
                {
                    intent.ReceivedSatoshis = intent.ExpectedSatoshis;
                    var auto = sp.GetRequiredService<PaymentSettlementService>();
                    await auto.SettleAsync(intent, "AUTO-SETTLE", now, ct);
                    await db.SaveChangesAsync(ct);
                    continue;
                }

                // 2) Watch the address using THIS intent's coin's explorer set.
                AddressDeposits deposits;
                try
                {
                    var explorer = explorers.For(intent.Coin);
                    deposits = await explorer.GetDepositsAsync(intent.Address, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // Transient/expected: explorer down or rate-limited. Skip this intent this cycle.
                    logger.LogWarning(ex, "Could not query deposits for intent {IntentId} ({Address})",
                        intent.Id, intent.Address);
                    continue;
                }

                // 3) Sum only FRESH deposits meeting the confirmation policy. The freshness window
                //    guards against a recycled address crediting a previous order's payment.
                var freshSince = intent.CreatedUtc.AddSeconds(-_opts.FreshTxGraceSeconds);
                long received = 0;
                string? lastTxId = null;
                foreach (var tx in deposits.Transactions)
                {
                    if (tx.SeenUtc < freshSince)
                    {
                        continue;
                    }
                    if (tx.Confirmations < _opts.MinConfirmations)
                    {
                        continue;
                    }
                    received += tx.ValueSatoshis;
                    lastTxId = tx.TxId;
                }

                // Record what ACTUALLY arrived (observed), not the expected amount  -  refunds and
                // receipts are denominated off this, and overpayments are visible to the operator.
                if (received != intent.ReceivedSatoshis)
                {
                    intent.ReceivedSatoshis = received;
                }

                // Settle once the received amount clears the expected amount MINUS the configured
                // underpayment tolerance (so a deposit a few units short  -  common from exchange
                // withdrawals  -  still completes the order). Overpayments clear too.
                if (received > 0 && received >= _opts.MinAcceptableSatoshis(intent.ExpectedSatoshis))
                {
                    if (received < intent.ExpectedSatoshis)
                    {
                        logger.LogInformation(
                            "Intent {IntentId} settling on a tolerated underpayment: received {Received} of {Expected} sat (short {Short}).",
                            intent.Id, received, intent.ExpectedSatoshis, intent.ExpectedSatoshis - received);
                    }
                    var settlement = sp.GetRequiredService<PaymentSettlementService>();
                    await settlement.SettleAsync(intent, lastTxId, now, ct);
                }

                await db.SaveChangesAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Processing payment intent {IntentId} failed; other intents continue",
                    intent.Id);
                // Discard any half-applied edit to this intent so it can't be flushed by a later save.
                try { await db.Entry(intent).ReloadAsync(ct); } catch { /* entity may be gone; ignore */ }
            }
        }
    }
}
