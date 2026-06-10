using Forge.Core;
using Forge.Patches;
using Forge.Protocol;
using Forge.Update;

namespace Forge.Agent;

/// <summary>
/// Executes a typed <see cref="JobRequest"/> against the Forge engine and the box's build tooling,
/// streaming progress through a log callback. This is the ONLY place the agent acts on a request: the
/// verb set is closed (<see cref="JobVerb"/>) and every parameter is validated — a peer can ask for a
/// build/update/patchset/publish, never "run this shell string". Compile/publish shell out only to a
/// pre-configured, operator-set hook script (never a path taken from the wire).
/// </summary>
public sealed class JobRunner
{
    private readonly GenerationPipeline _pipeline;
    private readonly IBaseTreeResolver _bases;
    private readonly string _workRoot;
    private readonly string? _buildHook;
    private readonly string? _publishHook;

    /// <summary>Creates a runner. <paramref name="buildHook"/>/<paramref name="publishHook"/> are operator-configured scripts (or null to disable those verbs).</summary>
    public JobRunner(GenerationPipeline pipeline, IBaseTreeResolver bases, string workRoot,
        string? buildHook = null, string? publishHook = null)
    {
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
        _bases = bases ?? throw new ArgumentNullException(nameof(bases));
        _workRoot = !string.IsNullOrWhiteSpace(workRoot) ? workRoot : throw new ArgumentNullException(nameof(workRoot));
        _buildHook = buildHook;
        _publishHook = publishHook;
    }

    /// <summary>Runs <paramref name="job"/>, forwarding each output line via <paramref name="log"/>(stream, text).</summary>
    public async Task<JobResult> RunAsync(JobRequest job, Func<string, string, Task> log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(log);

        try
        {
            return job.Verb switch
            {
                JobVerb.Status => Result(job, "ok", 0, "ready"),
                JobVerb.Patchset => await RunPatchsetAsync(job, log).ConfigureAwait(false),
                JobVerb.Update => await RunUpdateAsync(job, log).ConfigureAwait(false),
                JobVerb.Build => await RunBuildAsync(job, log, ct).ConfigureAwait(false),
                JobVerb.Publish => await RunPublishAsync(job, log, ct).ConfigureAwait(false),
                _ => Result(job, "failed", 1, "unsupported verb"),
            };
        }
        catch (Exception ex) when (ex is IOException or FormatException or InvalidOperationException
            or ArgumentException or DirectoryNotFoundException or KeyNotFoundException or OverflowException)
        {
            await log("stderr", ex.Message).ConfigureAwait(false);
            return Result(job, "failed", 1, ex.Message);
        }
    }

    private async Task<JobResult> RunPatchsetAsync(JobRequest job, Func<string, string, Task> log)
    {
        (CoinSpec spec, string baseTree, string outDir) = Prepare(job);
        await log("status", $"generating {spec.Identity.Name} against {Path.GetFileName(baseTree)}").ConfigureAwait(false);

        GenerationResult r = _pipeline.Run(spec, baseTree, outDir);
        if (!r.Success)
        {
            return Result(job, "failed", 1, string.Join("; ", r.Diagnostics.Select(d => d.ToString())));
        }

        string patch = TreePatchSet.Create(baseTree, outDir, ToEntries(r.Files, baseTree));
        await log("status", $"patch set {patch.Length} bytes").ConfigureAwait(false);
        return Result(job, "ok", 0, $"{r.Files.Count} files", patch);
    }

    private async Task<JobResult> RunUpdateAsync(JobRequest job, Func<string, string, Task> log)
    {
        CoinSpec spec = RecipeLoader.Parse(Require(job.RecipeJson, "recipeJson"));
        string newBase = _bases.Resolve(Require(job.BaseId, "baseId"), job.BaseRef);
        string? prevBase = job.PreviousBaseRef is null ? null : _bases.Resolve(Require(job.BaseId, "baseId"), job.PreviousBaseRef);
        string outDir = JobOut(job);

        UpdateOutcome o = new CoinUpdater(_pipeline).Update(spec, newBase, outDir, prevBase);
        foreach (string f in o.UpstreamChangedFiles)
        {
            await log("status", $"upstream changed: {f}").ConfigureAwait(false);
        }

        string status = o.Status switch
        {
            UpdateStatus.Updated => "updated",
            UpdateStatus.UpToDate => "uptodate",
            UpdateStatus.BlockedOnUpstream => "blocked-on-upstream",
            _ => "failed",
        };
        int exit = o.Status switch
        {
            UpdateStatus.Updated or UpdateStatus.UpToDate => 0,
            UpdateStatus.BlockedOnUpstream => 3,
            _ => 1,
        };
        return Result(job, status, exit, string.Join("; ", o.Diagnostics), o.Producible ? o.Patch : null);
    }

