using Foundry.Core.Models;

namespace Foundry.Core.Services.Payments;

/// <summary>
/// Lightweight, dependency-free sanity checks for crypto receive addresses. This is NOT a full
/// base58/bech32 checksum validator  -  it only filters obvious placeholders and clearly
/// implausible strings so the operator gets a clear "payments not configured" signal instead of
/// allocating a junk address. The explorer would reject a malformed address anyway; this just
/// keeps placeholders out of the live pool. Both supported coins use native-segwit (bech32)
/// addresses, differing only in their human-readable part: <c>bc1...</c> (BTC) / <c>ltc1...</c> (LTC).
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

        var hrpFull = CoinMeta.Hrp(coin); // "bc1" / "ltc1"
        var hrpOnly = hrpFull.EndsWith('1') ? hrpFull[..^1] : hrpFull; // "bc" / "ltc"
        if (!a.StartsWith(hrpOnly + "1", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Full BIP173/BIP350 native-segwit verification, including the checksum  -  so a mistyped (but
        // charset-valid) address can't enter the live pool and silently swallow customer deposits.
        return a.Length is >= 14 and <= 90 && IsValidSegwit(a, hrpOnly);
    }

    // ---- BIP173 (bech32) / BIP350 (bech32m) verification ----

    private const string Charset = "qpzry9x8gf2tvdw0s3jn54khce6mua7l";
    private static readonly uint[] Generator = [0x3b6a57b2, 0x26508e6d, 0x1ea119fa, 0x3d4233dd, 0x2a1462b3];

    /// <summary>Full segwit address validation: correct HRP, single case, charset, checksum and program length.</summary>
    private static bool IsValidSegwit(string address, string hrpOnly)
    {
        // BIP173: a bech32 string MUST be all-lowercase or all-uppercase; mixed case is invalid.
        var hasLower = address.Any(char.IsLower);
        var hasUpper = address.Any(char.IsUpper);
        if (hasLower && hasUpper)
        {
            return false;
        }
        var s = address.ToLowerInvariant();

        var sep = s.LastIndexOf('1');
        if (sep < 1 || sep + 7 > s.Length)
        {
            return false; // need a non-empty HRP and at least the 6-char checksum
        }
        if (!string.Equals(s[..sep], hrpOnly, StringComparison.Ordinal))
        {
            return false;
        }

        var dataPart = s[(sep + 1)..];
        var data = new int[dataPart.Length];
        for (var i = 0; i < dataPart.Length; i++)
        {
            var idx = Charset.IndexOf(dataPart[i], StringComparison.Ordinal);
            if (idx < 0)
            {
                return false; // character outside the bech32 charset
            }
            data[i] = idx;
        }

        // Checksum constant: 1 = bech32 (witness v0), 0x2bc830a3 = bech32m (witness v1..16).
        var values = HrpExpand(hrpOnly);
        var combined = new int[values.Length + data.Length];
        values.CopyTo(combined, 0);
        data.CopyTo(combined, values.Length);
        var mod = Polymod(combined);

        var witver = data[0];
        if (witver == 0)
        {
            if (mod != 1) return false;
        }
        else if (witver is >= 1 and <= 16)
        {
            if (mod != 0x2bc830a3) return false;
        }
        else
        {
            return false;
        }

        // The witness program is data[1..^6], 5-bit groups -> 8-bit bytes. Length must be 2..40, and
        // for v0 exactly 20 (P2WPKH) or 32 (P2WSH).
        var programGroups = data[1..^6];
        var program = ConvertBits(programGroups, 5, 8, pad: false);
        if (program is null || program.Length is < 2 or > 40)
        {
            return false;
        }
        if (witver == 0 && program.Length != 20 && program.Length != 32)
        {
            return false;
        }
        return true;
    }

    private static uint Polymod(IReadOnlyList<int> values)
    {
        uint chk = 1;
        foreach (var v in values)
        {
            var top = chk >> 25;
            chk = ((chk & 0x1ffffff) << 5) ^ (uint)v;
            for (var i = 0; i < 5; i++)
            {
                if (((top >> i) & 1) != 0)
                {
                    chk ^= Generator[i];
                }
            }
        }
        return chk;
    }

    private static int[] HrpExpand(string hrp)
    {
        var result = new int[(hrp.Length * 2) + 1];
        for (var i = 0; i < hrp.Length; i++)
        {
            result[i] = hrp[i] >> 5;
        }
        result[hrp.Length] = 0;
        for (var i = 0; i < hrp.Length; i++)
        {
            result[hrp.Length + 1 + i] = hrp[i] & 31;
        }
        return result;
    }

    private static int[]? ConvertBits(int[] data, int fromBits, int toBits, bool pad)
    {
        var acc = 0;
        var bits = 0;
        var maxv = (1 << toBits) - 1;
        var result = new List<int>();
        foreach (var value in data)
        {
            if (value < 0 || (value >> fromBits) != 0)
            {
                return null;
            }
            acc = (acc << fromBits) | value;
            bits += fromBits;
            while (bits >= toBits)
            {
                bits -= toBits;
                result.Add((acc >> bits) & maxv);
            }
        }
        if (pad)
        {
            if (bits > 0)
            {
                result.Add((acc << (toBits - bits)) & maxv);
            }
        }
        else if (bits >= fromBits || ((acc << (toBits - bits)) & maxv) != 0)
        {
            return null;
        }
        return [.. result];
    }
}
