using System.Diagnostics.CodeAnalysis;
using System.Net.WebSockets;
using System.Text;
using Forge.Protocol;

namespace Forge.Agent;

/// <summary>
/// The agent's side of the command channel: it <b>dials out</b> to the portal over WSS (so the build box
/// needs no inbound ports), authenticates every frame with the shared-secret HMAC envelope, and runs one
/// job at a time — streaming <see cref="FrameKind.Log"/> frames and a terminal <see cref="FrameKind.Result"/>.
/// Inbound frames that fail the HMAC or the replay window are dropped silently. Jobs are processed
/// sequentially (a build box runs one heavy compile at a time).
/// </summary>
[SuppressMessage("Reliability", "CA1001",
    Justification = "_sendLock is a SemaphoreSlim used only as an async send-serialization gate; its " +
        "AvailableWaitHandle is never accessed, so it holds no unmanaged resource and needs no disposal. " +
        "Making the connection IDisposable would force a CA2000 dance in the reconnect loop for no benefit.")]
public sealed class PortalConnection
{
    /// <summary>Max accepted inbound frame size (bytes) — guards against an endless/huge message exhausting memory.</summary>
    private const int MaxMessageBytes = 16 * 1024 * 1024;

    private readonly Uri _url;
    private readonly byte[] _key;
    private readonly string _agentId;
    private readonly JobRunner _runner;
    private readonly TimeSpan _jobTimeout;
    private readonly SlackSink? _slack;
    private readonly ReplayGuard _replay = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private long _rejected;

    /// <summary>Creates a connection to <paramref name="portalUrl"/> (a <c>wss://…</c> endpoint) authenticated by <paramref name="secret"/>. <paramref name="jobTimeout"/> bounds a single job's runtime. <paramref name="slack"/> is an optional box-side ops alert sink.</summary>
    public PortalConnection(Uri portalUrl, byte[] secret, string agentId, JobRunner runner, TimeSpan jobTimeout, SlackSink? slack = null)
    {
        _url = portalUrl ?? throw new ArgumentNullException(nameof(portalUrl));
        _key = secret ?? throw new ArgumentNullException(nameof(secret));
        _agentId = !string.IsNullOrWhiteSpace(agentId) ? agentId : throw new ArgumentNullException(nameof(agentId));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _jobTimeout = jobTimeout > TimeSpan.Zero ? jobTimeout : throw new ArgumentOutOfRangeException(nameof(jobTimeout));
        _slack = slack;
    }

    /// <summary>Connects, announces the agent, then serves jobs until the socket closes or <paramref name="ct"/> fires.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        // Normal/production TLS validation, plus an intrinsic pin for the self-signed DEV portal cert so a
        // freshly-provisioned box trusts the dev endpoint with no per-box CA install. The pin never matches a
        // real CA-issued cert, so production validation is unchanged. See DevTrust.
        ws.Options.RemoteCertificateValidationCallback = DevTrust.ValidateServerCertificate;
        await ws.ConnectAsync(_url, ct).ConfigureAwait(false);

        await SendAsync(ws, FrameKind.Hello,
            ProtocolJson.Serialize(new HelloPayload { AgentId = _agentId, Verbs = AllVerbs }), ct).ConfigureAwait(false);

        // Connected and serving: a boot banner to the server firehose so ops can see the box came online.
        if (_slack is not null)
        {
            await _slack.BootBannerAsync($"connected to {_url}; serving {string.Join(", ", AllVerbs)}.", ct).ConfigureAwait(false);
        }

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
                if ((n & (n - 1)) == 0) // powers of two: 1, 2, 4, 8, …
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

            await HandleJobAsync(ws, job, ct).ConfigureAwait(false);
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
                return null; // oversized / never-ending frame — drop the connection rather than OOM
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
    }
}
