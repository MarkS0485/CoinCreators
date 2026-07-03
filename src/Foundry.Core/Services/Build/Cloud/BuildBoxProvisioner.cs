using System.Security.Cryptography;
using Foundry.Core.Services.Forge;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// Default <see cref="IBuildBoxProvisioner"/> (singleton). Sequences the per-box bootstrap:
/// <list type="number">
/// <item>mint a fresh agent id + 32-byte HMAC secret (via the injected <see cref="IAgentIdentityFactory"/>);</item>
/// <item>register the secret in <see cref="ICloudAgentSecretStore"/> so the box's Forge Hello resolves;</item>
/// <item>build the box's cloud-init (artifact URLs/token from <see cref="HyperstackOptions"/> placeholders);</item>
/// <item>ask the <see cref="IBuildBoxAllocator"/> to provision a box for the tier;</item>
/// <item>on success, record the on-demand <c>RemoteServer</c> row; on exhaustion, invalidate the secret.</item>
/// </list>
/// The scoped <c>RemoteServerService</c> is resolved through a fresh scope per call (this is a singleton and
/// must never capture a scoped DbContext). NEVER throws for the no-capacity outcome  -  the secret is always
/// invalidated when no box results, so a failed attempt leaves no orphan secret and no row.
/// </summary>
public sealed class BuildBoxProvisioner(
    IBuildBoxAllocator allocator,
    ICloudAgentSecretStore secretStore,
    IAgentIdentityFactory identityFactory,
    CloudInitBuilder cloudInitBuilder,
    IArtifactUrlSigner artifactSigner,
    BaseTreeProvider baseTrees,
    IServiceScopeFactory scopeFactory,
    IHyperstackBalance balance,
    IOptionsMonitor<HyperstackOptions> options,
    TimeProvider clock,
    ILogger<BuildBoxProvisioner> logger) : IBuildBoxProvisioner
{
    public async Task<ProvisionOutcome> ProvisionForTierAsync(
        string tier, BuildJobClass jobClass, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tier);

        var opts = options.CurrentValue;

        // Balance guard (best-effort): skip provisioning when the account balance is KNOWN and below the
        // low-balance threshold. UNKNOWN balance => allowed (off by default), so this never blocks unless an
        // operator has configured a balance/threshold. NO secret is minted and NO box is touched when blocked.
        if (!await balance.ProvisioningAllowedAsync(ct))
        {
            logger.LogWarning(
                "Provisioner: balance guard BLOCKED provisioning tier '{Tier}' {JobClass} (account balance below "
                + "the low-balance threshold); no box provisioned.",
                tier, jobClass);
            return ProvisionOutcome.NoCapacity([]);
        }

        var agentId = identityFactory.NewAgentId(tier);
        var secret = identityFactory.NewSecret();

        try
        {
            // 1. Register the per-box secret BEFORE provisioning so the box's Hello can resolve the instant
            //    it dials in. If the chain is then exhausted we invalidate it below (no orphan).
            await secretStore.RegisterAsync(
                agentId, secret, new CloudAgentSecretMetadata(), ct);

            // 2. Mint the box's short-lived signed artifact URLs+tokens (agent binary + base bundle) against
            //    the portal's public base URL. Each token is bound to its artifact name; the box presents it
            //    as a bearer when it fetches on first boot. A missing signing key / public base => the box could
            //    never fetch, so we treat it as no-capacity (invalidate the secret, no row) rather than launch
            //    a box that cannot boot.
            var agentArtifact = artifactSigner.Mint("forge-agent", opts.PortalPublicBaseUrl);
            var bundleArtifact = artifactSigner.Mint(opts.BaseBundleName, opts.PortalPublicBaseUrl);
            if (agentArtifact is null || bundleArtifact is null)
            {
                await secretStore.InvalidateAsync(agentId, ct);
                logger.LogWarning(
                    "Provisioner: cannot mint signed artifact URLs (is the Artifacts:SigningKeyEnvVar key set and "
                    + "Hyperstack:PortalPublicBaseUrl configured?); invalidated secret for {Agent}, no box provisioned.",
                    agentId);
                return ProvisionOutcome.NoCapacity([]);
            }

            // The full base-repo manifest: every provisioned box gets ALL bases (bundle fast-path, else
            // per-base clone) so it can build ANY order, not just the one that triggered provisioning.
            var bases = baseTrees.Manifest()
                .Select(e => new CloudInitBaseEntry(e.Name, e.Repo, e.Tag, e.Commit, e.TargetSubdir))
                .ToList();

            // Build the cloud-init carrying the secret (base64) + the minted artifact URLs/tokens + base manifest.
            var userData = cloudInitBuilder.Build(new CloudInitInputs(
                AgentId: agentId,
                HmacSecretBase64: Convert.ToBase64String(secret),
                PortalWssUrl: opts.PortalWssUrl,
                AgentArtifactUrl: agentArtifact.Url,
                BaseBundleUrl: bundleArtifact.Url,
                AgentArtifactToken: agentArtifact.Token,
                BaseBundleToken: bundleArtifact.Token,
                Bases: bases));

            // 3. Allocate (walks the tier's candidate chain; inert provider => Exhausted, never throws).
            var allocation = await allocator.AllocateAsync(tier, jobClass, agentId, userData, ct);

            if (!allocation.Succeeded || allocation.Box is null || allocation.Candidate is null)
            {
                // 4a. No capacity: invalidate the secret we minted so nothing is left dangling.
                await secretStore.InvalidateAsync(agentId, ct);
                logger.LogInformation(
                    "Provisioner: tier '{Tier}' {JobClass} found no capacity; invalidated secret for {Agent}.",
                    tier, jobClass, agentId);
                return ProvisionOutcome.NoCapacity(allocation.CandidateOutcomes);
            }

            // 4b. Provisioned: record the on-demand RemoteServer row (scoped service via a fresh scope).
            var box = allocation.Box;
            var candidate = allocation.Candidate;
            using (var scope = scopeFactory.CreateScope())
            {
                var servers = scope.ServiceProvider.GetRequiredService<RemoteServerService>();
                await servers.UpsertCloudBoxAsync(
                    agentId: agentId,
                    cloudBoxId: box.BoxId,
                    tier: tier,
                    cores: candidate.Cores,
                    ramGb: candidate.RamGb,
                    provisionedUtc: clock.GetUtcNow().UtcDateTime,
                    ct,
                    // Cost-ledger inputs: the ACTUAL chosen candidate's flavour/region + the job class and the
                    // allocator's computed $/hr, so the box is tracked as an operating cost from the moment it opens.
                    flavorName: candidate.FlavorName,
                    region: candidate.Region,
                    jobClass: jobClass,
                    hourlyRate: allocation.HourlyCost,
                    isCpuOnly: candidate.IsCpuOnly,
                    isSpot: candidate.IsSpot);
            }

            logger.LogInformation(
                "Provisioner: provisioned box {BoxId} for tier '{Tier}' {JobClass} at ${Cost}/hr (agent {Agent}).",
                box.BoxId, tier, jobClass, allocation.HourlyCost, agentId);
            return ProvisionOutcome.Provisioned(box, agentId, allocation.HourlyCost, allocation.CandidateOutcomes);
        }
        finally
        {
            // The store kept its own copy; zero our plaintext secret as soon as we are done with it.
            CryptographicOperations.ZeroMemory(secret);
        }
    }
}
