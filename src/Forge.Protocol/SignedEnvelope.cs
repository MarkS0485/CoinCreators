using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Forge.Protocol;

/// <summary>
/// The signed wrapper around every protocol frame. The HMAC covers the frame kind, the payload, a
/// random nonce and a unix timestamp, so a frame cannot be altered, replayed, or forged without the
/// shared secret. This mirrors the estate's TSGB1 / Jack.Core HMAC remote-API scheme: WSS/TLS for
/// transport secrecy, HMAC-SHA256 for authenticity, nonce+timestamp for replay protection.
/// </summary>
/// <param name="Kind">The frame kind (Hello/Job/Log/Result).</param>
/// <param name="Payload">The JSON payload (a <see cref="JobRequest"/>, <see cref="LogFrame"/>, …).</param>
/// <param name="Nonce">A unique per-message random token (base64).</param>
/// <param name="TimestampUnix">Unix seconds when the frame was signed.</param>
/// <param name="Hmac">Base64 HMAC-SHA256 over the canonical message.</param>
public sealed record SignedEnvelope(FrameKind Kind, string Payload, string Nonce, long TimestampUnix, string Hmac)
{
    /// <summary>Signs a frame with the shared <paramref name="key"/>. <paramref name="nowUnix"/> and the nonce are injected for testability.</summary>
    public static SignedEnvelope Sign(byte[] key, FrameKind kind, string payload, long nowUnix, string? nonce = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(payload);
        string n = nonce ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        string mac = Convert.ToBase64String(Compute(key, kind, payload, n, nowUnix));
        return new SignedEnvelope(kind, payload, n, nowUnix, mac);
    }

    /// <summary>Constant-time HMAC check only (does not check timestamp/nonce — use <see cref="ReplayGuard"/> for those).</summary>
    public bool VerifyMac(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);

        // Reject implausible nonces before doing work, and bound the payload size considered.
        if (string.IsNullOrEmpty(Nonce) || Nonce.Length > 256 || Payload.Length > 32 * 1024 * 1024)
        {
            return false;
        }

        byte[] expected = Compute(key, Kind, Payload, Nonce, TimestampUnix);
        byte[] actual;
        try { actual = Convert.FromBase64String(Hmac); }
        catch (FormatException) { return false; }
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static byte[] Compute(byte[] key, FrameKind kind, string payload, string nonce, long ts)
    {
        // Length-prefixed canonical encoding: no field separator can be confused with field content, so
        // the boundary between nonce and (newline-bearing) payload is unambiguous regardless of contents.
        byte[] nonceBytes = Encoding.UTF8.GetBytes(nonce);
        byte[] payloadBytes = Encoding.UTF8.GetBytes(payload);

        using var ms = new MemoryStream(20 + nonceBytes.Length + payloadBytes.Length);
        Span<byte> i32 = stackalloc byte[4];
        Span<byte> i64 = stackalloc byte[8];

        BitConverter.TryWriteBytes(i32, (int)kind); ms.Write(i32);
        BitConverter.TryWriteBytes(i64, ts); ms.Write(i64);
        BitConverter.TryWriteBytes(i32, nonceBytes.Length); ms.Write(i32);
        ms.Write(nonceBytes);
        BitConverter.TryWriteBytes(i32, payloadBytes.Length); ms.Write(i32);
        ms.Write(payloadBytes);

        return HMACSHA256.HashData(key, ms.ToArray());
    }
}

/// <summary>
/// Rejects stale or replayed frames: a frame is accepted once if its timestamp is within
/// <see cref="WindowSeconds"/> of now and its nonce has not been seen inside that window. Thread-safe.
/// </summary>
public sealed class ReplayGuard
{
    /// <summary>Upper bound on retained nonces — caps memory even under a high-rate (authenticated) flood.</summary>
    private const int MaxEntries = 1_000_000;

    private readonly ConcurrentDictionary<string, long> _seen = new(StringComparer.Ordinal);
    private long _lastPrune;

    /// <summary>The accepted clock-skew / replay window, in seconds (default 300).</summary>
    public int WindowSeconds { get; }

    /// <summary>Creates a guard with the given acceptance window.</summary>
    public ReplayGuard(int windowSeconds = 300)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowSeconds);
        WindowSeconds = windowSeconds;
    }

    /// <summary>
    /// Returns true the first time a fresh (in-window, unseen-nonce) frame is presented; false for a
    /// stale timestamp or a replayed nonce.
    /// </summary>
    public bool Accept(string nonce, long timestampUnix, long nowUnix)
    {
        ArgumentException.ThrowIfNullOrEmpty(nonce);
        if (Math.Abs(nowUnix - timestampUnix) > WindowSeconds)
        {
            return false;
        }

        Prune(nowUnix);

        // Bound memory: if the store is saturated, force a sweep; if it is still full, refuse new nonces
        // rather than grow without limit (an authenticated flood degrades to rejection, not OOM).
        if (_seen.Count >= MaxEntries)
        {
            Interlocked.Exchange(ref _lastPrune, 0);
            Prune(nowUnix);
            if (_seen.Count >= MaxEntries)
            {
                return false;
            }
        }

        // TryAdd is atomic: it succeeds only for the first sighting of this nonce.
        return _seen.TryAdd(nonce, timestampUnix + WindowSeconds);
    }

    private void Prune(long nowUnix)
    {
        // Cheap throttled sweep of expired nonces.
        if (nowUnix - Interlocked.Read(ref _lastPrune) < WindowSeconds)
        {
            return;
        }

        Interlocked.Exchange(ref _lastPrune, nowUnix);
        foreach (var kv in _seen)
        {
            if (kv.Value < nowUnix)
            {
                _ = _seen.TryRemove(kv.Key, out _);
            }
        }
    }
}
