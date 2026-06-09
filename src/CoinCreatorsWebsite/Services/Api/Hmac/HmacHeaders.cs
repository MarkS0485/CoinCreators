namespace CoinCreatorsWebsite.Services.Api.Hmac;

/// <summary>
/// HTTP header names carrying the CoinCreators HMAC reseller-authentication envelope.
/// Renamed from Jack.Core's <c>X-Jack-*</c> to the CoinCreators <c>X-CC-*</c> scheme.
/// </summary>
public static class HmacHeaders
{
    /// <summary>Header carrying the reseller's public API key id (<c>X-CC-Key</c>).</summary>
    public const string Key = "X-CC-Key";

    /// <summary>Header carrying the request timestamp (unix seconds) used for skew checks (<c>X-CC-Timestamp</c>).</summary>
    public const string Timestamp = "X-CC-Timestamp";

    /// <summary>Header carrying the per-request nonce used for replay prevention (<c>X-CC-Nonce</c>).</summary>
    public const string Nonce = "X-CC-Nonce";

    /// <summary>Header carrying the base64 HMAC-SHA256 signature (<c>X-CC-Signature</c>).</summary>
    public const string Signature = "X-CC-Signature";
}
