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

        /// <summary>flavor -> how a provision attempt behaves: null = succeed; non-null = throw with this message.</summary>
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
        public Task<DeleteOutcome> DeleteAsync(string boxId, CancellationToken ct) => Task.FromResult(DeleteOutcome.Deleted);
        public Task<bool> AddSshIngressRuleAsync(string boxId, string cidr, CancellationToken ct) => Task.FromResult(false);
        public Task UpdateLabelsAsync(string boxId, IReadOnlyList<string> labels, CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<CloudFlavor>> ListFlavorsAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlyList<CloudFlavor>>([]);
    }

    /// <summary>The locked tier chains, mirroring appsettings.json (incl. the always-in-stock CPU-only fallback
    /// tail + the dedicated 'cpu'/testing tier). Enabled stays false (no live HTTP anywhere).</summary>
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
                    new TierCandidate { FlavorName = "n3-RTX-A4000x1", Region = "NORWAY-1", Gpu = "RTX-A4000", GpuCount = 1, Cores = 4, RamGb = 16 },
                    new TierCandidate { FlavorName = "n1-cpu-small", Region = "NORWAY-1", GpuCount = 0, Cores = 4, RamGb = 4, DiskGb = 100 },
                    new TierCandidate { FlavorName = "n3-RTX-A6000x1", Region = "CANADA-1", Gpu = "RTX-A6000", GpuCount = 1, Cores = 28, RamGb = 112 },
                },
            },
            ["medium"] = new HyperstackTier
            {
                Capacity = 6,
                Candidates =
                {
                    new TierCandidate { FlavorName = "n3-RTX-A4000x2", Region = "NORWAY-1", Gpu = "RTX-A4000", GpuCount = 2, Cores = 8, RamGb = 32 },
                    new TierCandidate { FlavorName = "n3-RTX-A6000x1", Region = "CANADA-1", Gpu = "RTX-A6000", GpuCount = 1, Cores = 28, RamGb = 112 },
                    new TierCandidate { FlavorName = "n1-cpu-medium", Region = "NORWAY-1", GpuCount = 0, Cores = 8, RamGb = 8, DiskGb = 100 },
                },
            },
            ["large"] = new HyperstackTier
            {
                Capacity = 12,
                Candidates =
                {
                    new TierCandidate { FlavorName = "n3-RTX-A6000x2", Region = "CANADA-1", Gpu = "RTX-A6000", GpuCount = 2, Cores = 60, RamGb = 240 },
                    new TierCandidate { FlavorName = "n3-RTX-A6000x1", Region = "CANADA-1", Gpu = "RTX-A6000", GpuCount = 1, Cores = 28, RamGb = 112 },
                    new TierCandidate { FlavorName = "n3-RTX-A4000x4", Region = "NORWAY-1", Gpu = "RTX-A4000", GpuCount = 4, Cores = 16, RamGb = 64 },
                    new TierCandidate { FlavorName = "n1-cpu-xlarge", Region = "CANADA-1", GpuCount = 0, Cores = 16, RamGb = 32, DiskGb = 100 },
                },
            },
            ["cpu"] = new HyperstackTier
            {
                Capacity = 2,
                Candidates =
                {
                    new TierCandidate { FlavorName = "n3-RTX-A6000x1-spot", Region = "CANADA-1", Gpu = "RTX-A6000-spot", GpuCount = 1, Cores = 28, RamGb = 112 },
                    new TierCandidate { FlavorName = "n3-RTX-A4000x1", Region = "NORWAY-1", Gpu = "RTX-A4000", GpuCount = 1, Cores = 4, RamGb = 16 },
                    new TierCandidate { FlavorName = "n1-cpu-small", Region = "NORWAY-1", GpuCount = 0, Cores = 4, RamGb = 4, DiskGb = 100 },
                    new TierCandidate { FlavorName = "n3-RTX-A6000x1", Region = "CANADA-1", Gpu = "RTX-A6000", GpuCount = 1, Cores = 28, RamGb = 112 },
                },
            },
        },
    };

    private static (HyperstackBuildBoxAllocator allocator, FakeProvisioner provisioner) Build(HyperstackOptions opts, FakeProvisioner provisioner)
    {
        var monitor = new StaticOptionsMonitor<HyperstackOptions>(opts);
        // Provider disabled => the price book uses the configured FallbackGpuPrices (no HTTP), so cost maths works.
        var priceBook = new HyperstackGpuPriceBook(
            new ThrowingHttpClientFactory(), monitor, new TestSecretResolver(), TimeProvider.System, NullLogger<HyperstackGpuPriceBook>.Instance);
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
        prov.Stock["n1-cpu-small"] = FlavorAvailability.OutOfStock; // force past the CPU-only tail to the GPU fallback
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
        // Testing (<=$0.50): A6000x2 ($1.00) over budget -> falls to A6000x1 ($0.50, at cap) which is in stock.
        var provTesting = new FakeProvisioner();
        provTesting.Stock["n3-RTX-A6000x2"] = FlavorAvailability.InStock;
        provTesting.Stock["n3-RTX-A6000x1"] = FlavorAvailability.InStock;
        var (allocTesting, _) = Build(LockedOptions(), provTesting);

        var testing = await allocTesting.AllocateAsync("large", BuildJobClass.Testing, AgentId, null, CancellationToken.None);
        Assert.True(testing.Succeeded);
        Assert.Equal("n3-RTX-A6000x1", testing.Candidate!.FlavorName);
        Assert.Equal(0.50m, testing.HourlyCost);
        Assert.Contains(testing.CandidateOutcomes, o => o.FlavorName == "n3-RTX-A6000x2" && o.Reason == AllocationSkipReason.OverBudget);

        // Paid (<=$2.00): A6000x2 ($1.00) is in budget and in stock -> chosen.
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
        prov.Stock["n1-cpu-small"] = FlavorAvailability.OutOfStock; // skip the CPU-only tail to reach the GPU fallback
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
        // Force the whole small chain  -  incl. the normally-always-in-stock CPU-only tail  -  out of stock.
        var prov = new FakeProvisioner();
        prov.Stock["n3-RTX-A4000x1"] = FlavorAvailability.OutOfStock;
        prov.Stock["n1-cpu-small"] = FlavorAvailability.OutOfStock;
        prov.Stock["n3-RTX-A6000x1"] = FlavorAvailability.OutOfStock;
        var (allocator, _) = Build(LockedOptions(), prov);

        var result = await allocator.AllocateAsync("small", BuildJobClass.Paid, AgentId, null, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(AllocationOutcome.Exhausted, result.Outcome);
        Assert.Empty(prov.Provisioned);
        Assert.Equal(3, result.CandidateOutcomes.Count);
        Assert.All(result.CandidateOutcomes, o => Assert.Equal(AllocationSkipReason.OutOfStock, o.Reason));
    }

    [Theory]
    [InlineData("large", "n3-RTX-A6000x2", 1.00)] // A6000 x2 = 2 x $0.50
    [InlineData("small", "n3-RTX-A4000x1", 0.15)] // A4000 x1 = 1 x $0.15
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

    /// <summary>Builds a price book over the locked options (provider disabled => uses the config fallback rates).</summary>
    private static IFlavorPriceBook PriceBook(HyperstackOptions opts)
        => new HyperstackGpuPriceBook(
            new ThrowingHttpClientFactory(),
            new StaticOptionsMonitor<HyperstackOptions>(opts),
            new TestSecretResolver(),
            TimeProvider.System,
            NullLogger<HyperstackGpuPriceBook>.Instance);

    [Theory]
    // CPU-only metered cost = Coresx$0.05 + RamGbx$0.025 + DiskGbx$0.000483871.
    [InlineData("n1-cpu-small", 4, 4, 100, 0.348)]
    [InlineData("n1-cpu-medium", 8, 8, 100, 0.648)]
    [InlineData("n1-cpu-xxlarge", 32, 64, 100, 3.248)]
    public async Task CpuOnly_Cost_Maths_Is_Metered(string flavor, int cores, int ramGb, int diskGb, double expected)
    {
        var candidate = new TierCandidate { FlavorName = flavor, Region = "NORWAY-1", GpuCount = 0, Cores = cores, RamGb = ramGb, DiskGb = diskGb };
        Assert.True(candidate.IsCpuOnly);

        var cost = await PriceBook(LockedOptions()).HourlyCostAsync(candidate, CancellationToken.None);

        Assert.Equal((decimal)expected, cost, precision: 3);
    }

    [Theory]
    // GPU cost is unchanged: per-GPU price x count.
    [InlineData("RTX-A6000", 2, 1.00)]
    [InlineData("RTX-A4000", 1, 0.15)]
    public async Task Gpu_Cost_Maths_Unchanged(string gpu, int count, double expected)
    {
        var candidate = new TierCandidate { FlavorName = $"flavor-{gpu}x{count}", Region = "X", Gpu = gpu, GpuCount = count, Cores = 99, RamGb = 99, DiskGb = 99 };
        Assert.False(candidate.IsCpuOnly);

        var cost = await PriceBook(LockedOptions()).HourlyCostAsync(candidate, CancellationToken.None);

        Assert.Equal((decimal)expected, cost);
    }

    [Fact]
    public async Task Testing_Cap_Allows_CpuSmall_But_Excludes_CpuMedium()
    {
        // Testing (<= $0.50): on the 'cpu' tier, spot + GPU primary out of stock -> n1-cpu-small ($0.348) is in budget + always in stock.
        var prov = new FakeProvisioner();
        prov.Stock["n3-RTX-A6000x1-spot"] = FlavorAvailability.OutOfStock;
        prov.Stock["n3-RTX-A4000x1"] = FlavorAvailability.OutOfStock;
        prov.Stock["n1-cpu-small"] = FlavorAvailability.InStock;
        var (allocator, _) = Build(LockedOptions(), prov);

        var small = await allocator.AllocateAsync("cpu", BuildJobClass.Testing, AgentId, null, CancellationToken.None);
        Assert.True(small.Succeeded);
        Assert.Equal("n1-cpu-small", small.Candidate!.FlavorName);
        Assert.Equal(0.348m, small.HourlyCost, precision: 3);

        // Testing on 'medium': n1-cpu-medium ($0.648) exceeds the $0.50 cap -> excluded. With both GPU entries
        // out of stock the chain exhausts (never the over-budget CPU box).
        var provMed = new FakeProvisioner();
        provMed.Stock["n3-RTX-A4000x2"] = FlavorAvailability.OutOfStock;
        provMed.Stock["n3-RTX-A6000x1"] = FlavorAvailability.OutOfStock;
        provMed.Stock["n1-cpu-medium"] = FlavorAvailability.InStock;
        var (allocMed, _) = Build(LockedOptions(), provMed);

        var med = await allocMed.AllocateAsync("medium", BuildJobClass.Testing, AgentId, null, CancellationToken.None);
        Assert.False(med.Succeeded);
        Assert.Equal(AllocationOutcome.Exhausted, med.Outcome);
        Assert.Contains(med.CandidateOutcomes, o => o.FlavorName == "n1-cpu-medium" && o.Reason == AllocationSkipReason.OverBudget);
    }

    [Fact]
    public async Task Paid_Cap_Allows_CpuMedium_But_Excludes_CpuXxlarge()
    {
        // Paid (<= $2.00): n1-cpu-medium ($0.648) is the always-in-stock tail and is in budget -> chosen when GPUs are gone.
        var prov = new FakeProvisioner();
        prov.Stock["n3-RTX-A4000x2"] = FlavorAvailability.OutOfStock;
        prov.Stock["n3-RTX-A6000x1"] = FlavorAvailability.OutOfStock;
        prov.Stock["n1-cpu-medium"] = FlavorAvailability.InStock;
        var (allocator, _) = Build(LockedOptions(), prov);

        var paid = await allocator.AllocateAsync("medium", BuildJobClass.Paid, AgentId, null, CancellationToken.None);
        Assert.True(paid.Succeeded);
        Assert.Equal("n1-cpu-medium", paid.Candidate!.FlavorName);
        Assert.Equal(0.648m, paid.HourlyCost, precision: 3);

        // n1-cpu-xxlarge ($3.248) exceeds even the $2.00 paid cap  -  verified directly against the price book.
        var xxl = new TierCandidate { FlavorName = "n1-cpu-xxlarge", Region = "CANADA-1", GpuCount = 0, Cores = 32, RamGb = 64, DiskGb = 100 };
        var xxlCost = await PriceBook(LockedOptions()).HourlyCostAsync(xxl, CancellationToken.None);
        Assert.True(xxlCost > LockedOptions().BudgetCapsPerHour.Paid, $"expected {xxlCost} > $2.00 cap");
    }

    [Fact]
    public async Task FallsThrough_GpuOutOfStock_To_CpuOnly_Tail_And_Succeeds()
    {
        // Every GPU flavour out of stock; the CPU-only tail is the always-in-stock backstop.
        var prov = new FakeProvisioner();
        prov.Stock["n3-RTX-A4000x1"] = FlavorAvailability.OutOfStock;
        prov.Stock["n3-RTX-A6000x1"] = FlavorAvailability.OutOfStock;
        prov.Stock["n1-cpu-small"] = FlavorAvailability.InStock; // CPU-only: reliably in stock
        var (allocator, _) = Build(LockedOptions(), prov);

        var result = await allocator.AllocateAsync("small", BuildJobClass.Paid, AgentId, null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("n1-cpu-small", result.Candidate!.FlavorName);
        Assert.True(result.Candidate.IsCpuOnly);
        Assert.Equal(0.348m, result.HourlyCost, precision: 3);
        // The CPU-only candidate still went through the normal stock check (not hardcoded in-stock).
        Assert.Contains("n1-cpu-small", prov.StockChecks);
        Assert.Equal(["n1-cpu-small"], prov.Provisioned);
    }

    // ---- P10: spot (reclaimable) environments ----

    [Theory]
    // IsSpot is inferred from the flavour name ending in -spot OR the gpu name containing "spot" (case-insensitive).
    [InlineData("n3-RTX-A6000x1-spot", "RTX-A6000", true)]
    [InlineData("n3-RTX-A6000x1", "RTX-A6000-spot", true)]
    [InlineData("n3-RTX-A6000X1-SPOT", "RTX-A6000", true)]
    [InlineData("n3-RTX-A6000x1", "RTX-A6000", false)]
    [InlineData("n1-cpu-small", "", false)]
    public void IsSpot_Inferred_From_Flavor_Or_Gpu(string flavor, string gpu, bool expected)
    {
        var candidate = new TierCandidate { FlavorName = flavor, Gpu = gpu, GpuCount = 1, Region = "CANADA-1" };
        Assert.Equal(expected, candidate.IsSpot);
    }

    [Fact]
    public async Task Spot_A6000_Priced_At_040_PerGpu()
    {
        // The spot flavour prices at $0.40/GPU/hr via its gpu name (per-GPU model), straight off the fallback map.
        var candidate = new TierCandidate { FlavorName = "n3-RTX-A6000x1-spot", Region = "CANADA-1", Gpu = "RTX-A6000-spot", GpuCount = 1, Cores = 28, RamGb = 112 };
        Assert.True(candidate.IsSpot);
        Assert.False(candidate.IsCpuOnly);

        var cost = await PriceBook(LockedOptions()).HourlyCostAsync(candidate, CancellationToken.None);

        Assert.Equal(0.40m, cost);
    }

    [Fact]
    public async Task Testing_Uses_Spot_As_Cheapest_Primary()
    {
        // Testing is interruption-tolerant => spot is allowed AND is the cheapest primary of the 'cpu' chain.
        var prov = new FakeProvisioner();
        prov.Stock["n3-RTX-A6000x1-spot"] = FlavorAvailability.InStock;
        var (allocator, _) = Build(LockedOptions(), prov);

        var result = await allocator.AllocateAsync("cpu", BuildJobClass.Testing, AgentId, null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("n3-RTX-A6000x1-spot", result.Candidate!.FlavorName);
        Assert.True(result.Candidate.IsSpot);
        Assert.Equal(0.40m, result.HourlyCost);
        Assert.Equal(["n3-RTX-A6000x1-spot"], prov.Provisioned);
    }

    [Fact]
    public async Task Paid_Skips_Spot_With_Reason_And_Uses_Next_OnDemand()
    {
        // Paid is NEVER interruption-tolerant => the spot primary is SKIPPED (spot-not-allowed-for-paid) and the
        // allocator falls to the next ON-DEMAND candidate. The spot candidate is never even stock-checked.
        var prov = new FakeProvisioner();
        prov.Stock["n3-RTX-A6000x1-spot"] = FlavorAvailability.InStock; // would be chosen if spot were allowed
        prov.Stock["n3-RTX-A4000x1"] = FlavorAvailability.InStock;
        var (allocator, _) = Build(LockedOptions(), prov);

        var result = await allocator.AllocateAsync("cpu", BuildJobClass.Paid, AgentId, null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("n3-RTX-A4000x1", result.Candidate!.FlavorName); // next on-demand candidate
        Assert.False(result.Candidate.IsSpot);
        Assert.Contains(result.CandidateOutcomes, o => o.FlavorName == "n3-RTX-A6000x1-spot"
            && o.Reason == AllocationSkipReason.SpotNotAllowedForPaid
            && o.Detail == "spot-not-allowed-for-paid");
        Assert.DoesNotContain("n3-RTX-A6000x1-spot", prov.StockChecks); // skipped BEFORE the stock check
        Assert.DoesNotContain("n3-RTX-A6000x1-spot", prov.Provisioned);
    }

    [Fact]
    public async Task Spot_Still_Subject_To_Stock_Check()
    {
        // Spot is allowed for Testing, but if it is out of stock the allocator falls through to the next candidate.
        var prov = new FakeProvisioner();
        prov.Stock["n3-RTX-A6000x1-spot"] = FlavorAvailability.OutOfStock;
        prov.Stock["n3-RTX-A4000x1"] = FlavorAvailability.InStock;
        var (allocator, _) = Build(LockedOptions(), prov);

        var result = await allocator.AllocateAsync("cpu", BuildJobClass.Testing, AgentId, null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("n3-RTX-A4000x1", result.Candidate!.FlavorName);
        Assert.Contains(result.CandidateOutcomes, o => o.FlavorName == "n3-RTX-A6000x1-spot" && o.Reason == AllocationSkipReason.OutOfStock);
        Assert.Contains("n3-RTX-A6000x1-spot", prov.StockChecks); // it WAS stock-checked (allowed for Testing)
    }

    [Fact]
    public async Task Spot_Still_Subject_To_Budget_Check()
    {
        // A pricey spot flavour ($1.00) must still be rejected over the Testing $0.50 cap even though spot is allowed.
        var opts = LockedOptions();
        opts.FallbackGpuPrices["RTX-A6000-spot"] = 1.00m; // force the spot primary over the testing cap
        var prov = new FakeProvisioner();
        prov.Stock["n3-RTX-A6000x1-spot"] = FlavorAvailability.InStock;
        prov.Stock["n3-RTX-A4000x1"] = FlavorAvailability.InStock;
        var (allocator, _) = Build(opts, prov);

        var result = await allocator.AllocateAsync("cpu", BuildJobClass.Testing, AgentId, null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("n3-RTX-A4000x1", result.Candidate!.FlavorName);
        Assert.Contains(result.CandidateOutcomes, o => o.FlavorName == "n3-RTX-A6000x1-spot" && o.Reason == AllocationSkipReason.OverBudget);
    }
}
