using System.Text;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Build;
using Foundry.Core.Services.Build;
using Foundry.Core.Services.Build.Cloud;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>
/// The opportunistic <see cref="BackfillScheduler"/> + <see cref="BackfillQueue"/> + the real
/// <see cref="BaseBundlePublishExecutor"/>. Drives <c>RunCycleAsync</c> directly against a fake executor +
/// an in-memory (sqlite) DbContext. Asserts the INERT-by-default contract, paid preemption, the idle-box /
/// window gate, failure/requeue, lease release, and that the real bundle executor writes the tarball at the
/// configured path.
/// </summary>
public class BackfillSchedulerTests : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly ServiceProvider _provider;
    private readonly FakeClock _clock = new(DateTime.UtcNow);

    public BackfillSchedulerTests()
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

    // ---- Fakes ----

    private sealed class FakeClock(DateTime now) : TimeProvider
    {
        public DateTime UtcNow { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(UtcNow, DateTimeKind.Utc));
    }

    /// <summary>Records each execute call; scripted to succeed, fail, or block on the cancellation token.</summary>
    private sealed class FakeExecutor(BackfillKind kind) : IBackfillExecutor
    {
        public int Calls { get; private set; }
        public bool WasCancelled { get; private set; }
        public bool ReturnFailure { get; set; }
        public bool BlockUntilCancelled { get; set; }

        public BackfillKind Kind { get; } = kind;

        public async Task<BackfillResult> ExecuteAsync(BackfillTask task, CancellationToken ct)
        {
            Calls++;
            if (BlockUntilCancelled)
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                    WasCancelled = true;
                    throw;
                }
            }
            return ReturnFailure ? BackfillResult.Failure("scripted failure") : BackfillResult.Success();
        }
    }

    private sealed class StubRegistry(IBackfillExecutor executor) : IBackfillExecutorRegistry
    {
        public IBackfillExecutor? For(BackfillKind kind) => kind == executor.Kind ? executor : null;
    }

    // ---- Helpers ----

    private BackfillScheduler NewScheduler(
        IBackfillExecutor executor, bool enabled = true, bool allowPortalSideWhenIdle = false,
        int windowMarginMinutes = 10, int maxConcurrent = 1, int minLifetimeMinutes = 60)
        => new(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            new StubRegistry(executor),
            new StaticOptionsMonitor<BackfillOptions>(new BackfillOptions
            {
                Enabled = enabled,
                WindowMarginMinutes = windowMarginMinutes,
                MaxConcurrent = maxConcurrent,
                AllowPortalSideWhenIdle = allowPortalSideWhenIdle,
            }),
            new StaticOptionsMonitor<AutoScalingOptions>(new AutoScalingOptions
            {
                MinLifetimeMinutes = minLifetimeMinutes,
                TierOrder = ["small", "medium", "large"],
            }),
            _clock,
            TestNotifications.Dispatcher(),
            NullLogger<BackfillScheduler>.Instance);

    private async Task<BackfillTask> EnqueueAsync(BackfillKind kind = BackfillKind.BaseBundlePublish, int maxAttempts = 3)
    {
        using var scope = _provider.CreateScope();
        var queue = scope.ServiceProvider.GetRequiredService<IBackfillQueue>();
        return await queue.EnqueueAsync(kind, payload: null, maxAttempts: maxAttempts);
    }

    private async Task SeedOnlineCloudBoxAsync(
        string agentId, int freeSlots, int minutesOld, RemoteServerStatus status = RemoteServerStatus.Online)
    {
        // Capacity is floor(min(cores/CoresPerSlot, ram/RamGbPerSlot)); size 8 cores + 8 GB per requested
        // free slot so capacity == freeSlots (InFlight 0). Floor at one slot so a 0 request stays sane.
        var slots = Math.Max(freeSlots, 1);
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.RemoteServers.Add(new RemoteServer
        {
            Name = agentId,
            Kind = RemoteServerKind.Remote,
            AgentId = agentId,
            CloudBoxId = $"vm-{agentId}",
            Tier = "small",
            Cores = slots * RemoteServer.DefaultCoresPerSlot,
            RamGb = slots * RemoteServer.DefaultRamGbPerSlot,
            InFlight = 0,
            Enabled = true,
            Status = status,
            CloudProvisionedUtc = _clock.UtcNow.AddMinutes(-minutesOld),
            CreatedUtc = _clock.UtcNow.AddMinutes(-minutesOld),
            UpdatedUtc = _clock.UtcNow.AddMinutes(-minutesOld),
        });
        await db.SaveChangesAsync();
    }

    private async Task SeedQueuedPaidRequestsAsync(int count)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        for (var i = 0; i < count; i++)
        {
            db.CoinRequests.Add(new CoinRequest
            {
                OwnerUserId = "u",
                Name = $"Coin{i}",
                Ticker = $"C{i}",
                Status = CoinRequestStatus.Queued,
                AssignedServerId = null,
            });
        }
        await db.SaveChangesAsync();
    }

    private async Task<BackfillTask> GetTaskAsync(int id)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.BackfillTasks.AsNoTracking().FirstAsync(t => t.Id == id);
    }

    // ---- Tests ----

    [Fact]
    public async Task Disabled_Does_Nothing_No_Claims_No_Executor_Calls()
    {
        await SeedOnlineCloudBoxAsync("box1", freeSlots: 2, minutesOld: 5);
        var task = await EnqueueAsync();
        var executor = new FakeExecutor(BackfillKind.BaseBundlePublish);
        var scheduler = NewScheduler(executor, enabled: false);

        await scheduler.RunCycleAsync(CancellationToken.None);

        Assert.Equal(0, executor.Calls);
        var row = await GetTaskAsync(task.Id);
        Assert.Equal(BackfillStatus.Queued, row.Status); // never claimed
    }

    [Fact]
    public async Task Paid_Demand_Preempts_No_New_Backfill_Started()
    {
        await SeedOnlineCloudBoxAsync("box1", freeSlots: 2, minutesOld: 5);
        await SeedQueuedPaidRequestsAsync(1); // demand present
        var task = await EnqueueAsync();
        var executor = new FakeExecutor(BackfillKind.BaseBundlePublish);
        var scheduler = NewScheduler(executor, enabled: true);

        await scheduler.RunCycleAsync(CancellationToken.None);

        Assert.Equal(0, executor.Calls);
        var row = await GetTaskAsync(task.Id);
        Assert.Equal(BackfillStatus.Queued, row.Status);
    }

    [Fact]
    public async Task Paid_Demand_Cancels_A_Running_Backfill_Tasks_Token()
    {
        // A box is idle within its window; the executor blocks until its token is cancelled. We start the
        // cycle (which claims + runs it), then introduce paid demand  -  the linked run token is cancelled,
        // and the task is left RESUMABLE (Running, lease released) rather than failed.
        await SeedOnlineCloudBoxAsync("box1", freeSlots: 2, minutesOld: 5);
        var task = await EnqueueAsync();
        var executor = new FakeExecutor(BackfillKind.BaseBundlePublish) { BlockUntilCancelled = true };
        var scheduler = NewScheduler(executor, enabled: true);

        using var cycleCts = new CancellationTokenSource();
        var cycle = scheduler.RunCycleAsync(cycleCts.Token);

        // Let the executor reach its blocking await, then preempt by cancelling the cycle (simulating the
        // host/preemption path that cancels the linked run token).
        await WaitUntilAsync(() => executor.Calls > 0);
        await cycleCts.CancelAsync();

        await cycle; // must not throw out

        Assert.True(executor.WasCancelled);
        var row = await GetTaskAsync(task.Id);
        // Cancelled mid-run => left resumable (Running), lease released, NOT failed.
        Assert.Equal(BackfillStatus.Running, row.Status);
        Assert.Null(row.ClaimedByAgentId);
        Assert.Equal(0, row.Attempts);
    }

    [Fact]
    public async Task Idle_Box_Within_Window_Claims_And_Runs_Task_To_Completed()
    {
        await SeedOnlineCloudBoxAsync("box1", freeSlots: 2, minutesOld: 5); // 55m remaining > 10m margin
        var task = await EnqueueAsync();
        var executor = new FakeExecutor(BackfillKind.BaseBundlePublish);
        var scheduler = NewScheduler(executor, enabled: true);

        await scheduler.RunCycleAsync(CancellationToken.None);

        Assert.Equal(1, executor.Calls);
        var row = await GetTaskAsync(task.Id);
        Assert.Equal(BackfillStatus.Completed, row.Status);
    }

    [Fact]
    public async Task Executor_Throws_Task_Requeued_Per_Attempts_And_Cycle_Does_Not_Throw()
    {
        await SeedOnlineCloudBoxAsync("box1", freeSlots: 2, minutesOld: 5);
        var task = await EnqueueAsync(maxAttempts: 2);
        var executor = new FakeExecutor(BackfillKind.BaseBundlePublish) { ReturnFailure = true };
        var scheduler = NewScheduler(executor, enabled: true);

        // First cycle: one failed attempt => requeued (attempts 1 < max 2).
        await scheduler.RunCycleAsync(CancellationToken.None);
        var afterFirst = await GetTaskAsync(task.Id);
        Assert.Equal(1, afterFirst.Attempts);
        Assert.Equal(BackfillStatus.Queued, afterFirst.Status);

        // Second cycle: second failed attempt => parked Failed (attempts 2 >= max 2).
        await scheduler.RunCycleAsync(CancellationToken.None);
        var afterSecond = await GetTaskAsync(task.Id);
        Assert.Equal(2, afterSecond.Attempts);
        Assert.Equal(BackfillStatus.Failed, afterSecond.Status);
    }

    [Fact]
    public async Task Remaining_Window_Below_Margin_Does_Not_Start()
    {
        // Box provisioned 55m ago: remaining = 60 - 55 = 5m < 10m margin => not idle-eligible.
        await SeedOnlineCloudBoxAsync("box1", freeSlots: 2, minutesOld: 55);
        var task = await EnqueueAsync();
        var executor = new FakeExecutor(BackfillKind.BaseBundlePublish);
        var scheduler = NewScheduler(executor, enabled: true, windowMarginMinutes: 10);

        await scheduler.RunCycleAsync(CancellationToken.None);

        Assert.Equal(0, executor.Calls);
        Assert.Equal(BackfillStatus.Queued, (await GetTaskAsync(task.Id)).Status);
    }

    [Fact]
    public async Task No_Idle_Box_But_AllowPortalSideWhenIdle_Runs_On_No_Demand_Alone()
    {
        // No cloud box at all, no demand. With AllowPortalSideWhenIdle the portal-side task still runs.
        var task = await EnqueueAsync();
        var executor = new FakeExecutor(BackfillKind.BaseBundlePublish);
        var scheduler = NewScheduler(executor, enabled: true, allowPortalSideWhenIdle: true);

        await scheduler.RunCycleAsync(CancellationToken.None);

        Assert.Equal(1, executor.Calls);
        Assert.Equal(BackfillStatus.Completed, (await GetTaskAsync(task.Id)).Status);
    }

    [Fact]
    public async Task RequeueLeasedFor_Releases_A_Boxes_Leased_Tasks()
    {
        var task = await EnqueueAsync();
        using var scope = _provider.CreateScope();
        var queue = scope.ServiceProvider.GetRequiredService<IBackfillQueue>();

        // Claim it under a box's lease.
        var claimed = await queue.ClaimNextAsync("box-A", TimeSpan.FromMinutes(10));
        Assert.NotNull(claimed);
        Assert.Equal(BackfillStatus.Running, (await GetTaskAsync(task.Id)).Status);

        // The box tears down => release everything it held back to Queued.
        await queue.RequeueLeasedForAsync("box-A");

        var row = await GetTaskAsync(task.Id);
        Assert.Equal(BackfillStatus.Queued, row.Status);
        Assert.Null(row.ClaimedByAgentId);
        Assert.Null(row.LeaseUntilUtc);
    }

    [Fact]
    public async Task BaseBundlePublishExecutor_Produces_Tar_At_Configured_Path()
    {
        // A couple of fake base trees on disk + a temp artifacts dir; the executor must ensure-all (no clone
        // needed, they exist) and write base-bundle/all.tar.gz under the artifacts dir, atomically.
        var temp = Directory.CreateTempSubdirectory("backfill-test");
        try
        {
            var basesRoot = Path.Combine(temp.FullName, "_bases");
            var btcDir = Path.Combine(basesRoot, "bitcoin");
            var dashDir = Path.Combine(basesRoot, "dash");
            Directory.CreateDirectory(btcDir);
            Directory.CreateDirectory(dashDir);
            await File.WriteAllTextAsync(Path.Combine(btcDir, "main.cpp"), "// bitcoin");
            await File.WriteAllTextAsync(Path.Combine(dashDir, "main.cpp"), "// dash");

            var engineOpts = new BuildEngineOptions { AutoClone = false };
            engineOpts.BaseTrees["Bitcoin"] = new BaseTreeOptions { Path = btcDir, Repo = "https://example/bitcoin.git", Tag = "v1" };
            engineOpts.BaseTrees["Dash"] = new BaseTreeOptions { Path = dashDir, Repo = "https://example/dash.git", Tag = "v1" };

            var baseTrees = new BaseTreeProvider(
                new StaticOptionsMonitor<BuildEngineOptions>(engineOpts), TestNotifications.Dispatcher(), NullLogger<BaseTreeProvider>.Instance);

            var artifactsDir = Path.Combine(temp.FullName, "artifacts");
            var backfillOpts = new BackfillOptions
            {
                ArtifactsDirectory = artifactsDir, // absolute => used as-is
                BaseBundleName = "base-bundle/all",
            };

            var executor = new BaseBundlePublishExecutor(
                baseTrees,
                new StaticOptionsMonitor<BackfillOptions>(backfillOpts),
                new FakeEnv(temp.FullName),
                TestNotifications.Dispatcher(),
                NullLogger<BaseBundlePublishExecutor>.Instance);

            var result = await executor.ExecuteAsync(
                new BackfillTask { Kind = BackfillKind.BaseBundlePublish }, CancellationToken.None);

            Assert.True(result.Succeeded, result.Message);

            var bundlePath = Path.Combine(artifactsDir, "base-bundle", "all.tar.gz");
            Assert.True(File.Exists(bundlePath), $"expected bundle at {bundlePath}");
            Assert.True(new FileInfo(bundlePath).Length > 0);
            // No stray temp file left behind.
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(artifactsDir, "base-bundle"), "*.tmp"));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private sealed class FakeEnv(string contentRoot) : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = contentRoot;
        public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = null!;
        public string ApplicationName { get; set; } = "Foundry.Core.Tests";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
        public string ContentRootPath { get; set; } = contentRoot;
        public string EnvironmentName { get; set; } = "Test";
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }
        if (!condition())
        {
            throw new TimeoutException("Condition not met within timeout.");
        }
    }

    public void Dispose()
    {
        _provider.Dispose();
        _conn.Dispose();
    }
}
