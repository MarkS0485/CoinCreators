using System.ComponentModel.DataAnnotations;

namespace Foundry.Core.Models;

/// <summary>
/// A customer's submitted coin specification. Fields mirror the Forge recipe
/// surface plus the forward-looking knobs (block spacing, amounts, difficulty algos,
/// specific rewards, random blocks). Optional fields are nullable so the form stays
/// generous and future-proof.
/// </summary>
public class CoinRequest
{
    public int Id { get; set; }

    /// <summary>ASP.NET Identity user id of the owner.</summary>
    [Required]
    public string OwnerUserId { get; set; } = string.Empty;

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    // ---- Core identity of the coin ----

    [Required]
    [Display(Name = "Coin name")]
    [StringLength(64)]
    public string Name { get; set; } = string.Empty;

    [Required]
    [Display(Name = "Ticker")]
    [StringLength(12)]
    public string Ticker { get; set; } = string.Empty;

    [Display(Name = "Genesis timestamp message")]
    [StringLength(256)]
    public string? PszTimestamp { get; set; }

    [Display(Name = "Tier")]
    public CoinTier Tier { get; set; } = CoinTier.Demo;

    /// <summary>
    /// True when the customer uploaded custom wallet icons for this build (paid tier only). The icon
    /// files live on disk under the per-request uploads folder (see <c>CoinIconStore</c>); at build
    /// time the <c>IconInjector</c> writes them into the generated source tree so the compiled wallet
    /// carries the customer's brand. Free/demo and custom-enquiry builds never set this.
    /// </summary>
    public bool HasCustomIcons { get; set; }

    // ---- Configurable economics & consensus ----

    [Display(Name = "Proof-of-work / hash algorithm")]
    [StringLength(64)]
    public string? Algorithm { get; set; }

    [Display(Name = "Block reward (satoshis)")]
    public long? GenesisRewardSatoshis { get; set; }

    [Display(Name = "Target block spacing (seconds)")]
    public int? BlockSpacingSeconds { get; set; }

    [Display(Name = "Maximum supply (coins)")]
    public long? MaxSupply { get; set; }

    [Display(Name = "Difficulty-adjustment algorithm")]
    [StringLength(64)]
    public string? DifficultyAlgo { get; set; }

    // ---- Forward-looking / advanced knobs ----

    [Display(Name = "Special / scheduled rewards")]
    [StringLength(4000)]
    public string? SpecialRewards { get; set; }

    [Display(Name = "Enable random-reward blocks")]
    public bool RandomBlocks { get; set; }

    [Display(Name = "Network ports (JSON)")]
    [StringLength(1000)]
    public string? NetworkPortsJson { get; set; }

    [Display(Name = "Anything else we should know?")]
    [StringLength(4000)]
    public string? ExtraSpecNotes { get; set; }

    // ---- Full submitted recipe ----

    /// <summary>
    /// The complete submitted coin recipe, serialized as one JSON blob (a
    /// <see cref="Models.Recipe.CoinRecipeForm"/>). This is the single source of truth for the
    /// rich Submit form: feature sections persist here without touching EF or migrations. The
    /// scalar summary columns above (Name/Ticker/Tier/Algorithm/...) are still set for the My Coins list.
    /// </summary>
    public string? RecipeJson { get; set; }

    // ---- Policy (server-authoritative; computed by PolicyValidator at Submit) ----

    /// <summary>
    /// The server-recomputed count of "unsafe" knob values: capable numeric economics/difficulty/
    /// checkpointing knobs set outside their policy safe range. This is the AUTHORITATIVE figure the
    /// checkout uses to price the GBP10-per-override "Unsafe value override" line  -  never the client's.
    /// </summary>
    public int UnsafeValueCount { get; set; }

    /// <summary>
    /// True when the customer proceeded with one or more unsafe values (i.e. <see cref="UnsafeValueCount"/>
    /// &gt; 0). The form carries no explicit disclaimer checkbox, so submitting a spec with unsafe values
    /// IS the acceptance; this records that they were warned (client-side) and chose to continue.
    /// </summary>
    public bool UnsafeDisclaimerAccepted { get; set; }

    // ---- Lifecycle ----

    public CoinRequestStatus Status { get; set; } = CoinRequestStatus.Submitted;

    // ---- Funding / scheduling ----

