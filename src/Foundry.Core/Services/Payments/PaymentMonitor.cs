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
/// queue the build when the expected amount is reached. Receive-only — it never spends.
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
                "as fully funded, with NO on-chain deposit. Test/internal boxes only — never production.");
        }
        else if (environment.IsDevelopment())
        {
            logger.LogWarning(
                "PaymentMonitor is INERT in Development: on-chain polling is skipped — use the admin " +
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
            // 1) Expire first — frees the address even if the explorer is down.
            if (intent.ExpiresUtc <= now)
            {
                intent.Status = PaymentStatus.Expired;
                logger.LogInformation("Intent {IntentId} expired (request {RequestId})",
                    intent.Id, intent.CoinRequestId);
                continue;
            }

            // 1b) AUTO-SETTLE (test): no chain to watch — treat the intent as fully funded and settle
            //     it now down the same path a real deposit would take.
            if (_opts.AutoSettle)
            {
                intent.ReceivedSatoshis = intent.ExpectedSatoshis;
                var auto = sp.GetRequiredService<PaymentSettlementService>();
                await auto.SettleAsync(intent, "AUTO-SETTLE", now, ct);
                continue;
            }

            // 2) Watch the address using THIS intent's coin's explorer set. One address/explorer
            //    failure must not kill the loop.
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

            if (received != intent.ReceivedSatoshis)
            {
                intent.ReceivedSatoshis = received;
            }

            if (received >= intent.ExpectedSatoshis)
            {
                var settlement = sp.GetRequiredService<PaymentSettlementService>();
                await settlement.SettleAsync(intent, lastTxId, now, ct);
            }
        }

        await db.SaveChangesAsync(ct);
    }
}
