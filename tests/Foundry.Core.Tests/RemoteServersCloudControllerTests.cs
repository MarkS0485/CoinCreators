using Foundry.Core.Areas.Admin.Controllers;
using Foundry.Core.Areas.Admin.Models;
using Foundry.Core.Data;
using Foundry.Core.Models.Build;
using Foundry.Core.Services.Build;
using Foundry.Core.Services.Build.Cloud;
using Foundry.Core.Services.Forge;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Tests;

/// <summary>
/// Admin cloud-provisioning UI on <see cref="RemoteServersController"/>: the ProvisionCloud picker degrades to a
/// "not configured" panel while the farm is off, ProvisionCloud(POST) refuses a non-configured / unknown tier
/// without throwing, and CancelCloud guards non-cloud rows. The controller never 500s when the farm is disabled.
/// </summary>
public sealed class RemoteServersCloudControllerTests : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly ServiceProvider _provider;

    public RemoteServersCloudControllerTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:");
        _conn.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_conn));
        services.AddScoped<ICostLedger, CostLedger>();
        services.Configure<SlackOptions>(_ => { });
        services.Configure<NotificationOptions>(o => o.Mode = NotificationMode.Firehose);
        services.AddSingleton<NotificationDispatcher>();
        services.AddScoped<RemoteServerService>();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    // ---- stubs ----

    private sealed class StubForgeAgents : IForgeAgentRegistry
    {
        public IReadOnlyList<ForgeAgentSnapshot> Snapshot() => [];
        public IReadOnlyCollection<string> ConnectedAgentIds => [];
    }

    private sealed class StubCloudProvisioner : ICloudProvisioner
    {
        public DeleteOutcome DeleteResult { get; set; } = DeleteOutcome.Deleted;
        public bool DeleteCalled { get; private set; }

        public Task<CloudBoxResult> ProvisionAsync(CloudBoxSpec spec, string? userData, IReadOnlyList<string>? labels, CancellationToken ct)
            => throw new CloudProvisioningException("disabled");
        public Task<CloudBoxResult?> GetAsync(string boxId, CancellationToken ct) => Task.FromResult<CloudBoxResult?>(null);
        public Task<IReadOnlyList<CloudBoxResult>> ListAsync(string? labelFilter, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<CloudBoxResult>>([]);
        public Task<DeleteOutcome> DeleteAsync(string boxId, CancellationToken ct)
        {
            DeleteCalled = true;
            return Task.FromResult(DeleteResult);
        }
        public Task<bool> AddSshIngressRuleAsync(string boxId, string cidr, CancellationToken ct) => Task.FromResult(false);
        public Task UpdateLabelsAsync(string boxId, IReadOnlyList<string> labels, CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<CloudFlavor>> ListFlavorsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<CloudFlavor>>([]);
        public Task<FlavorAvailability> GetFlavorAvailabilityAsync(string flavorName, string? region, CancellationToken ct)
            => Task.FromResult(FlavorAvailability.Unknown);
    }

    private sealed class StubBuildBoxProvisioner : IBuildBoxProvisioner
    {
        public bool Called { get; private set; }
        public Task<ProvisionOutcome> ProvisionForTierAsync(string tier, BuildJobClass jobClass, CancellationToken ct)
        {
            Called = true;
            return Task.FromResult(ProvisionOutcome.NoCapacity([]));
        }
    }

    private sealed class StubPriceBook : IFlavorPriceBook
    {
        public Task<decimal> PricePerGpuHourAsync(string gpu, CancellationToken ct) => Task.FromResult(0.15m);
        public Task<decimal> HourlyCostAsync(TierCandidate candidate, CancellationToken ct) => Task.FromResult(0.15m);
    }

    private static IOptionsMonitor<HyperstackOptions> Options(HyperstackOptions o) => new StaticOptionsMonitor(o);

    private sealed class StaticOptionsMonitor(HyperstackOptions value) : IOptionsMonitor<HyperstackOptions>
    {
        public HyperstackOptions CurrentValue { get; } = value;
        public HyperstackOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<HyperstackOptions, string?> listener) => null;
    }

    private RemoteServersController NewController(
        HyperstackOptions opts,
        StubCloudProvisioner? cloud = null,
        StubBuildBoxProvisioner? boxProvisioner = null,
        RemoteServerService? servers = null)
    {
        var controller = new RemoteServersController(
            servers ?? _provider.CreateScope().ServiceProvider.GetRequiredService<RemoteServerService>(),
            new StubForgeAgents(),
            cloud ?? new StubCloudProvisioner(),
            boxProvisioner ?? new StubBuildBoxProvisioner(),
            new StubPriceBook(),
            Options(opts),
            new TestSecretResolver(),
            NullLogger<RemoteServersController>.Instance);

        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        controller.TempData = new TempDataDictionary(controller.HttpContext, new NoOpTempDataProvider());
        return controller;
    }

    private sealed class NoOpTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object?> LoadTempData(HttpContext context) => new Dictionary<string, object?>();
        public void SaveTempData(HttpContext context, IDictionary<string, object?> values) { }
    }

    private static HyperstackOptions Disabled() => new() { Enabled = false };

    private static HyperstackOptions Enabled()
    {
        // Fully "configured" so MissingCloudConfig() returns empty when Hyperstack is on. (Whether the controller's
        // CloudFarmEnabled is true also depends on FORGE_LIB being compiled into the main assembly.)
        var o = new HyperstackOptions
        {
            Enabled = true,
            PortalWssUrl = "wss://portal.example/forge",
            PortalPublicBaseUrl = "https://portal.example",
        };
        o.Tiers["small"] = new HyperstackTier
        {
            Capacity = 2,
            Candidates = [new TierCandidate { FlavorName = "n3-RTX-A4000x1", Region = "NORWAY-1", Gpu = "RTX-A4000", GpuCount = 1, Cores = 4, RamGb = 16 }],
        };
        return o;
    }

    // ---- ProvisionCloud (GET): not-configured panel when disabled ----

    [Fact]
    public async Task ProvisionCloud_get_renders_not_configured_panel_when_disabled()
    {
        var controller = NewController(Disabled());

        var result = Assert.IsType<ViewResult>(await controller.ProvisionCloud(CancellationToken.None));
        var vm = Assert.IsType<ProvisionCloudViewModel>(result.Model);

        Assert.False(vm.Configured);
        Assert.NotEmpty(vm.MissingItems);
        Assert.Empty(vm.Tiers);
    }

    // ---- ProvisionCloud (POST): refuses when disabled, never throws / never calls the provisioner ----

    [Fact]
    public async Task ProvisionCloud_post_when_disabled_redirects_with_error_and_does_not_provision()
    {
        var boxProvisioner = new StubBuildBoxProvisioner();
        var controller = NewController(Disabled(), boxProvisioner: boxProvisioner);

        var result = await controller.ProvisionCloud(new ProvisionCloudViewModel { Tier = "small" }, CancellationToken.None);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(RemoteServersController.Index), redirect.ActionName);
        Assert.False(boxProvisioner.Called); // gated out before reaching the provisioner
        Assert.NotNull(controller.TempData["Error"]);
    }

    // ---- CancelCloud: guards a non-cloud row (no CloudBoxId) ----

    [Fact]
    public async Task CancelCloud_guards_non_cloud_row()
    {
        // Seed a plain remote row (no CloudBoxId).
        int id;
        using (var scope = _provider.CreateScope())
        {
            var svc = scope.ServiceProvider.GetRequiredService<RemoteServerService>();
            var row = await svc.CreateRemoteAsync("plain-box", null, "1.2.3.4", 8, 32, "Build", "*", true);
            id = row.Id;
        }

        var cloud = new StubCloudProvisioner();
        using var ctlScope = _provider.CreateScope();
        var controller = NewController(
            Enabled(), cloud: cloud,
            servers: ctlScope.ServiceProvider.GetRequiredService<RemoteServerService>());

        var result = await controller.CancelCloud(id, CancellationToken.None);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(RemoteServersController.Index), redirect.ActionName);
        Assert.False(cloud.DeleteCalled); // never asked the provider to delete a non-cloud row
        Assert.NotNull(controller.TempData["Error"]);
    }

    // ---- CancelCloud: a cloud row routes the delete to the provider and finalises the row ----

    [Fact]
    public async Task CancelCloud_on_cloud_row_deletes_at_provider_and_finalises_row()
    {
        int id;
        using (var scope = _provider.CreateScope())
        {
            var svc = scope.ServiceProvider.GetRequiredService<RemoteServerService>();
            var row = await svc.UpsertCloudBoxAsync(
                agentId: "forge-small-abc123", cloudBoxId: "vm-999", tier: "small",
                cores: 4, ramGb: 16, provisionedUtc: DateTime.UtcNow);
            id = row.Id;
        }

        var cloud = new StubCloudProvisioner { DeleteResult = DeleteOutcome.Deleted };
        using var ctlScope = _provider.CreateScope();
        var controller = NewController(
            Enabled(), cloud: cloud,
            servers: ctlScope.ServiceProvider.GetRequiredService<RemoteServerService>());

        var result = await controller.CancelCloud(id, CancellationToken.None);

        Assert.IsType<RedirectToActionResult>(result);
        Assert.True(cloud.DeleteCalled);
        Assert.NotNull(controller.TempData["Message"]);

        // The row is now disabled + offline (terminated).
        using var verify = _provider.CreateScope();
        var after = await verify.ServiceProvider.GetRequiredService<RemoteServerService>().GetAsync(id);
        Assert.NotNull(after);
        Assert.False(after!.Enabled);
        Assert.Equal(RemoteServerStatus.Offline, after.Status);
    }

    // ---- CancelCloud: a still-provisioning box (NotYetDeletable) warns and does NOT finalise ----

    [Fact]
    public async Task CancelCloud_when_not_yet_deletable_warns_and_leaves_row()
    {
        int id;
        using (var scope = _provider.CreateScope())
        {
            var svc = scope.ServiceProvider.GetRequiredService<RemoteServerService>();
            var row = await svc.UpsertCloudBoxAsync(
                agentId: "forge-small-def456", cloudBoxId: "vm-777", tier: "small",
                cores: 4, ramGb: 16, provisionedUtc: DateTime.UtcNow);
            id = row.Id;
        }

        var cloud = new StubCloudProvisioner { DeleteResult = DeleteOutcome.NotYetDeletable };
        using var ctlScope = _provider.CreateScope();
        var controller = NewController(
            Enabled(), cloud: cloud,
            servers: ctlScope.ServiceProvider.GetRequiredService<RemoteServerService>());

        await controller.CancelCloud(id, CancellationToken.None);

        Assert.True(cloud.DeleteCalled);
        Assert.NotNull(controller.TempData["Error"]); // "try again shortly"

        // The row remains live (still Enabled  -  the box is still being created).
        using var verify = _provider.CreateScope();
        var after = await verify.ServiceProvider.GetRequiredService<RemoteServerService>().GetAsync(id);
        Assert.NotNull(after);
        Assert.True(after!.Enabled);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _conn.Dispose();
    }
}
