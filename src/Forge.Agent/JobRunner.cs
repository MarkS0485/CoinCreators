using System.Diagnostics.CodeAnalysis;
using Forge.Core;
using Forge.Patches;
using Forge.Protocol;
using Forge.Update;

namespace Forge.Agent;

/// <summary>
/// Executes a typed <see cref="JobRequest"/> against the Forge engine and the box's build tooling,
/// streaming progress through a log callback. This is the ONLY place the agent acts on a request: the
/// verb set is closed (<see cref="JobVerb"/>) and every parameter is validated  -  a peer can ask for a
/// build/update/patchset/publish, never "run this shell string". Compile/publish shell out only to a
/// pre-configured, operator-set hook script (never a path taken from the wire).
/// </summary>
[SuppressMessage("Reliability", "CA1001",
    Justification = "_generationGate is a SemaphoreSlim used only as an async serialization gate; its " +
        "AvailableWaitHandle is never accessed, so it holds no unmanaged resource and needs no disposal. " +
        "JobRunner lives for the process lifetime, so making it IDisposable adds churn for no benefit.")]
public sealed class JobRunner
{
    private readonly GenerationPipeline _pipeline;
    private readonly IBaseTreeResolver _bases;
    private readonly string _workRoot;
    private readonly string? _buildHook;
    private readonly string? _publishHook;
    private readonly SlackSink? _slack;

    /// <summary>
    /// Serialises the in-process GENERATION phase across concurrent jobs  -  the shared
    /// <see cref="GenerationPipeline"/> (and any base-tree clone it triggers) must not run overlapped.
    /// Mirrors the portal BuildWorker's generation gate. The long compile/publish HOOK runs OUTSIDE this
    /// gate, so compiles still parallelise across slots  -  that is the actual throughput win.
    /// </summary>
    private readonly SemaphoreSlim _generationGate = new(1, 1);

    /// <summary>Creates a runner. <paramref name="buildHook"/>/<paramref name="publishHook"/> are operator-configured scripts (or null to disable those verbs). <paramref name="slack"/> is the optional box-side Slack sink for structured generation/build/regtest events.</summary>
    public JobRunner(GenerationPipeline pipeline, IBaseTreeResolver bases, string workRoot,
        string? buildHook = null, string? publishHook = null, SlackSink? slack = null)
    {
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
        _bases = bases ?? throw new ArgumentNullException(nameof(bases));
        _workRoot = !string.IsNullOrWhiteSpace(workRoot) ? workRoot : throw new ArgumentNullException(nameof(workRoot));
        _buildHook = buildHook;
        _publishHook = publishHook;
        _slack = slack;
    }

    /// <summary>
    /// Marker lines a build hook may emit on stdout/stderr so the agent can surface regtest-genesis outcomes to
    /// Slack without parsing free-form compiler noise. The hook prints one of these once it has spun up the
    /// freshly-built daemon on <c>-regtest</c> and asked it for the genesis block:
    /// <list type="bullet">
    /// <item><c>FORGE-REGTEST-OK &lt;genesisHash&gt;</c>  -  the daemon accepted/served its genesis block.</item>
    /// <item><c>FORGE-REGTEST-FAIL &lt;reason&gt;</c>  -  the daemon rejected/failed to produce genesis.</item>
    /// </list>
    /// Absent these markers the agent simply reports build success/failure from the hook's exit code.
    /// </summary>
    public const string RegtestOkMarker = "FORGE-REGTEST-OK";
    public const string RegtestFailMarker = "FORGE-REGTEST-FAIL";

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
        string coin = spec.Identity.Name;
        await log("status", $"generating {coin} against {Path.GetFileName(baseTree)}").ConfigureAwait(false);

        GenerationResult r = await GenerateGatedAsync(
            () => _pipeline.Run(spec, baseTree, outDir), CancellationToken.None).ConfigureAwait(false);
        if (!r.Success)
        {
            string diag = string.Join("; ", r.Diagnostics.Select(d => d.ToString()));
            _slack?.GenerationFailed(job.JobId, coin, diag);
            return Result(job, "failed", 1, diag);
        }

