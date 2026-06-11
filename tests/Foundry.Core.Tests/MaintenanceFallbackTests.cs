using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Build;
using Foundry.Core.Services.Build.Cloud;
using Foundry.Core.Services.Forge;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>
/// The P5 <see cref="MaintenanceFallback"/> guard. Drives the internal <c>RunCycleAsync</c> directly against
/// an in-memory (sqlite) DbContext + a fake clock + a fake provisioner + a temp artifacts dir. Asserts the
/// INERT-by-default contract, overdue detection (missing/old vs fresh bundle), idempotent enqueue across
/// cycles, that escalation stays off when ProvisionWhenBusyMinutes=0, and that — when escalation is on and a
/// maintenance task has been starved — it provisions exactly ONE cpu/Testing box (not a second while one
/// exists) and survives a NoCapacity outcome without throwing.
/// </summary>
public class MaintenanceFallbackTests : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly ServiceProvider _provider;
    private readonly FakeClock _clock = new(new DateTime(2026, 6, 10, 12, 0, 0, DateTimeKind.Utc));
    private readonly DirectoryInfo _temp;
    private readonly string _artifactsDir;

    public MaintenanceFallbackTests()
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

        _temp = Directory.CreateTempSubdirectory("maint-fallback-test");
        _artifactsDir = Path.Combine(_temp.FullName, "artifacts");
    }

    // ---- Fakes ----

    private sealed class FakeClock(DateTime now) : TimeProvider
    {
        public DateTime UtcNow { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(UtcNow, DateTimeKind.Utc));
    }

    /// <summary>Records each provision call (tier + job class) and returns a scripted outcome (Provisioned by default).</summary>
    private sealed class FakeProvisioner : IBuildBoxProvisioner
    {
        public List<(string Tier, BuildJobClass JobClass)> Calls { get; } = [];
        public bool ReturnNoCapacity { get; set; }

        public Task<ProvisionOutcome> ProvisionForTierAsync(string tier, BuildJobClass jobClass, CancellationToken ct)
        {
            Calls.Add((tier, jobClass));
            if (ReturnNoCapacity)
            {
                return Task.FromResult(ProvisionOutcome.NoCapacity([]));
            }
            var box = new CloudBoxResult($"vm-{tier}-{Calls.Count}", null, CloudBoxStatus.Provisioning);
            return Task.FromResult(ProvisionOutcome.Provisioned(box, $"agent-{tier}", 0.10m, []));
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

    // ---- Helpers ----

    private MaintenanceFallback NewGuard(
        FakeProvisioner provisioner,
        bool enabled = true,
        bool hyperstack = true,
        int stalenessThresholdHours = 36,
        int provisionWhenBusyMinutes = 0,
        int maxFallbackBoxes = 1,
        int maxBoxes = 2)
        => new(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            provisioner,
            new StaticOptionsMonitor<MaintenanceOptions>(new MaintenanceOptions
            {
                Enabled = enabled,
                StalenessThresholdHours = stalenessThresholdHours,
                ProvisionWhenBusyMinutes = provisionWhenBusyMinutes,
                MaxFallbackBoxes = maxFallbackBoxes,
            }),
            new StaticOptionsMonitor<BackfillOptions>(new BackfillOptions
            {
                ArtifactsDirectory = _artifactsDir, // absolute ⇒ used as-is
                BaseBundleName = "base-bundle/all",
            }),
            new StaticOptionsMonitor<AutoScalingOptions>(new AutoScalingOptions
            {
                MaxBoxes = maxBoxes,
                TierOrder = ["small", "medium", "large"],
            }),
            new StaticOptionsMonitor<HyperstackOptions>(new HyperstackOptions { Enabled = hyperstack }),
            new FakeEnv(_temp.FullName),
            _clock,
            new Foundry.Core.Services.Notifications.NotificationDispatcher(NullLogger<Foundry.Core.Services.Notifications.NotificationDispatcher>.Instance, new StaticOptionsMonitor<Foundry.Core.Services.Slack.SlackOptions>(new Foundry.Core.Services.Slack.SlackOptions())),
            NullLogger<MaintenanceFallback>.Instance);

    /// <summary>The resolved bundle path the guard checks ({artifacts}/base-bundle/all.tar.gz).</summary>
    private string BundlePath => Path.Combine(_artifactsDir, "base-bundle", "all.tar.gz");

    /// <summary>Write a base-bundle file with the given last-write age (hours in the past).</summary>
    private void WriteBundle(double ageHours)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(BundlePath)!);
        File.WriteAllText(BundlePath, "bundle");
        File.SetLastWriteTimeUtc(BundlePath, _clock.UtcNow.AddHours(-ageHours));
    }

    private async Task<List<BackfillTask>> GetTasksAsync()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.BackfillTasks.AsNoTracking().OrderBy(t => t.Id).ToListAsync();
    }

    private async Task SeedCloudBoxAsync(string tier, int minutesOld = 5)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var id = Guid.NewGuid().ToString("N")[..8];
        db.RemoteServers.Add(new RemoteServer
        {
            Name = $"agent-{tier}-{id}",
            Kind = RemoteServerKind.Remote,
            AgentId = $"agent-{tier}-{id}",
            CloudBoxId = $"vm-{tier}-{id}",
            Tier = tier,
            Cores = 4,
            RamGb = 8,
            InFlight = 0,
            Enabled = true,
            Status = RemoteServerStatus.Online,
            CloudProvisionedUtc = _clock.UtcNow.AddMinutes(-minutesOld),
            CreatedUtc = _clock.UtcNow.AddMinutes(-minutesOld),
            UpdatedUtc = _clock.UtcNow.AddMinutes(-minutesOld),
        });
        await db.SaveChangesAsync();
    }

    /// <summary>Seed a starved (Queued, never-claimed) maintenance task created <paramref name="minutesOld"/> ago.</summary>
    private async Task SeedStarvedMaintenanceTaskAsync(int minutesOld, BackfillKind kind = BackfillKind.BaseBundlePublish)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var created = _clock.UtcNow.AddMinutes(-minutesOld);
        db.BackfillTasks.Add(new BackfillTask
        {
            Kind = kind,
            Status = BackfillStatus.Queued,
            OccurrenceKey = $"maint:base-bundle:{created:O}",
            Attempts = 0,
            ClaimedByAgentId = null,
            LeaseUntilUtc = null,
            CreatedUtc = created,
            UpdatedUtc = created,
        });
        await db.SaveChangesAsync();
    }

    // ---- Tests ----

    [Fact]
    public async Task Disabled_Does_Nothing_No_Overdue_No_Enqueue_No_Provision()
    {
        // Bundle missing (would be overdue if enabled).
        var provisioner = new FakeProvisioner();
        var guard = NewGuard(provisioner, enabled: false);

        await guard.RunCycleAsync(CancellationToken.None);

        Assert.False(guard.IsMaintenanceOverdue);
        Assert.Empty(await GetTasksAsync());
        Assert.Empty(provisioner.Calls);
    }

    [Fact]
    public async Task Missing_Bundle_Is_Overdue_And_Enqueues_Maintenance_Tasks()
    {
        var provisioner = new FakeProvisioner();
        var guard = NewGuard(provisioner, enabled: true);

        await guard.RunCycleAsync(CancellationToken.None);

        Assert.True(guard.IsMaintenanceOverdue);
        var tasks = await GetTasksAsync();
        Assert.Contains(tasks, t => t.Kind == BackfillKind.BaseBundlePublish && t.OccurrenceKey!.StartsWith("maint:base-bundle:"));
        Assert.Contains(tasks, t => t.Kind == BackfillKind.BaseTreeRefresh && t.OccurrenceKey!.StartsWith("maint:base-trees:"));
        Assert.Equal(2, tasks.Count);
        // Enqueued immediately runnable (no future EarliestStartUtc floor — this is overdue, not a pull-forward).
        Assert.All(tasks, t => Assert.True(t.EarliestStartUtc <= _clock.UtcNow));
        // Escalation off by default ⇒ no provisioning.
        Assert.Empty(provisioner.Calls);
    }

    [Fact]
    public async Task Old_Bundle_Beyond_Threshold_Is_Overdue()
    {
        WriteBundle(ageHours: 48); // > 36h threshold
        var guard = NewGuard(new FakeProvisioner(), enabled: true, stalenessThresholdHours: 36);

        await guard.RunCycleAsync(CancellationToken.None);

        Assert.True(guard.IsMaintenanceOverdue);
        Assert.Equal(2, (await GetTasksAsync()).Count);
    }

    [Fact]
    public async Task Fresh_Bundle_Is_Not_Overdue_And_Enqueues_Nothing()
    {
        WriteBundle(ageHours: 1); // well within 36h
        var provisioner = new FakeProvisioner();
        var guard = NewGuard(provisioner, enabled: true);

        await guard.RunCycleAsync(CancellationToken.None);

        Assert.False(guard.IsMaintenanceOverdue);
        Assert.Empty(await GetTasksAsync());
        Assert.Empty(provisioner.Calls);
    }

    [Fact]
    public async Task Enqueue_Is_Idempotent_Across_Cycles()
    {
        var guard = NewGuard(new FakeProvisioner(), enabled: true);

        await guard.RunCycleAsync(CancellationToken.None);
        await guard.RunCycleAsync(CancellationToken.None);

        // Still exactly the two maintenance tasks (same per-day occurrence keys ⇒ no duplicates).
        Assert.Equal(2, (await GetTasksAsync()).Count);
    }

    [Fact]
    public async Task Escalation_Off_Never_Provisions_Even_When_Overdue_And_Starved()
    {
        // Overdue + a long-starved task + a busy farm, but ProvisionWhenBusyMinutes=0 ⇒ never provisions.
        await SeedCloudBoxAsync("small"); // farm busy with a paid box
        await SeedStarvedMaintenanceTaskAsync(minutesOld: 600);
        var provisioner = new FakeProvisioner();
        var guard = NewGuard(provisioner, enabled: true, provisionWhenBusyMinutes: 0);

        await guard.RunCycleAsync(CancellationToken.None);

        Assert.True(guard.IsMaintenanceOverdue);
        Assert.Empty(provisioner.Calls);
    }

    [Fact]
    public async Task Escalation_On_With_Starved_Task_Provisions_Exactly_One_Cpu_Testing_Box()
    {
        await SeedCloudBoxAsync("small"); // a paid box keeps the farm busy (and below MaxBoxes=2)
        await SeedStarvedMaintenanceTaskAsync(minutesOld: 200); // starved well beyond the 120m threshold
        var provisioner = new FakeProvisioner();
        var guard = NewGuard(provisioner, enabled: true, hyperstack: true,
            provisionWhenBusyMinutes: 120, maxFallbackBoxes: 1, maxBoxes: 2);

        await guard.RunCycleAsync(CancellationToken.None);

        var call = Assert.Single(provisioner.Calls);
        Assert.Equal("cpu", call.Tier);
        Assert.Equal(BuildJobClass.Testing, call.JobClass);
    }

    [Fact]
    public async Task Escalation_Does_Not_Provision_A_Second_While_A_Fallback_Box_Exists()
    {
        // A cpu fallback box already exists ⇒ MaxFallbackBoxes(1) reached ⇒ no further provisioning.
        await SeedCloudBoxAsync("cpu");
        await SeedStarvedMaintenanceTaskAsync(minutesOld: 200);
        var provisioner = new FakeProvisioner();
        var guard = NewGuard(provisioner, enabled: true, hyperstack: true,
            provisionWhenBusyMinutes: 120, maxFallbackBoxes: 1, maxBoxes: 3);

        await guard.RunCycleAsync(CancellationToken.None);

        Assert.Empty(provisioner.Calls);
    }

    [Fact]
    public async Task Escalation_Gated_By_Hyperstack_Disabled_Does_Not_Provision()
    {
        await SeedStarvedMaintenanceTaskAsync(minutesOld: 200);
        var provisioner = new FakeProvisioner();
        var guard = NewGuard(provisioner, enabled: true, hyperstack: false, provisionWhenBusyMinutes: 120);

        await guard.RunCycleAsync(CancellationToken.None);

        Assert.Empty(provisioner.Calls);
    }

    [Fact]
    public async Task Escalation_Not_Yet_Starved_Long_Enough_Does_Not_Provision()
    {
        // Task starved only 30m, threshold 120m ⇒ wait, don't escalate yet.
        await SeedStarvedMaintenanceTaskAsync(minutesOld: 30);
        var provisioner = new FakeProvisioner();
        var guard = NewGuard(provisioner, enabled: true, hyperstack: true, provisionWhenBusyMinutes: 120);

        await guard.RunCycleAsync(CancellationToken.None);

        Assert.Empty(provisioner.Calls);
    }

    [Fact]
    public async Task Escalation_At_MaxBoxes_Does_Not_Provision()
    {
        // Fleet already at MaxBoxes (2 paid boxes) ⇒ never exceed it for a fallback.
        await SeedCloudBoxAsync("small");
        await SeedCloudBoxAsync("medium");
        await SeedStarvedMaintenanceTaskAsync(minutesOld: 200);
        var provisioner = new FakeProvisioner();
        var guard = NewGuard(provisioner, enabled: true, hyperstack: true,
            provisionWhenBusyMinutes: 120, maxFallbackBoxes: 1, maxBoxes: 2);

        await guard.RunCycleAsync(CancellationToken.None);

        Assert.Empty(provisioner.Calls);
    }

    [Fact]
    public async Task Escalation_NoCapacity_Does_Not_Throw()
    {
        await SeedCloudBoxAsync("small");
        await SeedStarvedMaintenanceTaskAsync(minutesOld: 200);
        var provisioner = new FakeProvisioner { ReturnNoCapacity = true };
        var guard = NewGuard(provisioner, enabled: true, hyperstack: true, provisionWhenBusyMinutes: 120);

        await guard.RunCycleAsync(CancellationToken.None); // must not throw

        Assert.Single(provisioner.Calls); // attempted exactly once
    }

    public void Dispose()
    {
        _provider.Dispose();
        _conn.Dispose();
        try { _temp.Delete(recursive: true); } catch { /* best-effort */ }
    }
}
