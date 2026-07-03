using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Build;
using Foundry.Core.Services.Build.Cloud;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>
/// The P11 <see cref="DayAheadPlanner"/> + the <see cref="BackfillQueue"/> 24h-early claim guard. Drives the
/// internal <c>RunCycleAsync</c> directly against an in-memory (sqlite) DbContext + a fake clock. Asserts the
/// INERT-by-default contract, that an update due within the look-ahead window is pulled forward (with the
/// EarliestStartUtc floor), that a job due beyond the window is NOT, idempotency across cycles, the
/// per-cycle cap, the forecast counts, and that the queue claim refuses a not-yet-due pulled-forward task
/// until its window opens.
/// </summary>
public class DayAheadPlannerTests : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly ServiceProvider _provider;
    private readonly FakeClock _clock = new(new DateTime(2026, 6, 10, 12, 0, 0, DateTimeKind.Utc));

    public DayAheadPlannerTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:");
        _conn.Open();

        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_conn));
        services.AddScoped<IBackfillQueue>(sp =>
            new BackfillQueue(sp.GetRequiredService<AppDbContext>(), _clock));
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    private sealed class FakeClock(DateTime now) : TimeProvider
    {
        public DateTime UtcNow { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(UtcNow, DateTimeKind.Utc));
    }

    // ---- Helpers ----

    private DayAheadPlanner NewPlanner(
        bool enabled = true, int lookAheadHours = 24, int maxPullForward = 5)
        => new(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            new StaticOptionsMonitor<PlannerOptions>(new PlannerOptions
            {
                Enabled = enabled,
                LookAheadHours = lookAheadHours,
                MaxPullForwardPerCycle = maxPullForward,
            }),
            new StaticOptionsMonitor<AutoScalingOptions>(new AutoScalingOptions
            {
                MaxBoxes = 2,
                TierOrder = ["small", "medium", "large"],
            }),
            new StaticOptionsMonitor<HyperstackOptions>(new HyperstackOptions
            {
                Tiers = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["small"] = new HyperstackTier { Capacity = 2 },
                },
            }),
            _clock,
            TestNotifications.Dispatcher(),
            NullLogger<DayAheadPlanner>.Instance);

    /// <summary>Seed a Paid maintenance-plan order whose next scheduled update is due in <paramref name="dueInHours"/>.</summary>
    private async Task<int> SeedScheduledUpdateAsync(double dueInHours, string orderNumber = "CG-2026-0001")
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var request = new CoinRequest
        {
            OwnerUserId = "u",
            Name = "Coin",
            Ticker = "C",
            Status = CoinRequestStatus.Ready,
        };
        db.CoinRequests.Add(request);
        await db.SaveChangesAsync();

        var order = new Order
        {
            OrderNumber = orderNumber,
            OwnerUserId = "u",
            CoinRequestId = request.Id,
            Status = OrderStatus.Paid,
            MaintenancePlan = MaintenancePlan.Daily,
            NextUpdateDueUtc = _clock.UtcNow.AddHours(dueInHours),
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        return order.Id;
    }

    private async Task<List<BackfillTask>> GetTasksAsync()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.BackfillTasks.AsNoTracking().OrderBy(t => t.Id).ToListAsync();
    }

    /// <summary>The pulled-forward task(s) for SCHEDULED UPDATES (SpeculativePrebuild with an order payload).</summary>
    private static List<BackfillTask> UpdateTasks(IEnumerable<BackfillTask> tasks)
        => tasks.Where(t => t.Kind == BackfillKind.SpeculativePrebuild && t.OccurrenceKey != null
                            && t.OccurrenceKey.StartsWith("update:", StringComparison.Ordinal)).ToList();

    // ---- Tests ----

    [Fact]
    public async Task Disabled_Does_Nothing_No_Enqueues()
    {
        await SeedScheduledUpdateAsync(dueInHours: 6); // would be eligible if enabled
        var planner = NewPlanner(enabled: false);

        await planner.RunCycleAsync(CancellationToken.None);

        Assert.Empty(await GetTasksAsync());
        Assert.Equal(DayAheadPlan.Empty, planner.CurrentPlan);
    }

    [Fact]
    public async Task Update_Due_In_6h_Is_Pulled_Forward_With_EarliestStart_Due_Minus_24h()
    {
        await SeedScheduledUpdateAsync(dueInHours: 6);
        var planner = NewPlanner(enabled: true, lookAheadHours: 24);

        await planner.RunCycleAsync(CancellationToken.None);

        var updates = UpdateTasks(await GetTasksAsync());
        var task = Assert.Single(updates);
        Assert.Equal(BackfillStatus.Queued, task.Status);
        var due = _clock.UtcNow.AddHours(6);
        Assert.Equal(due, task.DueUtc);
        // EarliestStartUtc = Due - 24h = 18h in the PAST => immediately claimable.
        Assert.Equal(due.AddHours(-24), task.EarliestStartUtc);
        Assert.True(task.EarliestStartUtc < _clock.UtcNow);
    }

    [Fact]
    public async Task Update_Due_In_30h_Beyond_Window_Is_Not_Pulled_Forward()
    {
        await SeedScheduledUpdateAsync(dueInHours: 30); // > 24h away
        var planner = NewPlanner(enabled: true, lookAheadHours: 24);

        await planner.RunCycleAsync(CancellationToken.None);

        Assert.Empty(UpdateTasks(await GetTasksAsync()));
    }

    [Fact]
    public async Task Idempotency_Two_Cycles_Do_Not_Double_Enqueue_Same_Occurrence()
    {
        await SeedScheduledUpdateAsync(dueInHours: 6);
        var planner = NewPlanner(enabled: true);

        await planner.RunCycleAsync(CancellationToken.None);
        await planner.RunCycleAsync(CancellationToken.None);

        Assert.Single(UpdateTasks(await GetTasksAsync()));
    }

    [Fact]
    public async Task MaxPullForwardPerCycle_Caps_Enqueues()
    {
        // Three eligible updates, cap of 1 => only one pulled forward this cycle.
        await SeedScheduledUpdateAsync(dueInHours: 3, orderNumber: "CG-2026-0001");
        await SeedScheduledUpdateAsync(dueInHours: 6, orderNumber: "CG-2026-0002");
        await SeedScheduledUpdateAsync(dueInHours: 9, orderNumber: "CG-2026-0003");
        var planner = NewPlanner(enabled: true, maxPullForward: 1);

        await planner.RunCycleAsync(CancellationToken.None);

        Assert.Single(UpdateTasks(await GetTasksAsync()));
    }

    [Fact]
    public async Task Forecast_Counts_Scheduled_Updates_In_Window_And_Exposes_Plan()
    {
        await SeedScheduledUpdateAsync(dueInHours: 3, orderNumber: "CG-2026-0001");
        await SeedScheduledUpdateAsync(dueInHours: 9, orderNumber: "CG-2026-0002");
        await SeedScheduledUpdateAsync(dueInHours: 30, orderNumber: "CG-2026-0003"); // out of window
        var planner = NewPlanner(enabled: true);

        await planner.RunCycleAsync(CancellationToken.None);

        var plan = planner.CurrentPlan;
        Assert.Equal(2, plan.ScheduledUpdates); // only the two within 24h
        Assert.Equal(TimeSpan.FromHours(24), plan.LookAhead);
        Assert.True(plan.PeakDemand >= 1);
        // Two updates / 2 slots/box, never more than MaxBoxes(2): advisory recommends 1 box.
        Assert.InRange(plan.RecommendedFleetForPeak, 1, 2);
    }

    [Fact]
    public async Task LookAhead_Is_Hard_Clamped_To_24h()
    {
        // Configure 48h, but a job 30h out must still be OUT of window (clamp to 24h).
        await SeedScheduledUpdateAsync(dueInHours: 30);
        var planner = NewPlanner(enabled: true, lookAheadHours: 48);

        await planner.RunCycleAsync(CancellationToken.None);

        Assert.Empty(UpdateTasks(await GetTasksAsync()));
        Assert.Equal(TimeSpan.FromHours(24), planner.CurrentPlan.LookAhead);
    }

    [Fact]
    public async Task ClaimNext_Skips_Task_With_Future_EarliestStart_Then_Returns_It_Once_Passed()
    {
        using var scope = _provider.CreateScope();
        var queue = scope.ServiceProvider.GetRequiredService<IBackfillQueue>();

        // Enqueue a pulled-forward task whose window opens 2h from now.
        var earliest = _clock.UtcNow.AddHours(2);
        var due = _clock.UtcNow.AddHours(26);
        await queue.EnqueueScheduledAsync(
            BackfillKind.SpeculativePrebuild, "update:CG-X:slot", due, earliest);

        // Now: window not yet open => claim returns nothing.
        var early = await queue.ClaimNextAsync("box-A", TimeSpan.FromMinutes(10));
        Assert.Null(early);

        // Advance past the window => now claimable.
        _clock.UtcNow = _clock.UtcNow.AddHours(3);
        var claimed = await queue.ClaimNextAsync("box-A", TimeSpan.FromMinutes(10));
        Assert.NotNull(claimed);
        Assert.Equal(BackfillStatus.Running, claimed!.Status);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _conn.Dispose();
    }
}
