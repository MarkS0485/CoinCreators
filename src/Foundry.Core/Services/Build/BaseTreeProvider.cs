using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Build;

/// <summary>
/// Ensures the upstream base source tree for a coin's base chain exists on disk, cloning it
/// (shallow, at the configured tag  -  or by fetching the pinned commit for tag-less bases) when
/// authorised and absent. Returns the local path the
/// <see cref="IGenerationRunner"/> patches, or <c>null</c> when no tree can be provided (e.g.
/// no path and no repo configured for that base -> "automated build not yet available").
/// </summary>
public sealed class BaseTreeProvider(
    IOptionsMonitor<BuildEngineOptions> options,
    NotificationDispatcher notifications,
    ILogger<BaseTreeProvider> logger)
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> CloneLocks =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Resolve (and if needed clone) the base tree for <paramref name="baseName"/> (e.g. "Bitcoin").
    /// Appends progress to <paramref name="log"/>. Returns the local tree path, or null if unavailable.
    /// </summary>
    public async Task<string?> EnsureBaseTreeAsync(string baseName, StringBuilder log, CancellationToken ct = default)
    {
        var opts = options.CurrentValue;
        if (!opts.BaseTrees.TryGetValue(baseName, out var bt))
        {
            log.AppendLine($"Base '{baseName}': no BuildEngine:BaseTrees entry configured.");
            return null;
        }

        // 1) Configured path already on disk -> use it.
        if (!string.IsNullOrWhiteSpace(bt.Path) && IsPopulatedTree(bt.Path))
        {
            log.AppendLine($"Base '{baseName}': using existing tree at {bt.Path}.");
            return bt.Path;
        }

        // 2) AutoClone path: need a target path + a repo/tag.
        if (!opts.AutoClone)
        {
            log.AppendLine($"Base '{baseName}': not on disk and AutoClone is disabled.");
            return null;
        }

        if (string.IsNullOrWhiteSpace(bt.Path) || !bt.CanAutoClone(opts.AutoClone))
        {
            log.AppendLine($"Base '{baseName}': cannot auto-clone (need Path + Repo + Tag/Commit).");
            return null;
        }

        var gate = CloneLocks.GetOrAdd(baseName, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            // Re-check after acquiring the lock (another job may have just cloned it).
            if (IsPopulatedTree(bt.Path))
            {
                log.AppendLine($"Base '{baseName}': tree appeared at {bt.Path} (cloned concurrently).");
                return bt.Path;
            }

            return await CloneAsync(baseName, bt, log, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<string?> CloneAsync(string baseName, BaseTreeOptions bt, StringBuilder log, CancellationToken ct)
    {
        var path = bt.Path!;
        try
        {
            // Clean a stale/partial directory so the clone target is empty.
            // CA3003: 'path' is an admin-configured base-tree location (BaseTreeOptions), never raw client input.
#pragma warning disable CA3003
            if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
            {
                log.AppendLine($"Base '{baseName}': clearing non-empty target {path} before clone.");
                Directory.Delete(path, recursive: true);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? path);
#pragma warning restore CA3003

            if (!string.IsNullOrWhiteSpace(bt.Tag))
            {
                // Tagged base: shallow clone at the tag, then best-effort pin to the exact commit.
                log.AppendLine($"Base '{baseName}': cloning {bt.Repo} @ {bt.Tag} (shallow) -> {path} ...");
                var (code, output) = await RunGitAsync(
                    ["clone", "--depth", "1", "--branch", bt.Tag!, bt.Repo!, path], workingDir: null, ct);
                log.Append(output);
                if (code != 0)
                {
                    log.AppendLine($"Base '{baseName}': git clone failed (exit {code}).");
                    return null;
                }

                // In a depth-1 clone the pinned commit may be unreachable; the tag is sufficient, so log + continue.
                if (!string.IsNullOrWhiteSpace(bt.Commit))
                {
                    var (cc, co) = await RunGitAsync(["checkout", bt.Commit!], workingDir: path, ct);
                    log.Append(co);
                    log.AppendLine(cc == 0
                        ? $"Base '{baseName}': checked out pinned commit {bt.Commit}."
                        : $"Base '{baseName}': pinned commit {bt.Commit} not reachable in shallow clone  -  tag {bt.Tag} is sufficient.");
                }
            }
            else
            {
                // Commit-only base (no release tag): shallow-fetch the exact pinned SHA. Hosts like GitHub
                // serve a `fetch <sha>` for any reachable commit, so this stays depth-1 and pins precisely.
                log.AppendLine($"Base '{baseName}': fetching {bt.Repo} @ commit {bt.Commit} (shallow) -> {path} ...");
                foreach (var (step, args, wd) in new (string, string[], string?)[]
                         {
                             ("init", ["init", path], null),
                             ("remote", ["remote", "add", "origin", bt.Repo!], path),
                             ("fetch", ["fetch", "--depth", "1", "origin", bt.Commit!], path),
                             ("checkout", ["checkout", "FETCH_HEAD"], path),
                         })
                {
                    var (code, output) = await RunGitAsync(args, workingDir: wd, ct);
                    log.Append(output);
                    if (code != 0)
                    {
                        log.AppendLine($"Base '{baseName}': git {step} failed (exit {code}).");
                        return null;
                    }
                }
                log.AppendLine($"Base '{baseName}': checked out pinned commit {bt.Commit}.");
            }

            if (!IsPopulatedTree(path))
            {
                log.AppendLine($"Base '{baseName}': clone completed but tree looks empty at {path}.");
                return null;
            }

            log.AppendLine($"Base '{baseName}': clone ready at {path}.");
            return path;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Cloning base tree {Base} failed", baseName);
            notifications.OpsError(SlackChannelKind.Forge, $"Cloning base tree {baseName} failed", ex);
            log.AppendLine($"Base '{baseName}': clone threw  -  {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// The full set of base repos that can be cloned, derived from <c>BuildEngine:BaseTrees</c>. Each entry
    /// carries the upstream repo + tag (+ optional pinned commit) and the <see cref="BaseRepoManifestEntry.TargetSubdir"/>
    /// a build box must clone it into so the agent's <c>BaseTreeResolver</c> finds it under <c>FORGE_BASES</c>.
    /// Entries lacking a repo (no upstream to clone) are SKIPPED and surfaced via <paramref name="skipped"/>.
    /// Pure + deterministic (config-ordered): safe to render into a boot script or call from a backfill.
    /// </summary>
    public IReadOnlyList<BaseRepoManifestEntry> Manifest(out IReadOnlyList<string> skipped)
    {
        var entries = new List<BaseRepoManifestEntry>();
        var dropped = new List<string>();

        foreach (var (name, bt) in options.CurrentValue.BaseTrees)
        {
            if (string.IsNullOrWhiteSpace(bt.Repo))
            {
                dropped.Add(name);
                continue;
            }

            entries.Add(new BaseRepoManifestEntry(
                Name: name,
                Repo: bt.Repo!.Trim(),
                Tag: string.IsNullOrWhiteSpace(bt.Tag) ? null : bt.Tag!.Trim(),
                Commit: string.IsNullOrWhiteSpace(bt.Commit) ? null : bt.Commit!.Trim(),
                TargetSubdir: TargetSubdirFor(name)));
        }

        skipped = dropped;
        return entries;
    }

    /// <summary>Convenience overload of <see cref="Manifest(out IReadOnlyList{string})"/> that drops the skip list.</summary>
    public IReadOnlyList<BaseRepoManifestEntry> Manifest() => Manifest(out _);

    /// <summary>
    /// Ensure EVERY base in the manifest is present on the PORTAL'S disk (the base-bundle producer / fat-box /
    /// backfill calls this on demand to guarantee all bases are cloned). Iterates the manifest and defers to
    /// <see cref="EnsureBaseTreeAsync"/> for each (so it respects <c>AutoClone</c> and the per-base clone lock),
    /// continuing on individual failures. Returns a per-base summary. NOT run automatically at startup.
    /// </summary>
    public async Task<IReadOnlyList<EnsureBaseResult>> EnsureAllBaseTreesAsync(StringBuilder log, CancellationToken ct = default)
    {
        var results = new List<EnsureBaseResult>();
        var manifest = Manifest(out var skipped);

        foreach (var name in skipped)
        {
            log.AppendLine($"Base '{name}': skipped (no Repo configured).");
            results.Add(new EnsureBaseResult(name, Path: null, Succeeded: false, Skipped: true));
        }

        foreach (var entry in manifest)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var path = await EnsureBaseTreeAsync(entry.Name, log, ct);
                results.Add(new EnsureBaseResult(entry.Name, path, Succeeded: path is not null, Skipped: false));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "EnsureAllBaseTrees: base {Base} threw", entry.Name);
                notifications.OpsError(SlackChannelKind.Forge, $"EnsureAllBaseTrees: base {entry.Name} threw", ex);
                log.AppendLine($"Base '{entry.Name}': ensure threw  -  {ex.Message}");
                results.Add(new EnsureBaseResult(entry.Name, Path: null, Succeeded: false, Skipped: false));
            }
        }

        return results;
    }

    /// <summary>
    /// The folder name a base must be cloned into under <c>FORGE_BASES</c> on a build box. The agent's
    /// <c>BaseTreeResolver</c> keys on the recipe base id (the catalog name / BaseTrees key, e.g. <c>Bitcoin</c>,
    /// <c>eCash</c>) and looks for <c>&lt;FORGE_BASES&gt;/base-&lt;id&gt;</c> then <c>&lt;FORGE_BASES&gt;/&lt;id&gt;</c>,
    /// so the subdir is the base name verbatim (the resolver's second candidate).
    /// </summary>
    private static string TargetSubdirFor(string baseName) => baseName;

    /// <summary>
    /// A directory counts as a usable base tree only if it has a CHECKED-OUT working tree  -  i.e. at
    /// least one entry other than <c>.git</c>. A lone <c>.git/</c> (a clone that created the repo but
    /// whose checkout never completed  -  e.g. interrupted, or killed mid-checkout) must NOT pass: it
    /// would be handed to the patcher as "ready", which then can't find the source it needs
    /// (<c>src/chainparams.cpp</c> etc.) and the build fails with a confusing missing-path error.
    /// Returning false for a <c>.git</c>-only stub lets AutoClone clear it and re-clone it properly.
    /// </summary>
    // CA3003: 'path' is a system/admin-configured base-tree location, never raw client input.
#pragma warning disable CA3003
    private static bool IsPopulatedTree(string path)
        => Directory.Exists(path)
           && Directory.EnumerateFileSystemEntries(path)
               .Any(e => !string.Equals(Path.GetFileName(e), ".git", StringComparison.OrdinalIgnoreCase));
#pragma warning restore CA3003

    private static async Task<(int Code, string Output)> RunGitAsync(
        IReadOnlyList<string> args, string? workingDir, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (!string.IsNullOrEmpty(workingDir))
        {
            psi.WorkingDirectory = workingDir;
        }
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var proc = new Process { StartInfo = psi };
        var sb = new StringBuilder();
        proc.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (sb) sb.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (sb) sb.AppendLine(e.Data); };

        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        await proc.WaitForExitAsync(ct);
        return (proc.ExitCode, sb.ToString());
    }
}

/// <summary>
/// One cloneable base repo from <c>BuildEngine:BaseTrees</c>: the upstream repo + tag (+ optional pinned
/// commit) and the folder name it must be cloned into under <c>FORGE_BASES</c> so the build agent finds it.
/// </summary>
/// <param name="Name">The base name / catalog key (e.g. <c>Bitcoin</c>, <c>eCash</c>).</param>
/// <param name="Repo">Upstream git repo URL (always present  -  entries without one are excluded from the manifest).</param>
/// <param name="Tag">Tag to shallow-clone (<c>--branch</c>), or null when the base is pinned by commit only.</param>
/// <param name="Commit">Pinned commit (best-effort checkout after a shallow clone), or null.</param>
/// <param name="TargetSubdir">Folder under <c>FORGE_BASES</c> to clone into (the base name verbatim).</param>
public sealed record BaseRepoManifestEntry(
    string Name,
    string Repo,
    string? Tag,
    string? Commit,
    string TargetSubdir);

/// <summary>Per-base outcome of <see cref="BaseTreeProvider.EnsureAllBaseTreesAsync"/>.</summary>
/// <param name="Name">The base name.</param>
/// <param name="Path">The resolved on-disk tree path, or null when it could not be provided.</param>
/// <param name="Succeeded">True when a usable tree is on disk for this base.</param>
/// <param name="Skipped">True when the base carried no repo and was not attempted.</param>
public sealed record EnsureBaseResult(string Name, string? Path, bool Succeeded, bool Skipped);