    /// <summary>
    /// When set, this build was funded by a white-label reseller's build TOKEN (an API build): the
    /// id of the reseller whose balance paid for it. Used to refund the token (idempotently) if the
    /// build ends <see cref="CoinRequestStatus.Failed"/>. Null for retail (crypto-order) builds.
    /// </summary>
    public int? FundedByResellerId { get; set; }

    /// <summary>
    /// True for reseller / API builds: the <c>BuildWorker</c> claims priority Queued requests ahead
    /// of retail ones (queue-jump). Retail builds leave this false.
    /// </summary>
    public bool IsPriority { get; set; }

    /// <summary>
    /// Set true when a build ends <see cref="CoinRequestStatus.Failed"/> so the customer may re-queue
    /// it WITHOUT a new charge (token already refunded / retail order not re-charged). Cleared when a
    /// fresh attempt is queued. Makes the free-retry entitlement idempotent and explicit.
    /// </summary>
    public bool RetryAllowedFree { get; set; }

    // ---- Delivery / GitHub (populated by a later wave / external engine) ----

    /// <summary>The private GitHub repo created for this build (<c>{OrderNumber}-{CoinName}</c>), once provisioned.</summary>
    [StringLength(400)]
    public string? RepoUrl { get; set; }

    /// <summary>True once the customer has been granted access to <see cref="RepoUrl"/>.</summary>
    public bool RepoAccessGranted { get; set; }

    // ---- Discord (per-order private notification channel + access role; populated by the notification writer) ----

    /// <summary>
    /// The Discord channel snowflake created for this coin/order (a private channel hidden from @everyone and
    /// visible to the order ROLE + the CoinCreatorsDev staff role). Null until provisioned. Non-null is the
    /// idempotency guard that stops the notification writer ever creating a second channel for the same coin.
    /// </summary>
    [StringLength(32)]
    public string? DiscordChannelId { get; set; }

    /// <summary>
    /// The Discord ROLE snowflake created for this order (Task 12). The order's private channel grants this
    /// role access; a user gains access by being ASSIGNED this role (membership IS the access), so it can be
    /// shared with more than one person without per-user overwrites. Null until provisioned; non-null is the
    /// idempotency guard that stops a second role ever being created for the same order.
    /// </summary>
    [StringLength(32)]
    public string? DiscordRoleId { get; set; }

    /// <summary>When the Discord channel was created, if it has been.</summary>
    public DateTime? DiscordChannelCreatedUtc { get; set; }

    // ---- In-app build job telemetry (populated by BuildWorker) ----

    /// <summary>Full step-by-step log of the most recent build run (assemble -> validate -> base tree -> generate -> zip), including mined genesis hashes.</summary>
    public string? BuildLog { get; set; }

    /// <summary>The error that caused the last build to fail, if any.</summary>
    public string? LastBuildError { get; set; }

    /// <summary>When the worker last claimed this job and started building.</summary>
    public DateTime? BuildStartedUtc { get; set; }

    /// <summary>When the most recent build finished (Ready or Failed).</summary>
    public DateTime? BuildFinishedUtc { get; set; }

    /// <summary>How many times the worker has attempted to build this request.</summary>
    public int BuildAttempts { get; set; }

    // ---- Work-scheduler assignment (populated by BuildScheduler; additive layer) ----

    /// <summary>
    /// The <see cref="Build.RemoteServer"/> this request is assigned to, set by the <c>BuildScheduler</c>.
    /// A request assigned to the Internal row is executed by the existing <c>BuildWorker</c>; one assigned
    /// to a Remote row is dispatched to a Forge agent. Null means unassigned (still picked up internally,
    /// preserving the zero-remote / no-FORGE single-build path).
    /// </summary>
    public int? AssignedServerId { get; set; }

    /// <summary>
    /// The kind of server this request was assigned to (<c>Internal</c> / <c>Remote</c>), recorded
    /// alongside <see cref="AssignedServerId"/> for telemetry and routing.
    /// </summary>
    [StringLength(16)]
    public string? AssignmentKind { get; set; }

    public ICollection<BuildArtifact> Artifacts { get; set; } = new List<BuildArtifact>();
    public ICollection<PaymentRecord> Payments { get; set; } = new List<PaymentRecord>();

    /// <summary>
    /// Per-attempt terminal build history (one <see cref="Build.BuildRun"/> per finished attempt).
    /// Additive to the latest-run snapshot fields above; written by the <c>BuildWorker</c>.
    /// </summary>
    public ICollection<Build.BuildRun> Runs { get; set; } = new List<Build.BuildRun>();
}
