using System.Text.Json;
using Foundry.Core.Services.Settings;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// BEST-EFFORT account-balance guard for the cloud build farm. There is NO guaranteed billing API, so this is
/// deliberately forgiving: it tries a configurable set of candidate balance endpoints (any/all may 404) and
/// also accepts a MANUAL override balance from config. The whole guard is OFF by default  -  with no candidate
/// endpoints AND no manual balance configured, the balance is always UNKNOWN and provisioning is always allowed.
///
/// <see cref="ProvisioningAllowedAsync"/> never blocks on missing data: balance UNKNOWN => allowed; balance KNOWN
/// and below <see cref="BalanceGuardOptions.LowBalanceThreshold"/> => blocked. So the guard only ever stops a
/// provision when it has a concrete number that is too low  -  it never grounds the farm because it could not read.
/// </summary>
public interface IHyperstackBalance
{
    /// <summary>
    /// The account balance, or null when unknown. Resolution order: a configured MANUAL override (wins, so an
    /// operator can pin a figure without any API), else the first candidate endpoint that returns a parseable
    /// number. ALL endpoints 404 / disabled / unconfigured => null. Never throws.
    /// </summary>
    Task<decimal?> GetBalanceAsync(CancellationToken ct = default);

    /// <summary>
    /// Whether a new box may be provisioned. UNKNOWN balance => true (don't block on missing data). KNOWN and
    /// below the low-balance threshold => false. KNOWN and at/above the threshold => true. Never throws.
    /// </summary>
    Task<bool> ProvisioningAllowedAsync(CancellationToken ct = default);
}

/// <summary>
/// Bound from the <c>Hyperstack:BalanceGuard</c> config section. OFF by default: with no
/// <see cref="ManualBalance"/> and an empty <see cref="CandidateEndpoints"/>, the balance is always unknown and
/// provisioning is never blocked. The threshold and endpoints are only consulted once one of those is set.
/// </summary>
public sealed class BalanceGuardOptions
{
    /// <summary>
    /// A MANUAL override balance ($). When set (non-null), it WINS over any live endpoint  -  an operator can pin a
    /// known figure without a working billing API. Null (default) => no manual balance; fall through to endpoints.
    /// </summary>
    public decimal? ManualBalance { get; set; }

    /// <summary>
    /// The low-balance threshold ($). When the balance is KNOWN and strictly below this, provisioning is blocked.
    /// Default $0  -  so even with a manual balance set, the guard only blocks once the balance actually hits zero
    /// (raise it to keep a buffer). Ignored entirely while the balance is unknown.
    /// </summary>
    public decimal LowBalanceThreshold { get; set; }

    /// <summary>
    /// Ordered RELATIVE billing endpoints (appended to <see cref="HyperstackOptions.BaseUrl"/>) to try in turn  -
    /// the provider exposes no documented balance endpoint, so this is a best-guess list and ALL may 404. Empty
    /// (default) => no live attempt at all. Each is GET with the <c>api_key</c> header; the first parseable number
    /// wins. e.g. <c>billing/balance</c>, <c>account/balance</c>, <c>credits</c>.
    /// </summary>
    public List<string> CandidateEndpoints { get; set; } = [];

    /// <summary>How long (seconds) a fetched balance is cached before a re-fetch. Default 300.</summary>
    public int CacheSeconds { get; set; } = 300;
}

