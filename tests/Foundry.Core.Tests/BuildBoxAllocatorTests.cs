using Foundry.Core.Services.Build.Cloud;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.Core.Tests;

/// <summary>
/// The stock-and-budget-aware tier ALLOCATION layer (<see cref="HyperstackBuildBoxAllocator"/>). Verifies it
/// picks the first in-stock, in-budget candidate; skips out-of-stock and over-budget candidates; falls through
/// a create-time stock race; returns Exhausted (throwing nothing) when the whole chain is unavailable; and that
/// the per-GPU-per-hour cost maths is correct. Uses a fake provisioner (no HTTP) + the config fallback prices.
/// </summary>
public class BuildBoxAllocatorTests
{
    private const string AgentId = "forge-agent-1";

    /// <summary>A programmable fake provisioner: per-flavour stock + a per-flavour provisioning behaviour.</summary>
    private sealed class FakeProvisioner : ICloudProvisioner
    {
        public Dictionary<string, FlavorAvailability> Stock { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>flavor → how a provision attempt behaves: null = succeed; non-null = throw with this message.</summary>
        public Dictionary<string, string?> ProvisionFailure { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Provisioned { get; } = [];
        public List<string> StockChecks { get; } = [];

        public Task<FlavorAvailability> GetFlavorAvailabilityAsync(string flavorName, string? region, CancellationToken ct)
        {
            StockChecks.Add(flavorName);
            return Task.FromResult(Stock.TryGetValue(flavorName, out var a) ? a : FlavorAvailability.Unknown);
        }

        public Task<CloudBoxResult> ProvisionAsync(
            CloudBoxSpec spec, string? userData, IReadOnlyList<string>? labels, CancellationToken ct)
        {
            if (ProvisionFailure.TryGetValue(spec.FlavorName, out var msg) && msg is not null)
            {
                throw new CloudProvisioningException(msg);
            }
            Provisioned.Add(spec.FlavorName);
            return Task.FromResult(new CloudBoxResult($"box-{spec.FlavorName}", "203.0.113.9", CloudBoxStatus.Provisioning, spec.Name));
        }

        public Task<CloudBoxResult?> GetAsync(string boxId, CancellationToken ct) => Task.FromResult<CloudBoxResult?>(null);
        public Task<IReadOnlyList<CloudBoxResult>> ListAsync(string? labelFilter, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<CloudBoxResult>>([]);
        public Task DeleteAsync(string boxId, CancellationToken ct) => Task.CompletedTask;
        public Task UpdateLabelsAsync(string boxId, IReadOnlyList<string> labels, CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<CloudFlavor>> ListFlavorsAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlyList<CloudFlavor>>([]);
    }

    /// <summary>The locked tier chains, mirroring appsettings.json. Enabled stays false (no live HTTP anywhere).</summary>
    private static HyperstackOptions LockedOptions() => new()
    {
        Enabled = false,
        Tiers =
        {
            ["small"] = new HyperstackTier
            {
                Capacity = 2,
                Candidates =
                {
                    new TierCandidate { FlavorName = "n3-RTX-A4000x1", Region = "NORWAY-1", Gpu = "RTX-A4000", GpuCount = 1 },
                    new TierCandidate { FlavorName = "n3-RTX-A6000x1", Region = "CANADA-1", Gpu = "RTX-A6000", GpuCount = 1 },
                },
            },
            ["medium"] = new HyperstackTier
            {
                Capacity = 6,
                Candidates =
                {
                    new TierCandidate { FlavorName = "n3-RTX-A4000x2", Region = "NORWAY-1", Gpu = "RTX-A4000", GpuCount = 2 },
                    new TierCandidate { FlavorName = "n3-RTX-A6000x1", Region = "CANADA-1", Gpu = "RTX-A6000", GpuCount = 1 },
                },
            },
            ["large"] = new HyperstackTier
            {
                Capacity = 12,
                Candidates =
                {
                    new TierCandidate { FlavorName = "n3-RTX-A6000x2", Region = "CANADA-1", Gpu = "RTX-A6000", GpuCount = 2 },
                    new TierCandidate { FlavorName = "n3-RTX-A6000x1", Region = "CANADA-1", Gpu = "RTX-A6000", GpuCount = 1 },
                    new TierCandidate { FlavorName = "n3-RTX-A4000x4", Region = "NORWAY-1", Gpu = "RTX-A4000", GpuCount = 4 },
                },
            },
        },
    };

    private static (HyperstackBuildBoxAllocator allocator, FakeProvisioner provisioner) Build(HyperstackOptions opts, FakeProvisioner provisioner)
    {
        var monitor = new StaticOptionsMonitor<HyperstackOptions>(opts);
        // Provider disabled ⇒ the price book uses the configured FallbackGpuPrices (no HTTP), so cost maths works.
        var priceBook = new HyperstackGpuPriceBook(
            new ThrowingHttpClientFactory(), monitor, TimeProvider.System, NullLogger<HyperstackGpuPriceBook>.Instance);
        var allocator = new HyperstackBuildBoxAllocator(
            provisioner, priceBook, monitor, TimeProvider.System, NullLogger<HyperstackBuildBoxAllocator>.Instance);
        return (allocator, provisioner);
    }

    /// <summary>Asserts the price book never touches the network while the provider is disabled.</summary>
    private sealed class ThrowingHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
            => throw new InvalidOperationException("No HTTP must happen while Hyperstack is disabled.");
    }

    [Fact]
    public async Task Picks_First_InStock_InBudget_Candidate()
    {
        var prov = new FakeProvisioner();
        prov.Stock["n3-RTX-A4000x1"] = FlavorAvailability.InStock;
        var (allocator, _) = Build(LockedOptions(), prov);

        var result = await allocator.AllocateAsync("small", BuildJobClass.Paid, AgentId, "#cloud-config\n", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("n3-RTX-A4000x1", result.Candidate!.FlavorName);
        Assert.Equal(0.15m, result.HourlyCost);
        Assert.Single(prov.Provisioned);
        Assert.Equal("n3-RTX-A4000x1", prov.Provisioned[0]);
    }

    [Fact]
    public async Task Skips_OutOfStock_Primary_FallsTo_Next()
    {
        var prov = new FakeProvisioner();
        prov.Stock["n3-RTX-A4000x1"] = FlavorAvailability.OutOfStock;
        prov.Stock["n3-RTX-A6000x1"] = FlavorAvailability.InStock;
        var (allocator, _) = Build(LockedOptions(), prov);

        var result = await allocator.AllocateAsync("small", BuildJobClass.Paid, AgentId, null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("n3-RTX-A6000x1", result.Candidate!.FlavorName);
        Assert.Equal(0.50m, result.HourlyCost);
        // The primary was recorded as skipped out-of-stock and never provisioned.
        Assert.Contains(result.CandidateOutcomes, o => o.FlavorName == "n3-RTX-A4000x1" && o.Reason == AllocationSkipReason.OutOfStock);
        Assert.DoesNotContain("n3-RTX-A4000x1", prov.Provisioned);
    }

    [Fact]
    public async Task A6000x2_Excluded_For_Testing_But_Allowed_For_Paid()
    {
        // Testing (≤$0.50): A6000x2 ($1.00) over budget → falls to A6000x1 ($0.50, at cap) which is in stock.
        var provTesting = new FakeProvisioner();
        provTesting.Stock["n3-RTX-A6000x2"] = FlavorAvailability.InStock;
        provTesting.Stock["n3-RTX-A6000x1"] = FlavorAvailability.InStock;
        var (allocTesting, _) = Build(LockedOptions(), provTesting);

        var testing = await allocTesting.AllocateAsync("large", BuildJobClass.Testing, AgentId, null, CancellationToken.None);
        Assert.True(testing.Succeeded);
        Assert.Equal("n3-RTX-A6000x1", testing.Candidate!.FlavorName);
        Assert.Equal(0.50m, testing.HourlyCost);
        Assert.Contains(testing.CandidateOutcomes, o => o.FlavorName == "n3-RTX-A6000x2" && o.Reason == AllocationSkipReason.OverBudget);

        // Paid (≤$2.00): A6000x2 ($1.00) is in budget and in stock → chosen.
        var provPaid = new FakeProvisioner();
        provPaid.Stock["n3-RTX-A6000x2"] = FlavorAvailability.InStock;
        var (allocPaid, _) = Build(LockedOptions(), provPaid);

        var paid = await allocPaid.AllocateAsync("large", BuildJobClass.Paid, AgentId, null, CancellationToken.None);
        Assert.True(paid.Succeeded);
        Assert.Equal("n3-RTX-A6000x2", paid.Candidate!.FlavorName);
        Assert.Equal(1.00m, paid.HourlyCost);
    }

    [Fact]
    public async Task CreateTime_StockRace_On_First_FallsThrough_To_Second()
    {
        var prov = new FakeProvisioner();
        prov.Stock["n3-RTX-A4000x1"] = FlavorAvailability.InStock; // stock said yes...
        prov.ProvisionFailure["n3-RTX-A4000x1"] = "out of stock for this flavor"; // ...but the create lost the race
        prov.Stock["n3-RTX-A6000x1"] = FlavorAvailability.InStock;
        var (allocator, _) = Build(LockedOptions(), prov);

        var result = await allocator.AllocateAsync("small", BuildJobClass.Paid, AgentId, null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("n3-RTX-A6000x1", result.Candidate!.FlavorName);
        Assert.Contains(result.CandidateOutcomes, o => o.FlavorName == "n3-RTX-A4000x1" && o.Reason == AllocationSkipReason.StockRaceOnCreate);
        Assert.Equal(["n3-RTX-A6000x1"], prov.Provisioned);
    }

    [Fact]
    public async Task Whole_Chain_Exhausted_Returns_Exhausted_Throws_Nothing()
    {
        var prov = new FakeProvisioner();
        prov.Stock["n3-RTX-A4000x1"] = FlavorAvailability.OutOfStock;
        prov.Stock["n3-RTX-A6000x1"] = FlavorAvailability.OutOfStock;
        var (allocator, _) = Build(LockedOptions(), prov);

        var result = await allocator.AllocateAsync("small", BuildJobClass.Paid, AgentId, null, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(AllocationOutcome.Exhausted, result.Outcome);
        Assert.Empty(prov.Provisioned);
        Assert.Equal(2, result.CandidateOutcomes.Count);
        Assert.All(result.CandidateOutcomes, o => Assert.Equal(AllocationSkipReason.OutOfStock, o.Reason));
    }

    [Theory]
    [InlineData("large", "n3-RTX-A6000x2", 1.00)] // A6000 x2 = 2 × $0.50
    [InlineData("small", "n3-RTX-A4000x1", 0.15)] // A4000 x1 = 1 × $0.15
    public async Task Cost_Maths_Is_PerGpu_TimesCount(string tier, string expectedFlavor, double expectedCost)
    {
        var prov = new FakeProvisioner();
        prov.Stock[expectedFlavor] = FlavorAvailability.InStock;
        var (allocator, _) = Build(LockedOptions(), prov);

        var result = await allocator.AllocateAsync(tier, BuildJobClass.Paid, AgentId, null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(expectedFlavor, result.Candidate!.FlavorName);
        Assert.Equal((decimal)expectedCost, result.HourlyCost);
    }
}
