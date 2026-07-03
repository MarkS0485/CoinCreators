using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// The stock-and-budget-aware TIER ALLOCATION layer that sits BETWEEN the raw <see cref="ICloudProvisioner"/>
/// and the (future) autoscaler. Given a tier name and a job class, it walks the tier's ordered candidate
/// chain  -  skipping any candidate that is over-budget for the job class or out of stock  -  and provisions the
/// first viable one, handling create-time stock races by falling through to the next candidate.
///
/// It NEVER throws for the out-of-stock / over-budget / chain-exhausted cases: those are normal outcomes the
/// caller (the scaler) acts on by leaving the job Queued and retrying. Exceptions are reserved for genuine bugs.
/// </summary>
public interface IBuildBoxAllocator
{
    /// <summary>
    /// Allocate (provision) one build box for <paramref name="tier"/> and <paramref name="jobClass"/>.
    /// <paramref name="agentId"/> labels the box for the Forge handshake/reaper; <paramref name="userData"/>
    /// is the cloud-init the box boots on. Returns an <see cref="AllocationResult"/> describing the outcome.
    /// </summary>
    Task<AllocationResult> AllocateAsync(
        string tier, BuildJobClass jobClass, string agentId, string? userData, CancellationToken ct);
}

/// <summary>Why a single candidate in the chain was skipped or failed (for logging/diagnostics).</summary>
/// <param name="FlavorName">The candidate flavour.</param>
/// <param name="Region">The candidate region.</param>
/// <param name="HourlyCost">The computed $/hr for the candidate (gpuCount x pricePerGpu).</param>
/// <param name="Reason">Why it was not used.</param>
/// <param name="Detail">Optional extra detail (e.g. an error message on a transient failure).</param>
public sealed record CandidateOutcome(
    string FlavorName,
    string Region,
    decimal HourlyCost,
    AllocationSkipReason Reason,
    string? Detail = null);

/// <summary>Why the allocator did not provision on a given candidate.</summary>
public enum AllocationSkipReason
{
    /// <summary>The candidate's hourly cost exceeded the job-class budget cap.</summary>
    OverBudget,

    /// <summary>The provider reported the flavour out of stock before the attempt.</summary>
    OutOfStock,

    /// <summary>A create-time race / no-stock / quota / conflict failure during provisioning  -  fell through.</summary>
    StockRaceOnCreate,

    /// <summary>Some other transient error during provisioning  -  recorded and fell through.</summary>
    TransientError,

    /// <summary>The candidate is a SPOT (reclaimable) flavour and the job class is Paid  -  spot is never used for paid builds.</summary>
    SpotNotAllowedForPaid,
}

/// <summary>The outcome of an allocation attempt: success (with chosen candidate + cost) or exhaustion (with reasons).</summary>
/// <param name="Outcome">Whether a box was provisioned or the chain was exhausted.</param>
/// <param name="Box">The provisioned box, when <see cref="AllocationOutcome.Provisioned"/>.</param>
/// <param name="Candidate">The chosen candidate, when provisioned.</param>
/// <param name="HourlyCost">The chosen box's $/hr, when provisioned.</param>
/// <param name="Tier">The tier requested.</param>
/// <param name="JobClass">The job class requested.</param>
/// <param name="CandidateOutcomes">Per-candidate skip/fail reasons (always populated for diagnostics).</param>
public sealed record AllocationResult(
    AllocationOutcome Outcome,
    CloudBoxResult? Box,
    TierCandidate? Candidate,
    decimal HourlyCost,
    string Tier,
    BuildJobClass JobClass,
    IReadOnlyList<CandidateOutcome> CandidateOutcomes)
{
    /// <summary>True when a box was provisioned.</summary>
    public bool Succeeded => Outcome == AllocationOutcome.Provisioned;

    /// <summary>A box was provisioned on <paramref name="candidate"/> at <paramref name="hourlyCost"/>.</summary>
    public static AllocationResult Success(
        CloudBoxResult box, TierCandidate candidate, decimal hourlyCost,
        string tier, BuildJobClass jobClass, IReadOnlyList<CandidateOutcome> outcomes)
        => new(AllocationOutcome.Provisioned, box, candidate, hourlyCost, tier, jobClass, outcomes);

    /// <summary>The whole chain was walked without a viable, in-stock, in-budget candidate.</summary>
    public static AllocationResult Exhausted(
        string tier, BuildJobClass jobClass, IReadOnlyList<CandidateOutcome> outcomes)
        => new(AllocationOutcome.Exhausted, null, null, 0m, tier, jobClass, outcomes);
}

