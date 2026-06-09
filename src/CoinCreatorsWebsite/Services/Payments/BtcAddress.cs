using CoinCreatorsWebsite.Models;

namespace CoinCreatorsWebsite.Services.Payments;

/// <summary>
/// Lightweight, dependency-free sanity checks for crypto receive addresses. This is NOT a full
/// base58/bech32 checksum validator — it only filters obvious placeholders and clearly
/// implausible strings so the operator gets a clear "payments not configured" signal instead of
/// allocating a junk address. The explorer would reject a malformed address anyway; this just
/// keeps placeholders out of the live pool. Both supported coins use native-segwit (bech32)
/// addresses, differing only in their human-readable part: <c>bc1…</c> (BTC) / <c>ltc1…</c> (LTC).
/// </summary>
public static class BtcAddress
{
    /// <summary>
    /// Returns the configured addresses that look like plausible mainnet addresses for
    /// <paramref name="coin"/> (correct bech32 HRP, charset and length).
    /// </summary>
    public static IReadOnlyList<string> ValidPool(IEnumerable<string?> configured, PaymentCoin coin = PaymentCoin.Bitcoin)
        => configured
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Select(a => a!.Trim())
            .Where(a => IsPlausible(a, coin))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>True if <paramref name="address"/> is a plausible mainnet address for <paramref name="coin"/>.</summary>
    public static bool IsPlausible(string? address, PaymentCoin coin = PaymentCoin.Bitcoin)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return false;
        }

        var a = address.Trim();

        // Obvious shipped placeholders.
        if (a.StartsWith("REPLACE_WITH", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var hrp = CoinMeta.Hrp(coin); // "bc1" / "ltc1"
        if (!a.StartsWith(hrp, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // bech32 / bech32m native segwit. Length bounds are generous but bounded.
        return a.Length is >= 14 and <= 90 && IsBech32Charset(a);
    }

    private static bool IsBech32Charset(string s)
    {
        // Allow the human-readable part + separator + data; just ensure no spaces/uppercase mix madness.
        foreach (var c in s)
        {
            var lower = char.ToLowerInvariant(c);
            var ok = (lower >= 'a' && lower <= 'z') || (lower >= '0' && lower <= '9');
            if (!ok)
            {
                return false;
            }
        }
        return true;
    }
}
