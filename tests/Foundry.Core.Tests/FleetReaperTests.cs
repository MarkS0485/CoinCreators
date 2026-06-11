using Foundry.Core.Data;
using Foundry.Core.Models.Build;
using Foundry.Core.Services.Build;
using Foundry.Core.Services.Build.Cloud;
using Foundry.Core.Services.Forge;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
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
        services.Configure<Foundry.Core.Services.Slack.SlackOptions>(_ => { });
        services.AddSingleton<Foundry.Core.Services.Notifications.NotificationDispatcher>();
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

    /// <summary>Returns a scripted live fleet; records Delete calls. Optionally throws from Delete / List, or
    /// maps a box id to a scripted <see cref="DeleteOutcome"/> (e.g. NotYetDeletable / NotFound).</summary>
    private sealed class FakeCloudProvisioner : ICloudProvisioner
    {
        public List<CloudBoxResult> Live { get; } = [];
        public List<string> Deleted { get; } = [];
        public bool DeleteThrows { get; set; }
        public bool ListThrows { get; set; }

        /// <summary>Per-box-id scripted delete outcomes; a box id absent from this map deletes normally (Deleted).</summary>
        public Dictionary<string, DeleteOutcome> Outcomes { get; } = [];

        public Task<IReadOnlyList<CloudBoxResult>> ListAsync(string? labelFilter, CancellationToken ct)
        {
            if (ListThrows)
            {
                throw new CloudProvisioningException("list failed");
            }
            return Task.FromResult<IReadOnlyList<CloudBoxResult>>(Live);
        }

        public Task<DeleteOutcome> DeleteAsync(string boxId, CancellationToken ct)
        {
            Deleted.Add(boxId);
            if (DeleteThrows)
            {
                throw new CloudProvisioningException("Hyperstack DELETE returned 404: not found");
            }
            return Task.FromResult(Outcomes.TryGetValue(boxId, out var o) ? o : DeleteOutcome.Deleted);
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

    /// <summary>A minimal <see cref="IHostEnvironment"/> whose <see cref="EnvironmentName"/> the test sets.</summary>
    private sealed class FakeEnv(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Foundry.Core.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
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
        int orphanGraceMinutes = 15, int maxLifetimeMinutes = 360,
        bool reapOrphans = true, bool reapOrphansInDev = false,
        // Default to a NON-dev (Production) environment so the existing reap expectations hold; dev tests
        // pass environmentName: "Development" explicitly to exercise the dev orphan-reaping guard.
        string environmentName = "Production")
        => new(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            cloud,
            secrets,
            prices,
            new StaticOptionsMonitor<ReaperOptions>(new ReaperOptions
            {
                Enabled = reaperEnabled,
                ReapOrphans = reapOrphans,
                ReapOrphansInDev = reapOrphansInDev,
                OrphanGraceMinutes = orphanGraceMinutes,
                MaxLifetimeMinutes = maxLifetimeMinutes,
                HourlySpendCeiling = spendCeiling,
            }),
            new StaticOptionsMonitor<HyperstackOptions>(Hyper(hyperstackEnabled)),
            new FakeEnv(environmentName),
            _clock,
            new Foundry.Core.Services.Notifications.NotificationDispatcher(NullLogger<Foundry.Core.Services.Notifications.NotificationDispatcher>.Instance, new StaticOptionsMonitor<Foundry.Core.Services.Slack.SlackOptions>(new Foundry.Core.Services.Slack.SlackOptions())),
            NullLogger<FleetReaper>.Instance);

    /// <summary>
    /// A synthetic provider box as the LIVE provider returns it: a forge-prefixed NAME, a <c>created_at</c>
    /// timestamp some minutes in the past, and EMPTY labels (the provider drops key=value labels on create).
    /// The reaper identifies it by the name prefix and ages it by <c>created_at</c> — not by any label.
    /// </summary>
    private CloudBoxResult LiveBox(string boxId, int ageMinutes, string tier = "small")
    {
        var created = _clock.UtcNow.AddMinutes(-ageMinutes);
        var name = boxId.StartsWith("forge-", StringComparison.OrdinalIgnoreCase) ? boxId : $"forge-{tier}-{boxId}";
        return new CloudBoxResult(
            boxId, null, CloudBoxStatus.Running, Name: name,
            CreatedAtUtc: DateTime.SpecifyKind(created, DateTimeKind.Utc), Labels: []);
    }

    /// <summary>A provider box whose NAME does NOT carry the forge- prefix — the reaper must ignore it entirely.</summary>
    private CloudBoxResult NonForgeBox(string boxId, int ageMinutes)
    {
        var created = _clock.UtcNow.AddMinutes(-ageMinutes);
        return new CloudBoxResult(
            boxId, null, CloudBoxStatus.Running, Name: $"someone-else-{boxId}",
            CreatedAtUtc: DateTime.SpecifyKind(created, DateTimeKind.Utc), Labels: []);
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

    [Fact]
    public async Task ForgePrefixed_Box_With_Empty_Labels_Is_Identified_As_Ours_And_Reaped_As_Orphan_Past_Grace()
    {
        // A live provider box: forge-prefixed name, EMPTY labels, no DB row, older than the 15m orphan grace.
        var cloud = new FakeCloudProvisioner();
        cloud.Live.Add(LiveBox("forge-small-aabbccdd", ageMinutes: 30));
        var reaper = NewReaper(cloud, new FakeSecretStore(), new FakePriceBook(1.00m), orphanGraceMinutes: 15);

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Contains("forge-small-aabbccdd", cloud.Deleted); // identified by NAME PREFIX, not labels
    }

    [Fact]
    public async Task ForgePrefixed_Box_With_Empty_Labels_Within_Grace_Is_Spared()
    {
        var cloud = new FakeCloudProvisioner();
        cloud.Live.Add(LiveBox("forge-small-eeff0011", ageMinutes: 5)); // within 15m grace
        var reaper = NewReaper(cloud, new FakeSecretStore(), new FakePriceBook(1.00m), orphanGraceMinutes: 15);

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Empty(cloud.Deleted);
    }

    [Fact]
    public async Task NonForge_Prefixed_Box_Is_Ignored_Entirely()
    {
        // A box that is not ours (no forge- prefix), very old — must NEVER be reaped or even considered.
        var cloud = new FakeCloudProvisioner();
        cloud.Live.Add(NonForgeBox("vm-someone-else", ageMinutes: 9999));
        var reaper = NewReaper(cloud, new FakeSecretStore(), new FakePriceBook(1.00m), orphanGraceMinutes: 15);

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Empty(cloud.Deleted);
        Assert.Equal(0m, reaper.CurrentHourlySpend); // not even counted toward spend
    }

    [Fact]
    public async Task Age_Comes_From_CreatedAt_Even_With_Empty_Labels_And_No_Row()
    {
        // created_at 7h ago vs 6h (360m) cap, EMPTY labels, no DB row ⇒ hard-capped purely on created_at.
        var cloud = new FakeCloudProvisioner();
        cloud.Live.Add(LiveBox("forge-small-77777777", ageMinutes: 420));
        var reaper = NewReaper(cloud, new FakeSecretStore(), new FakePriceBook(1.00m), maxLifetimeMinutes: 360);

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Contains("forge-small-77777777", cloud.Deleted);
    }

    [Fact]
    public async Task NotYetDeletable_Leaves_Row_Untouched_Then_Reaps_On_A_Later_Cycle()
    {
        // A hard-cap-due box that is still in BUILD: the provider refuses the delete (NotYetDeletable). The
        // reaper must NOT mark the row terminated or invalidate the secret — the box stays alive for retry.
        await SeedRowAsync("agent-build", "forge-small-12341234", "small", enabled: true, RemoteServerStatus.Online, ageMinutes: 420);
        var cloud = new FakeCloudProvisioner();
        cloud.Live.Add(LiveBox("forge-small-12341234", ageMinutes: 420));
        cloud.Outcomes["forge-small-12341234"] = DeleteOutcome.NotYetDeletable;
        var secrets = new FakeSecretStore();
        var reaper = NewReaper(cloud, secrets, new FakePriceBook(1.00m), maxLifetimeMinutes: 360);

        await reaper.RunCycleAsync(CancellationToken.None); // must not throw

        Assert.Contains("forge-small-12341234", cloud.Deleted); // delete WAS attempted
        Assert.DoesNotContain("agent-build", secrets.Invalidated); // but no teardown followed
        var row1 = await GetRowAsync("forge-small-12341234");
        Assert.True(row1!.Enabled); // still alive in the DB
        Assert.Equal(RemoteServerStatus.Online, row1.Status);

        // Next cycle: the box has reached ACTIVE and is now deletable.
        cloud.Outcomes.Remove("forge-small-12341234");
        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Contains("agent-build", secrets.Invalidated);
        var row2 = await GetRowAsync("forge-small-12341234");
        Assert.False(row2!.Enabled);
        Assert.Equal(RemoteServerStatus.Offline, row2.Status);
    }

    [Fact]
    public async Task NotFound_Is_Treated_As_Gone_And_Row_Marked_Terminated()
    {
        // An orphan past grace whose provider delete reports NotFound (404) ⇒ already gone: full teardown runs.
        await SeedRowAsync("agent-404", "forge-small-99887766", "small", enabled: false, RemoteServerStatus.Offline, ageMinutes: 30);
        var cloud = new FakeCloudProvisioner();
        cloud.Live.Add(LiveBox("forge-small-99887766", ageMinutes: 30));
        cloud.Outcomes["forge-small-99887766"] = DeleteOutcome.NotFound;
        var secrets = new FakeSecretStore();
        var reaper = NewReaper(cloud, secrets, new FakePriceBook(1.00m));

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Contains("forge-small-99887766", cloud.Deleted);
        Assert.Contains("agent-404", secrets.Invalidated);
        var row = await GetRowAsync("forge-small-99887766");
        Assert.False(row!.Enabled);
        Assert.Equal(RemoteServerStatus.Offline, row.Status);
    }

    // ---- Dev-mode orphan-reaping guard ----

    [Fact]
    public async Task Dev_Env_Orphan_Past_Grace_Is_Not_Terminated()
    {
        // The developer's own build box has no DB row and looks like an orphan. In Development the reaper must
        // NEVER issue a provider DELETE for a no-DB-row box (skipped + logged) — even well past the orphan grace.
        var cloud = new FakeCloudProvisioner();
        cloud.Live.Add(LiveBox("vm-dev-orphan", ageMinutes: 30)); // no DB row, > 15m grace
        var secrets = new FakeSecretStore();
        var reaper = NewReaper(cloud, secrets, new FakePriceBook(1.00m),
            orphanGraceMinutes: 15, environmentName: "Development");

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Empty(cloud.Deleted);       // spared in dev
        Assert.Empty(secrets.Invalidated);
    }

    [Fact]
    public async Task Dev_Env_Known_Box_With_Stale_Row_Is_Still_Terminated()
    {
        // Dev protects only UNKNOWN (no-DB-row) boxes. A box WITH a matching terminated/disabled row is a KNOWN
        // box (failed teardown) and is still reaped in Development.
        await SeedRowAsync("agent-dev-stale", "vm-dev-stale", "small", enabled: false, RemoteServerStatus.Offline, ageMinutes: 20);
        var cloud = new FakeCloudProvisioner();
        cloud.Live.Add(LiveBox("vm-dev-stale", ageMinutes: 20));
        var secrets = new FakeSecretStore();
        var reaper = NewReaper(cloud, secrets, new FakePriceBook(1.00m), environmentName: "Development");

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Contains("vm-dev-stale", cloud.Deleted);
        Assert.Contains("agent-dev-stale", secrets.Invalidated);
    }

    [Fact]
    public async Task Dev_Env_No_Row_Box_Past_MaxLifetime_Is_Not_Terminated()
    {
        // The dev guard sits AHEAD of the hard cap: a no-DB-row box older than MaxLifetime is STILL spared in dev
        // (a long-lived developer build box must not be reaped just because it passed the runaway cap).
        var cloud = new FakeCloudProvisioner();
        cloud.Live.Add(LiveBox("vm-dev-old", ageMinutes: 420)); // 7h vs 360m cap, no DB row
        var secrets = new FakeSecretStore();
        var reaper = NewReaper(cloud, secrets, new FakePriceBook(1.00m),
            maxLifetimeMinutes: 360, environmentName: "Development");

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Empty(cloud.Deleted);       // spared past hard-cap too
        Assert.Empty(secrets.Invalidated);
    }

    [Fact]
    public async Task Production_Env_Orphan_Past_Grace_Is_Terminated()
    {
        // The default (Production) environment reaps orphans exactly as before — unchanged behaviour.
        var cloud = new FakeCloudProvisioner();
        cloud.Live.Add(LiveBox("vm-prod-orphan", ageMinutes: 30));
        var reaper = NewReaper(cloud, new FakeSecretStore(), new FakePriceBook(1.00m),
            orphanGraceMinutes: 15, environmentName: "Production");

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Contains("vm-prod-orphan", cloud.Deleted);
    }

    [Fact]
    public async Task Production_Env_ReapOrphans_False_Spares_Orphan()
    {
        // The ReapOrphans flag works independently of environment: false ⇒ no-DB-row boxes are spared even in prod.
        var cloud = new FakeCloudProvisioner();
        cloud.Live.Add(LiveBox("vm-flag-orphan", ageMinutes: 30));
        var secrets = new FakeSecretStore();
        var reaper = NewReaper(cloud, secrets, new FakePriceBook(1.00m),
            orphanGraceMinutes: 15, reapOrphans: false, environmentName: "Production");

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Empty(cloud.Deleted);
        Assert.Empty(secrets.Invalidated);
    }

    [Fact]
    public async Task Dev_Env_With_ReapOrphansInDev_Override_Terminates_Orphan()
    {
        // The explicit override re-enables orphan reaping in Development.
        var cloud = new FakeCloudProvisioner();
        cloud.Live.Add(LiveBox("vm-dev-override", ageMinutes: 30));
        var reaper = NewReaper(cloud, new FakeSecretStore(), new FakePriceBook(1.00m),
            orphanGraceMinutes: 15, reapOrphansInDev: true, environmentName: "Development");

        await reaper.RunCycleAsync(CancellationToken.None);

        Assert.Contains("vm-dev-override", cloud.Deleted);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _conn.Dispose();
    }
}
