using System.Diagnostics;
using System.Security.Cryptography;
using Foundry.Core.Data;
using Foundry.Core.Services.Build;
using Foundry.Core.Services.Build.Cloud;
using Foundry.Core.Services.Forge;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// ============================================================================================
// Foundry.Core cloud build-farm  -  one-shot END-TO-END validation harness.
//
// Proves the single unverified leg: a REAL Hyperstack box boots, its forge-agent dials this
// portal over WSS, completes the HMAC Hello, and registers. The box trusts our DEV self-signed
// cert (portal-ca.crt) in advance  -  installed by the slim cloud-init the probe builds.
//
// It reuses the REAL Foundry.Core services (no re-implementation):
//   * ForgeChannelEndpoint    -  the actual WSS /forge/agent handler (HMAC Hello + per-frame verify)
//   * ForgeAgentRegistry      -  the live-connection registry the endpoint registers into
//   * CloudAgentSecretStore   -  the dynamic per-box secret store the Hello resolves against
//   * HyperstackProvisioner   -  the actual NexGen/Hyperstack REST provisioner (real paid box!)
//   * ArtifactEndpoint/Signer -  the actual signed-URL artifact server the box fetches the agent from
//
// BUILD/COMPILE ONLY in CI/dev. RUNNING provisions a real PAID box  -  the operator runs it.
// ============================================================================================

return await E2EProbe.RunAsync(args);

