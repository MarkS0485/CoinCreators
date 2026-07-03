#if FORGE_LIB
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Forge.Protocol;

namespace Foundry.Core.Services.Forge;

/// <summary>
/// A single authenticated agent connection. Owns the agent's verified shared secret (for signing
/// outbound Job frames and verifying inbound frames), the send side of the WebSocket (serialised
/// behind a lock  -  one writer at a time), the per-job awaiting <see cref="JobResult"/> tasks, and the
/// per-job log sinks. Identity is the <c>agentId</c>; the duplex pump in
/// <see cref="ForgeChannelEndpoint"/> drives receives, routing Log/Result here.
///
/// The secret is held only in memory for the connection's lifetime and zeroed on dispose; it is never
/// logged or surfaced.
/// </summary>
internal sealed class ForgeAgentConnection : IDisposable
{
    private readonly WebSocket _socket;
    private readonly byte[] _secret;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly TimeProvider _clock;

    private readonly ConcurrentDictionary<string, TaskCompletionSource<JobResult>> _pending = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Func<LogFrame, Task>> _logSinks = new(StringComparer.Ordinal);

    public string AgentId { get; }
    public IReadOnlyList<string> Verbs { get; }
    public DateTime ConnectedUtc { get; }
    public DateTime LastSeenUtc { get; private set; }

    public ForgeAgentConnection(string agentId, IReadOnlyList<string> verbs, WebSocket socket, byte[] secret, TimeProvider clock)
    {
        AgentId = agentId;
        Verbs = verbs;
        _socket = socket;
        _secret = secret;
        _clock = clock;
        ConnectedUtc = clock.GetUtcNow().UtcDateTime;
        LastSeenUtc = ConnectedUtc;
    }

    public void Touch() => LastSeenUtc = _clock.GetUtcNow().UtcDateTime;

    private long NowUnix => _clock.GetUtcNow().ToUnixTimeSeconds();

    /// <summary>Signs <paramref name="kind"/>+<paramref name="payload"/> with this agent's secret and sends it as a single text frame.</summary>
    public async Task SendAsync(FrameKind kind, string payload, CancellationToken ct)
    {
        var envelope = SignedEnvelope.Sign(_secret, kind, payload, NowUnix);
        var json = ProtocolJson.Serialize(envelope);
        var bytes = Encoding.UTF8.GetBytes(json);

        await _sendLock.WaitAsync(ct);
        try
        {
            await _socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>Verifies a received envelope's HMAC against this agent's secret (constant-time, in SignedEnvelope).</summary>
    public bool VerifyMac(SignedEnvelope envelope) => envelope.VerifyMac(_secret);

    /// <summary>
    /// Registers an awaiting result + optional log sink for a dispatched job, then returns the Task to
    /// await. The job id must be unique for the connection's lifetime (the dispatcher enforces uniqueness).
    /// </summary>
    public Task<JobResult> RegisterJob(string jobId, Func<LogFrame, Task>? onLog, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<JobResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(jobId, tcs))
        {
            throw new InvalidOperationException($"a job '{jobId}' is already in flight on agent '{AgentId}'");
        }

        if (onLog is not null)
        {
            _logSinks[jobId] = onLog;
        }

        // Cancellation (caller timeout / shutdown) fails the awaiting task and unregisters the job.
        ct.Register(() =>
        {
            if (_pending.TryRemove(jobId, out var t))
            {
                _logSinks.TryRemove(jobId, out _);
                t.TrySetCanceled();
            }
        });

        return tcs.Task;
    }

    /// <summary>Routes an inbound Log frame to its job's sink (best-effort; sink exceptions are swallowed by the caller).</summary>
    public async Task RouteLogAsync(LogFrame log)
    {
        if (_logSinks.TryGetValue(log.JobId, out var sink))
        {
            await sink(log);
        }
    }

    /// <summary>Completes the awaiting Task for a Result frame and clears the job's log sink.</summary>
    public void CompleteResult(JobResult result)
    {
        _logSinks.TryRemove(result.JobId, out _);
        if (_pending.TryRemove(result.JobId, out var tcs))
        {
            tcs.TrySetResult(result);
        }
    }

    /// <summary>Fails every in-flight job (connection dropped / closing) so callers don't hang.</summary>
    public void FailAllPending(Exception ex)
    {
        foreach (var kv in _pending)
        {
            if (_pending.TryRemove(kv.Key, out var tcs))
            {
                tcs.TrySetException(ex);
            }
        }
        _logSinks.Clear();
    }

    public void Dispose()
    {
        FailAllPending(new OperationCanceledException("agent connection disposed"));
        _sendLock.Dispose();
        CryptographicOperations.ZeroMemory(_secret);
    }
}
#endif
