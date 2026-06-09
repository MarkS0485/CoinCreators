using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Options;

namespace CoinCreatorsWebsite.Services.Build;

/// <summary>
/// Ensures the upstream base source tree for a coin's base chain exists on disk, cloning it
/// (shallow, at the configured tag) when authorised and absent. Returns the local path the
/// <see cref="IGenerationRunner"/> patches, or <c>null</c> when no tree can be provided (e.g.
/// no path and no repo configured for that base → "automated build not yet available").
/// </summary>
public sealed class BaseTreeProvider(
    IOptionsMonitor<BuildEngineOptions> options,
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

        // 1) Configured path already on disk → use it.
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

        if (string.IsNullOrWhiteSpace(bt.Path) || string.IsNullOrWhiteSpace(bt.Repo) || string.IsNullOrWhiteSpace(bt.Tag))
        {
            log.AppendLine($"Base '{baseName}': cannot auto-clone (need Path + Repo + Tag).");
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
            if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
            {
                log.AppendLine($"Base '{baseName}': clearing non-empty target {path} before clone.");
                Directory.Delete(path, recursive: true);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? path);

            log.AppendLine($"Base '{baseName}': cloning {bt.Repo} @ {bt.Tag} (shallow) → {path} …");
            var (code, output) = await RunGitAsync(
                ["clone", "--depth", "1", "--branch", bt.Tag!, bt.Repo!, path], workingDir: null, ct);
            log.Append(output);
            if (code != 0)
            {
                log.AppendLine($"Base '{baseName}': git clone failed (exit {code}).");
                return null;
            }

            // Best-effort pin to the exact commit. In a depth-1 clone the commit may be unreachable;
            // the tag is sufficient, so we just log and continue.
            if (!string.IsNullOrWhiteSpace(bt.Commit))
            {
                var (cc, co) = await RunGitAsync(["checkout", bt.Commit!], workingDir: path, ct);
                log.Append(co);
                log.AppendLine(cc == 0
                    ? $"Base '{baseName}': checked out pinned commit {bt.Commit}."
                    : $"Base '{baseName}': pinned commit {bt.Commit} not reachable in shallow clone — tag {bt.Tag} is sufficient.");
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
            log.AppendLine($"Base '{baseName}': clone threw — {ex.Message}");
            return null;
        }
    }

    private static bool IsPopulatedTree(string path)
        => Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any();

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
