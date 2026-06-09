namespace CoinCreatorsWebsite.Services.Api.Hmac;

/// <summary>The request surface that participates in the HMAC signature.</summary>
public sealed record HmacRequestParts(string Method, string Path, string? Query, ReadOnlyMemory<byte> Body)
{
    /// <summary>An empty request body.</summary>
    public static ReadOnlyMemory<byte> EmptyBody => ReadOnlyMemory<byte>.Empty;
}
