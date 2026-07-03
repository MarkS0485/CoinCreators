using Foundry.Core.Services.Forge;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// Orchestration glue ABOVE the tier allocator: mints a per-box identity + HMAC secret, registers the
/// secret in <see cref="ICloudAgentSecretStore"/>, builds the box's cloud-init, asks the allocator to
/// provision a box for the tier, and (on success) records the on-demand <c>RemoteServer</c> row. INERT
/// while Hyperstack is disabled: the allocator's stock/provision calls go through the disabled provisioner,
/// which throws before any HTTP, so this returns <see cref="ProvisionOutcome.NoCapacity"/> without a box,
/// without a row, and without a leaked secret  -  never throwing for the normal exhausted case.
/// </summary>
public interface IBuildBoxProvisioner
{
    /// <summary>
    /// Provision one on-demand build box for <paramref name="tier"/> and <paramref name="jobClass"/>.
    /// On success the secret is registered and a <c>RemoteServer</c> row recorded; on exhaustion the freshly
    /// minted secret is invalidated (no orphan) and NO row is created. Never throws for those two outcomes.
    /// </summary>
    Task<ProvisionOutcome> ProvisionForTierAsync(string tier, BuildJobClass jobClass, CancellationToken ct);
}

/// <summary>Generates the per-box agent id and HMAC secret. Injected so tests can stub it deterministically.</summary>
public interface IAgentIdentityFactory
{
    /// <summary>A fresh, unique agent id for a box in <paramref name="tier"/> (e.g. <c>forge-small-1a2b3c4d</c>).</summary>
    string NewAgentId(string tier);

    /// <summary>A fresh HMAC secret (>= 32 bytes of CSPRNG entropy). The caller owns/zeroes the returned array.</summary>
    byte[] NewSecret();
}

/// <summary>Default <see cref="IAgentIdentityFactory"/>: a short random GUID suffix + a 32-byte CSPRNG secret.</summary>
public sealed class AgentIdentityFactory : IAgentIdentityFactory
{
    /// <summary>Per-box HMAC secret length (matches the Forge agent minimum).</summary>
    public const int SecretBytes = 32;

    public string NewAgentId(string tier)
    {
        var slug = string.IsNullOrWhiteSpace(tier) ? "box" : tier.Trim().ToLowerInvariant();
        var shortGuid = Guid.NewGuid().ToString("N")[..8];
        return $"forge-{slug}-{shortGuid}";
    }

    public byte[] NewSecret() => System.Security.Cryptography.RandomNumberGenerator.GetBytes(SecretBytes);
}

/// <summary>Whether a provision attempt produced a box, or found no capacity (chain exhausted / provider inert).</summary>
public enum ProvisionResult
{
    /// <summary>A box was provisioned, the secret registered, and a <c>RemoteServer</c> row recorded.</summary>
    Provisioned,

    /// <summary>No box: the allocator exhausted the candidate chain (over-budget / out of stock / provider off).</summary>
    NoCapacity,
}

/// <summary>The outcome of <see cref="IBuildBoxProvisioner.ProvisionForTierAsync"/>.</summary>
/// <param name="Result">Provisioned vs no-capacity.</param>
/// <param name="Box">The provider box, when provisioned.</param>
/// <param name="AgentId">The minted agent id, when provisioned.</param>
/// <param name="HourlyCost">The provisioned box's $/hr, when provisioned.</param>
/// <param name="Reasons">Per-candidate skip/fail reasons (from the allocator), for diagnostics.</param>
public sealed record ProvisionOutcome(
    ProvisionResult Result,
    CloudBoxResult? Box,
    string? AgentId,
    decimal HourlyCost,
    IReadOnlyList<CandidateOutcome> Reasons)
{
    /// <summary>True when a box was provisioned.</summary>
    public bool Succeeded => Result == ProvisionResult.Provisioned;

    /// <summary>A box was provisioned on <paramref name="agentId"/> at <paramref name="hourlyCost"/>.</summary>
    public static ProvisionOutcome Provisioned(
        CloudBoxResult box, string agentId, decimal hourlyCost, IReadOnlyList<CandidateOutcome> reasons)
        => new(ProvisionResult.Provisioned, box, agentId, hourlyCost, reasons);

    /// <summary>No box was provisioned (chain exhausted). No row created; any minted secret was invalidated.</summary>
    public static ProvisionOutcome NoCapacity(IReadOnlyList<CandidateOutcome> reasons)
        => new(ProvisionResult.NoCapacity, null, null, 0m, reasons);
}