/// <summary>The high-level outcome of an allocation attempt.</summary>
public enum AllocationOutcome
{
    /// <summary>A box was provisioned.</summary>
    Provisioned,

    /// <summary>No viable candidate (all over-budget / out of stock / lost the create race). Leave the job Queued, retry.</summary>
    Exhausted,
}

/// <summary>
/// <see cref="IBuildBoxAllocator"/> over the Hyperstack provisioner. ALWAYS SAFE to register: it does no work
/// until <see cref="AllocateAsync"/> is called, and the underlying provisioner stays inert while
/// <see cref="HyperstackOptions.Enabled"/> is false (it throws before any HTTP), which surfaces here as a
/// transient error per candidate and ultimately an <see cref="AllocationOutcome.Exhausted"/> result  -  never a crash.
/// </summary>
public sealed class HyperstackBuildBoxAllocator(
    ICloudProvisioner provisioner,
    IFlavorPriceBook priceBook,
    IOptionsMonitor<HyperstackOptions> options,
    TimeProvider clock,
    ILogger<HyperstackBuildBoxAllocator> logger) : IBuildBoxAllocator
{
    public async Task<AllocationResult> AllocateAsync(
        string tier, BuildJobClass jobClass, string agentId, string? userData, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tier);
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);

        var opts = options.CurrentValue;
        var tierCfg = opts.FindTier(tier);
        var candidates = tierCfg?.EffectiveCandidates() ?? [];
        var cap = opts.BudgetCapsPerHour.For(jobClass);
        var outcomes = new List<CandidateOutcome>();

        if (candidates.Count == 0)
        {
            logger.LogWarning("Allocator: tier '{Tier}' has no candidate chain configured.", tier);
            return AllocationResult.Exhausted(tier, jobClass, outcomes);
        }

        foreach (var candidate in candidates)
        {
            // a0. SPOT SAFETY GATE. Spot boxes are reclaimable WITHOUT notice, so they are NEVER used for a Paid
            //     customer build  -  only for interruption-tolerant classes (Testing et al). Skip + record the reason.
            if (candidate.IsSpot && !jobClass.AllowsSpot())
            {
                logger.LogInformation(
                    "Allocator: skipped SPOT candidate {Flavor} ({Region})  -  spot-not-allowed-for-paid ({JobClass}).",
                    candidate.FlavorName, candidate.Region, jobClass);
                outcomes.Add(new CandidateOutcome(candidate.FlavorName, candidate.Region, 0m, AllocationSkipReason.SpotNotAllowedForPaid, "spot-not-allowed-for-paid"));
                continue;
            }

            // a. Cost / budget gate. The price book applies the right model (per-GPU for GPU flavours; metered
            //    vCPU/RAM/disk for CPU-only flavours).
            var hourlyCost = await priceBook.HourlyCostAsync(candidate, ct);
            if (hourlyCost > cap)
            {
                logger.LogInformation(
                    "Allocator: skipped over-budget candidate {Flavor} ({Region}) at ${Cost}/hr > ${Cap}/hr cap for {JobClass}.",
                    candidate.FlavorName, candidate.Region, hourlyCost, cap, jobClass);
                outcomes.Add(new CandidateOutcome(candidate.FlavorName, candidate.Region, hourlyCost, AllocationSkipReason.OverBudget));
                continue;
            }

            // b. Live stock check (NEVER ASSUME STOCK). Unknown is treated as "worth trying" (still race-guarded on create).
            FlavorAvailability availability;
            try
            {
                availability = await provisioner.GetFlavorAvailabilityAsync(candidate.FlavorName, candidate.Region, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (CloudProvisioningException ex)
            {
                // Provider off/unreachable: record as transient and try the next candidate.
                logger.LogInformation(
                    "Allocator: stock check unavailable for {Flavor} ({Region}): {Message}",
                    candidate.FlavorName, candidate.Region, ex.Message);
                outcomes.Add(new CandidateOutcome(candidate.FlavorName, candidate.Region, hourlyCost, AllocationSkipReason.TransientError, ex.Message));
                continue;
            }

            if (availability == FlavorAvailability.OutOfStock)
            {
                logger.LogInformation(
                    "Allocator: skipped out-of-stock candidate {Flavor} ({Region}).",
                    candidate.FlavorName, candidate.Region);
                outcomes.Add(new CandidateOutcome(candidate.FlavorName, candidate.Region, hourlyCost, AllocationSkipReason.OutOfStock));
                continue;
            }

            // c. Attempt to provision. Create is still racy even when stock said yes.
            var spec = new CloudBoxSpec(Name: agentId, FlavorName: candidate.FlavorName, Region: candidate.Region);
            var labels = BuildLabels(tier, jobClass, candidate.IsCpuOnly ? "cpu-only" : candidate.Gpu, candidate.IsSpot);
            try
            {
                var box = await provisioner.ProvisionAsync(spec, userData, labels, ct);
                logger.LogInformation(
                    "Allocator: provisioned {Flavor} ({Region}) for tier '{Tier}' {JobClass} at ${Cost}/hr (box {BoxId}).",
                    candidate.FlavorName, candidate.Region, tier, jobClass, hourlyCost, box.BoxId);
                return AllocationResult.Success(box, candidate, hourlyCost, tier, jobClass, outcomes);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (CloudProvisioningException ex)
            {
                // d. A no-stock / quota / conflict (race) -> fall through to the next candidate; record either way.
                var reason = IsStockRace(ex.Message) ? AllocationSkipReason.StockRaceOnCreate : AllocationSkipReason.TransientError;
                logger.LogInformation(
                    "Allocator: provisioning {Flavor} ({Region}) failed ({Reason}); trying next candidate. {Message}",
                    candidate.FlavorName, candidate.Region, reason, ex.Message);
                outcomes.Add(new CandidateOutcome(candidate.FlavorName, candidate.Region, hourlyCost, reason, ex.Message));
            }
        }

        // Whole chain exhausted: leave the job Queued, retry next cycle. NEVER throw here.
        logger.LogInformation(
            "Allocator: candidate chain for tier '{Tier}' {JobClass} exhausted ({Count} candidates tried); leaving work queued.",
            tier, jobClass, outcomes.Count);
        return AllocationResult.Exhausted(tier, jobClass, outcomes);
    }

    /// <summary>
    /// Provider labels (<= 10). We still SET these (harmless, future-proof) but NOTHING may depend on reading
    /// them back: the provider currently DROPS key=value labels on create  -  a 200 create comes back with
    /// <c>labels: []</c>. The reaper therefore identifies our boxes by NAME PREFIX (the box is named
    /// <c>forge-&lt;tier&gt;-&lt;shortid&gt;</c>) and ages them by the provider <c>created_at</c>, not these labels.
    /// </summary>
    private IReadOnlyList<string> BuildLabels(string tier, BuildJobClass jobClass, string gpu, bool isSpot)
    {
        var labels = new List<string>
        {
            "role=forge-build",
            $"tier={tier.ToLowerInvariant()}",
            $"jobclass={(jobClass == BuildJobClass.Paid ? "paid" : "testing")}",
            $"gpu={gpu}",
            $"created={clock.GetUtcNow().UtcDateTime:O}",
        };
        if (isSpot)
        {
            labels.Add("spot=true");
        }
        return labels;
    }

    /// <summary>Heuristic: does a provisioning failure look like a stock/quota/conflict race (vs a hard error)?</summary>
    private static bool IsStockRace(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }
        var m = message.ToLowerInvariant();
        return m.Contains("stock")
            || m.Contains("quota")
            || m.Contains("capacity")
            || m.Contains("conflict")
            || m.Contains("409")
            || m.Contains("unavailable")
            || m.Contains("no available")
            || m.Contains("insufficient")
            || m.Contains("503")
            || m.Contains("500")
            || m.Contains("502")
            || m.Contains("504");
    }
}
