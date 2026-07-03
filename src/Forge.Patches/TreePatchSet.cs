using System.Text;

namespace Forge.Patches;

/// <summary>One file's role in a coin patch: a modification of an upstream file, or a Forge-added file.</summary>
public enum PatchEntryKind
{
    /// <summary>The file exists in both the base and the coin tree and was changed.</summary>
    Modified,

    /// <summary>The file exists only in the coin tree (e.g. <c>genesis.json</c>, <c>COIN.md</c>).</summary>
    Added,
}

/// <summary>A single file's contribution to a coin patch.</summary>
public sealed record PatchEntry(string RelativePath, PatchEntryKind Kind);

/// <summary>
/// Produces a coin's <b>patch set</b>: a standard multi-file unified diff between an upstream base
/// tree and the generated coin tree, scoped to exactly the files Forge changed or added. The result is
/// a single <c>.patch</c> string (each file separated by its <c>diff --git</c> header) that re-applies
/// onto a fresh upstream checkout with <see cref="PatchApplier"/> (or <c>git apply -p1</c>). This is the
/// audit/diff artifact that travels with a coin  -  the visible "what Forge did to upstream".
/// </summary>
public static class TreePatchSet
{
    /// <summary>
    /// Builds the patch for the given <paramref name="entries"/> (typically the generator's
    /// <c>GeneratedFile</c> list mapped to <see cref="PatchEntry"/>). <paramref name="baseTreeRoot"/> is
    /// the upstream tree; <paramref name="coinTreeRoot"/> is the generated tree. Files whose content is
    /// unchanged contribute nothing. Returns an empty string if nothing differs.
    /// </summary>
    public static string Create(string baseTreeRoot, string coinTreeRoot, IEnumerable<PatchEntry> entries)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseTreeRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(coinTreeRoot);
        ArgumentNullException.ThrowIfNull(entries);

        var sb = new StringBuilder();
        foreach (PatchEntry e in entries.OrderBy(e => e.RelativePath, StringComparer.Ordinal))
        {
            string rel = e.RelativePath.Replace('\\', '/');
            string coinPath = Path.Combine(coinTreeRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(coinPath))
            {
                continue; // listed but not present; skip rather than fail the whole patch
            }

            string newText = File.ReadAllText(coinPath);

            if (e.Kind == PatchEntryKind.Added)
            {
                string? add = UnifiedDiff.Generate(oldPath: null, newPath: rel, oldText: "", newText: newText);
                if (add is not null) { sb.Append(add); }
                continue;
            }

            string basePath = Path.Combine(baseTreeRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            string oldText = File.Exists(basePath) ? File.ReadAllText(basePath) : "";
            string? block = UnifiedDiff.Generate(oldPath: rel, newPath: rel, oldText: oldText, newText: newText);
            if (block is not null) { sb.Append(block); }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Builds a patch by walking the whole coin tree and diffing every file against the base tree
    /// (a file absent from the base is treated as <see cref="PatchEntryKind.Added"/>). Use this when no
    /// explicit changed-file list is available  -  e.g. the standalone <c>forge patchset</c> on two trees.
    /// VCS/build noise (<c>.git</c>, <c>build</c>, <c>bin</c>, <c>obj</c>, <c>.libs</c>) is skipped.
    /// </summary>
    public static string CreateFullTree(string baseTreeRoot, string coinTreeRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseTreeRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(coinTreeRoot);

        var entries = new List<PatchEntry>();
        var coinRoot = new DirectoryInfo(coinTreeRoot);
        foreach (FileInfo f in coinRoot.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(coinTreeRoot, f.FullName).Replace('\\', '/');
            if (IsNoise(rel))
            {
                continue;
            }

            string basePath = Path.Combine(baseTreeRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            entries.Add(new PatchEntry(rel, File.Exists(basePath) ? PatchEntryKind.Modified : PatchEntryKind.Added));
        }

        return Create(baseTreeRoot, coinTreeRoot, entries);
    }

    private static bool IsNoise(string relativePath)
    {
        foreach (string seg in relativePath.Split('/'))
        {
            if (seg is ".git" or "build" or "bin" or "obj" or ".libs" or "depends")
            {
                return true;
            }
        }

        return false;
    }
}
