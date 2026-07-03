using System.ComponentModel.DataAnnotations;
using Foundry.Core.Services.Build.Cloud;

namespace Foundry.Core.Models.Build;

/// <summary>
/// One COGS ledger line for a single cloud build box's lifetime: opened when the box is provisioned
/// (<c>ICostLedger.OpenAsync</c>, hooked from <c>RemoteServerService.UpsertCloudBoxAsync</c>) and closed when
/// it is torn down (<c>ICostLedger.CloseAsync</c>, hooked from <c>MarkCloudBoxTerminatedAsync</c>). A build box
/// is an operating cost  -  this captures it so it can be summarised (by day / job class / tier-region) and
/// attributed to the orders whose builds ran on the box.
///
/// The cost is COMPUTED here  -  never fetched from a billing API: <see cref="ComputedCost"/> =
/// <see cref="HourlyRate"/> x hours(<see cref="StartedUtc"/> -> <see cref="EndedUtc"/>). It stays null while the
/// box is still open; rollups accrue an open box's cost to "now". Money is <c>decimal</c>; columns are TEXT
/// (matching the rest of the schema's money columns) so no binary float representation creeps in.
/// </summary>
public class BoxCostEntry
{
    public int Id { get; set; }

    /// <summary>The cloud provider's box id (Hyperstack VM id) this line tracks. One OPEN line per box id.</summary>
    [Required]
    [StringLength(120)]
    public string CloudBoxId { get; set; } = string.Empty;

    /// <summary>The box's Forge agent id (used to correlate with the <c>RemoteServer</c> row / builds), or null.</summary>
    [StringLength(120)]
    public string? AgentId { get; set; }

    /// <summary>The capacity tier the box was provisioned at (<c>small</c>/<c>medium</c>/<c>large</c>/<c>cpu</c>), or null.</summary>
    [StringLength(32)]
    public string? Tier { get; set; }

    /// <summary>The ACTUAL provider flavour the box was provisioned as (e.g. <c>n3-RTX-A4000x1</c>), or null.</summary>
    [StringLength(120)]
    public string? FlavorName { get; set; }

    /// <summary>The region the box landed in (e.g. <c>NORWAY-1</c> / <c>CANADA-1</c>), or null.</summary>
    [StringLength(64)]
    public string? Region { get; set; }

    /// <summary>The job class the box was provisioned for (Paid / Testing). Drives the by-class rollup.</summary>
    public BuildJobClass JobClass { get; set; } = BuildJobClass.Testing;

    /// <summary>The computed hourly rate ($/hr) for this box's flavour, captured at open time (the price book result).</summary>
    public decimal HourlyRate { get; set; }

    /// <summary>When the box was provisioned (the cost clock starts here).</summary>
    public DateTime StartedUtc { get; set; }

    /// <summary>When the box was torn down (the cost clock stops here), or null while still running.</summary>
    public DateTime? EndedUtc { get; set; }

    /// <summary>
    /// The total computed cost ($) once closed: <see cref="HourlyRate"/> x hours(Started->Ended), rounded to
    /// 4 dp. Null while open (rollups accrue an open box's cost to "now" on the fly).
    /// </summary>
    public decimal? ComputedCost { get; set; }

    /// <summary>True when this box was a CPU-only flavour (metered cost model), false for a GPU flavour.</summary>
    public bool IsCpuOnly { get; set; }

    /// <summary>Free-form note (e.g. why a close was a no-op, or a manual adjustment annotation).</summary>
    [StringLength(400)]
    public string? Notes { get; set; }
}
