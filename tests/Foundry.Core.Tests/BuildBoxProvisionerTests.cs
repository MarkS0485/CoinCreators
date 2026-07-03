using Foundry.Core.Data;
using Foundry.Core.Models.Build;
using Foundry.Core.Services.Build;
using Foundry.Core.Services.Build.Cloud;
using Foundry.Core.Services.Forge;
using Foundry.Core.Services.Settings;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>
/// The provision-orchestration glue (<see cref="BuildBoxProvisioner"/>). Verifies the happy path (secret
/// registered + RemoteServer row recorded with CloudBoxId/Tier + Provisioned outcome) and the exhausted path
/// (secret invalidated, NO row, NoCapacity outcome, nothing thrown). A fake allocator stands in for the
/// stock/budget walk; a deterministic id/secret factory makes the assertions exact.
/// </summary>
public class BuildBoxProvisionerTests : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly ServiceProvider _provider;
    private readonly SettingsSecretProtector _protector;

    public BuildBoxProvisionerTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:");
        _conn.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_conn));
        services.AddScoped<ICostLedger, CostLedger>();
        services.Configure<Foundry.Core.Services.Slack.SlackOptions>(_ => { });
        services.AddSingleton<Foundry.Core.Services.Notifications.NotificationDispatcher>();
        services.AddScoped<RemoteServerService>();
        _provider = services.BuildServiceProvider();

        using (var scope = _provider.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
        }

        _protector = new SettingsSecretProtector(DataProtectionProvider.Create("Foundry.Core.Tests"));
    }

    /// <summary>A deterministic identity factory: a fixed agent id + a fixed 32-byte secret.</summary>
    private sealed class FixedIdentity(string agentId) : IAgentIdentityFactory
    {
        public string NewAgentId(string tier) => agentId;
        public byte[] NewSecret() => Enumerable.Repeat((byte)0x42, 32).ToArray();
    }

    /// <summary>A fake allocator that returns a fixed pre-built result.</summary>
    private sealed class FakeAllocator(AllocationResult result) : IBuildBoxAllocator
    {
        public string? LastUserData { get; private set; }
        public string? LastAgentId { get; private set; }

        public Task<AllocationResult> AllocateAsync(
            string tier, BuildJobClass jobClass, string agentId, string? userData, CancellationToken ct)
        {
            LastUserData = userData;
            LastAgentId = agentId;
            return Task.FromResult(result);
        }
    }

    /// <summary>A fake signer that records the names/base it was asked to mint and returns fixed tokens.</summary>
    private sealed class FakeSigner : IArtifactUrlSigner
    {
        public List<(string Name, string Base)> Minted { get; } = [];
        public bool ReturnNull { get; init; }

        public SignedArtifact? Mint(string name, string publicBaseUrl)
        {
            Minted.Add((name, publicBaseUrl));
            if (ReturnNull)
            {
                return null;
            }
            return new SignedArtifact(
                $"{publicBaseUrl.TrimEnd('/')}/forge/artifacts/{name}",
                $"tok-{name}",
                DateTimeOffset.UtcNow.AddMinutes(15));
        }

        public ArtifactTokenError Validate(string name, string? token) => ArtifactTokenError.None;
    }

    private CloudAgentSecretStore NewSecretStore()
        => new(_provider.GetRequiredService<IServiceScopeFactory>(), _protector, NullLogger<CloudAgentSecretStore>.Instance);

    /// <summary>A BaseTreeProvider over a small in-memory BaseTrees set (two repo bases + one repo-less base).</summary>
    private static BaseTreeProvider NewBaseTrees()
    {
        var opts = new BuildEngineOptions();
        opts.BaseTrees["Bitcoin"] = new BaseTreeOptions
        {
            Path = "App_Data/_bases/bitcoin", Repo = "https://github.com/bitcoin/bitcoin.git", Tag = "v29.1", Commit = "abc123",
        };
        opts.BaseTrees["Litecoin"] = new BaseTreeOptions
        {
            Path = "App_Data/_bases/litecoin", Repo = "https://github.com/litecoin-project/litecoin.git", Tag = "v0.21.5.5",
        };
        // No Repo => excluded from the manifest.
        opts.BaseTrees["LocalOnly"] = new BaseTreeOptions { Path = "App_Data/_bases/local" };
        return new BaseTreeProvider(
            new StaticOptionsMonitor<BuildEngineOptions>(opts), TestNotifications.Dispatcher(), NullLogger<BaseTreeProvider>.Instance);
    }

    /// <summary>A balance guard with a fixed allow/block decision (default: always allow, like the off-by-default guard).</summary>
    private sealed class FakeBalance(bool allowed = true) : IHyperstackBalance
    {
        public Task<decimal?> GetBalanceAsync(CancellationToken ct = default) => Task.FromResult<decimal?>(null);
        public Task<bool> ProvisioningAllowedAsync(CancellationToken ct = default) => Task.FromResult(allowed);
    }

    private BuildBoxProvisioner NewProvisioner(
        IBuildBoxAllocator allocator, ICloudAgentSecretStore store, string agentId, IArtifactUrlSigner signer,
        IHyperstackBalance? balance = null)
        => new(
            allocator,
            store,
            new FixedIdentity(agentId),
            new CloudInitBuilder(),
            signer,
            NewBaseTrees(),
            _provider.GetRequiredService<IServiceScopeFactory>(),
            balance ?? new FakeBalance(),
            new StaticOptionsMonitor<HyperstackOptions>(new HyperstackOptions
            {
                Enabled = false,
                PortalWssUrl = "wss://portal.example/forge/agent",
                PortalPublicBaseUrl = "https://portal.example",
                BaseBundleName = "base-bundle/all",
            }),
            TimeProvider.System,
            NullLogger<BuildBoxProvisioner>.Instance);

    private async Task<RemoteServer?> FindRow(string agentId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.RemoteServers.AsNoTracking().FirstOrDefaultAsync(s => s.AgentId == agentId);
    }

    [Fact]
    public async Task HappyPath_Registers_Secret_And_Records_RemoteServer_Row()
    {
        const string agentId = "forge-small-aaaa1111";
        var candidate = new TierCandidate
        {
            FlavorName = "n3-RTX-A4000x1", Region = "NORWAY-1", Gpu = "RTX-A4000", GpuCount = 1, Cores = 4, RamGb = 16,
        };
        var box = new CloudBoxResult("vm-100", "203.0.113.5", CloudBoxStatus.Provisioning, agentId);
        var success = AllocationResult.Success(box, candidate, 0.15m, "small", BuildJobClass.Paid, []);

        var allocator = new FakeAllocator(success);
        var store = NewSecretStore();
        var signer = new FakeSigner();
        var provisioner = NewProvisioner(allocator, store, agentId, signer);

        var outcome = await provisioner.ProvisionForTierAsync("small", BuildJobClass.Paid, CancellationToken.None);

        Assert.True(outcome.Succeeded);
        Assert.Equal(ProvisionResult.Provisioned, outcome.Result);
        Assert.Equal(agentId, outcome.AgentId);
        Assert.Equal("vm-100", outcome.Box!.BoxId);
        Assert.Equal(0.15m, outcome.HourlyCost);

        // The secret is registered + resolvable.
        Assert.NotNull(store.TryResolve(agentId));

        // The provisioner requested signed URLs for the agent + base bundle against the portal's public base.
        Assert.Contains(("forge-agent", "https://portal.example"), signer.Minted);
        Assert.Contains(("base-bundle/all", "https://portal.example"), signer.Minted);

        // The allocator was asked to provision a box for this agent id.
        Assert.Equal(agentId, allocator.LastAgentId);

        // The cloud-init carried the secret (base64 of 32 x 0x42) + the minted artifact URLs/tokens.
        Assert.Contains(Convert.ToBase64String(Enumerable.Repeat((byte)0x42, 32).ToArray()), allocator.LastUserData);
        Assert.Contains("https://portal.example/forge/artifacts/forge-agent", allocator.LastUserData);
        Assert.Contains("Authorization: Bearer tok-forge-agent", allocator.LastUserData);

        // Every box gets ALL bases: the cloud-init carries the clone-bases script with a per-base fallback
        // clone for each manifest base (Bitcoin + Litecoin), and excludes the repo-less LocalOnly base.
        Assert.Contains("clone-bases.sh", allocator.LastUserData);
        Assert.Contains("https://github.com/bitcoin/bitcoin.git", allocator.LastUserData);
        Assert.Contains("https://github.com/litecoin-project/litecoin.git", allocator.LastUserData);
        Assert.DoesNotContain("App_Data/_bases/local", allocator.LastUserData);

        // A RemoteServer row was created with the cloud fields.
        var row = await FindRow(agentId);
        Assert.NotNull(row);
        Assert.Equal("vm-100", row!.CloudBoxId);
        Assert.Equal("small", row.Tier);
        Assert.Equal(RemoteServerKind.Remote, row.Kind);
        Assert.Equal(4, row.Cores);
        Assert.Equal(16, row.RamGb);
        Assert.NotNull(row.CloudProvisionedUtc);
    }

    [Fact]
    public async Task ExhaustedPath_Invalidates_Secret_And_Creates_No_Row()
    {
        const string agentId = "forge-small-bbbb2222";
        var exhausted = AllocationResult.Exhausted("small", BuildJobClass.Paid,
        [
            new CandidateOutcome("n3-RTX-A4000x1", "NORWAY-1", 0.15m, AllocationSkipReason.OutOfStock),
        ]);

        var allocator = new FakeAllocator(exhausted);
        var store = NewSecretStore();
        var provisioner = NewProvisioner(allocator, store, agentId, new FakeSigner());

        // Must not throw.
        var outcome = await provisioner.ProvisionForTierAsync("small", BuildJobClass.Paid, CancellationToken.None);

        Assert.False(outcome.Succeeded);
        Assert.Equal(ProvisionResult.NoCapacity, outcome.Result);
        Assert.Null(outcome.Box);
        Assert.Single(outcome.Reasons);

        // The minted secret was invalidated (no orphan)  -  neither cache nor DB knows it.
        Assert.Null(store.TryResolve(agentId));
        Assert.Null(await store.ResolveAsync(agentId, CancellationToken.None));

        // No RemoteServer row was created.
        Assert.Null(await FindRow(agentId));
    }

    [Fact]
    public async Task NoSigningKey_Invalidates_Secret_And_Creates_No_Row_Without_Allocating()
    {
        const string agentId = "forge-small-cccc3333";
        var candidate = new TierCandidate { FlavorName = "n3-RTX-A4000x1", Region = "NORWAY-1", Cores = 4, RamGb = 16 };
        var box = new CloudBoxResult("vm-200", null, CloudBoxStatus.Provisioning, agentId);
        var success = AllocationResult.Success(box, candidate, 0.15m, "small", BuildJobClass.Paid, []);

        var allocator = new FakeAllocator(success);
        var store = NewSecretStore();
        // Signer cannot mint (no key / no public base) => a box that could never boot must NOT be launched.
        var provisioner = NewProvisioner(allocator, store, agentId, new FakeSigner { ReturnNull = true });

        var outcome = await provisioner.ProvisionForTierAsync("small", BuildJobClass.Paid, CancellationToken.None);

        Assert.False(outcome.Succeeded);
        Assert.Equal(ProvisionResult.NoCapacity, outcome.Result);

        // The allocator was never reached  -  nothing was provisioned.
        Assert.Null(allocator.LastAgentId);

        // The minted secret was invalidated and no row was created.
        Assert.Null(store.TryResolve(agentId));
        Assert.Null(await FindRow(agentId));
    }

    public void Dispose()
    {
        _provider.Dispose();
        _conn.Dispose();
    }
}
