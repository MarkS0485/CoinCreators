using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Foundry.Core.Models.Build;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// REAL backfill executor for <see cref="BackfillKind.BaseBundlePublish"/>. On a paid box's idle window it
/// ensures EVERY base tree is present on the portal's disk (<see cref="BaseTreeProvider.EnsureAllBaseTreesAsync"/>),
/// then packs all resolved base trees into the artifacts base-bundle tarball
/// (<c>{ArtifactsDir}/{BaseBundleName}.tar.gz</c>, default <c>base-bundle/all.tar.gz</c>) so a freshly-provisioned
/// box can fetch a ready-made bundle from <c>GET /forge/artifacts/{name}</c>.
///
/// The tarball is written ATOMICALLY: built to a temp file in the same directory, then moved over the final
/// path (overwrite) so a reader never sees a half-written bundle. This is PORTAL-SIDE work (it touches only
/// the portal's disk + the artifacts dir); it does not run anything on the cloud box  -  the box is merely the
/// justification that we are inside paid, already-billed capacity.
/// </summary>
public sealed class BaseBundlePublishExecutor(
    BaseTreeProvider baseTrees,
    IOptionsMonitor<BackfillOptions> options,
    IWebHostEnvironment env,
    NotificationDispatcher notifications,
    ILogger<BaseBundlePublishExecutor> logger) : IBackfillExecutor
{
    public BackfillKind Kind => BackfillKind.BaseBundlePublish;

    public async Task<BackfillResult> ExecuteAsync(BackfillTask task, CancellationToken ct)
    {
        var opts = options.CurrentValue;
        var log = new StringBuilder();

        // 1) Ensure every base tree is on the portal's disk (respects AutoClone + per-base clone locks).
        var results = await baseTrees.EnsureAllBaseTreesAsync(log, ct);
        var trees = results.Where(r => r.Succeeded && r.Path is not null).ToList();
        if (trees.Count == 0)
        {
            return BackfillResult.Failure(
                "BaseBundlePublish: no base trees are available on disk (none could be ensured)  -  nothing to bundle.");
        }

        // 2) Resolve the final bundle path under the artifacts directory ({dir}/{BaseBundleName}.tar.gz).
        var finalPath = ResolveBundlePath(opts);
        var bundleDir = Path.GetDirectoryName(finalPath)!;
        Directory.CreateDirectory(bundleDir);

        // 3) Build to a temp file in the SAME directory, then atomically move it over the final path.
        var tempPath = Path.Combine(bundleDir, $".{Path.GetFileName(finalPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
            await using (var tar = new TarWriter(gz, TarEntryFormat.Pax, leaveOpen: false))
            {
                foreach (var tree in trees)
                {
                    ct.ThrowIfCancellationRequested();
                    // Each base tree is placed under its own subdir (the base name) inside the tarball so the
                    // box's BaseTreeResolver finds <FORGE_BASES>/<id>. CreateEntryFromDirectory-style walk.
                    await AddTreeAsync(tar, tree.Name, tree.Path!, ct);
                }
            }

            // Atomic publish: replace any existing bundle in one move.
            File.Move(tempPath, finalPath, overwrite: true);
            var size = new FileInfo(finalPath).Length;
            logger.LogInformation(
                "BaseBundlePublish: wrote base bundle ({Count} base(s), {Size:N0} bytes) -> {Path}.",
                trees.Count, size, finalPath);
            return BackfillResult.Success($"Published base bundle with {trees.Count} base(s) -> {finalPath} ({size:N0} bytes).");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TryDelete(tempPath);
            throw; // keep the task Running + resumable; the scheduler releases the lease
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "BaseBundlePublish: building the base bundle threw.");
            notifications.OpsError(SlackChannelKind.Systems, "BaseBundlePublish: building the base bundle threw", ex);
            TryDelete(tempPath);
            return BackfillResult.Failure("BaseBundlePublish: " + ex.Message);
        }
    }

    /// <summary>Resolve <c>{ArtifactsDir}/{BaseBundleName}.tar.gz</c>, the artifacts dir relative to the content root.</summary>
    private string ResolveBundlePath(BackfillOptions opts)
    {
        var root = opts.ArtifactsDirectory;
        if (!Path.IsPathRooted(root))
        {
            root = Path.Combine(env.ContentRootPath, root);
        }
        var name = string.IsNullOrWhiteSpace(opts.BaseBundleName) ? "base-bundle/all" : opts.BaseBundleName.Trim().Trim('/');
        return Path.GetFullPath(Path.Combine(root, name + ".tar.gz"));
    }

    /// <summary>Recursively add a directory's files to the tar under <paramref name="rootEntryName"/>.</summary>
    private static async Task AddTreeAsync(TarWriter tar, string rootEntryName, string treePath, CancellationToken ct)
    {
        var fullRoot = Path.GetFullPath(treePath);
        foreach (var file in Directory.EnumerateFiles(fullRoot, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(fullRoot, file).Replace('\\', '/');
            var entryName = $"{rootEntryName}/{rel}";
            await tar.WriteEntryAsync(file, entryName, ct);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // best-effort cleanup of the temp file
        }
    }
}
