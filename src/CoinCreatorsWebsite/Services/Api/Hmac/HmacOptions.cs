namespace CoinCreatorsWebsite.Services.Api.Hmac;

/// <summary>
/// Tuning for HMAC request validation: clock-skew tolerance and nonce retention. Ported from
/// Jack.Core's <c>Security/HmacOptions</c> (renamespaced + made self-contained). Bound from the
/// <c>WhiteLabel:Hmac</c> config section (<c>SkewSeconds</c> / <c>NonceTtlSeconds</c>).
/// </summary>
public sealed class HmacOptions
{
    /// <summary>Config section bound to this options class.</summary>
    public const string SectionName = "WhiteLabel:Hmac";

    /// <summary>Maximum allowed difference between request timestamp and server time, either direction. Default 90s.</summary>
    public int SkewSeconds { get; set; } = 90;

    /// <summary>How long a nonce is remembered to reject replays. Default 180s (twice the skew window).</summary>
    public int NonceTtlSeconds { get; set; } = 180;

    /// <summary>The configured skew as a <see cref="TimeSpan"/> (validated strictly positive).</summary>
    public TimeSpan MaxClockSkew
        => SkewSeconds > 0
            ? TimeSpan.FromSeconds(SkewSeconds)
            : throw new ArgumentOutOfRangeException(nameof(SkewSeconds), SkewSeconds, "Clock skew must be positive.");

    /// <summary>The configured nonce lifetime as a <see cref="TimeSpan"/> (validated strictly positive).</summary>
    public TimeSpan NonceLifetime
        => NonceTtlSeconds > 0
            ? TimeSpan.FromSeconds(NonceTtlSeconds)
            : throw new ArgumentOutOfRangeException(nameof(NonceTtlSeconds), NonceTtlSeconds, "Nonce lifetime must be positive.");
}
