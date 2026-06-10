using Foundry.Core.Data;
using Foundry.Core.Models.Build;
using Foundry.Core.Services.Build;
using Foundry.Core.Services.Build.Cloud;
using Foundry.Core.Services.Forge;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>
/// The <see cref="FleetReaper"/> — the INDEPENDENT cost-leak backstop. Drives <c>RunCycleAsync</c> directly
/// against a fake <see cref="ICloudProvisioner"/> returning a SYNTHETIC provider list + an in-memory (sqlite)
/// DbContext, asserting the reap predicates (orphan / hard-cap / stale-row / vanished) and the cost-guard
/// alarm, plus the INERT-by-default contract (gated by Hyperstack:Enabled) and 404 robustness.
/// </summary>
public class FleetReaperTests : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly ServiceProvider _provider;
    private readonly FakeClock _clock = new(DateTime.UtcNow);

    public FleetReaperTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:");
        _conn.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_conn));
        services.AddScoped<ICostLedger, CostLedger>();
        services.AddScoped<RemoteServerService>();
        services.AddScoped<IBackfillQueue, BackfillQueue>();
        services.AddSingleton<TimeProvider>(_clock);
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

    /// <summary>Returns a scripted live fleet; records Delete calls. Optionally throws (404) from Delete / List.</summary>
    private sealed class FakeCloudProvisioner : ICloudProvisioner
    {
        public List<CloudBoxResult> Live { get; } = [];
        public List<string> Deleted { get; } = [];
        public bool DeleteThrows { get; set; }
        public bool ListThrows { get; set; }

        public Task<IReadOnlyList<CloudBoxResult>> ListAsync(string? labelFilter, CancellationToken ct)
        {
            if (ListThrows)
            {
                throw new CloudProvisioningException("list failed");
            }
            return Task.FromResult<IReadOnlyList<CloudBoxResult>>(Live);
        }

        public Task DeleteAsync(string boxId, CancellationToken ct)
        {
            Deleted.Add(boxId);
            if (DeleteThrows)
            {
                throw new CloudProvisioningException("Hyperstack DELETE returned 404: not found");
            }
            return Task.CompletedTask;
        }

        public Task<CloudBoxResult> ProvisionAsync(CloudBoxSpec spec, string? userData, IReadOnlyList<string>? labels, CancellationToken ct)
            => throw new NotSupportedException();
        public Task<CloudBoxResult?> GetAsync(string boxId, CancellationToken ct) => Task.FromResult<CloudBoxResult?>(null);
        public Task<bool> AddSshIngressRuleAsync(string boxId, string cidr, CancellationToken ct) => Task.FromResult(false);
        public Task UpdateLabelsAsync(string boxId, IReadOnlyList<string> labels, CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<CloudFlavor>> ListFlavorsAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlyList<CloudFlavor>>([]);
        public Task<FlavorAvailability> GetFlavorAvailabilityAsync(string flavorName, string? region, CancellationToken ct)
            => Task.FromResult(FlavorAvailability.Unknown);
    }

    /// <summary>Records the agent ids whose secrets were invalidated.</summary>
    private sealed class FakeSecretStore : ICloudAgentSecretStore
    {
        public List<string> Invalidated { get; } = [];

        public Task InvalidateAsync(string agentId, CancellationToken ct)
        {
            Invalidated.Add(agentId);
            return Task.CompletedTask;
        }

        public Task RegisterAsync(string agentId, byte[] secretBytes, CloudAgentSecretMetadata? metadata, CancellationToken ct)
            => Task.CompletedTask;
        public CloudAgentResolution? TryResolve(string agentId) => null;
        public Task<CloudAgentResolution?> ResolveAsync(string agentId, CancellationToken ct)
            => Task.FromResult<CloudAgentResolution?>(null);
    }

    /// <summary>A flat per-candidate price book: every candidate costs <see cref="Cost"/>/hr.</summary>
    private sealed class FakePriceBook(decimal cost) : IFlavorPriceBook
    {
        public decimal Cost { get; } = cost;
        public Task<decimal> PricePerGpuHourAsync(string gpu, CancellationToken ct) => Task.FromResult(Cost);
        public Task<decimal> HourlyCostAsync(TierCandidate candidate, CancellationToken ct) => Task.FromResult(Cost);
    }

    // ---- Helpers ----

    private static HyperstackOptions Hyper(bool enabled = true, decimal candidateCost = 1.00m)
    {
        var opts = new HyperstackOptions { Enabled = enabled };
        // A single configured tier with one candidate so the cost guard can map a box → a priced candidate.
        opts.Tiers["small"] = new HyperstackTier
        {
            Capacity = 2,
            Candidates = [new TierCandidate { FlavorName = "n3-RTX-A4000x1", Gpu = "RTX-A4000", GpuCount = 1, Region = "NORWAY-1" }],
        };
        return opts;
    }

    private FleetReaper NewReaper(
        FakeCloudProvisioner cloud, FakeSecretStore secrets, FakePriceBook prices,
        bool reaperEnabled = true, bool hyperstackEnabled = true, decimal spendCeiling = 4.00m,
        int orphanGraceMinutes = 15, int maxLifetimeMinutes = 360)
        => new(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            cloud,
            secrets,
            prices,
            new StaticOptionsMonitor<ReaperOptions>(new ReaperOptions
            {
                Enabled = reaperEnabled,
                OrphanGraceMinutes = orphanGraceMinutes,
                MaxLifetimeMinutes = maxLifetimeMinutes,
                HourlySpendCeiling = spendCeiling,
            }),
            new StaticOptionsMonitor<HyperstackOptions>(Hyper(hyperstackEnabled)),
            _clock,
            NullLogger<FleetReaper>.Instance);

    /// <summary>A synthetic provider box carrying a round-trip-ISO <c>created</c> label some minutes in the past.</summary>
    private CloudBoxResult LiveBox(string boxId, int ageMinutes, string tier = "small")
    {
        var created = _clock.UtcNow.AddMinutes(-ageMinutes);
        return new CloudBoxResult(boxId, null, CloudBoxStatus.Running, Name: boxId, Labels:
        [
            FleetReaper.RoleLabel,
            $"tier={tier}",
            $"created={created:O}",
        ]);
    }

    private async Task SeedRowAsync(
        string agentId, string cloudBoxId, string tier, bool enabled, RemoteServerStatus status, int ageMinutes,
        bool isSpot = false)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var provisioned = _clock.UtcNow.AddMinutes(-ageMinutes);
        db.RemoteServers.Add(new RemoteServer
        {
            Name = agentId,
            Kind = RemoteServerKind.Remote,
            AgentId = agentId,
            CloudBoxId = cloudBoxId,
            Tier = tier,
            Cores = 4,
            RamGb = 16,
            Enabled = enabled,
            Status = status,
            IsSpot = isSpot,
            CloudProvisionedUtc = provisioned,
            CreatedUtc = provisioned,
            UpdatedUtc = provisioned,
        });
        await db.SaveChangesAsync();
    }

    /// <summary>Enqueue a backfill task and lease it to <paramref name="agentId"/> (Running), returning its id.</summary>
    private async Task<int> SeedLeasedBackfillAsync(string agentId)
    {
        using var scope = _provider.CreateScope();
        var queue = scope.ServiceProvider.GetRequiredService<IBackfillQueue>();
        await queue.EnqueueAsync(BackfillKind.BaseBundlePublish, ct: CancellationToken.None);
        var claimed = await queue.ClaimNextAsync(agentId, TimeSpan.FromMinutes(30), CancellationToken.None);
        Assert.NotNull(claimed);
        return claimed!.Id;
    }

    private async Task<BackfillStatus> GetBackfillStatusAsync(int taskId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var task = await db.BackfillTasks.AsNoTracking().FirstAsync(t => t.Id == taskId);
        return task.Status;
    }

    private async Task<RemoteServer?> GetRowAsync(string cloudBoxId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.RemoteServers.AsNoTracking().FirstOrDefaultAsync(s => s.CloudBoxId == cloudBoxId);
    }

    // ---- Tests ----

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Disabled_Either_Flag_Off_Makes_No_Provider_Calls_And_No_Terminations(bool reaper, bool hyperstack)
    {
        var cloud = new FakeCloudProvisioner();
        cloud.Live.Add(LiveBox("vm-orphan", ageMinutes: 999)); // would be reaped if enabled
        var reaperSvc = NewReaper(cloud, new FakeSecretStore(), new FakePriceBook(1.00m),
            reaperEnabled: reaper, hyperstackEnabled: hyperstack);

        await reaperSvc.RunCycleAsync(CancellationToken.None);

        Assert.Empty(cloud.Deleted);
    }

    [Fact]
    public async Task Orphan_Older_Than_Grace_Is_Terminated()
    {
        var cloud = new FakeCloudProvisioner();
        cloud.Live.Add(LiveBox("vm-orphan", ageMinutes: 30)); // no DB row at all, > 15m grace
        var secrets = new FakeSecretStore();
        var reaper = NewReaper(cloud, secrets, new FakePriceBook(1.00m), orphanGraceMinutes: 15);

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Contains("vm-orphan", cloud.Deleted);
    }

    [Fact]
    public async Task Orphan_Younger_Than_Grace_Is_Left()
    {
        var cloud = new FakeCloudProvisioner();
        cloud.Live.Add(LiveBox("vm-fresh", ageMinutes: 5)); // no DB row, within 15m grace (mid-provision)
        var reaper = NewReaper(cloud, new FakeSecretStore(), new FakePriceBook(1.00m), orphanGraceMinutes: 15);

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Empty(cloud.Deleted);
    }

    [Fact]
    public async Task Box_Older_Than_MaxLifetime_With_Healthy_Row_Is_Hard_Capped()
    {
        // Healthy ENABLED + Online row, but the box is 7h old vs the 360m (6h) cap.
        await SeedRowAsync("agent-runaway", "vm-runaway", "small", enabled: true, RemoteServerStatus.Online, ageMinutes: 420);
        var cloud = new FakeCloudProvisioner();
        cloud.Live.Add(LiveBox("vm-runaway", ageMinutes: 420));
        var secrets = new FakeSecretStore();
        var reaper = NewReaper(cloud, secrets, new FakePriceBook(1.00m), maxLifetimeMinutes: 360);

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Contains("vm-runaway", cloud.Deleted);            // hard-cap kill regardless of healthy row
        Assert.Contains("agent-runaway", secrets.Invalidated);
        var row = await GetRowAsync("vm-runaway");
        Assert.NotNull(row);
        Assert.False(row!.Enabled);
        Assert.Equal(RemoteServerStatus.Offline, row.Status);
    }

    [Fact]
    public async Task Box_With_Terminated_Row_But_Alive_Is_Terminated()
    {
        // Row flagged terminated (disabled + Offline) but the provider VM is still alive (failed teardown).
        await SeedRowAsync("agent-stale", "vm-stale", "small", enabled: false, RemoteServerStatus.Offline, ageMinutes: 20);
        var cloud = new FakeCloudProvisioner();
        cloud.Live.Add(LiveBox("vm-stale", ageMinutes: 20));
        var secrets = new FakeSecretStore();
        var reaper = NewReaper(cloud, secrets, new FakePriceBook(1.00m));

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Contains("vm-stale", cloud.Deleted);
        Assert.Contains("agent-stale", secrets.Invalidated);
    }

    [Fact]
    public async Task Enabled_Row_Whose_Box_Vanished_Is_Reconciled_Without_Delete()
    {
        // Enabled row, but the provider list is EMPTY (box deleted out-of-band). No Delete needed; row reconciled.
        await SeedRowAsync("agent-ghost", "vm-ghost", "small", enabled: true, RemoteServerStatus.Online, ageMinutes: 20);
        var cloud = new FakeCloudProvisioner(); // empty Live
        var secrets = new FakeSecretStore();
        var reaper = NewReaper(cloud, secrets, new FakePriceBook(1.00m));

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Empty(cloud.Deleted); // no provider delete — the box is already gone
        Assert.Contains("agent-ghost", secrets.Invalidated);
        var row = await GetRowAsync("vm-ghost");
        Assert.NotNull(row);
        Assert.False(row!.Enabled);
        Assert.Equal(RemoteServerStatus.Offline, row.Status);
    }

    [Fact]
    public async Task Vanished_Spot_Box_Is_Reconciled_And_Backfill_Requeued()
    {
        // A SPOT box vanished from the provider (reclaimed without notice). It is reconciled IDENTICALLY to an
        // on-demand vanish (terminated + secret invalidated, no provider delete) and any backfill it leased is
        // requeued so a fresh box resumes the work. The spot flag only changes the log SEVERITY (INFO, not alarm).
        await SeedRowAsync("agent-spot", "vm-spot", "cpu", enabled: true, RemoteServerStatus.Online, ageMinutes: 20, isSpot: true);
        var taskId = await SeedLeasedBackfillAsync("agent-spot");
        Assert.Equal(BackfillStatus.Running, await GetBackfillStatusAsync(taskId)); // leased to the spot box

        var cloud = new FakeCloudProvisioner(); // empty Live ⇒ the box has vanished (reclaimed)
        var secrets = new FakeSecretStore();
        var reaper = NewReaper(cloud, secrets, new FakePriceBook(0.40m));

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Empty(cloud.Deleted); // no provider delete — the box is already gone
        Assert.Contains("agent-spot", secrets.Invalidated);
        var row = await GetRowAsync("vm-spot");
        Assert.NotNull(row);
        Assert.False(row!.Enabled);
        Assert.Equal(RemoteServerStatus.Offline, row.Status);
        // The reclaimed box's leased backfill is requeued/resumable (the existing RequeueLeasedFor path).
        Assert.Equal(BackfillStatus.Queued, await GetBackfillStatusAsync(taskId));
    }

    [Fact]
    public async Task Vanished_OnDemand_Box_Reconcile_Is_Unchanged_And_Backfill_Requeued()
    {
        // Control: a NON-spot box vanishing follows the original reconcile path unchanged — terminated, secret
        // invalidated, no provider delete, and its leased backfill requeued.
        await SeedRowAsync("agent-od", "vm-od", "small", enabled: true, RemoteServerStatus.Online, ageMinutes: 20, isSpot: false);
        var taskId = await SeedLeasedBackfillAsync("agent-od");

        var cloud = new FakeCloudProvisioner(); // empty Live
        var secrets = new FakeSecretStore();
        var reaper = NewReaper(cloud, secrets, new FakePriceBook(1.00m));

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Empty(cloud.Deleted);
        Assert.Contains("agent-od", secrets.Invalidated);
        var row = await GetRowAsync("vm-od");
        Assert.False(row!.Enabled);
        Assert.Equal(RemoteServerStatus.Offline, row.Status);
        Assert.Equal(BackfillStatus.Queued, await GetBackfillStatusAsync(taskId));
    }

    [Fact]
    public async Task Healthy_In_Window_Box_With_Matching_Row_Is_Not_Touched()
    {
        await SeedRowAsync("agent-ok", "vm-ok", "small", enabled: true, RemoteServerStatus.Online, ageMinutes: 30);
        var cloud = new FakeCloudProvisioner();
        cloud.Live.Add(LiveBox("vm-ok", ageMinutes: 30)); // within 360m cap, enabled row, not flagged
        var secrets = new FakeSecretStore();
        var reaper = NewReaper(cloud, secrets, new FakePriceBook(1.00m));

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Empty(cloud.Deleted);
        Assert.Empty(secrets.Invalidated);
        var row = await GetRowAsync("vm-ok");
        Assert.NotNull(row);
        Assert.True(row!.Enabled);
        Assert.Equal(RemoteServerStatus.Online, row.Status);
    }

    [Fact]
    public async Task Total_Spend_Over_Ceiling_Does_Not_Trigger_Terminations()
    {
        // Three healthy in-window boxes at $2/hr each = $6/hr, over a $4 ceiling. Alarm only — NO kills.
        for (var i = 0; i < 3; i++)
        {
            await SeedRowAsync($"agent-{i}", $"vm-{i}", "small", enabled: true, RemoteServerStatus.Online, ageMinutes: 20);
        }
        var cloud = new FakeCloudProvisioner();
        for (var i = 0; i < 3; i++)
        {
            cloud.Live.Add(LiveBox($"vm-{i}", ageMinutes: 20));
        }
        var reaper = NewReaper(cloud, new FakeSecretStore(), new FakePriceBook(2.00m), spendCeiling: 4.00m);

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Empty(cloud.Deleted); // the ceiling never terminates healthy paid boxes
        Assert.Equal(6.00m, reaper.CurrentHourlySpend);
    }

    [Fact]
    public async Task Delete_Throwing_404_Does_Not_Abort_The_Cycle()
    {
        // Two orphans; deleting any one throws (404). The cycle must continue and still attempt both.
        await Task.CompletedTask;
        var cloud = new FakeCloudProvisioner { DeleteThrows = true };
        cloud.Live.Add(LiveBox("vm-a", ageMinutes: 30));
        cloud.Live.Add(LiveBox("vm-b", ageMinutes: 30));
        var reaper = NewReaper(cloud, new FakeSecretStore(), new FakePriceBook(1.00m));

        await reaper.RunCycleAsync(CancellationToken.None); // must not throw

        Assert.Contains("vm-a", cloud.Deleted);
        Assert.Contains("vm-b", cloud.Deleted);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _conn.Dispose();
    }
}
