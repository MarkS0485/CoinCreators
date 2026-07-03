namespace Foundry.Core.Services.Build.Cloud;

/// <summary>Liveness of a cloud build box as reported by the provider.</summary>
public enum CloudBoxStatus
{
    /// <summary>The provider reported a state this client does not recognise (or none).</summary>
    Unknown,

    /// <summary>The box is being created / booting.</summary>
    Provisioning,

    /// <summary>The box is up and running.</summary>
    Running,

    /// <summary>The box is stopped/shut off but not deleted.</summary>
    Stopped,

    /// <summary>The box is being torn down.</summary>
    Deleting,

    /// <summary>The provider reported an error state for the box.</summary>
    Error,
}

/// <summary>
/// What to provision: the tier (resolved by the caller to a provider flavour), the cloud-init
/// <see cref="UserData"/> the box runs on first boot, and the <see cref="Labels"/> the reaper sweeps by.
/// </summary>
/// <param name="Name">Operator-facing box name (also the provider VM name).</param>
/// <param name="FlavorName">Provider flavour (instance size) to launch.</param>
/// <param name="UserData">cloud-init script run on first boot (carries the per-box agent secret); may be null.</param>
/// <param name="Labels">Provider labels (<= 10)  -  the orchestrator/reaper key off these (e.g. <c>role=forge-build</c>).</param>
/// <param name="Region">
/// The candidate's region (A4000=>NORWAY-1, A6000=>CANADA-1). The provisioner resolves the per-region
/// <c>environment_name</c> + <c>key_name</c> + <c>image_name</c> from this; null falls back to the global values.
/// </param>
public sealed record CloudBoxSpec(
    string Name,
    string FlavorName,
    string? UserData = null,
    IReadOnlyList<string>? Labels = null,
    string? Region = null);

/// <summary>The result of a provision/get/list call: the provider box id, its first public IP (if assigned), status, name, created-at, and labels.</summary>
/// <param name="BoxId">The provider's box id (Hyperstack virtual-machine id).</param>
/// <param name="Ip">The box's public/floating IP once assigned, or null while still pending.</param>
/// <param name="Status">The box's mapped liveness.</param>
/// <param name="Name">
/// The provider box name, when known. The provisioner names every box <c>forge-&lt;tier&gt;-&lt;shortid&gt;</c>
/// (the agent id), so the reaper IDENTIFIES "our" boxes by this name prefix  -  NOT by labels, which the
/// provider currently drops (a create with <c>key=value</c> labels returns HTTP 200 but the VM comes back
/// with <c>labels: []</c>).
/// </param>
/// <param name="CreatedAtUtc">
/// The provider's <c>created_at</c> timestamp (UTC), when reported. This is the reaper's authoritative box
/// age, since labels  -  including any <c>created=</c> stamp  -  are not round-tripped by the provider.
/// </param>
/// <param name="Labels">
/// The box's provider labels, when the provider returned them. UNRELIABLE: the provider currently drops
/// <c>key=value</c> labels on create, so a live box typically comes back with an empty list. Kept for
/// forward-compatibility / diagnostics  -  nothing load-bearing may depend on reading these back.
/// </param>
public sealed record CloudBoxResult(
    string BoxId,
    string? Ip,
    CloudBoxStatus Status,
    string? Name = null,
    DateTime? CreatedAtUtc = null,
    IReadOnlyList<string>? Labels = null);

/// <summary>A provider flavour (instance size) the orchestrator can map a tier onto.</summary>
/// <param name="Name">The flavour name passed back as <see cref="CloudBoxSpec.FlavorName"/>.</param>
/// <param name="Cpu">vCPU count, when reported.</param>
/// <param name="RamGb">RAM in GB, when reported.</param>
public sealed record CloudFlavor(string Name, int? Cpu, int? RamGb);

/// <summary>
/// Provider-agnostic on-demand build-box lifecycle: create, get, list (by label), delete, relabel, and
/// enumerate flavours. The Hyperstack implementation is a thin REST wrapper; the orchestrator
/// (<c>FarmScaler</c>, later phases) drives it. INERT until the provider is enabled  -  every call throws
/// <see cref="CloudProvisioningException"/> when the feature is off, so no accidental live calls occur.
/// </summary>
public interface ICloudProvisioner
{
    /// <summary>Provision a single box. <paramref name="userData"/> is the cloud-init; <paramref name="labels"/> are provider labels (<= 10).</summary>
    Task<CloudBoxResult> ProvisionAsync(
        CloudBoxSpec spec, string? userData, IReadOnlyList<string>? labels, CancellationToken ct);