internal static class E2EProbe
{
    public static async Task<int> RunAsync(string[] args)
    {
        // ---- Config / env -------------------------------------------------------------------
        int port = EnvInt("PORT", 8443);
        string publicIp = Env("PUBLIC_IP", "86.141.178.213");
        string flavor = Env("FLAVOR", "n1-cpu-small");
        string region = Env("REGION", "NORWAY-1");
        string envName = Env("HYPERSTACK_ENV", "default-NORWAY-1");
        string keyName = Env("HYPERSTACK_KEY", "Norway");
        string image = Env("HYPERSTACK_IMAGE", "Ubuntu Server 24.04 LTS R570 CUDA 12.8 with Docker");
        string seed = args.Length > 0 ? args[0] : Env("E2E_SEED", Guid.NewGuid().ToString("N"));

        // The probe's content root is its own bin dir; resolve repo-relative paths from there.
        // tools/E2EProbe/bin/<cfg>/net10.0 -> repo root is five levels up.
        string repoRoot = ResolveRepoRoot();
        string toolsDir = Path.Combine(repoRoot, "tools");
        string pfxPath = Env("PORTAL_PFX", Path.Combine(toolsDir, "dev-certs", "portal.pfx"));
        string pfxPassword = Env("PORTAL_PFX_PASSWORD", "forge-dev");
        string caPemPath = Env("PORTAL_CA_PEM", Path.Combine(toolsDir, "dev-certs", "portal-ca.crt"));
        // Artifacts dir: the SAME directory publish-agent.ps1 stages the binary into.
        string artifactsDir = Env("ARTIFACTS_DIR",
            Path.Combine(repoRoot, "src", "Foundry.Core", "App_Data", "artifacts"));
        // DataProtection key ring: a known dir so the encrypted per-box secret round-trips within the run.
        string dpKeysDir = Env("DP_KEYS_DIR", Path.Combine(toolsDir, "dev-certs", "dp-keys"));
        // A throwaway probe DB so we never disturb the app's foundry.db.
        string probeDb = Env("PROBE_DB", Path.Combine(toolsDir, "dev-certs", "e2e-probe.db"));

        string publicBase = $"https://{publicIp}:{port}";
        string portalWss = $"wss://{publicIp}:{port}{ForgeChannelEndpoint.Path}";

        // ---- Preflight ----------------------------------------------------------------------
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HYPERSTACK_API_KEY")))
        {
            Console.Error.WriteLine("E2EProbe: HYPERSTACK_API_KEY env var is not set. It is required to provision a box.");
            return 2;
        }
        // The artifact signer reads this env var. Generate one for the run if absent (a dev convenience  -
        // it is still READ from the environment, never hard-coded).
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FORGE_ARTIFACT_SIGNING_KEY")))
        {
            var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            Environment.SetEnvironmentVariable("FORGE_ARTIFACT_SIGNING_KEY", key);
            Console.WriteLine("E2EProbe: FORGE_ARTIFACT_SIGNING_KEY was unset; generated an ephemeral 32-byte key for this run.");
        }
        if (!File.Exists(pfxPath))
        {
            Console.Error.WriteLine($"E2EProbe: portal cert not found at '{pfxPath}'. Run tools/gen-dev-cert.ps1 first.");
            return 2;
        }
        if (!File.Exists(caPemPath))
        {
            Console.Error.WriteLine($"E2EProbe: portal CA PEM not found at '{caPemPath}'. Run tools/gen-dev-cert.ps1 first.");
            return 2;
        }
        var agentBinary = Path.Combine(artifactsDir, "forge-agent", "forge-agent");
        if (!File.Exists(agentBinary))
        {
            Console.Error.WriteLine(
                $"E2EProbe: published agent not found at '{agentBinary}'. Run tools/publish-agent.ps1 first.");
            return 2;
        }

        Directory.CreateDirectory(dpKeysDir);
        Directory.CreateDirectory(Path.GetDirectoryName(probeDb)!);

        Console.WriteLine("E2EProbe configuration:");
        Console.WriteLine($"  public base : {publicBase}");
        Console.WriteLine($"  portal WSS  : {portalWss}");
        Console.WriteLine($"  flavor      : {flavor}   region: {region}   env: {envName}   key: {keyName}");
        Console.WriteLine($"  artifacts   : {artifactsDir}");
        Console.WriteLine();

        // ---- Build the portal web host (minimal DI mirroring Program.cs) --------------------
        var builder = WebApplication.CreateBuilder(args);
        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });
        builder.Logging.SetMinimumLevel(LogLevel.Information);

        // Inline config: ForgeAgents enabled, Hyperstack enabled with the locked NORWAY-1 defaults + image,
        // floating IP forced ON for guaranteed egress, Artifacts pointed at the published-agent directory.
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = $"Data Source={probeDb};Cache=Shared",

            ["ForgeAgents:Enabled"] = "true",
            ["ForgeAgents:ReplayWindowSeconds"] = "300",
            ["ForgeAgents:IdleTimeoutSeconds"] = "300",

            ["Hyperstack:Enabled"] = "true",
            ["Hyperstack:ApiKeyEnvVar"] = "HYPERSTACK_API_KEY",
            ["Hyperstack:BaseUrl"] = HyperstackOptions.DefaultBaseUrl,
            ["Hyperstack:ImageName"] = image,
            ["Hyperstack:EnvironmentName"] = envName,
            ["Hyperstack:KeyName"] = keyName,
            // Force a public/floating IP so the box has guaranteed egress to dial the portal WSS.
            ["Hyperstack:AssignFloatingIp"] = "true",
            ["Hyperstack:RegionDefaults:NORWAY-1:EnvironmentName"] = envName,
            ["Hyperstack:RegionDefaults:NORWAY-1:KeyName"] = keyName,

            ["Artifacts:Directory"] = artifactsDir,
            ["Artifacts:SigningKeyEnvVar"] = "FORGE_ARTIFACT_SIGNING_KEY",
            ["Artifacts:TtlMinutes"] = "30",
        });

        var services = builder.Services;

        // Database (the probe DB) + the EF migrations the app uses; needed by the secret store + remote-server svc.
        services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={probeDb};Cache=Shared"));

        // DataProtection persisted to a known dir so the encrypted per-box secret round-trips this process.
        services.AddDataProtection()
            .SetApplicationName("Foundry.Core")
            .PersistKeysToFileSystem(new DirectoryInfo(dpKeysDir));

        services.AddSingleton(TimeProvider.System);

        // Options binding (same sections as Program.cs).
        services.Configure<ForgeAgentOptions>(builder.Configuration.GetSection(ForgeAgentOptions.SectionName));
        services.Configure<HyperstackOptions>(builder.Configuration.GetSection(HyperstackOptions.SectionName));
        services.Configure<ArtifactOptions>(builder.Configuration.GetSection(ArtifactOptions.SectionName));
        services.Configure<BuildEngineOptions>(builder.Configuration.GetSection(BuildEngineOptions.SectionName));

        // Settings secret protector (used by CloudAgentSecretStore for at-rest encryption of secrets).
        services.AddSingleton<Foundry.Core.Services.Settings.SettingsSecretProtector>();

        // Forge command channel  -  the REAL endpoint + registry + dynamic secret store.
        services.AddSingleton<ForgeAgentRegistry>();
        services.AddSingleton<IForgeAgentRegistry>(sp => sp.GetRequiredService<ForgeAgentRegistry>());
        services.AddSingleton<ForgeChannelEndpoint>();
        services.AddSingleton<ICloudAgentSecretStore, CloudAgentSecretStore>();

        // Hyperstack provisioner (the REAL REST client) + its typed HttpClient.
        services.AddHttpClient(HyperstackProvisioner.HttpClientName, http =>
        {
            http.Timeout = TimeSpan.FromSeconds(60);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Foundry.Core/1.0 (+https://foundry; e2e-probe)");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        });
        services.AddSingleton<ICloudProvisioner, HyperstackProvisioner>();

        // Artifact serving (signed URL + endpoint), exactly as Program.cs registers it.
        services.AddSingleton<IArtifactUrlSigner, ArtifactUrlSigner>();
        services.AddSingleton<ArtifactEndpoint>();

        // The allocation/provision-orchestration layer (registered for parity with Program.cs even though the
        // probe drives ICloudProvisioner.ProvisionAsync directly). All are SAFE/cheap to register.
        services.AddSingleton<IFlavorPriceBook, HyperstackGpuPriceBook>();
        services.AddSingleton<IBuildBoxAllocator, HyperstackBuildBoxAllocator>();
        services.AddSingleton<IAgentIdentityFactory, AgentIdentityFactory>();
        services.AddSingleton<CloudInitBuilder>();
        services.AddSingleton<BaseTreeProvider>();
        services.AddSingleton<IHyperstackBalance, HyperstackBalance>();
        services.AddScoped<ICostLedger, CostLedger>();
        services.AddScoped<RemoteServerService>();
        services.AddSingleton<IBuildBoxProvisioner, BuildBoxProvisioner>();

        // Kestrel: HTTPS only on 0.0.0.0:PORT with the DEV pfx.
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.ListenAnyIP(port, listen =>
            {
                listen.UseHttps(pfxPath, pfxPassword);
                listen.Protocols = HttpProtocols.Http1AndHttp2;
            });
        });

        var app = builder.Build();

        // The DB must exist (the secret store + remote-server service persist to it).
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.MigrateAsync();
        }

        app.UseWebSockets();

        // Map the REAL endpoints exactly as Program.cs does.
        app.Map(ForgeChannelEndpoint.Path, async context =>
        {
            var endpoint = context.RequestServices.GetRequiredService<ForgeChannelEndpoint>();
            await endpoint.HandleAsync(context);
        });
        app.Map(ArtifactEndpoint.Path, async (HttpContext context, string? name) =>
        {
            var endpoint = context.RequestServices.GetRequiredService<ArtifactEndpoint>();
            await endpoint.HandleAsync(context, name ?? string.Empty);
        });
        app.MapGet("/health", () => Results.Ok("ok"));

        await app.StartAsync();
        var addresses = app.Services.GetRequiredService<IServer>().Features
            .Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()?.Addresses;
        Console.WriteLine($"E2EProbe: portal listening on {string.Join(", ", addresses ?? [])}");
        Console.WriteLine();

        // ---- Run the driver -----------------------------------------------------------------
        var registry = app.Services.GetRequiredService<ForgeAgentRegistry>();
        var secretStore = app.Services.GetRequiredService<ICloudAgentSecretStore>();
        var signer = app.Services.GetRequiredService<IArtifactUrlSigner>();
        var provisioner = app.Services.GetRequiredService<ICloudProvisioner>();
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("E2EProbe");

        // Ctrl-C: cancel the driver so teardown still runs.
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        var driver = new Driver(
            registry, secretStore, signer, provisioner, logger,
            publicBase, portalWss, caPemPath, flavor, region, seed);

        int exitCode;
        try
        {
            exitCode = await driver.RunAsync(cts.Token);
        }
        finally
        {
            await app.StopAsync();
        }
        return exitCode;
    }

    // ---- driver: mint secret, sign URL, build cloud-init, provision, poll, teardown ---------
    private sealed class Driver(
        ForgeAgentRegistry registry,
        ICloudAgentSecretStore secretStore,
        IArtifactUrlSigner signer,
        ICloudProvisioner provisioner,
        ILogger logger,
        string publicBase,
        string portalWss,
        string caPemPath,
        string flavor,
        string region,
        string seed)
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan Budget = TimeSpan.FromMinutes(15);

        public async Task<int> RunAsync(CancellationToken ct)
        {
            // Deterministic-ish agent id from the seed (first 8 hex of a SHA256 of the seed).
            var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(seed));
            var shortId = Convert.ToHexString(hash)[..8].ToLowerInvariant();
            var agentId = $"forge-e2e-{shortId}";

            // 1) Per-box secret (32 bytes) registered in the dynamic store so the Hello resolves.
            var secret = RandomNumberGenerator.GetBytes(32);
            var secretB64 = Convert.ToBase64String(secret);
            await secretStore.RegisterAsync(
                agentId, secret, new CloudAgentSecretMetadata(AllowedVerbs: ["Build", "Status"]), ct);
            CryptographicOperations.ZeroMemory(secret);
            logger.LogInformation("Registered per-box secret for agent {Agent}.", agentId);

            // 2) Signed artifact URL for the forge-agent binary.
            var signed = signer.Mint("forge-agent", publicBase);
            if (signed is null)
            {
                logger.LogError("Could not mint a signed artifact URL (FORGE_ARTIFACT_SIGNING_KEY unset?).");
                await secretStore.InvalidateAsync(agentId, ct);
                return 3;
            }
            logger.LogInformation("Minted signed agent URL (expires {Exp:u}).", signed.ExpiresUtc);

            // 3) Slim cloud-init (inline; NOT the full CloudInitBuilder  -  no docker, no base clone).
            var caPem = await File.ReadAllTextAsync(caPemPath, ct);
            var cloudInit = BuildSlimCloudInit(caPem, signed, agentId, secretB64);

            // 4) Provision ONE box. floating IP is forced on via Hyperstack:AssignFloatingIp=true.
            var spec = new CloudBoxSpec(
                Name: agentId, FlavorName: flavor, UserData: cloudInit, Region: region,
                Labels: ["role=forge-build", "purpose=e2e-probe"]);

            string? boxId = null;
            try
            {
                CloudBoxResult box;
                try
                {
                    box = await provisioner.ProvisionAsync(spec, cloudInit, spec.Labels, ct);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Provisioning failed.");
                    await secretStore.InvalidateAsync(agentId, ct);
                    return 4;
                }

                boxId = box.BoxId;
                Console.WriteLine();
                Console.WriteLine($"==> PROVISIONED box id: {boxId}  (status {box.Status}, ip {box.Ip ?? "pending"})");
                Console.WriteLine();

                // 5) Poll the registry for the agent to register (Hello succeeded), logging box transitions.
                var connected = await PollForConnectionAsync(agentId, boxId, ct);

                if (connected)
                {
                    Console.WriteLine();
                    Console.WriteLine($"E2E SUCCESS: agent {agentId} connected and authenticated over WSS");
                    Console.WriteLine();
                    return 0;
                }

                var last = await SafeGetStatusAsync(boxId, ct);
                Console.WriteLine();
                Console.WriteLine($"E2E TIMEOUT: agent {agentId} never registered within {Budget.TotalMinutes:0} min. Last box status: {last}.");
                Console.WriteLine();
                return 5;
            }
            finally
            {
                await TeardownAsync(boxId, agentId);
            }
        }

        private async Task<bool> PollForConnectionAsync(string agentId, string boxId, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            CloudBoxStatus? lastStatus = null;
            while (sw.Elapsed < Budget && !ct.IsCancellationRequested)
            {
                // The endpoint registers the live connection by agentId; ConnectedAgentIds reflects it.
                if (registry.ConnectedAgentIds.Contains(agentId))
                {
                    return true;
                }

                var status = await SafeGetStatusAsync(boxId, ct);
                if (status != lastStatus)
                {
                    logger.LogInformation("Box {Box} status: {Status} (waiting for Hello, {Elapsed:0}s elapsed).",
                        boxId, status, sw.Elapsed.TotalSeconds);
                    lastStatus = status;
                }

                try { await Task.Delay(PollInterval, ct); }
                catch (OperationCanceledException) { break; }
            }
            return registry.ConnectedAgentIds.Contains(agentId);
        }

        private async Task<CloudBoxStatus?> SafeGetStatusAsync(string boxId, CancellationToken ct)
        {
            try
            {
                var box = await provisioner.GetAsync(boxId, CancellationToken.None);
                return box?.Status;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Box status read failed (transient).");
                return null;
            }
        }

        /// <summary>
        /// ALWAYS-run teardown: delete the box (retrying while the provider says NotYetDeletable because the box
        /// is still in BUILD), then invalidate the per-box secret. Prints a clear warning with the id if the box
        /// could not be confirmed deleted so the operator can remove it manually.
        /// </summary>
        private async Task TeardownAsync(string? boxId, string agentId)
        {
            if (!string.IsNullOrWhiteSpace(boxId))
            {
                var deleted = false;
                var sw = Stopwatch.StartNew();
                var teardownBudget = TimeSpan.FromMinutes(5);
                while (sw.Elapsed < teardownBudget)
                {
                    try
                    {
                        var outcome = await provisioner.DeleteAsync(boxId, CancellationToken.None);
                        if (outcome is DeleteOutcome.Deleted or DeleteOutcome.NotFound)
                        {
                            deleted = true;
                            break;
                        }
                        // NotYetDeletable: box still in BUILD  -  wait and retry.
                        logger.LogInformation("Box {Box} not yet deletable (still building); retrying...", boxId);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Delete attempt for box {Box} failed; retrying...", boxId);
                    }
                    await Task.Delay(TimeSpan.FromSeconds(10), CancellationToken.None);
                }

                if (deleted)
                {
                    Console.WriteLine($"TEARDOWN: box {boxId} deleted");
                }
                else
                {
                    Console.WriteLine(
                        $"TEARDOWN WARNING: box {boxId} could NOT be confirmed deleted within 5 min  -  " +
                        $"DELETE IT MANUALLY in the Hyperstack console to stop billing.");
                }
            }

            try
            {
                await secretStore.InvalidateAsync(agentId, CancellationToken.None);
                logger.LogInformation("Invalidated per-box secret for agent {Agent}.", agentId);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not invalidate the per-box secret for {Agent}.", agentId);
            }
        }

        /// <summary>
        /// The SLIM cloud-init: trust our DEV cert, fetch the signed agent binary, write a 0600 agent.env,
        /// and run the agent. NO docker, NO base clone  -  this only validates connect + HMAC Hello.
        /// </summary>
        private string BuildSlimCloudInit(string caPem, SignedArtifact signed, string agentId, string secretB64)
        {
            var agentEnv = string.Join('\n',
                $"FORGE_PORTAL_URL={portalWss}",
                $"FORGE_AGENT_SECRET={secretB64}",
                $"FORGE_AGENT_ID={agentId}",
                "FORGE_BASES=/var/forge/bases",
                "FORGE_WORK=/var/forge/work");

            var fetchAgent =
                $"curl -fsSL -H 'Authorization: Bearer {signed.Token}' -o /var/forge/forge-agent '{signed.Url}'";

            var runAgent =
                "bash -c 'set -a; . /var/forge/agent.env; set +a; " +
                "nohup /var/forge/forge-agent >/var/forge/agent.log 2>&1 &'";

            var sb = new System.Text.StringBuilder();
            sb.Append("#cloud-config\n");
            sb.Append("write_files:\n");
            AppendWriteFile(sb, "/usr/local/share/ca-certificates/forge-portal.crt", "0644", caPem);
            AppendWriteFile(sb, "/var/forge/agent.env", "0600", agentEnv);
            sb.Append("runcmd:\n");
            sb.Append("  - mkdir -p /var/forge /var/forge/bases /var/forge/work\n");
            // Install our DEV cert into the system trust store so the agent's default ClientWebSocket trusts WSS.
            sb.Append("  - update-ca-certificates\n");
            sb.Append($"  - {fetchAgent}\n");
            sb.Append("  - chmod +x /var/forge/forge-agent\n");
            sb.Append($"  - {runAgent}\n");
            return sb.ToString();
        }

        private static void AppendWriteFile(System.Text.StringBuilder sb, string path, string permissions, string content)
        {
            sb.Append($"  - path: {path}\n");
            sb.Append($"    permissions: '{permissions}'\n");
            sb.Append("    content: |\n");
            foreach (var line in content.Replace("\r", string.Empty).Split('\n'))
            {
                sb.Append("      ");
                sb.Append(line);
                sb.Append('\n');
            }
        }
    }

    // ---- small env helpers ------------------------------------------------------------------
    private static string Env(string name, string fallback)
    {
        var v = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(v) ? fallback : v.Trim();
    }

    private static int EnvInt(string name, int fallback)
    {
        var v = Environment.GetEnvironmentVariable(name);
        return int.TryParse(v, out var n) ? n : fallback;
    }

    /// <summary>Walk up from the probe's base dir to the repo root (the folder that has a tools/ subdir).</summary>
    private static string ResolveRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "tools"))
                && Directory.Exists(Path.Combine(dir.FullName, "src")))
            {
                return dir.FullName;
            }
        }
        // Fallback: assume the conventional layout tools/E2EProbe/bin/<cfg>/net10.0.
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    }
}
