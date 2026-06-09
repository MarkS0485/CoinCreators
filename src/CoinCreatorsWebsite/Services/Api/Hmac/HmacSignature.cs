namespace CoinCreatorsWebsite.Services.Api.Hmac;

/// <summary>The signed envelope a client sends with a request: keyId, timestamp, nonce, signature.</summary>
public sealed record HmacSignature(string KeyId, long UnixTimestamp, string Nonce, string SignatureBase64);
