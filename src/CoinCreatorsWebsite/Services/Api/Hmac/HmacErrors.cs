namespace CoinCreatorsWebsite.Services.Api.Hmac;

/// <summary>The outcome category of an HMAC validation attempt (maps to a stable error code).</summary>
public enum HmacError
{
    /// <summary>No error — the request signature is valid.</summary>
    None = 0,

    /// <summary>One or more required <c>X-CC-*</c> headers were missing or malformed.</summary>
    MissingHeaders,

    /// <summary>The signing key id could not be resolved to an active reseller.</summary>
    UnknownKey,

    /// <summary>The request timestamp is outside the allowed clock-skew window.</summary>
    Skew,

    /// <summary>The computed HMAC signature does not match.</summary>
    InvalidSignature,

    /// <summary>The request nonce has already been seen (replay).</summary>
    Replay,
}

/// <summary>Stable, dot-scoped error codes + messages returned by the HMAC validator (for ProblemDetails).</summary>
public static class HmacErrors
{
    public static (string Code, string Detail) Describe(HmacError error) => error switch
    {
        HmacError.MissingHeaders => ("security.hmac.missing-headers", "Required X-CC-* authentication headers are missing or malformed."),
        HmacError.UnknownKey => ("security.hmac.unknown-key", "Signing key is not recognised."),
        HmacError.Skew => ("security.hmac.skew", "Request timestamp is outside the allowed window."),
        HmacError.InvalidSignature => ("security.hmac.invalid-signature", "Request signature is invalid."),
        HmacError.Replay => ("security.hmac.replay", "Request nonce has already been used."),
        _ => ("security.hmac.error", "Request authentication failed."),
    };
}
