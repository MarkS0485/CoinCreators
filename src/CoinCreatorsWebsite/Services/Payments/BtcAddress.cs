namespace CoinCreatorsWebsite.Services.Payments;

/// <summary>
/// Lightweight, dependency-free sanity checks for Bitcoin addresses. This is NOT a full
/// base58/bech32 checksum validator — it only filters obvious placeholders and clearly
/// implausible strings so the operator gets a clear "payments not configured" signal
/// instead of allocating a junk address. The explorer would reject a malformed address
/// anyway; this just keeps placeholders out of the live pool.
/// </summary>
public static class BtcAddress
{
    /// <summary>Returns the configured addresses that look like plausible BTC addresses.</summary>
    public static IReadOnlyList<string> ValidPool(IEnumerable<string?> configured)
        => configured
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Select(a => a!.Trim())
            .Where(IsPlausible)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>True if <paramref name="address"/> is a plausible mainnet BTC address.</summary>
    public static bool IsPlausible(string? address)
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

        // bech32 / bech32m (native segwit): bc1...
        if (a.StartsWith("bc1", StringComparison.OrdinalIgnoreCase))
        {
            return a.Length is >= 14 and <= 90 && IsBech32Charset(a);
        }

        // Legacy P2PKH (1...) / P2SH (3...): base58, no 0 O I l.
        if (a.Length is >= 26 and <= 35 && (a[0] == '1' || a[0] == '3'))
        {
            return IsBase58(a);
        }

        return false;
    }

    private static bool IsBase58(string s)
    {
        const string alphabet = "123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz";
        foreach (var c in s)
        {
            if (alphabet.IndexOf(c) < 0)
            {
                return false;
            }
        }
        return true;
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
