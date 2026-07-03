using Forge.Core;
using Forge.Patches;

namespace Forge.Update;

/// <summary>The classification of an update attempt against a newer upstream base.</summary>
public enum UpdateStatus
{
    /// <summary>Upstream changed one or more of the coin's patched files and Forge re-applied cleanly  -  a fresh wallet was produced.</summary>
    Updated,

    /// <summary>Upstream did not touch any of the coin's patched files, so the regenerated wallet is unchanged.</summary>
    UpToDate,

    /// <summary>Upstream moved or removed an anchor Forge depends on, so generation could not be re-applied. Wait for upstream (or update the generator).</summary>
    BlockedOnUpstream,

    /// <summary>Generation failed for a reason other than upstream drift (recipe/validation error).</summary>
    Failed,
}

/// <summary>The result of <see cref="CoinUpdater.Update"/>.</summary>
/// <param name="Status">How the attempt was classified.</param>
/// <param name="Patch">The coin's patch set against the new base (empty on failure)  -  the diff artifact to publish.</param>
/// <param name="UpstreamChangedFiles">The coin's patched files whose upstream content changed since the previous base (the drift absorbed). Empty unless a previous base was supplied.</param>
/// <param name="Genesis">Per-network genesis block hash of the regenerated coin (managed-mine bases only; empty for compile-and-mine).</param>
/// <param name="Diagnostics">Human-readable diagnostics from the generation run.</param>
public sealed record UpdateOutcome(
    UpdateStatus Status,
    string Patch,
    IReadOnlyList<string> UpstreamChangedFiles,
    IReadOnlyDictionary<string, string> Genesis,
    IReadOnlyList<string> Diagnostics)
{
    /// <summary>True when a buildable, up-to-date tree was produced (<see cref="UpdateStatus.Updated"/> or <see cref="UpdateStatus.UpToDate"/>).</summary>
    public bool Producible => Status is UpdateStatus.Updated or UpdateStatus.UpToDate;
}

/// <summary>
/// The headless <b>update engine</b>: re-derives a coin against a <i>newer upstream base</i> and
/// classifies the outcome. This is the ingress a portal's <c>UpdateCodeSource(orderId)</c> calls  -
/// resolve the order's recipe + the latest upstream base tree, hand them here, then (on
/// <see cref="UpdateOutcome.Producible"/>) run the portal's existing compile + GitHub-republish steps.
///
/// <para>
/// <b>Re-generation IS the update.</b> Forge patches a base by exact anchors, so re-running a coin's
/// recipe against a newer base either re-applies cleanly (<see cref="UpdateStatus.Updated"/> /
/// <see cref="UpdateStatus.UpToDate"/>) or fails loudly when upstream moved/removed an anchor
/// (<see cref="UpdateStatus.BlockedOnUpstream"/>). So a coin's buildability "depends only on upstream":
/// when it breaks, the fix is to wait for upstream or to update that base's generator  -  never silent
/// drift. The patch set (Forge's changes vs the new upstream) is emitted alongside as the audit artifact.
/// </para>
/// </summary>
public sealed class CoinUpdater
{
    private readonly GenerationPipeline _pipeline;

    /// <summary>Creates an updater over a configured generation pipeline (the same one used for first-build).</summary>
    public CoinUpdater(GenerationPipeline pipeline)
    {
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
    }

    /// <summary>
    /// Re-generates <paramref name="spec"/> against <paramref name="newBaseTreePath"/> (a fresh upstream
    /// checkout) into <paramref name="outputPath"/>. When <paramref name="previousBaseTreePath"/> is
    /// supplied, the outcome distinguishes <see cref="UpdateStatus.Updated"/> (upstream touched a patched
    /// file) from <see cref="UpdateStatus.UpToDate"/> (it did not).
    /// </summary>
    public UpdateOutcome Update(
        CoinSpec spec, string newBaseTreePath, string outputPath, string? previousBaseTreePath = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentException.ThrowIfNullOrWhiteSpace(newBaseTreePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        GenerationResult result = _pipeline.Run(spec, newBaseTreePath, outputPath);
        var diagnostics = result.Diagnostics.Select(d => d.ToString()).ToList();

        if (!result.Success)
        {
            bool blocked = result.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error && d.Code == "patch");
            return new UpdateOutcome(
                blocked ? UpdateStatus.BlockedOnUpstream : UpdateStatus.Failed,
                Patch: "", UpstreamChangedFiles: [], Genesis: EmptyGenesis, Diagnostics: diagnostics);
        }

        // Classify each touched file as a modification of an upstream file or a Forge-added file.
        var entries = result.Files
            .Select(f => new PatchEntry(
                f.RelativePath,
                File.Exists(ResolveBasePath(newBaseTreePath, f.RelativePath))
                    ? PatchEntryKind.Modified
                    : PatchEntryKind.Added))
            .ToList();

        string patch = TreePatchSet.Create(newBaseTreePath, outputPath, entries);

        var changed = new List<string>();
        var status = UpdateStatus.Updated;
        if (!string.IsNullOrWhiteSpace(previousBaseTreePath))
        {
            changed = entries
                .Where(e => e.Kind == PatchEntryKind.Modified)
                .Where(e => UpstreamFileChanged(previousBaseTreePath!, newBaseTreePath, e.RelativePath))
                .Select(e => e.RelativePath)
                .ToList();
            if (changed.Count == 0)
            {
                status = UpdateStatus.UpToDate;
            }
        }

        var genesis = result.Genesis.ToDictionary(kv => kv.Key, kv => kv.Value.BlockHashHex, StringComparer.Ordinal);
        return new UpdateOutcome(status, patch, changed, genesis, diagnostics);
    }

    private static readonly IReadOnlyDictionary<string, string> EmptyGenesis =
        new Dictionary<string, string>(StringComparer.Ordinal);

    private static string ResolveBasePath(string root, string relativePath) =>
        Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));

    private static bool UpstreamFileChanged(string prevRoot, string newRoot, string relativePath)
    {
        string a = ResolveBasePath(prevRoot, relativePath);
        string b = ResolveBasePath(newRoot, relativePath);
        if (!File.Exists(a) || !File.Exists(b))
        {
            return true; // appeared/disappeared upstream  -  a change worth surfacing
        }

        return !string.Equals(File.ReadAllText(a), File.ReadAllText(b), StringComparison.Ordinal);
    }
}
