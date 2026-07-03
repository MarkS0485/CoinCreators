namespace Foundry.Core.Services.Forge;

/// <summary>
/// A read-only snapshot of a connected (or recently connected) Forge build agent, for the admin view.
/// Carries no secret material.
/// </summary>
public sealed record ForgeAgentSnapshot(
    string AgentId,
    IReadOnlyList<string> Verbs,
    DateTime ConnectedUtc,
    DateTime LastSeenUtc,
    bool Connected);

/// <summary>
/// Tracks which Forge build agents are currently connected over the command channel (singleton,
/// thread-safe). Identity is by <c>agentId</c> from the authenticated Hello frame, NOT by socket  -  a
/// reconnecting agent replaces its prior live connection. Exposes a read-only snapshot for the admin
/// console and is the lookup the dispatcher uses to pick a live agent for a job.
///
/// The connection object itself is intentionally <c>object</c> at this interface so the contract stays
/// free of the Forge.Protocol types (which are #if-compiled). The concrete implementation stores the
/// real connection handle and the dispatcher casts it back under <c>FORGE_LIB</c>.
/// </summary>
public interface IForgeAgentRegistry
{
    /// <summary>Read-only snapshot of all known agents (connected first), for the admin view. No secrets.</summary>
    IReadOnlyList<ForgeAgentSnapshot> Snapshot();

    /// <summary>The set of <c>agentId</c>s currently holding a live connection.</summary>
    IReadOnlyCollection<string> ConnectedAgentIds { get; }
}
