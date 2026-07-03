using Foundry.Core.Services.Diagnostics;
using Foundry.Core.Services.Notifications;
using Foundry.Core.Services.Slack;
using Microsoft.Extensions.Options;
#if FORGE_LIB
using System.Net.WebSockets;
using System.Text;
using Forge.Protocol;
using Foundry.Core.Services.Build;
#endif

namespace Foundry.Core.Services.Forge;

/// <summary>
/// The portal-side WebSocket handler for the Forge command channel, mapped at <c>/forge/agent</c>. The
/// AGENT dials out to the portal over WSS; the portal is the WS server. The endpoint:
/// <list type="number">
/// <item>refuses the upgrade unless the request is HTTPS (WSS/TLS only) and the channel is configured;</item>
/// <item>reads the FIRST text frame, requires <c>Kind==Hello</c>, resolves the agent's secret from the
/// environment, HMAC-verifies the frame and replay-guards it, and rejects unknown ids / bad MAC / stale frames;</item>
/// <item>registers the connection by <c>agentId</c> + declared verbs, then runs the duplex pump:
/// every inbound frame is HMAC-verified + replay-guarded, <c>Log</c> routes to the job's sink and
/// <c>Result</c> completes the awaiting task; idle past the timeout closes the socket gracefully.</item>
/// </list>
/// </summary>
public sealed class ForgeChannelEndpoint(
    ForgeAgentRegistry registry,
    IOptionsMonitor<ForgeAgentOptions> options,
    TimeProvider clock,
#pragma warning disable CS9113 // scopeFactory + cloudSecrets + notifications + heartbeats are only consumed under FORGE_LIB.
    IServiceScopeFactory scopeFactory,
    ICloudAgentSecretStore cloudSecrets,
    NotificationDispatcher notifications,
    IWorkerHeartbeatRegistry heartbeats,
#pragma warning restore CS9113
    ILogger<ForgeChannelEndpoint> logger)
{
    /// <summary>The route the endpoint is mapped at.</summary>
    public const string Path = "/forge/agent";

    /// <summary>Hard upper bound on a single inbound message (the envelope payload itself caps at 32 MiB).</summary>
    private const int MaxFrameBytes = 40 * 1024 * 1024;

    /// <summary>Handles one agent connection from accept to close. Wired in Program.cs at <see cref="Path"/>.</summary>
    public async Task HandleAsync(HttpContext context)
    {
        var opts = options.CurrentValue;

        // WSS/TLS ONLY: refuse the upgrade unless the request arrived over HTTPS.
        if (!context.Request.IsHttps)
        {
            logger.LogWarning("Forge channel upgrade refused: connection is not HTTPS (WSS/TLS required).");
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        // Open the channel on the master switch alone: ephemeral cloud boxes authenticate via the
        // dynamic per-box secret store (resolved at the Hello stage), so the endpoint must NOT require
        // a non-empty static ForgeAgents list. Unknown ids / bad MAC are still rejected at Hello.
        if (!opts.Enabled)
        {
            logger.LogWarning("Forge channel upgrade refused: channel disabled (ForgeAgents:Enabled is false).");
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

#if FORGE_LIB
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var replay = new ReplayGuard(Math.Max(1, opts.ReplayWindowSeconds));
        var idle = TimeSpan.FromSeconds(Math.Max(5, opts.IdleTimeoutSeconds));

        ForgeAgentConnection? connection = null;
        try
        {
            // ---- 1) First frame MUST be a valid, authenticated Hello. ----
            var first = await ReceiveTextAsync(socket, idle, context.RequestAborted);
            if (first is null)
            {
                await CloseAsync(socket, WebSocketCloseStatus.ProtocolError, "expected Hello");
                return;
            }

            var auth = await AuthenticateHelloAsync(socket, first, opts, replay);
            if (auth is null)
            {
                // AuthenticateHello already closed the socket with a precise status.
                return;
            }
            connection = auth.Connection;
            var (helloCores, helloRamGb) = (auth.Cores, auth.RamGb);

            registry.Register(connection);
            logger.LogInformation("Forge agent '{Agent}' connected (verbs: {Verbs}).",
                connection.AgentId, string.Join(",", connection.Verbs));

            // Mirror the connected agent into the RemoteServer (build box) table so the BuildScheduler can
            // size + assign work to it. Resolve the scoped service via a fresh scope (never capture it in
            // this singleton). Bases come from the agent's config allow-list; optional hardware hints come
            // from the Hello frame (forward-compatible  -  absent on older agents).
            await UpsertAgentServerAsync(connection.AgentId, connection.Verbs, helloCores, helloRamGb, opts);

            // Surface the agent as a live worker on the Worker-health board, with its first metrics sample.
            BeatAgent(connection, auth.Metrics);

            // ---- 2) Duplex pump: verify + replay-guard every frame; route Log/Result. ----
            await PumpAsync(socket, connection, replay, idle, context.RequestAborted);
        }
        catch (OperationCanceledException)
        {
            // host shutdown / client abort  -  fall through to cleanup.
        }
        catch (WebSocketException ex)
        {
            logger.LogInformation("Forge agent '{Agent}' socket closed: {Msg}", connection?.AgentId ?? "?", ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Forge channel handler error for agent '{Agent}'", connection?.AgentId ?? "?");
            notifications.OpsError(SlackChannelKind.Systems, $"Forge channel handler error for agent '{connection?.AgentId ?? "?"}'", ex);
        }
        finally
        {
            if (connection is not null)
            {
                registry.Remove(connection);
                connection.FailAllPending(new IOException("agent connection closed"));
                connection.Dispose();
                // Reflect the disconnect in the build-box table (Offline + last heartbeat).
                await MarkAgentOfflineAsync(connection.AgentId);
                logger.LogInformation("Forge agent '{Agent}' disconnected.", connection.AgentId);
            }
        }
#else
        // Channel code is compiled out without the engine; never accept the upgrade.
        logger.LogDebug("Forge channel unavailable (FORGE_LIB not defined).");
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await Task.CompletedTask;
#endif
    }

#if FORGE_LIB
    /// <summary>An authenticated Hello result: the ready connection plus the agent's optional hardware hints + live metrics.</summary>
    private sealed record HelloAuth(ForgeAgentConnection Connection, int? Cores, int? RamGb, HostMetricsSample? Metrics);

    /// <summary>
    /// Validates the Hello frame: deserialize -> require Kind==Hello -> resolve the declared agent's
    /// secret from env -> HMAC-verify -> replay-guard. Closes the socket with a precise status and
    /// returns null on any failure; returns a ready (unregistered) connection + hardware hints on success.
    /// </summary>
    private async Task<HelloAuth?> AuthenticateHelloAsync(
        WebSocket socket, string firstFrameJson, ForgeAgentOptions opts, ReplayGuard replay)
    {
        SignedEnvelope envelope;
        try
        {
            envelope = ProtocolJson.Deserialize<SignedEnvelope>(firstFrameJson);
        }
        catch (Exception)
        {
            await CloseAsync(socket, WebSocketCloseStatus.ProtocolError, "malformed envelope");
            return null;
        }

        if (envelope.Kind != FrameKind.Hello)
        {
            await CloseAsync(socket, WebSocketCloseStatus.PolicyViolation, "first frame must be Hello");
            return null;
        }

        ForgeHello? hello;
        try
        {
            hello = ProtocolJson.Deserialize<ForgeHello>(envelope.Payload);
        }
        catch (Exception)
        {
            await CloseAsync(socket, WebSocketCloseStatus.ProtocolError, "malformed Hello");
            return null;
        }

        var agentId = hello?.AgentId;

        // STATIC path first: a configured ForgeAgents agent resolves its secret DB-encrypted-first (the
        // per-agent Forge:Agent:{AgentId}:Secret key) -> the configured SecretEnvVar, then the byte length
        // is validated against the >=32-byte minimum here (the secret is never logged).
        var cfg = opts.Find(agentId);
        if (cfg is not null)
        {
            var staticSecret = ResolveAgentSecret(cfg, out var secretError);
            if (staticSecret is null)
            {
                // Secret missing/short  -  config problem, but never reveal detail to the client. Log only the reason (no secret).
                logger.LogError("Forge Hello rejected for agent '{Agent}': {Reason}.", cfg.AgentId, secretError);
                notifications.OpsError(SlackChannelKind.Systems, $"Forge Hello rejected for agent '{cfg.AgentId}': {secretError}");
                await CloseAsync(socket, WebSocketCloseStatus.PolicyViolation, "unauthorised");
                return null;
            }

            return await FinishHelloAsync(
                socket, envelope, replay, hello!, cfg.AgentId, staticSecret, cfg.AllowsVerb);
        }

        // DYNAMIC path: a freshly provisioned cloud box presents a per-box secret minted by the
        // orchestrator and persisted (encrypted) in the cloud secret store. Consulted only AFTER the
        // static lookup misses, so behaviour is identical to today when the store is empty.
        var resolution = await cloudSecrets.ResolveAsync(agentId!, CancellationToken.None);
        if (resolution is null)
        {
            // Unknown agent id (neither static nor dynamic)  -  reject. (Do not reveal which part failed.)
            logger.LogWarning("Forge Hello rejected: unknown agentId '{Agent}'.", agentId);
            await CloseAsync(socket, WebSocketCloseStatus.PolicyViolation, "unauthorised");
            return null;
        }

        var allowedVerbs = resolution.AllowedVerbs;
        bool AllowsDynamicVerb(string v) => allowedVerbs.Any(a => string.Equals(a, v, StringComparison.OrdinalIgnoreCase));

        // The connection owns + zeroes its secret on dispose; hand it a CLONE so the store's cached copy
        // (shared across reconnects of the same box) is never corrupted.
        return await FinishHelloAsync(
            socket, envelope, replay, hello!, agentId!, (byte[])resolution.Secret.Clone(), AllowsDynamicVerb);
    }

    /// <summary>
    /// Resolve a static agent's shared secret DB-encrypted-first (<c>Forge:Agent:{AgentId}:Secret</c>) ->
    /// its configured <see cref="ForgeAgentConfig.SecretEnvVar"/>, decode base64-or-UTF8, then enforce the
    /// >= <see cref="ForgeAgentOptions.MinSecretBytes"/> minimum. Returns null (with <paramref name="error"/>
    /// set, no secret revealed) when unset or too short. Mirrors the old <c>ForgeAgentConfig.ResolveSecret</c>
    /// but DB-first via <see cref="ISecretResolver"/> resolved through a fresh scope.
    /// </summary>
    private byte[]? ResolveAgentSecret(ForgeAgentConfig cfg, out string? error)
    {
        error = null;
        using var scope = scopeFactory.CreateScope();
        var resolver = scope.ServiceProvider.GetRequiredService<Settings.ISecretResolver>();

        var bytes = resolver.ResolveBytes($"Forge:Agent:{cfg.AgentId}:Secret", cfg.SecretEnvVar);
        if (bytes is null)
        {
            error = $"agent '{cfg.AgentId}' secret (DB key 'Forge:Agent:{cfg.AgentId}:Secret' / env var '{cfg.SecretEnvVar}') is not set";
            return null;
        }
        if (bytes.Length < ForgeAgentOptions.MinSecretBytes)
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);
            error = $"agent '{cfg.AgentId}' secret is too short (< {ForgeAgentOptions.MinSecretBytes} bytes)";
            return null;
        }
        return bytes;
    }

    /// <summary>
    /// Shared tail of Hello authentication once a secret (static or dynamic) has been resolved: HMAC-verify
    /// -> replay-guard -> intersect declared verbs with the allow-list -> build the authenticated connection.
    /// Zeroes the secret and closes the socket on any failure. Identical verification flow for both paths.
    /// </summary>
    private async Task<HelloAuth?> FinishHelloAsync(
        WebSocket socket, SignedEnvelope envelope, ReplayGuard replay, ForgeHello hello,
        string agentId, byte[] secret, Func<string, bool> allowsVerb)
    {
        if (!envelope.VerifyMac(secret))
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(secret);
            logger.LogWarning("Forge Hello rejected: bad HMAC for agent '{Agent}'.", agentId);
            await CloseAsync(socket, WebSocketCloseStatus.PolicyViolation, "unauthorised");
            return null;
        }

        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        if (!replay.Accept(envelope.Nonce, envelope.TimestampUnix, now))
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(secret);
            logger.LogWarning("Forge Hello rejected: stale/replayed frame for agent '{Agent}'.", agentId);
            await CloseAsync(socket, WebSocketCloseStatus.PolicyViolation, "unauthorised");
            return null;
        }

        // Declared verbs are intersected with the allow-list  -  an agent can only advertise what its
        // secret is permitted to drive.
        var declared = (hello.Verbs ?? [])
            .Where(allowsVerb)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // CA2000: the connection's lifetime is owned by ForgeAgentRegistry (Register disposes the prior
        // socket on reconnect, Remove disposes it on disconnect). This method only constructs and hands
        // it off to the caller, which registers it  -  disposing here would close the socket immediately.
#pragma warning disable CA2000
        return new HelloAuth(
            new ForgeAgentConnection(agentId, declared, socket, secret, clock),
            hello.Cores,
            hello.RamGb,
            hello.Metrics);
#pragma warning restore CA2000
    }

    /// <summary>
    /// Upsert the connected agent's <see cref="Foundry.Core.Models.Build.RemoteServer"/> row (build box)
    /// so the BuildScheduler can size + assign work to it. Resolved through a FRESH scope  -  the scoped
    /// <see cref="RemoteServerService"/> is never captured by this singleton endpoint. Bases come from the
    /// agent's config allow-list; cores/RAM are optional Hello hints (kept admin-entered when absent).
    /// Resilient: a database hiccup must never drop the live agent connection.
    /// </summary>
    private async Task UpsertAgentServerAsync(
        string agentId, IReadOnlyList<string> verbs, int? cores, int? ramGb, ForgeAgentOptions opts)
    {
        try
        {
            var bases = opts.Find(agentId)?.AllowedBaseIds ?? [];
            using var scope = scopeFactory.CreateScope();
            var servers = scope.ServiceProvider.GetRequiredService<RemoteServerService>();
            await servers.UpsertFromAgentAsync(agentId, verbs, bases, cores, ramGb, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not upsert RemoteServer row for agent '{Agent}'", agentId);
            notifications.OpsError(SlackChannelKind.Systems, $"Could not upsert RemoteServer row for agent '{agentId}'", ex);
        }
    }

    /// <summary>Mark the agent's build-box row Offline on disconnect (fresh scope; never throws to caller).</summary>
    private async Task MarkAgentOfflineAsync(string agentId)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var servers = scope.ServiceProvider.GetRequiredService<RemoteServerService>();
            await servers.MarkOfflineAsync(agentId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not mark RemoteServer row Offline for agent '{Agent}'", agentId);
            notifications.OpsError(SlackChannelKind.Systems, $"Could not mark RemoteServer row Offline for agent '{agentId}'", ex);
        }
    }

    /// <summary>
    /// Report the agent to the in-memory worker-health registry as a "Build agent" worker, attaching its
    /// latest host metrics. Called on connect and on every keepalive Hello, so the board stays live + fresh.
    /// </summary>
    private void BeatAgent(ForgeAgentConnection conn, HostMetricsSample? metrics)
    {
        var status = conn.Verbs.Count > 0
            ? $"online . serves {string.Join(", ", conn.Verbs)}"
            : "online";
        heartbeats.Beat(conn.AgentId, status, "Build agent", metrics);
    }

    /// <summary>Parse the keepalive Hello's body (best-effort) for fresh metrics and refresh the worker board.</summary>
    private void RefreshAgentMetrics(ForgeAgentConnection conn, SignedEnvelope envelope)
    {
        HostMetricsSample? metrics = null;
        try
        {
            metrics = ProtocolJson.Deserialize<ForgeHello>(envelope.Payload).Metrics;
        }
        catch
        {
            // A malformed/absent metrics body is fine  -  still count the keepalive as a tick.
        }
        BeatAgent(conn, metrics);
    }

    /// <summary>Receive/verify loop until the socket closes or goes idle past the timeout.</summary>
    private async Task PumpAsync(
        WebSocket socket, ForgeAgentConnection conn, ReplayGuard replay, TimeSpan idle, CancellationToken ct)
    {
        while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            var json = await ReceiveTextAsync(socket, idle, ct);
            if (json is null)
            {
                // Clean close or idle timeout.
                if (socket.State == WebSocketState.Open)
                {
                    await CloseAsync(socket, WebSocketCloseStatus.NormalClosure, "idle");
                }
                return;
            }

            SignedEnvelope envelope;
            try
            {
                envelope = ProtocolJson.Deserialize<SignedEnvelope>(json);
            }
            catch (Exception)
            {
                logger.LogWarning("Forge agent '{Agent}': dropping malformed frame.", conn.AgentId);
                continue;
            }

            // HMAC-verify EVERY frame (not just Hello) + replay-guard EVERY frame.
            if (!conn.VerifyMac(envelope))
            {
                logger.LogWarning("Forge agent '{Agent}': bad HMAC on {Kind} frame  -  dropping.", conn.AgentId, envelope.Kind);
                continue;
            }

            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            if (!replay.Accept(envelope.Nonce, envelope.TimestampUnix, now))
            {
                logger.LogWarning("Forge agent '{Agent}': stale/replayed {Kind} frame  -  dropping.", conn.AgentId, envelope.Kind);
                continue;
            }

            conn.Touch();
            registry.TouchSnapshot(conn);

            switch (envelope.Kind)
            {
                case FrameKind.Log:
                    await RouteLogAsync(conn, envelope);
                    break;

                case FrameKind.Result:
                    RouteResult(conn, envelope);
                    break;

                case FrameKind.Hello:
                    // A re-Hello is the agent's 40s keepalive. Identity is fixed for this socket, so we don't
                    // re-auth  -  but we DO refresh the Worker-health board with the fresh host-metrics it carries.
                    RefreshAgentMetrics(conn, envelope);
                    break;

                default:
                    // Job is portal->agent only; an agent must never send it.
                    logger.LogWarning("Forge agent '{Agent}': unexpected {Kind} frame  -  dropping.", conn.AgentId, envelope.Kind);
                    break;
            }
        }
    }

    private async Task RouteLogAsync(ForgeAgentConnection conn, SignedEnvelope envelope)
    {
        try
        {
            var log = ProtocolJson.Deserialize<LogFrame>(envelope.Payload);
            await conn.RouteLogAsync(log);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Forge agent '{Agent}': bad Log payload.", conn.AgentId);
        }
    }

    private void RouteResult(ForgeAgentConnection conn, SignedEnvelope envelope)
    {
        try
        {
            var result = ProtocolJson.Deserialize<JobResult>(envelope.Payload);
            conn.CompleteResult(result);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Forge agent '{Agent}': bad Result payload.", conn.AgentId);
        }
    }

    /// <summary>
    /// Receive one complete UTF-8 text message, bounded by <see cref="MaxFrameBytes"/> and the idle
    /// timeout. Returns null on a clean close or idle timeout; throws on socket faults.
    /// </summary>
    private static async Task<string?> ReceiveTextAsync(WebSocket socket, TimeSpan idle, CancellationToken ct)
    {
        using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idleCts.CancelAfter(idle);

        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();
        WebSocketReceiveResult result;
        try
        {
            do
            {
                result = await socket.ReceiveAsync(buffer, idleCts.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return null;
                }
#pragma warning disable CA1849 // MemoryStream.Write is an in-memory copy (no I/O)  -  no async needed.
                ms.Write(buffer, 0, result.Count);
#pragma warning restore CA1849
                if (ms.Length > MaxFrameBytes)
                {
                    throw new WebSocketException("inbound frame exceeds the size cap");
                }
            }
            while (!result.EndOfMessage);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Idle timeout (not host shutdown)  -  treat as a quiet close.
            return null;
        }

        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    private static async Task CloseAsync(WebSocket socket, WebSocketCloseStatus status, string description)
    {
        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try
            {
                await socket.CloseAsync(status, description, CancellationToken.None);
            }
            catch
            {
                // best-effort close; ignore secondary faults.
            }
        }
    }
#endif
}