    /// <summary>Fetch a box's current state, or null if the provider no longer knows it.</summary>
    Task<CloudBoxResult?> GetAsync(string boxId, CancellationToken ct);

    /// <summary>List boxes, optionally filtered to those carrying <paramref name="labelFilter"/> (e.g. <c>role=forge-build</c>).</summary>
    Task<IReadOnlyList<CloudBoxResult>> ListAsync(string? labelFilter, CancellationToken ct);

    /// <summary>
    /// Terminate a box. Returns a <see cref="DeleteOutcome"/> describing what happened: <see cref="DeleteOutcome.Deleted"/>
    /// (a delete was accepted), <see cref="DeleteOutcome.NotFound"/> (already gone  -  idempotent success), or
    /// <see cref="DeleteOutcome.NotYetDeletable"/> (the provider rejected the delete because the box is still being
    /// created  -  a NON-fatal, transient outcome the caller should retry on a later cycle, NOT treat as terminated).
    /// A genuine error still throws <see cref="CloudProvisioningException"/>.
    /// </summary>
    Task<DeleteOutcome> DeleteAsync(string boxId, CancellationToken ct);

    /// <summary>
    /// Break-glass only: add a single port-22 (tcp) INGRESS security-group rule to <paramref name="boxId"/>
    /// scoped to <paramref name="cidr"/>. BEST-EFFORT  -  a failure is logged and swallowed (the box is already
    /// up), never thrown, so it cannot fail a provision. Returns true when a rule was posted, false when it
    /// was skipped (blank/refused CIDR) or the post failed. The caller (<see cref="ProvisionAsync"/>) invokes
    /// this when break-glass SSH is effective; it never opens 22 to <c>0.0.0.0/0</c> unless explicitly allowed.
    /// </summary>
    Task<bool> AddSshIngressRuleAsync(string boxId, string cidr, CancellationToken ct);

    /// <summary>Replace a box's labels with <paramref name="labels"/> (<= 10).</summary>
    Task UpdateLabelsAsync(string boxId, IReadOnlyList<string> labels, CancellationToken ct);

    /// <summary>Enumerate the provider's flavours so the orchestrator can map a tier to a concrete size.</summary>
    Task<IReadOnlyList<CloudFlavor>> ListFlavorsAsync(CancellationToken ct);

    /// <summary>
    /// Live stock check for a single flavour in a region (reads <c>stock_available</c> from
    /// <c>GET core/flavors</c>). NEVER ASSUME STOCK: the allocator calls this before each provision attempt.
    /// Returns the availability, defaulting to <see cref="FlavorAvailability.Unknown"/> when the provider
    /// does not report it (caller treats Unknown as "worth trying"  -  the create is still race-guarded).
    /// </summary>
    Task<FlavorAvailability> GetFlavorAvailabilityAsync(string flavorName, string? region, CancellationToken ct);
}

/// <summary>
/// The outcome of a provider terminate. Distinguishes a real delete and an already-gone box (both success)
/// from the LIVE-observed case where the provider refuses the delete because the box is still in BUILD  -
/// which the caller must treat as "leave it, retry next cycle", NOT as terminated.
/// </summary>
public enum DeleteOutcome
{
    /// <summary>The provider accepted the delete (the box is being torn down).</summary>
    Deleted,

    /// <summary>The provider no longer knows the box (404)  -  deletion is idempotent, so this is success: already gone.</summary>
    NotFound,

    /// <summary>
    /// The provider rejected the delete (HTTP 400, "currently being created and cannot be deleted yet"): the box
    /// is still in BUILD/CREATING. NON-fatal and TRANSIENT  -  the caller leaves the box (and its DB row) alone and
    /// retries on a later cycle, once the box reaches ACTIVE and becomes deletable. NEVER treated as terminated.
    /// </summary>
    NotYetDeletable,
}

/// <summary>Whether a provider flavour is reported as in stock right now.</summary>
public enum FlavorAvailability
{
    /// <summary>The provider does not report stock for this flavour  -  treat as "worth attempting" (race-guarded).</summary>
    Unknown,

    /// <summary>The flavour reports <c>stock_available=true</c>.</summary>
    InStock,

    /// <summary>The flavour reports <c>stock_available=false</c>  -  skip it.</summary>
    OutOfStock,
}

/// <summary>Raised when a cloud provisioning call fails or is attempted while the provider is disabled.</summary>
public sealed class CloudProvisioningException : Exception
{
    public CloudProvisioningException(string message) : base(message) { }

    public CloudProvisioningException(string message, Exception inner) : base(message, inner) { }
}
