using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net.WebSockets;
using System.Text;
using Forge.Protocol;

namespace Forge.Agent;

/// <summary>
/// The agent's side of the command channel: it <b>dials out</b> to the portal over WSS (so the build box
/// needs no inbound ports), authenticates every frame with the shared-secret HMAC envelope, and runs up to
/// <c>jobSlots</c> jobs concurrently  -  each streaming <see cref="FrameKind.Log"/> frames and a terminal
/// <see cref="FrameKind.Result"/>. Inbound frames that fail the HMAC or the replay window are dropped
/// silently. A free slot is awaited before the next job is accepted (natural backpressure), so the box
/// runs as many heavy compiles in parallel as its hardware was sized for  -  never more.
/// </summary>
[SuppressMessage("Reliability", "CA1001",
    Justification = "_sendLock is a SemaphoreSlim used only as an async send-serialization gate; its " +
        "AvailableWaitHandle is never accessed, so it holds no unmanaged resource and needs no disposal. " +
        "Making the connection IDisposable would force a CA2000 dance in the reconnect loop for no benefit.")]
public sealed class PortalConnection
{
    /// <summary>Max accepted inbound frame size (bytes)  -  guards against an endless/huge message exhausting memory.</summary>
    private const int MaxMessageBytes = 16 * 1024 * 1024;

    private readonly Uri _url;
    private readonly byte[] _key;
    private readonly string _agentId;
    private readonly JobRunner _runner;
    private readonly TimeSpan _jobTimeout;
    private readonly int _cores;
    private readonly int _ramGb;
    private readonly int _jobSlots;
    private readonly SlackSink? _slack;
    private readonly ReplayGuard _replay = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    /// <summary>Bounds concurrent in-flight jobs to the box's sized slot count (one heavy compile per slot).</summary>
    private readonly SemaphoreSlim _slots;
    private long _rejected;

    /// <summary>Creates a connection to <paramref name="portalUrl"/> (a <c>wss://...</c> endpoint) authenticated by <paramref name="secret"/>. <paramref name="jobTimeout"/> bounds a single job's runtime. <paramref name="cores"/>/<paramref name="ramGb"/> are advertised to the portal so it can size this box's build capacity. <paramref name="jobSlots"/> caps concurrent jobs (>=1, should match the portal's computed capacity). <paramref name="slack"/> is an optional box-side ops alert sink.</summary>
    public PortalConnection(Uri portalUrl, byte[] secret, string agentId, JobRunner runner, TimeSpan jobTimeout, int cores, int ramGb, int jobSlots, SlackSink? slack = null)
    {
        _url = portalUrl ?? throw new ArgumentNullException(nameof(portalUrl));
        _key = secret ?? throw new ArgumentNullException(nameof(secret));
        _agentId = !string.IsNullOrWhiteSpace(agentId) ? agentId : throw new ArgumentNullException(nameof(agentId));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _jobTimeout = jobTimeout > TimeSpan.Zero ? jobTimeout : throw new ArgumentOutOfRangeException(nameof(jobTimeout));
        _cores = Math.Max(0, cores);
        _ramGb = Math.Max(0, ramGb);
        _jobSlots = jobSlots > 0 ? jobSlots : throw new ArgumentOutOfRangeException(nameof(jobSlots));
        _slots = new SemaphoreSlim(_jobSlots, _jobSlots);
        _slack = slack;
    }

