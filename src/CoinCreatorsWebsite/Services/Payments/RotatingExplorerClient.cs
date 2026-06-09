using Microsoft.Extensions.Options;

namespace CoinCreatorsWebsite.Services.Payments;

/// <summary>
/// Spreads load across the configured Esplora providers. Each call uses ONE provider
/// (round-robin), not all of them, so a polling cycle is gentle on free APIs. On error it
/// fails over to the next healthy provider and applies a short per-provider backoff so a
/// flaky/throttled endpoint is skipped for a while.
/// </summary>
public sealed class RotatingExplorerClient(
    EsploraClient esplora,
    IOptions<PaymentsOptions> options,
    ILogger<RotatingExplorerClient> logger) : IBlockExplorerClient
{
    private static readonly TimeSpan Backoff = TimeSpan.FromMinutes(2);

    private readonly ExplorerEndpoint[] _endpoints = options.Value.Explorers ?? [];
    private readonly DateTime[] _backoffUntil = new DateTime[(options.Value.Explorers ?? []).Length];
    private int _cursor;
    private readonly Lock _gate = new();

    public async Task<AddressDeposits> GetDepositsAsync(string address, CancellationToken ct)
    {
        if (_endpoints.Length == 0)
        {
            throw new InvalidOperationException("No block explorers configured.");
        }

        var start = NextCursor();
        Exception? last = null;
        var now = DateTime.UtcNow;

        for (var i = 0; i < _endpoints.Length; i++)
        {
            var idx = (start + i) % _endpoints.Length;

            // Skip endpoints currently in backoff (unless every endpoint is backed off, in
            // which case we still try the first candidate rather than give up entirely).
            if (i < _endpoints.Length - 1 && _backoffUntil[idx] > now)
            {
                continue;
            }

            var endpoint = _endpoints[idx];
            try
            {
                var deposits = await esplora.GetDepositsAsync(endpoint.BaseUrl, address, ct);
                return deposits;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
                _backoffUntil[idx] = DateTime.UtcNow.Add(Backoff);
                logger.LogWarning(ex, "Explorer {Name} failed for {Address}; backing off and failing over",
                    endpoint.Name, address);
            }
        }

        throw new InvalidOperationException(
            $"All {_endpoints.Length} explorer(s) failed for address {address}.", last);
    }

    private int NextCursor()
    {
        lock (_gate)
        {
            var c = _cursor;
            _cursor = (_cursor + 1) % _endpoints.Length;
            return c;
        }
    }
}
