using System.Net;
using System.Text.Json.Serialization;

namespace CoinCreatorsWebsite.Services.Payments;

/// <summary>
/// Parses the Esplora REST API (mempool.space / blockstream.info / mempool.emzy.de all
/// speak it) for a single endpoint. Receive-only: it only calls
/// <c>GET {base}/address/{addr}/txs</c> and sums vouts paying the watched address.
/// Used by <see cref="RotatingExplorerClient"/>, which owns rotation/failover.
/// </summary>
public sealed class EsploraClient(HttpClient http)
{
    /// <summary>Fetch deposits from one Esplora endpoint. Throws on HTTP/parse failure.</summary>
    public async Task<AddressDeposits> GetDepositsAsync(string baseUrl, string address, CancellationToken ct)
    {
        var url = $"{baseUrl.TrimEnd('/')}/address/{Uri.EscapeDataString(address)}/txs";

        using var response = await http.GetAsync(url, ct);
        if (response.StatusCode is HttpStatusCode.TooManyRequests
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.BadGateway
            or HttpStatusCode.GatewayTimeout)
        {
            throw new HttpRequestException($"Explorer throttled/unavailable: {(int)response.StatusCode}");
        }

        response.EnsureSuccessStatusCode();

        var txs = await response.Content.ReadFromJsonAsync<List<EsploraTx>>(cancellationToken: ct)
                  ?? new List<EsploraTx>();

        var now = DateTime.UtcNow;
        var result = new List<AddressTx>(txs.Count);
        foreach (var tx in txs)
        {
            if (string.IsNullOrEmpty(tx.TxId))
            {
                continue;
            }

            // Sum outputs that pay the watched address.
            long valueToAddr = 0;
            if (tx.Vout is not null)
            {
                foreach (var vout in tx.Vout)
                {
                    if (string.Equals(vout.ScriptPubKeyAddress, address, StringComparison.Ordinal))
                    {
                        valueToAddr += vout.Value;
                    }
                }
            }

            if (valueToAddr <= 0)
            {
                continue;
            }

            var confirmed = tx.Status?.Confirmed ?? false;
            DateTime? blockTime = confirmed && tx.Status?.BlockTime is { } bt
                ? DateTimeOffset.FromUnixTimeSeconds(bt).UtcDateTime
                : null;

            result.Add(new AddressTx(
                TxId: tx.TxId,
                ValueSatoshis: valueToAddr,
                Confirmed: confirmed,
                // Esplora /txs doesn't return a confirmation count directly; treat a confirmed
                // tx as >=1, unconfirmed as 0. MinConfirmations==0/1 is what matters for credit.
                Confirmations: confirmed ? 1 : 0,
                BlockTimeUtc: blockTime,
                SeenUtc: blockTime ?? now));
        }

        return new AddressDeposits(address, result);
    }

    // ---- Esplora JSON shapes (only the fields we need) ----

    private sealed class EsploraTx
    {
        [JsonPropertyName("txid")] public string? TxId { get; set; }
        [JsonPropertyName("vout")] public List<EsploraVout>? Vout { get; set; }
        [JsonPropertyName("status")] public EsploraStatus? Status { get; set; }
    }

    private sealed class EsploraVout
    {
        [JsonPropertyName("scriptpubkey_address")] public string? ScriptPubKeyAddress { get; set; }
        [JsonPropertyName("value")] public long Value { get; set; }
    }

    private sealed class EsploraStatus
    {
        [JsonPropertyName("confirmed")] public bool Confirmed { get; set; }
        [JsonPropertyName("block_time")] public long? BlockTime { get; set; }
    }
}