/// <summary>
/// Default <see cref="IHyperstackBalance"/>. Manual override first; else walks <see cref="BalanceGuardOptions.CandidateEndpoints"/>
/// against the Hyperstack base URL with the api_key header, returning the first parseable number and caching it.
/// Inert (no HTTP) while Hyperstack is disabled or the API key is unset, and silently degrades to UNKNOWN on any
/// failure  -  so it can never block provisioning by failing to read.
/// </summary>
public sealed class HyperstackBalance(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<HyperstackOptions> hyperstackOptions,
    IOptionsMonitor<BalanceGuardOptions> guardOptions,
    ISecretResolver secrets,
    TimeProvider clock,
    ILogger<HyperstackBalance> logger) : IHyperstackBalance, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private decimal? _cached;
    private DateTimeOffset _cacheUntil = DateTimeOffset.MinValue;

    /// <summary>Disposes the concurrency gate (the DI container disposes this singleton at shutdown).</summary>
    public void Dispose() => _gate.Dispose();

    public async Task<decimal?> GetBalanceAsync(CancellationToken ct = default)
    {
        var guard = guardOptions.CurrentValue;

        // 1. Manual override wins  -  no API needed.
        if (guard.ManualBalance is { } manual)
        {
            return manual;
        }

        // 2. No endpoints configured => unknown (guard stays off).
        if (guard.CandidateEndpoints is not { Count: > 0 })
        {
            return null;
        }

        // 3. Inert while the provider is disabled / unconfigured: never touch the network.
        var hyper = hyperstackOptions.CurrentValue;
        if (!hyper.Enabled || secrets.Resolve("Hyperstack:ApiKey", hyper.ApiKeyEnvVar) is null)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        if (_cached is not null && now < _cacheUntil)
        {
            return _cached;
        }

        await _gate.WaitAsync(ct);
        try
        {
            if (_cached is not null && now < _cacheUntil)
            {
                return _cached;
            }

            var balance = await TryFetchAsync(hyper, guard, ct);
            if (balance is not null)
            {
                _cached = balance;
                _cacheUntil = now.AddSeconds(Math.Max(1, guard.CacheSeconds));
            }
            return balance;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Hyperstack balance fetch failed; treating balance as unknown.");
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> ProvisioningAllowedAsync(CancellationToken ct = default)
    {
        var balance = await GetBalanceAsync(ct);
        if (balance is null)
        {
            // Unknown => allowed. Never block on missing data.
            return true;
        }

        var threshold = guardOptions.CurrentValue.LowBalanceThreshold;
        if (balance < threshold)
        {
            logger.LogWarning(
                "Hyperstack balance guard: balance ${Balance} is below the ${Threshold} threshold; BLOCKING provisioning.",
                balance, threshold);
            return false;
        }
        return true;
    }

    /// <summary>Walk the candidate endpoints; return the first parseable number, or null when all miss.</summary>
    private async Task<decimal?> TryFetchAsync(HyperstackOptions hyper, BalanceGuardOptions guard, CancellationToken ct)
    {
        var apiKey = secrets.Resolve("Hyperstack:ApiKey", hyper.ApiKeyEnvVar);
        if (apiKey is null)
        {
            return null;
        }

        var baseUrl = string.IsNullOrWhiteSpace(hyper.BaseUrl) ? HyperstackOptions.DefaultBaseUrl : hyper.BaseUrl;
        if (!baseUrl.EndsWith('/'))
        {
            baseUrl += "/";
        }
        var client = httpClientFactory.CreateClient(HyperstackProvisioner.HttpClientName);

        foreach (var relative in guard.CandidateEndpoints)
        {
            if (string.IsNullOrWhiteSpace(relative))
            {
                continue;
            }
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(baseUrl), relative.Trim()));
                request.Headers.TryAddWithoutValidation("api_key", apiKey); // auth only; never logged

                using var response = await client.SendAsync(request, ct);
                if (!response.IsSuccessStatusCode)
                {
                    logger.LogDebug("Hyperstack balance endpoint {Endpoint} returned {Status}; trying next.", relative, (int)response.StatusCode);
                    continue;
                }

                var stream = await response.Content.ReadAsStreamAsync(ct);
                var parsed = await ParseBalanceAsync(stream, ct);
                if (parsed is not null)
                {
                    return parsed;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Hyperstack balance endpoint {Endpoint} failed; trying next.", relative);
            }
        }
        return null;
    }

    /// <summary>
    /// Pull a balance out of an arbitrary JSON body: a bare number, or the first numeric value under a
    /// likely key (<c>balance</c> / <c>credit(s)</c> / <c>amount</c> / <c>available</c>), at any depth.
    /// </summary>
    private static async Task<decimal?> ParseBalanceAsync(Stream stream, CancellationToken ct)
    {
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        return FindBalance(doc.RootElement);
    }

    private static readonly string[] BalanceKeys = ["balance", "credit", "credits", "amount", "available", "remaining"];

    private static decimal? FindBalance(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Number when element.TryGetDecimal(out var d):
                return d;
            case JsonValueKind.String when decimal.TryParse(
                element.GetString(), System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var s):
                return s;
            case JsonValueKind.Object:
                // Prefer a property whose name matches a balance key, else recurse into children.
                foreach (var prop in element.EnumerateObject())
                {
                    if (BalanceKeys.Any(k => prop.Name.Contains(k, StringComparison.OrdinalIgnoreCase))
                        && FindBalance(prop.Value) is { } match)
                    {
                        return match;
                    }
                }
                foreach (var prop in element.EnumerateObject())
                {
                    if (FindBalance(prop.Value) is { } nested)
                    {
                        return nested;
                    }
                }
                return null;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    if (FindBalance(item) is { } found)
                    {
                        return found;
                    }
                }
                return null;
            default:
                return null;
        }
    }
}
