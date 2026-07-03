# API  -  `Forge.Protocol`

The WSS command-channel wire types, shared by `forge-agent` and any portal. Namespace
`Forge.Protocol`. Source: `src/Forge.Protocol/`. Standalone  -  depends only on `System.Text.Json`.

For the protocol semantics (transport, lifecycle, verb behaviour) see
[COMMAND-CHANNEL.md](../COMMAND-CHANNEL.md). This page is the type surface.

Back to the [API index](../API-REFERENCE.md).

---

## `SignedEnvelope` (`SignedEnvelope.cs`)

```csharp
public sealed record SignedEnvelope(FrameKind Kind, string Payload, string Nonce, long TimestampUnix, string Hmac)
{
    public static SignedEnvelope Sign(byte[] key, FrameKind kind, string payload, long nowUnix, string? nonce = null);
    public bool VerifyMac(byte[] key);   // constant-time HMAC check only (not freshness)
}
```

- `Sign` injects a random 16-byte base64 nonce (or the supplied one, for tests) and computes the
  HMAC over the **length-prefixed canonical bytes** (see
  [COMMAND-CHANNEL.md](../COMMAND-CHANNEL.md#canonical-signing-bytes)).
- `VerifyMac` rejects implausible nonce/payload sizes early, recomputes the HMAC, and compares with
  `CryptographicOperations.FixedTimeEquals`. Pair it with `ReplayGuard` for freshness.

## `ReplayGuard` (`SignedEnvelope.cs`)

```csharp
public sealed class ReplayGuard
{
    public ReplayGuard(int windowSeconds = 300);
    public int WindowSeconds { get; }
    public bool Accept(string nonce, long timestampUnix, long nowUnix);  // true once per fresh, unseen frame
}
```

Rejects a frame outside `+/-WindowSeconds` of `nowUnix` or whose nonce was already seen in the window.
Retains at most 1,000,000 nonces; refuses new ones when saturated (degrades to rejection, never
OOM). Thread-safe.

---

## Frames & jobs (`Messages.cs`)

```csharp
public enum FrameKind { Hello, Job, Log, Result }              // integer order 0..3 (used in the HMAC)
public enum JobVerb   { Build, Update, Patchset, Publish, Status }

public sealed record JobRequest
{
    public required string JobId { get; init; }     // <=128, fs-safe slug, no ".."
    public required JobVerb Verb { get; init; }
    public string? RecipeJson { get; init; }          // Build/Update/Patchset
    public string? BaseId { get; init; }              // resolved to an on-disk base tree
    public string? BaseRef { get; init; }             // optional explicit upstream ref
    public string? PreviousBaseRef { get; init; }     // Update: distinguish Updated vs UpToDate
    public string? CoinId { get; init; }              // Publish; echoed in logs, opaque to agent
    public string? PublishJson { get; init; }         // Publish: target repo + access, JSON
}

public sealed record JobResult
{
    public required string JobId { get; init; }
    public required string Status { get; init; }      // ok | updated | uptodate | blocked-on-upstream | failed
    public int ExitCode { get; init; }                // incl. 3 (blocked), 124 (timeout)
    public string? Message { get; init; }
    public string? Patch { get; init; }               // emitted patch for Build/Update/Patchset
}

public sealed record LogFrame
{
    public required string JobId { get; init; }
    public long Seq { get; init; }                    // monotonic per job
    public required string Stream { get; init; }      // "stdout" | "stderr" | "status"
    public required string Text { get; init; }
}
```

JSON property names are explicit camelCase (`[JsonPropertyName]`).

---

## `ProtocolJson` (`Messages.cs`)

```csharp
public static class ProtocolJson
{
    public static JsonSerializerOptions Options { get; }   // camelCase, enums as PascalCase strings, ignore-null, compact
    public static string Serialize<T>(T value);
    public static T Deserialize<T>(string json);            // throws FormatException on malformed input
}
```

`Options` uses `JsonStringEnumConverter` with **no naming policy**, so `FrameKind`/`JobVerb`
serialise as their member names (`"Job"`, `"Build"`). The one lowercased exception is the
`Hello.verbs` array (built separately by the connection). See
[COMMAND-CHANNEL.md](../COMMAND-CHANNEL.md#json-serialization-rules).