    /// <summary>Connects, announces the agent, then serves jobs until the socket closes or <paramref name="ct"/> fires.</summary>
    [SuppressMessage("Reliability", "CA2025",
        Justification = "The concurrent job tasks capture the ClientWebSocket, but the finally block awaits " +
            "Task.WhenAll(running) BEFORE the 'using var ws' scope disposes it, so no task can outlive the socket. " +
            "The analyzer cannot see this through the tracked-task dictionary.")]
    public async Task RunAsync(CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        // Normal/production TLS validation, plus an intrinsic pin for the self-signed DEV portal cert so a
        // freshly-provisioned box trusts the dev endpoint with no per-box CA install. The pin never matches a
        // real CA-issued cert, so production validation is unchanged. See DevTrust.
        ws.Options.RemoteCertificateValidationCallback = DevTrust.ValidateServerCertificate;
        await ws.ConnectAsync(_url, ct).ConfigureAwait(false);

        await SendAsync(ws, FrameKind.Hello,
            ProtocolJson.Serialize(BuildHello()), ct).ConfigureAwait(false);

        // Connected and serving: a boot banner to the server firehose so ops can see the box came online.
        if (_slack is not null)
        {
            await _slack.BootBannerAsync(
                $"connected to {_url}; serving {string.Join(", ", AllVerbs)} ({_cores}c/{_ramGb}GB, {_jobSlots} slots).",
                ct).ConfigureAwait(false);
        }

        // Heartbeat: the portal closes any socket that is silent past its idle timeout (default 120s). An
        // agent that is connected but NOT currently building sends nothing on its own  -  so it would be
        // disconnected every ~120s, and (worse) each disconnect FailAllPendings any job dispatched to it,
        // killing in-flight builds. Keep the socket alive by re-sending a Hello frame well inside the
        // window; the portal already treats a duplicate Hello as a no-op that resets the idle timer.
        using var hbCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var heartbeat = HeartbeatLoopAsync(ws, hbCts.Token);

        // Up to _jobSlots jobs run at once. We await a free slot before accepting the next job (backpressure)
        // and launch each on its own task so reads keep flowing. Tracked so shutdown can drain in-flight work.
        var running = new ConcurrentDictionary<Task, byte>();
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                string? message = await ReceiveAsync(ws, ct).ConfigureAwait(false);
                if (message is null)
                {
                    break;
                }

                SignedEnvelope env;
                try { env = ProtocolJson.Deserialize<SignedEnvelope>(message); }
                catch (FormatException) { continue; }

                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (!env.VerifyMac(_key) || !_replay.Accept(env.Nonce, env.TimestampUnix, now) || env.Kind != FrameKind.Job)
                {
                    // Drop silently on the wire (no oracle), but surface a throttled local count so an
                    // operator can see probing / a misconfigured/compromised peer.
                    long n = Interlocked.Increment(ref _rejected);
                    if ((n & (n - 1)) == 0) // powers of two: 1, 2, 4, 8, ...
                    {
                        Console.Error.WriteLine($"forge-agent: dropped {n} unauthenticated/replayed frame(s)");
                        // Surface to ops (throttled): probing / a misconfigured or compromised peer.
                        _slack?.Report(SlackChannelKind.Systems, $":shield: dropped {n} unauthenticated/replayed frame(s)");
                    }

                    continue;
                }

                JobRequest job;
                try { job = ProtocolJson.Deserialize<JobRequest>(env.Payload); }
                catch (FormatException) { continue; }

                // Block here until a build slot frees  -  never accept more concurrent jobs than the box is
                // sized for. The portal's capacity guard already limits dispatch; this is belt-and-braces.
                await _slots.WaitAsync(ct).ConfigureAwait(false);
                var jobTask = RunJobWithSlotAsync(ws, job, ct);
                running[jobTask] = 0;
                _ = jobTask.ContinueWith(t => running.TryRemove(t, out _),
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        finally
        {
            // Stop the heartbeat first so it can't race a send against the closing socket.
            await hbCts.CancelAsync().ConfigureAwait(false);
            try { await heartbeat.ConfigureAwait(false); } catch { /* heartbeat faults are non-fatal */ }

            // Drain in-flight jobs so a clean disconnect/shutdown doesn't abandon a build mid-stream.
            try { await Task.WhenAll(running.Keys).ConfigureAwait(false); }
            catch { /* individual job faults are already logged in RunJobWithSlotAsync */ }
        }
    }

    /// <summary>Interval between keepalive Hellos  -  comfortably under the portal's 120s default idle timeout.</summary>
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(40);

    /// <summary>
    /// Periodically re-sends a Hello frame so an idle (non-building) agent is not closed by the portal's
    /// idle timeout. Exits quietly when the connection ends or a send fails (the receive loop owns the
    /// real disconnect handling); a send fault here just stops the heartbeat.
    /// </summary>
    private async Task HeartbeatLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                await Task.Delay(HeartbeatInterval, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || ws.State != WebSocketState.Open)
                {
                    break;
                }
                await SendAsync(ws, FrameKind.Hello,
                    ProtocolJson.Serialize(BuildHello()), ct)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // normal shutdown
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"forge-agent: heartbeat stopped: {ex.Message}");
        }
    }

    /// <summary>Runs one job on a held build slot, releasing the slot when it terminates (success or fault).</summary>
    private async Task RunJobWithSlotAsync(ClientWebSocket ws, JobRequest job, CancellationToken ct)
    {
        try
        {
            await HandleJobAsync(ws, job, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // A faulted job must not take the agent down or leak its slot; log and move on.
            Console.Error.WriteLine($"forge-agent: job {job.JobId} faulted: {ex.Message}");
        }
        finally
        {
            _ = _slots.Release();
        }
    }

    private async Task HandleJobAsync(ClientWebSocket ws, JobRequest job, CancellationToken ct)
    {
        // Job-received narrative for ops (best-effort): which verb landed on this box and when.
        _slack?.Report(SlackChannelKind.Server, $":inbox_tray: job {job.JobId} received: {job.Verb.ToString().ToLowerInvariant()}");

        long seq = 0;
        // Per-job deadline linked to the connection token: a hung/runaway job fails on its own without
        // bringing the agent down. Shutdown (ct) is distinguished from a job timeout by the `when` filter.
        using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        jobCts.CancelAfter(_jobTimeout);

        Task Log(string stream, string text) =>
            SendAsync(ws, FrameKind.Log, ProtocolJson.Serialize(new LogFrame
            {
                JobId = job.JobId,
                Seq = Interlocked.Increment(ref seq),
                Stream = stream,
                Text = text,
            }), ct);

        JobResult result;
        try
        {
            result = await _runner.RunAsync(job, Log, jobCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            result = new JobResult { JobId = job.JobId, Status = "failed", ExitCode = 124, Message = "job timed out" };
        }

        // Box-side ops alert on a failed/timed-out job (best-effort, fire-and-forget). JobRunner already emits the
        // specific generation/build/regtest events; this is the catch-all for terminal failures of verbs without a
        // more specific event (e.g. publish, update, timeout) and belt-and-braces if the portal's forward is lost.
        if (!string.Equals(result.Status, "ok", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(result.Status, "updated", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(result.Status, "uptodate", StringComparison.OrdinalIgnoreCase))
        {
            _slack?.JobFailed(job.JobId, job.Verb.ToString().ToLowerInvariant(), result.Status, result.ExitCode, result.Message);
        }

        await SendAsync(ws, FrameKind.Result, ProtocolJson.Serialize(result), ct).ConfigureAwait(false);
    }

    private async Task SendAsync(ClientWebSocket ws, FrameKind kind, string payload, CancellationToken ct)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        SignedEnvelope env = SignedEnvelope.Sign(_key, kind, payload, now);
        byte[] bytes = Encoding.UTF8.GetBytes(ProtocolJson.Serialize(env));

        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
        }
        finally
        {
            _ = _sendLock.Release();
        }
    }

    private static async Task<string?> ReceiveAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            WebSocketReceiveResult r;
            try { r = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false); }
            catch (WebSocketException) { return null; }

            if (r.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            ms.Write(buffer, 0, r.Count);
            if (ms.Length > MaxMessageBytes)
            {
                return null; // oversized / never-ending frame  -  drop the connection rather than OOM
            }

            if (r.EndOfMessage)
            {
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }
    }

    private static readonly IReadOnlyList<string> AllVerbs =
        [.. Enum.GetNames<JobVerb>().Select(n => n.ToLowerInvariant())];

    private sealed record HelloPayload
    {
        public required string AgentId { get; init; }
        public required IReadOnlyList<string> Verbs { get; init; }

        /// <summary>Hardware hints so the portal can size this box's remote build capacity (forward-compatible).</summary>
        public int? Cores { get; init; }
        public int? RamGb { get; init; }

        /// <summary>Live host telemetry (CPU load, RAM, disk, net IO) sampled per heartbeat; null on non-Linux.</summary>
        public HostMetricsSample? Metrics { get; init; }
    }

    /// <summary>Builds a Hello payload with a FRESH host-metrics sample  -  call per send so the heartbeat carries live telemetry.</summary>
    private HelloPayload BuildHello() => new()
    {
        AgentId = _agentId,
        Verbs = AllVerbs,
        Cores = _cores,
        RamGb = _ramGb,
        Metrics = HostMetrics.Read(),
    };
}