    private async Task<JobResult> RunBuildAsync(JobRequest job, Func<string, string, Task> log, CancellationToken ct)
    {
        (CoinSpec spec, string baseTree, string outDir) = Prepare(job);
        GenerationResult r = _pipeline.Run(spec, baseTree, outDir);
        if (!r.Success)
        {
            return Result(job, "failed", 1, string.Join("; ", r.Diagnostics.Select(d => d.ToString())));
        }

        await log("status", $"generated {r.Files.Count} files into {outDir}").ConfigureAwait(false);

        if (_buildHook is null)
        {
            return Result(job, "ok", 0, "generated (no compile hook configured)");
        }

        // The operator-configured build hook compiles the tree (cmake/autotools/container per coin).
        int code = await ProcessRunner.RunAsync(_buildHook, [outDir, spec.Algorithm], _workRoot, log, ct).ConfigureAwait(false);
        return code == 0
            ? Result(job, "ok", 0, "built")
            : Result(job, "failed", code, $"build hook exited {code}");
    }

    private async Task<JobResult> RunPublishAsync(JobRequest job, Func<string, string, Task> log, CancellationToken ct)
    {
        if (_publishHook is null)
        {
            return Result(job, "failed", 1, "no publish hook configured");
        }

        string outDir = JobOut(job);
        string coinId = Require(job.CoinId, "coinId");
        int code = await ProcessRunner.RunAsync(_publishHook, [outDir, coinId, job.PublishJson ?? ""], _workRoot, log, ct).ConfigureAwait(false);
        return code == 0
            ? Result(job, "ok", 0, "published")
            : Result(job, "failed", code, $"publish hook exited {code}");
    }

    private (CoinSpec Spec, string BaseTree, string OutDir) Prepare(JobRequest job)
    {
        CoinSpec spec = RecipeLoader.Parse(Require(job.RecipeJson, "recipeJson"));
        string baseTree = _bases.Resolve(Require(job.BaseId, "baseId"), job.BaseRef);
        return (spec, baseTree, JobOut(job));
    }

    private string JobOut(JobRequest job)
    {
        // jobId is wire-controlled and used as a directory name. Reject anything that isn't a plain slug,
        // then re-confirm with a canonical-path containment check (GetInvalidFileNameChars differs per OS,
        // so the string check alone is not authoritative on Linux).
        string id = job.JobId;
        if (string.IsNullOrWhiteSpace(id) || id.Length > 128 || id.Contains("..", StringComparison.Ordinal)
            || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            throw new ArgumentException($"invalid jobId '{id}'");
        }

        string root = Path.GetFullPath(_workRoot);
        string full = Path.GetFullPath(Path.Combine(root, id));
        if (full != root && !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException($"jobId '{id}' escapes the work root");
        }

        return full;
    }

    private static IReadOnlyList<PatchEntry> ToEntries(IReadOnlyList<GeneratedFile> files, string baseTreeRoot) =>
        [.. files.Select(f => new PatchEntry(
            f.RelativePath,
            File.Exists(Path.Combine(baseTreeRoot, f.RelativePath.Replace('/', Path.DirectorySeparatorChar)))
                ? PatchEntryKind.Modified
                : PatchEntryKind.Added))];

    private static string Require(string? value, string name) =>
        !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException($"missing required field '{name}'");

    private static JobResult Result(JobRequest job, string status, int exitCode, string? message, string? patch = null) =>
        new() { JobId = job.JobId, Status = status, ExitCode = exitCode, Message = message, Patch = patch };
}
