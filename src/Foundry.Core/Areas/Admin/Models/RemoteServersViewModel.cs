using Foundry.Core.Models.Build;

namespace Foundry.Core.Areas.Admin.Models;

/// <summary>
/// Operator view of the build-box (RemoteServer) table: the in-app library (Internal, capacity 1) and any
/// remote Forge agents (capacity sized by hardware), with live free-slot/heartbeat state.
/// </summary>
public sealed record RemoteServersIndexViewModel(IReadOnlyList<RemoteServerRow> Servers)
{
    /// <summary>Whether the "Provision cloud server" button is shown (cloud farm compiled in + Hyperstack on).</summary>
    public bool CloudAvailable { get; init; }
}

/// <summary>One build box as shown to the operator.</summary>
public sealed record RemoteServerRow(
    int Id,
    string Name,
    RemoteServerKind Kind,
    string? AgentId,
    string? Endpoint,
    int Cores,
    int RamGb,
    int Capacity,
    int InFlight,
    int FreeSlots,
    bool Enabled,
    RemoteServerStatus Status,
    DateTime? LastHeartbeatUtc,
    string AllowedVerbsCsv,
    string AllowedBasesCsv,
    string? CloudBoxId = null,
    string? Tier = null,
    string? Region = null,
    DateTime? CloudProvisionedUtc = null)
{
    /// <summary>The Internal box (the in-app library) is non-deletable and capacity-locked at 1.</summary>
    public bool IsInternal => Kind == RemoteServerKind.Internal;

    /// <summary>True when this row tracks an on-demand cloud (Hyperstack) box  -  i.e. it carries a provider box id.</summary>
    public bool IsCloud => !string.IsNullOrWhiteSpace(CloudBoxId);
}

/// <summary>Create/Edit form for a build box.</summary>
public sealed record RemoteServerEditViewModel
{
    public int Id { get; init; }
    public bool IsNew { get; init; }
    public bool IsInternal { get; init; }

    public string Name { get; init; } = string.Empty;
    public string? Endpoint { get; init; }
    public int Cores { get; init; }
    public int RamGb { get; init; }
    public string AllowedVerbsCsv { get; init; } = string.Empty;
    public string AllowedBasesCsv { get; init; } = string.Empty;
    public bool Enabled { get; init; } = true;
}
