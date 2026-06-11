using Foundry.Core.Data;
using Foundry.Core.Models;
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
/// The <see cref="FarmScaler"/> autoscaling state machine. Drives <c>RunCycleAsync</c> directly against a
/// fake provisioner + fake cloud provisioner + fake secret store and an in-memory (sqlite) DbContext, and
/// asserts the scale-up / drain-and-replace / additional-box / terminate / floor decisions. Crucially also
/// asserts the INERT-by-default contract: with either flag off, NOTHING is provisioned or terminated.
/// </summary>
public class FarmScalerTests : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly ServiceProvider _provider;
    private readonly FakeClock _clock = new(DateTime.UtcNow);

    public FarmScalerTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:");
        _conn.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(_clock);
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_conn));
        services.AddScoped<ICostLedger, CostLedger>();
        services.Configure<Foundry.Core.Services.Slack.SlackOptions>(_ => { });
        services.AddSingleton<Foundry.Core.Services.Notifications.NotificationDispatcher>();
        services.AddScoped<RemoteServerService>();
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

    /// <summary>Records every provision request and returns a scripted outcome (Provisioned by default).</summary>
    private sealed class FakeProvisioner : IBuildBoxProvisioner
    {
        public List<string> ProvisionedTiers { get; } = [];
        public bool ReturnNoCapacity { get; set; }

        public Task<ProvisionOutcome> ProvisionForTierAsync(string tier, BuildJobClass jobClass, CancellationToken ct)
        {
            ProvisionedTiers.Add(tier);
            if (ReturnNoCapacity)
            {
                return Task.FromResult(ProvisionOutcome.NoCapacity([]));
            }
            var box = new CloudBoxResult($"vm-{tier}-{ProvisionedTiers.Count}", null, CloudBoxStatus.Provisioning);
            return Task.FromResult(ProvisionOutcome.Provisioned(box, $"agent-{tier}", 0.15m, []));
        }
    }

    /// <summary>Records the delete calls; everything else is a no-op.</summary>
    private sealed class FakeCloudProvisioner : ICloudProvisioner
    {
        public List<string> Deleted { get; } = [];

        /// <summary>When set, the box id maps to a scripted outcome; otherwise a delete returns <see cref="DeleteOutcome.Deleted"/>.</summary>
        public Dictionary<string, DeleteOutcome> Outcomes { get; } = [];

        public Task<DeleteOutcome> DeleteAsync(string boxId, CancellationToken ct)
        {
            Deleted.Add(boxId);
            return Task.FromResult(Outcomes.TryGetValue(boxId, out var o) ? o : DeleteOutcome.Deleted);
        }

        public Task<CloudBoxResult> ProvisionAsync(CloudBoxSpec spec, string? userData, IReadOnlyList<string>? labels, CancellationToken ct)
            => throw new NotSupportedException();
        public Task<CloudBoxResult?> GetAsync(string boxId, CancellationToken ct) => Task.FromResult<CloudBoxResult?>(null);
        public Task<IReadOnlyList<CloudBoxResult>> ListAsync(string? labelFilter, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<CloudBoxResult>>([]);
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

    // ---- Helpers ----

    private FarmScaler NewScaler(
        FakeProvisioner provisioner, FakeCloudProvisioner cloud, FakeSecretStore secrets,
        bool autoScaling = true, bool hyperstack = true, int minLifetimeMinutes = 60, int maxBoxes = 2)
        => new(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            provisioner,
            cloud,
            secrets,
            new StaticOptionsMonitor<AutoScalingOptions>(new AutoScalingOptions
            {
                Enabled = autoScaling,
                MinLifetimeMinutes = minLifetimeMinutes,
                MaxBoxes = maxBoxes,
                TierOrder = ["small", "medium", "large"],
            }),
            new StaticOptionsMonitor<HyperstackOptions>(new HyperstackOptions { Enabled = hyperstack }),
            _clock,
            new Foundry.Core.Services.Notifications.NotificationDispatcher(NullLogger<Foundry.Core.Services.Notifications.NotificationDispatcher>.Instance, new StaticOptionsMonitor<Foundry.Core.Services.Slack.SlackOptions>(new Foundry.Core.Services.Slack.SlackOptions())),
            NullLogger<FarmScaler>.Instance);

    private async Task SeedCloudBoxAsync(
        string agentId, string cloudBoxId, string tier, int cores, int ramGb, int inFlight,
        RemoteServerStatus status, DateTime provisionedUtc)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.RemoteServers.Add(new RemoteServer
        {
            Name = agentId,
            Kind = RemoteServerKind.Remote,
            AgentId = agentId,
            CloudBoxId = cloudBoxId,
            Tier = tier,
            Cores = cores,
            RamGb = ramGb,
            InFlight = inFlight,
            Enabled = true,
            Status = status,
            CloudProvisionedUtc = provisionedUtc,
            CreatedUtc = provisionedUtc,
            UpdatedUtc = provisionedUtc,
        });
        await db.SaveChangesAsync();
    }

    private async Task SeedQueuedRequestsAsync(int count)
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

    private async Task<RemoteServer> GetRowAsync(string cloudBoxId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.RemoteServers.AsNoTracking().FirstAsync(s => s.CloudBoxId == cloudBoxId);
    }

    // ---- Tests ----

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Disabled_Either_Flag_Off_Does_Nothing(bool autoScaling, bool hyperstack)
    {
        await SeedQueuedRequestsAsync(5); // demand exists, but we're disabled
        var provisioner = new FakeProvisioner();
        var cloud = new FakeCloudProvisioner();
        var secrets = new FakeSecretStore();
        var scaler = NewScaler(provisioner, cloud, secrets, autoScaling: autoScaling, hyperstack: hyperstack);

        await scaler.RunCycleAsync(CancellationToken.None);

        Assert.Empty(provisioner.ProvisionedTiers);
        Assert.Empty(cloud.Deleted);
        Assert.Empty(secrets.Invalidated);
    }

    [Fact]
    public async Task No_Boxes_With_Backlog_Provisions_Smallest_Tier_Once()
    {
        await SeedQueuedRequestsAsync(3);
        var provisioner = new FakeProvisioner();
        var scaler = NewScaler(provisioner, new FakeCloudProvisioner(), new FakeSecretStore());

        await scaler.RunCycleAsync(CancellationToken.None);

        Assert.Single(provisioner.ProvisionedTiers);
        Assert.Equal("small", provisioner.ProvisionedTiers[0]);
    }

    [Fact]
    public async Task Full_Small_Box_With_Backlog_Provisions_Medium_And_Drains_Small_Without_Terminating()
    {
        // A small box at capacity (cores 4, ram 16 → capacity 4, InFlight 4 → FreeSlots 0), provisioned now.
        await SeedCloudBoxAsync("agent-small", "vm-small", "small", cores: 4, ramGb: 16, inFlight: 4,
            RemoteServerStatus.Online, _clock.UtcNow);
        await SeedQueuedRequestsAsync(2);

        var provisioner = new FakeProvisioner();
        var cloud = new FakeCloudProvisioner();
        var secrets = new FakeSecretStore();
        var scaler = NewScaler(provisioner, cloud, secrets);

        await scaler.RunCycleAsync(CancellationToken.None);

        // Provisioned the NEXT tier up.
        Assert.Single(provisioner.ProvisionedTiers);
        Assert.Equal("medium", provisioner.ProvisionedTiers[0]);

        // The old small box was marked Draining...
        var row = await GetRowAsync("vm-small");
        Assert.Equal(RemoteServerStatus.Draining, row.Status);

        // ...but NOT terminated (within its paid window; still has in-flight work anyway).
        Assert.Empty(cloud.Deleted);
        Assert.Empty(secrets.Invalidated);
    }

    [Fact]
    public async Task All_Large_And_Full_Below_MaxBoxes_Provisions_Additional_Smallest()
    {
        // One large box at capacity (cores 60, ram 240 → capacity 60, InFlight 60 → full).
        await SeedCloudBoxAsync("agent-large", "vm-large", "large", cores: 60, ramGb: 240, inFlight: 60,
            RemoteServerStatus.Online, _clock.UtcNow);
        await SeedQueuedRequestsAsync(4);

        var provisioner = new FakeProvisioner();
        var scaler = NewScaler(provisioner, new FakeCloudProvisioner(), new FakeSecretStore(), maxBoxes: 2);

        await scaler.RunCycleAsync(CancellationToken.None);

        Assert.Single(provisioner.ProvisionedTiers);
        Assert.Equal("small", provisioner.ProvisionedTiers[0]); // additional box starts smallest
    }

    [Fact]
    public async Task All_Large_And_Full_At_MaxBoxes_Provisions_Nothing()
    {
        await SeedCloudBoxAsync("agent-large1", "vm-large1", "large", cores: 60, ramGb: 240, inFlight: 60,
            RemoteServerStatus.Online, _clock.UtcNow);
        await SeedCloudBoxAsync("agent-large2", "vm-large2", "large", cores: 60, ramGb: 240, inFlight: 60,
            RemoteServerStatus.Online, _clock.UtcNow);
        await SeedQueuedRequestsAsync(4);

        var provisioner = new FakeProvisioner();
        var scaler = NewScaler(provisioner, new FakeCloudProvisioner(), new FakeSecretStore(), maxBoxes: 2);

        await scaler.RunCycleAsync(CancellationToken.None);

        Assert.Empty(provisioner.ProvisionedTiers); // at MaxBoxes — nothing
    }

    [Fact]
    public async Task Draining_Drained_Box_Past_Floor_Is_Terminated()
    {
        // Draining, InFlight==0, provisioned 90 minutes ago (past the 60m floor). No demand.
        await SeedCloudBoxAsync("agent-drain", "vm-drain", "small", cores: 4, ramGb: 16, inFlight: 0,
            RemoteServerStatus.Draining, _clock.UtcNow.AddMinutes(-90));

        var provisioner = new FakeProvisioner();
        var cloud = new FakeCloudProvisioner();
        var secrets = new FakeSecretStore();
        var scaler = NewScaler(provisioner, cloud, secrets);

        await scaler.RunCycleAsync(CancellationToken.None);

        Assert.Contains("vm-drain", cloud.Deleted);
        Assert.Contains("agent-drain", secrets.Invalidated);

        // Row marked terminated (disabled + Offline).
        var row = await GetRowAsync("vm-drain");
        Assert.False(row.Enabled);
        Assert.Equal(RemoteServerStatus.Offline, row.Status);
    }

    [Fact]
    public async Task Draining_Drained_Box_Within_Floor_Is_Not_Terminated()
    {
        // Draining, InFlight==0, provisioned only 10 minutes ago (within the 60m floor).
        await SeedCloudBoxAsync("agent-young", "vm-young", "small", cores: 4, ramGb: 16, inFlight: 0,
            RemoteServerStatus.Draining, _clock.UtcNow.AddMinutes(-10));

        var cloud = new FakeCloudProvisioner();
        var secrets = new FakeSecretStore();
        var scaler = NewScaler(new FakeProvisioner(), cloud, secrets);

        await scaler.RunCycleAsync(CancellationToken.None);

        Assert.Empty(cloud.Deleted);
        Assert.Empty(secrets.Invalidated);

        var row = await GetRowAsync("vm-young");
        Assert.True(row.Enabled);
        Assert.Equal(RemoteServerStatus.Draining, row.Status);
    }

    [Fact]
    public async Task NoCapacity_Outcome_Completes_Without_Throwing_And_Leaves_Backlog()
    {
        await SeedQueuedRequestsAsync(3);
        var provisioner = new FakeProvisioner { ReturnNoCapacity = true };
        var scaler = NewScaler(provisioner, new FakeCloudProvisioner(), new FakeSecretStore());

        await scaler.RunCycleAsync(CancellationToken.None); // must not throw

        // It attempted exactly one provision (smallest tier) and left the requests queued.
        Assert.Single(provisioner.ProvisionedTiers);
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(3, await db.CoinRequests.CountAsync(r => r.Status == CoinRequestStatus.Queued));
    }

    [Fact]
    public async Task Demand_Within_Free_Slots_Provisions_Nothing()
    {
        // One online box with spare capacity (capacity 4, InFlight 1 → 3 free) and only 2 queued.
        await SeedCloudBoxAsync("agent-spare", "vm-spare", "small", cores: 4, ramGb: 16, inFlight: 1,
            RemoteServerStatus.Online, _clock.UtcNow);
        await SeedQueuedRequestsAsync(2);

        var provisioner = new FakeProvisioner();
        var scaler = NewScaler(provisioner, new FakeCloudProvisioner(), new FakeSecretStore());

        await scaler.RunCycleAsync(CancellationToken.None);

        Assert.Empty(provisioner.ProvisionedTiers);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _conn.Dispose();
    }
}
