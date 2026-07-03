namespace Forge.Protocol;

/// <summary>
/// A point-in-time snapshot of a build box's host resources, small enough to ride along on the agent's
/// existing 40-second keepalive Hello (and emitted by the portal for its own local box). All fields are
/// best-effort: a reader that cannot determine a value leaves it null, and the whole sample is null when
/// the host is not Linux or /proc is unreadable. The wire form is camelCase JSON via
/// <see cref="ProtocolJson"/>; adding it is forward-compatible (older portals/agents simply ignore it).
/// </summary>
/// <param name="CpuLoad1">1-minute load average (from <c>/proc/loadavg</c>). Compare against core count for utilisation.</param>
/// <param name="RamUsedMb">RAM in use = MemTotal - MemAvailable, in MiB.</param>
/// <param name="RamFreeMb">RAM available to start new work (MemAvailable), in MiB.</param>
/// <param name="RamTotalMb">Total RAM (MemTotal), in MiB  -  lets the UI show used/total without a second field.</param>
/// <param name="DiskFreeMb">Free space on the build volume, in MiB (builds fill disk  -  this is the one to watch).</param>
/// <param name="NetIoTotalMb">Cumulative network IO (rx + tx across real interfaces) since boot, in MiB.</param>
public sealed record HostMetricsSample(
    double? CpuLoad1,
    long? RamUsedMb,
    long? RamFreeMb,
    long? RamTotalMb,
    long? DiskFreeMb,
    long? NetIoTotalMb);

/// <summary>
/// Reads <see cref="HostMetricsSample"/> from the local host. Linux-only (the build boxes + portal are all
/// Linux); returns <c>null</c> elsewhere or on any read failure so a dev box / Windows agent degrades to
/// "no metrics" rather than throwing. Pure reads of <c>/proc</c> + a <see cref="DriveInfo"/>  -  no allocations
/// worth caching, called once per heartbeat (~40s).
/// </summary>
public static class HostMetrics
{
    private const long Mib = 1024 * 1024;

    /// <summary>
    /// Sample the host. <paramref name="diskPath"/> selects the volume for the free-space figure (defaults
    /// to root "/"); on these single-volume boxes the build dir and root share a filesystem.
    /// </summary>
    public static HostMetricsSample? Read(string? diskPath = null)
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        try
        {
            var (used, free, total) = ReadMemoryMb();
            return new HostMetricsSample(
                CpuLoad1: ReadLoad1(),
                RamUsedMb: used,
                RamFreeMb: free,
                RamTotalMb: total,
                DiskFreeMb: ReadDiskFreeMb(diskPath),
                NetIoTotalMb: ReadNetIoTotalMb());
        }
        catch
        {
            // Telemetry must never break the heartbeat  -  a partial/failed read just reports "no metrics".
            return null;
        }
    }

    private static double? ReadLoad1()
    {
        try
        {
            var text = File.ReadAllText("/proc/loadavg");
            var first = text.AsSpan().Trim();
            var sp = first.IndexOf(' ');
            if (sp > 0 && double.TryParse(first[..sp], System.Globalization.CultureInfo.InvariantCulture, out var load))
            {
                return Math.Round(load, 2);
            }
        }
        catch { /* best-effort */ }
        return null;
    }

    private static (long? Used, long? Free, long? Total) ReadMemoryMb()
    {
        try
        {
            long totalKb = 0, availKb = 0;
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                if (line.StartsWith("MemTotal:", StringComparison.Ordinal)) totalKb = ParseKb(line);
                else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal)) availKb = ParseKb(line);
                if (totalKb > 0 && availKb > 0) break;
            }
            if (totalKb <= 0) return (null, null, null);
            long totalMb = totalKb / 1024;
            long freeMb = availKb / 1024;
            return (Math.Max(0, totalMb - freeMb), freeMb, totalMb);
        }
        catch { return (null, null, null); }
    }

    private static long ParseKb(string line)
    {
        // "MemTotal:       58_000_000 kB" -> the numeric token.
        foreach (var tok in line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (long.TryParse(tok, out var kb)) return kb;
        }
        return 0;
    }

    private static long? ReadDiskFreeMb(string? diskPath)
    {
        try
        {
            // DriveInfo keys on a mount root; on these boxes everything lives on "/". Use the root rather
            // than the (possibly nested) build path so the lookup always resolves.
            _ = diskPath; // reserved: multi-volume boxes could map path->mount here.
            var di = new DriveInfo("/");
            return di.AvailableFreeSpace / Mib;
        }
        catch { return null; }
    }

    private static long? ReadNetIoTotalMb()
    {
        try
        {
            long total = 0;
            foreach (var raw in File.ReadLines("/proc/net/dev"))
            {
                var line = raw.Trim();
                var colon = line.IndexOf(':');
                if (colon <= 0) continue;                       // skip the two header rows
                var iface = line[..colon].Trim();
                if (iface == "lo") continue;                    // ignore loopback
                var cols = line[(colon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                // /proc/net/dev columns after the name: rx_bytes=[0] ... tx_bytes=[8].
                if (cols.Length >= 9
                    && long.TryParse(cols[0], out var rx)
                    && long.TryParse(cols[8], out var tx))
                {
                    total += rx + tx;
                }
            }
            return total / Mib;
        }
        catch { return null; }
    }
}
