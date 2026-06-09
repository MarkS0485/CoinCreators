using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace CoinCreatorsWebsite.Services.Api.Hmac;

/// <summary>
/// Builds the deterministic canonical string that both signer and validator hash:
/// <c>METHOD|path|canonicalQuery|SHA256hex(body)|unixSeconds|nonce|keyId</c>.
/// Ported verbatim (logic) from Jack.Core's <c>Security/HmacCanonicalRequest</c>, renamespaced
/// and made self-contained. The trailing field is the reseller's <c>keyId</c> (the public id).
/// </summary>
public static class HmacCanonicalRequest
{
    /// <summary>
    /// Produces the canonical request string. <paramref name="method"/> is upper-cased,
    /// <paramref name="path"/> is used verbatim, the query is normalised (keys sorted ordinal;
    /// values decoded then re-encoded), and an empty body hashes the empty byte array.
    /// </summary>
    public static string Build(
        string method,
        string path,
        string? query,
        ReadOnlySpan<byte> body,
        long unixSeconds,
        string nonce,
        string keyId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(nonce);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);

        var builder = new StringBuilder(160);
        builder.Append(method.ToUpperInvariant());
        builder.Append('|');
        builder.Append(path);
        builder.Append('|');
        builder.Append(CanonicalizeQuery(query));
        builder.Append('|');
        builder.Append(HashHex(body));
        builder.Append('|');
        builder.Append(unixSeconds.ToString(CultureInfo.InvariantCulture));
        builder.Append('|');
        builder.Append(nonce);
        builder.Append('|');
        builder.Append(keyId);
        return builder.ToString();
    }

    /// <summary>Lower-case hex SHA-256 of <paramref name="body"/> (empty body hashes empty bytes).</summary>
    public static string HashHex(ReadOnlySpan<byte> body)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(body, hash);
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>
    /// Normalises a query string: each key sorted ordinal (ties broken by encoded value),
    /// values URL-decoded then re-encoded, joined as <c>k=v&amp;k=v</c>. Returns "" when empty.
    /// </summary>
    public static string CanonicalizeQuery(string? query)
    {
        if (string.IsNullOrEmpty(query))
        {
            return string.Empty;
        }

        var trimmed = query.StartsWith('?') ? query[1..] : query;
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        var pairs = new List<(string Key, string Value)>();
        foreach (var segment in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = segment.IndexOf('=', StringComparison.Ordinal);
            string rawKey, rawValue;
            if (eq < 0)
            {
                rawKey = segment;
                rawValue = string.Empty;
            }
            else
            {
                rawKey = segment[..eq];
                rawValue = segment[(eq + 1)..];
            }

            var key = Encode(Decode(rawKey));
            var value = Encode(Decode(rawValue));
            pairs.Add((key, value));
        }

        pairs.Sort(static (a, b) =>
        {
            var byKey = string.CompareOrdinal(a.Key, b.Key);
            return byKey != 0 ? byKey : string.CompareOrdinal(a.Value, b.Value);
        });

        var builder = new StringBuilder(trimmed.Length);
        for (var i = 0; i < pairs.Count; i++)
        {
            if (i > 0)
            {
                builder.Append('&');
            }

            builder.Append(pairs[i].Key);
            builder.Append('=');
            builder.Append(pairs[i].Value);
        }

        return builder.ToString();
    }

    private static string Decode(string value) => Uri.UnescapeDataString(value.Replace('+', ' '));

    private static string Encode(string value) => Uri.EscapeDataString(value);
}
