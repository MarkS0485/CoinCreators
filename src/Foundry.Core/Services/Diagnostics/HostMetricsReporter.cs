using Forge.Protocol;

namespace Foundry.Core.Services.Diagnostics;

/// <summary>
/// Reports the LOCAL build box's host telemetry (CPU load, RAM, disk, net IO) to the worker-health board,
/// the same way connected remote agents do over their WSS keepalive. The portal host is itself a build box
/// (it runs the in-process <c>BuildWorker</c>), so without this its hardware would be invisible while every
/// remote agent's is shown. Cheap: one /proc sample every <see cref="Interval"/>.
/// </summary>
public sealed class HostMetricsReporter(IWorkerHeartbeatRegistry heartbeats, ILogger<HostMetricsReporter> logger)
    : BackgroundService
{
    /// <summary>The board name for the local box. Distinct from the logical "BuildWorker" lane worker.</summary>
    public const string WorkerName = "Local build box";

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // First sample immediately so the row appears on boot, then on the interval.
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var metrics = HostMetrics.Read();
                heartbeats.Beat(WorkerName, metrics is null ? "online (metrics unavailable)" : "online", "Build box", metrics);
            }
            catch (Exception ex)
            {
                // Never let telemetry crash the host; record and keep going.
                logger.LogDebug(ex, "HostMetricsReporter sample failed");
                heartbeats.Error(WorkerName, ex.Message);
            }

            try { await Task.Delay(Interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
