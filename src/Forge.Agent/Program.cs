using System.Globalization;
using Forge.Core;
using Forge.Generators.Masternode;
using Forge.Generators.Pos;
using Forge.Generators.Pow;
using Forge.Generators.Token;

namespace Forge.Agent;

/// <summary>
/// The Forge build agent. Runs on powerful build hardware, dials out to the portal over WSS, and serves
/// typed jobs (build/update/patchset/publish). Configuration is environment-only (no secrets on the
/// command line):
/// <list type="bullet">
/// <item><c>FORGE_PORTAL_URL</c>  -  the portal endpoint, must be <c>wss://...</c>.</item>
/// <item><c>FORGE_AGENT_SECRET</c>  -  shared HMAC key, base64 or hex, >= 32 bytes.</item>
/// <item><c>FORGE_AGENT_ID</c>  -  this agent's id (defaults to the machine name).</item>
/// <item><c>FORGE_BASES</c>  -  directory holding the on-disk base trees (<c>base-&lt;id&gt;</c>).</item>
/// <item><c>FORGE_WORK</c>  -  scratch root for job outputs.</item>
/// <item><c>FORGE_BUILD_HOOK</c> / <c>FORGE_PUBLISH_HOOK</c>  -  operator-set compile/publish scripts (optional).</item>
/// <item><c>FORGE_CORES</c> / <c>FORGE_RAM_GB</c>  -  override auto-detected hardware advertised to the portal
///   (defaults: <c>Environment.ProcessorCount</c> and <c>/proc/meminfo</c> MemTotal).</item>
/// <item><c>FORGE_JOB_SLOTS</c>  -  override concurrent build slots (default <c>floor(min(cores/8, ram/8))</c>,
///   min 1). Pin this to match the portal if its <c>BuildEngine:CoresPerSlot/RamGbPerSlot</c> are retuned.</item>
/// <item><c>FORGE_SLACK_TOKEN</c>  -  optional Slack Web-API token (<c>xoxb-</c>/<c>xoxp-</c>) for box-side ops
///   alerts, routed per concern to the same channels Foundry uses (forge-errors / stack-errors /
///   systems-monitor / server-messages). Preferred over the webhook. Unset => falls back to the webhook.</item>
/// <item><c>FORGE_SLACK_WEBHOOK_URL</c>  -  optional Slack incoming-webhook (single channel) as a fallback when
///   no token is set. Unset (with no token) => no Slack. See <c>Trust/README.md</c> for the full set of
///   <c>FORGE_SLACK_*</c> settings (channel-name overrides, auto-create).</item>
/// </list>
/// </summary>
internal static class Program
{
    private static async Task<int> Main()
    {
        // Box-side ops Slack sink (optional, off unless FORGE_SLACK_WEBHOOK_URL is set). Created first so the
        // early startup-config errors below can alert ops too. Uses the provisional id until FORGE_AGENT_ID is read.
        var slack = new SlackSink(Env("FORGE_AGENT_ID") ?? Environment.MachineName);

        // Resolve/validate the configured Slack channels up front (or state clearly why Slack is off). Best-effort
        // and never fatal  -  a missing channel/credential is logged loudly so the operator can fix it.
        await slack.InitializeAsync().ConfigureAwait(false);

        string? url = Env("FORGE_PORTAL_URL");
        string? secret = Env("FORGE_AGENT_SECRET");
        if (url is null || secret is null)
        {
            Console.Error.WriteLine("forge-agent: set FORGE_PORTAL_URL (wss://...) and FORGE_AGENT_SECRET (base64/hex >=32 bytes).");
            await slack.StartupAbortedAsync("FORGE_PORTAL_URL / FORGE_AGENT_SECRET not set.").ConfigureAwait(false);
            return 2;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? portal) ||
            !string.Equals(portal.Scheme, "wss", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("forge-agent: FORGE_PORTAL_URL must be an absolute wss:// URL (TLS is required).");
            await slack.StartupAbortedAsync("FORGE_PORTAL_URL must be an absolute wss:// URL.").ConfigureAwait(false);
            return 2;
        }

        byte[] key;
        try { key = DecodeSecret(secret); }
        catch (FormatException ex)
        {
            Console.Error.WriteLine($"forge-agent: bad FORGE_AGENT_SECRET  -  {ex.Message}");
            await slack.StartupAbortedAsync($"bad FORGE_AGENT_SECRET  -  {ex.Message}").ConfigureAwait(false);
            return 2;
        }

        string agentId = Env("FORGE_AGENT_ID") ?? Environment.MachineName;
        string work = Env("FORGE_WORK") ?? Path.Combine(Path.GetTempPath(), "forge-agent");
        Directory.CreateDirectory(work);

        // Per-job runtime cap (minutes); generous default for a big compile, but bounded so a hung job
        // cannot wedge the agent forever. 1..1440 min.
        int timeoutMin = int.TryParse(Env("FORGE_JOB_TIMEOUT_MIN"), out int t) ? Math.Clamp(t, 1, 1440) : 180;
        var jobTimeout = TimeSpan.FromMinutes(timeoutMin);

        // Hardware sizing: report cores/RAM so the portal can size this box's build capacity, and run that
        // many builds concurrently. 8 cores + 8 GB per slot is a soft target that creates a little contention
        // for optimal throughput (a single build on a big box is wasteful). Detection is overridable per box.
        const int coresPerSlot = 8, ramGbPerSlot = 8;
        int cores = int.TryParse(Env("FORGE_CORES"), out int cc) && cc > 0 ? cc : Environment.ProcessorCount;
        int ramGb = int.TryParse(Env("FORGE_RAM_GB"), out int rr) && rr > 0 ? rr : DetectRamGb();
        // jobSlots must match the portal's computed capacity (same 8/8 policy). If the portal's
        // BuildEngine:CoresPerSlot/RamGbPerSlot are retuned, pin FORGE_JOB_SLOTS to match.
        int jobSlots = int.TryParse(Env("FORGE_JOB_SLOTS"), out int js) && js > 0
            ? js
            : Math.Max(1, Math.Min(cores / coresPerSlot, ramGb / ramGbPerSlot));

        var pipeline = new GenerationPipeline(BuildGenerators(), new AlgorithmCatalogue());
        var runner = new JobRunner(
            pipeline, new BaseTreeResolver(Env("FORGE_BASES")), work,
            buildHook: Env("FORGE_BUILD_HOOK"), publishHook: Env("FORGE_PUBLISH_HOOK"), slack: slack);

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        Console.WriteLine(
            $"forge-agent {agentId} -> {portal} ({cores}c/{ramGb}GB, {jobSlots} concurrent slots; " +
            "verbs: build, update, patchset, publish, status)");

        // Dial-and-serve with capped exponential backoff; the agent keeps trying to reach the portal.
        int backoff = 1;
        while (!cts.IsCancellationRequested)
        {
            bool cleanExit = false;
            try
            {
                await new PortalConnection(portal, key, agentId, runner, jobTimeout, cores, ramGb, jobSlots, slack).RunAsync(cts.Token).ConfigureAwait(false);
                backoff = 1; // clean disconnect  -  reconnect promptly
            }
            catch (OperationCanceledException)
            {
                cleanExit = true;
            }
            catch (Exception ex) when (ex is System.Net.WebSockets.WebSocketException or IOException or HttpRequestException)
            {
                Console.Error.WriteLine($"forge-agent: connection error  -  {ex.Message}");
                // Box-side gap-filler: the portal is unreachable, so it cannot forward this itself. Only alert
                // once per outage (when we're about to back off from the first failure) to avoid a flood.
                if (backoff == 1)
                {
                    await slack.PortalUnreachableAsync($"{portal}: {ex.Message}").ConfigureAwait(false);
                }
            }

            if (cleanExit || cts.IsCancellationRequested) { break; }
            try { await Task.Delay(TimeSpan.FromSeconds(backoff), cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            backoff = Math.Min(backoff * 2, 60);
        }

        // Graceful-shutdown banner so ops can tell an intentional offline from an outage. Best-effort,
        // with its own token so it still sends after the run loop's cancellation.
        try
        {
            await slack.ReportAsync(SlackChannelKind.Server, ":wave: agent offline (intentional shutdown).", CancellationToken.None).ConfigureAwait(false);
        }
        catch { /* best-effort: never let a shutdown notice block exit */ }

        return 0;
    }

    private static string? Env(string name)
    {
        string? v = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(v) ? null : v;
    }

    /// <summary>
    /// Best-effort total physical RAM in GB. On Linux (the build fleet is Ubuntu) reads <c>/proc/meminfo</c>
    /// <c>MemTotal</c>, the authoritative figure; otherwise falls back to the GC's container/cgroup-aware
    /// view of available memory. Returns at least 1 so a slot can always be computed. Override with
    /// <c>FORGE_RAM_GB</c> to pin it.
    /// </summary>
    private static int DetectRamGb()
    {
        try
        {
            if (OperatingSystem.IsLinux() && File.Exists("/proc/meminfo"))
            {
                foreach (string line in File.ReadLines("/proc/meminfo"))
                {
                    if (!line.StartsWith("MemTotal:", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    // Format: "MemTotal:       65760456 kB"
                    string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2 && long.TryParse(parts[1], out long kb))
                    {
                        return (int)Math.Max(1, kb / 1024 / 1024); // kB -> GB
                    }
                    break;
                }
            }
        }
        catch (IOException) { /* fall through to the GC estimate */ }

        long bytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return (int)Math.Max(1, bytes / (1024L * 1024 * 1024));
    }

    /// <summary>Decodes the shared secret from base64 or hex and enforces a minimum key length.</summary>
    private static byte[] DecodeSecret(string secret)
    {
        byte[] key = TryHex(secret, out byte[]? hex) ? hex! : Convert.FromBase64String(secret);
        if (key.Length < 32)
        {
            throw new FormatException("key must be at least 32 bytes (256 bits).");
        }

        return key;
    }

    private static bool TryHex(string s, out byte[]? bytes)
    {
        bytes = null;
        if (s.Length % 2 != 0 || !s.All(Uri.IsHexDigit))
        {
            return false;
        }

        var b = new byte[s.Length / 2];
        for (int i = 0; i < b.Length; i++)
        {
            b[i] = byte.Parse(s.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        bytes = b;
        return true;
    }

    private static ICoinGenerator[] BuildGenerators() =>
    [
        new BitcoinPowGenerator(), new NamecoinPowGenerator(), new GroestlcoinPowGenerator(),
        new LitecoinPowGenerator(), new MonacoinPowGenerator(), new DigiBytePowGenerator(),
        new DogecoinPowGenerator(), new FlorincoinPowGenerator(), new VertcoinPowGenerator(),
        new FeathercoinPowGenerator(), new PepecoinPowGenerator(), new VergePowGenerator(),
        new MyriadcoinPowGenerator(), new EcashPowGenerator(), new BitcoinGoldPowGenerator(),
        new KomodoPowGenerator(),
        // Masternode family.
        new DashMasternodeGenerator(), new ChaincoinMasternodeGenerator(),
        new RaptoreumMasternodeGenerator(), new SyscoinMasternodeGenerator(),
        new GoByteMasternodeGenerator(), new StakeCubeMasternodeGenerator(),
        new PacGlobalMasternodeGenerator(), new SparksMasternodeGenerator(),
        new IonMasternodeGenerator(), new AbsoluteMasternodeGenerator(),
        new TerracoinMasternodeGenerator(), new BitcoreMasternodeGenerator(),
        new SmartCashMasternodeGenerator(), new CrownMasternodeGenerator(),
        new BlocknetMasternodeGenerator(), new BataMasternodeGenerator(),
        new VivoMasternodeGenerator(), new MonetaryUnitMasternodeGenerator(),
        new WagerrMasternodeGenerator(), new PhoreMasternodeGenerator(),
        // PoS family.
        new PivxPosGenerator(), new ParticlPosGenerator(), new PeercoinPosGenerator(),
        new KobocoinPosGenerator(), new GalaxyCashPosGenerator(), new QtumPosGenerator(),
        new VeilPosGenerator(),
        // Token family.
        new RavencoinTokenGenerator(), new MeowcoinTokenGenerator(), new EvrmoreTokenGenerator(),
        new NeoxaTokenGenerator(), new FiroTokenGenerator(),
    ];
}
