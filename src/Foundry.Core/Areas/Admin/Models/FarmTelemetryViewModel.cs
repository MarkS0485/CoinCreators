using Foundry.Core.Models.Build;

namespace Foundry.Core.Areas.Admin.Models;

/// <summary>The high-level kind of a build box, for the telemetry grouping/badge.</summary>
public enum BoxKind
{
    /// <summary>The in-app library (in-process BuildWorker), capacity 1.</summary>
    Internal,

    /// <summary>A static, admin-registered Forge build box (e.g. the Norway / Canada boxes).</summary>
    Forge,

    /// <summary>An on-demand cloud box (has a CloudBoxId)  -  the only kind that can be terminated here.</summary>
    Cloud,
}

/// <summary>
/// One live row on the farm-telemetry board: a build box with its kind, liveness, hardware, current load and
///  -  for cloud boxes  -  its captured hourly rate and accrued lifetime spend.
/// </summary>
/// <param name="Id">The RemoteServer row id.</param>
/// <param name="Name">The box's display name.</param>
/// <param name="Kind">Internal / Forge / Cloud.</param>
/// <param name="Enabled">Operator master switch (a disabled box is never assigned work).</param>
/// <param name="Status">The box's liveness status.</param>
/// <param name="LastHeartbeatUtc">The freshest heartbeat (persisted  live registry), or null.</param>
/// <param name="Cores">Hardware cores.</param>
/// <param name="RamGb">Hardware RAM (GB).</param>
/// <param name="Capacity">Concurrent build slots.</param>
/// <param name="InFlight">Builds currently assigned and not yet terminal ("current job" load).</param>
/// <param name="Endpoint">The agent endpoint/host (display only), or null.</param>
/// <param name="Region">The region a cloud box landed in, or null.</param>
/// <param name="CloudBoxId">The provider box id (cloud boxes only), or null.</param>
/// <param name="Tier">The cloud tier, or null.</param>
/// <param name="HourlyRate">The captured $/hr for a cloud box (0 when unknown / non-cloud).</param>
/// <param name="LifetimeSpend">The accrued $ for a cloud box (closed cost, or open cost accrued to now).</param>
public sealed record FarmBoxRow(
    int Id,
    string Name,
    BoxKind Kind,
    bool Enabled,
    RemoteServerStatus Status,
    DateTime? LastHeartbeatUtc,
    int Cores,
    int RamGb,
    int Capacity,
    int InFlight,
    string? Endpoint,
    string? Region,
    string? CloudBoxId,
    string? Tier,
    decimal HourlyRate,
    decimal LifetimeSpend);

/// <summary>
/// The farm-telemetry board: every build box with live load + cost, plus the rolled-up fleet figures. Overlaps
/// the RemoteServers management page on purpose  -  this is the live, cost-aware telemetry view, not CRUD.
/// </summary>
/// <param name="Boxes">All build boxes, Internal first then by name.</param>
/// <param name="LiveHourlyRate">Sum of the captured hourly rate across enabled cloud boxes ($/hr right now).</param>
/// <param name="WindowSpend">Total cloud spend over the summarised window (default: last 30 days).</param>
/// <param name="OpenCloudBoxes">How many cloud cost lines are still open (accruing).</param>
public sealed record FarmTelemetryViewModel(
    IReadOnlyList<FarmBoxRow> Boxes,
    decimal LiveHourlyRate,
    decimal WindowSpend,
    int OpenCloudBoxes);