        _slack?.Generated(job.JobId, coin, r.Files.Count);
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

        UpdateOutcome o = await GenerateGatedAsync(
            () => new CoinUpdater(_pipeline).Update(spec, newBase, outDir, prevBase), CancellationToken.None).ConfigureAwait(false);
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
        string coin = spec.Identity.Name;
        GenerationResult r = await GenerateGatedAsync(
            () => _pipeline.Run(spec, baseTree, outDir), ct).ConfigureAwait(false);
        if (!r.Success)
        {
            string diag = string.Join("; ", r.Diagnostics.Select(d => d.ToString()));
            _slack?.GenerationFailed(job.JobId, coin, diag);
            return Result(job, "failed", 1, diag);
        }

        _slack?.Generated(job.JobId, coin, r.Files.Count);
        await log("status", $"generated {r.Files.Count} files into {outDir}").ConfigureAwait(false);

        if (_buildHook is null)
        {
            return Result(job, "ok", 0, "generated (no compile hook configured)");
        }

        // The operator-configured build hook compiles the tree (cmake/autotools/container per coin) and may run a
        // regtest-genesis smoke test, emitting a FORGE-REGTEST-OK/FAIL marker line we surface to Slack. We tap the
        // log stream to catch those markers without disturbing the normal forward-to-portal flow.
        string? regtestGenesis = null;
        bool regtestFailed = false;
        string? regtestFailReason = null;

        Task TapLog(string stream, string text)
        {
            ScanForRegtestMarker(text, ref regtestGenesis, ref regtestFailed, ref regtestFailReason);
            return log(stream, text);
        }

        int code = await ProcessRunner.RunAsync(_buildHook, [outDir, spec.Algorithm], _workRoot, TapLog, ct).ConfigureAwait(false);
        if (code != 0)
        {
            _slack?.BuildFailed(job.JobId, coin, code, $"build hook exited {code}");
            return Result(job, "failed", code, $"build hook exited {code}");
        }

        _slack?.Built(job.JobId, coin);

        // Regtest outcome (only when the hook emitted a marker): success => firehose, failure => forge-errors.
        if (regtestFailed)
        {
            _slack?.RegtestFailed(job.JobId, coin, regtestFailReason ?? "(no reason given)");
        }
        else if (regtestGenesis is not null)
        {
            _slack?.RegtestAccepted(job.JobId, coin, regtestGenesis);
        }

        return Result(job, "ok", 0, "built");
    }

    /// <summary>Parses a single build-hook output line for the regtest-genesis markers (see <see cref="RegtestOkMarker"/>).</summary>
    private static void ScanForRegtestMarker(string text, ref string? genesis, ref bool failed, ref string? failReason)
    {
        string line = text.Trim();
        if (line.StartsWith(RegtestOkMarker, StringComparison.Ordinal))
        {
            string rest = line[RegtestOkMarker.Length..].Trim();
            genesis = rest.Length > 0 ? rest : genesis ?? "";
        }
        else if (line.StartsWith(RegtestFailMarker, StringComparison.Ordinal))
        {
            failed = true;
            string rest = line[RegtestFailMarker.Length..].Trim();
            if (rest.Length > 0)
            {
                failReason = rest;
            }
        }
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

    /// <summary>Runs the synchronous <paramref name="generate"/> step under <see cref="_generationGate"/> so the
    /// shared pipeline never runs overlapped while concurrent jobs' compile hooks proceed in parallel.</summary>
    private async Task<T> GenerateGatedAsync<T>(Func<T> generate, CancellationToken ct)
    {
        await _generationGate.WaitAsync(ct).ConfigureAwait(false);
        try { return generate(); }
        finally { _ = _generationGate.Release(); }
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
