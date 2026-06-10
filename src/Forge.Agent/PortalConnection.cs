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
    private readonly Uri _url;
    private readonly byte[] _key;
    private readonly string _agentId;
    private readonly JobRunner _runner;
    private readonly ReplayGuard _replay = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    /// <summary>Creates a connection to <paramref name="portalUrl"/> (a <c>wss://…</c> endpoint) authenticated by <paramref name="secret"/>.</summary>
    public PortalConnection(Uri portalUrl, byte[] secret, string agentId, JobRunner runner)
    {
        _url = portalUrl ?? throw new ArgumentNullException(nameof(portalUrl));
        _key = secret ?? throw new ArgumentNullException(nameof(secret));
        _agentId = !string.IsNullOrWhiteSpace(agentId) ? agentId : throw new ArgumentNullException(nameof(agentId));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
    }

    /// <summary>Connects, announces the agent, then serves jobs until the socket closes or <paramref name="ct"/> fires.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(_url, ct).ConfigureAwait(false);

        await SendAsync(ws, FrameKind.Hello,
            ProtocolJson.Serialize(new HelloPayload { AgentId = _agentId, Verbs = AllVerbs }), ct).ConfigureAwait(false);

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
                continue; // unauthenticated / replayed / not a job — drop
            }

            JobRequest job;
            try { job = ProtocolJson.Deserialize<JobRequest>(env.Payload); }
            catch (FormatException) { continue; }

            await HandleJobAsync(ws, job, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleJobAsync(ClientWebSocket ws, JobRequest job, CancellationToken ct)
    {
        long seq = 0;
        Task Log(string stream, string text) =>
            SendAsync(ws, FrameKind.Log, ProtocolJson.Serialize(new LogFrame
            {
                JobId = job.JobId,
                Seq = Interlocked.Increment(ref seq),
                Stream = stream,
                Text = text,
            }), ct);

        JobResult result = await _runner.RunAsync(job, Log, ct).ConfigureAwait(false);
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
