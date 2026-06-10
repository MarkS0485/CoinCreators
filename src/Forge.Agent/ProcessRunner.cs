using System.Diagnostics;

namespace Forge.Agent;

/// <summary>Runs an allow-listed external program (build/publish tooling) and streams its output line by line.</summary>
public static class ProcessRunner
{
    /// <summary>
    /// Launches <paramref name="fileName"/> with <paramref name="arguments"/> in <paramref name="workingDir"/>,
    /// forwarding each stdout/stderr line to <paramref name="onLine"/> as it arrives, and returns the exit code.
    /// The argument list is passed structured (never a shell string), so there is no shell interpolation.
    /// </summary>
    public static async Task<int> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDir,
        Func<string, string, Task> onLine,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(onLine);

        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string a in arguments)
        {
            psi.ArgumentList.Add(a);
        }

        using var proc = new Process { StartInfo = psi };
        var pending = new List<Task>();
        proc.OutputDataReceived += (_, e) => { if (e.Data is not null) { pending.Add(onLine("stdout", e.Data)); } };
        proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) { pending.Add(onLine("stderr", e.Data)); } };

        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        try
        {
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Timeout / shutdown: kill the whole tree so a runaway compiler can't keep running detached.
            try { proc.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { /* already exited */ }
            catch (System.ComponentModel.Win32Exception) { /* race on exit */ }
            throw;
        }

        await Task.WhenAll(pending).ConfigureAwait(false);
        return proc.ExitCode;
    }
}
