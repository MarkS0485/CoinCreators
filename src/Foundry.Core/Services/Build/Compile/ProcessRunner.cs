using System.Diagnostics;
using System.Text;

namespace Foundry.Core.Services.Build.Compile;

/// <summary>The captured outcome of running an external command.</summary>
/// <param name="Started">False when the executable could not even be launched (e.g. not on PATH).</param>
/// <param name="ExitCode">Process exit code (-1 if it never started or timed out/killed).</param>
/// <param name="StdOut">Captured standard output.</param>
/// <param name="StdErr">Captured standard error (plus a launch/timeout note when applicable).</param>
public readonly record struct ProcessResult(bool Started, int ExitCode, string StdOut, string StdErr)
{
    /// <summary>True only when the process launched and exited 0.</summary>
    public bool Success => Started && ExitCode == 0;

    /// <summary>A compact one-line summary suitable for a build log.</summary>
    public string Summary =>
        !Started ? $"(could not start: {StdErr.Trim()})"
                 : $"exit {ExitCode}";
}

/// <summary>
/// Minimal, dependency-free wrapper around <see cref="Process"/> for invoking CLI tools
/// (<c>gh</c>, <c>git</c>, <c>ssh</c>, <c>scp</c>, <c>cmake</c>, ...). The estate uses CLI tools over
/// NuGet client libraries, so this is the single launch point. It captures stdout/stderr, enforces a
/// timeout (killing the whole process tree), and NEVER throws for a non-zero exit or a missing
/// executable  -  callers inspect <see cref="ProcessResult"/> and degrade gracefully. Extra environment
/// variables (e.g. <c>GH_TOKEN</c>) can be injected per call without leaking into the parent process.
/// </summary>
public sealed class ProcessRunner(ILogger<ProcessRunner> logger)
{
    public async Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDir = null,
        IReadOnlyDictionary<string, string?>? extraEnv = null,
        int timeoutSeconds = 300,
        CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }
        if (!string.IsNullOrWhiteSpace(workingDir))
        {
            psi.WorkingDirectory = workingDir;
        }
        if (extraEnv is not null)
        {
            foreach (var (k, v) in extraEnv)
            {
                psi.Environment[k] = v ?? string.Empty;
            }
        }

        using var process = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (stdout) stdout.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (stderr) stderr.AppendLine(e.Data); };

        try
        {
            if (!process.Start())
            {
                return new ProcessResult(false, -1, string.Empty, $"{fileName}: failed to start");
            }
        }
        catch (Exception ex)
        {
            // Most commonly: the executable is not installed / not on PATH. Degrade gracefully.
            logger.LogDebug(ex, "Could not launch {File}", fileName);
            return new ProcessResult(false, -1, string.Empty, $"{fileName}: {ex.Message}");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds)));

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            if (ct.IsCancellationRequested)
            {
                // Real shutdown  -  let the build loop see the cancellation.
                throw;
            }
            lock (stderr) stderr.AppendLine($"(timed out after {timeoutSeconds}s; process killed)");
            return new ProcessResult(true, -1, stdout.ToString(), stderr.ToString());
        }

        // Drain any buffered async output. The process has already exited (WaitForExitAsync above), so
        // this parameterless WaitForExit is a non-blocking flush of the async output handlers  -  there is
        // no async equivalent for that final drain.
#pragma warning disable CA1849
        process.WaitForExit();
#pragma warning restore CA1849
        return new ProcessResult(true, process.ExitCode, stdout.ToString(), stderr.ToString());
    }

    private void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not kill process {Id}", process.Id);
        }
    }
}
