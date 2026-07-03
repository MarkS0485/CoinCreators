using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Microsoft.Extensions.Caching.Memory;

namespace Foundry.Core.Services.Analytics;

/// <summary>
/// Looks up IP -> ISO country code via the free ip-api.com service. Each unique
/// IP hits the network at most once per week thanks to the in-memory cache,
/// which keeps us comfortably under the 45-req/min rate limit and means the
/// per-request cost is effectively zero after the first hit.
/// </summary>
/// <remarks>
/// Singleton. Failures (timeout, non-200, parse error, rate-limit) cache a
/// short-lived null so we don't hammer the API on outage. Private/loopback IPs
/// short-circuit to null without making any call.
/// </remarks>
public sealed class IpApiGeoLookup : IGeoLookup
{
    public const string HttpClientName = nameof(IpApiGeoLookup);

    private static readonly TimeSpan SuccessTtl = TimeSpan.FromDays(7);
    private static readonly TimeSpan FailureTtl = TimeSpan.FromHours(1);
    private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(2);

    private readonly IHttpClientFactory _http;
    private readonly IMemoryCache _cache;
    private readonly ILogger<IpApiGeoLookup> _log;

    public IpApiGeoLookup(IHttpClientFactory http, IMemoryCache cache, ILogger<IpApiGeoLookup> log)
    {
        _http  = http;
        _cache = cache;
        _log   = log;
    }

    public async Task<string?> LookupCountryAsync(IPAddress? ip, CancellationToken ct = default)
    {
        if (ip is null || IsPrivate(ip)) return null;

        var key = "geo:" + ip;
        if (_cache.TryGetValue<string?>(key, out var cached)) return cached;

        string? country = null;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(HttpTimeout);

            var client = _http.CreateClient(HttpClientName);
            var resp = await client.GetFromJsonAsync<IpApiResponse>(
                $"http://ip-api.com/json/{ip}?fields=status,countryCode", cts.Token);

            if (resp is { Status: "success" } && !string.IsNullOrWhiteSpace(resp.CountryCode))
                country = resp.CountryCode;
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException)
        {
            _log.LogDebug(ex, "Geo lookup for {Ip} failed; caching null briefly.", ip);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Unexpected geo lookup error for {Ip}.", ip);
        }

        _cache.Set(key, country, country is null ? FailureTtl : SuccessTtl);
        return country;
    }

    private static bool IsPrivate(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            // 10/8
            if (b[0] == 10) return true;
            // 172.16/12
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            // 192.168/16
            if (b[0] == 192 && b[1] == 168) return true;
            // 169.254/16 link-local
            if (b[0] == 169 && b[1] == 254) return true;
            return false;
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // IPv6 link-local fe80::/10 and unique-local fc00::/7
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal) return true;
            var b = ip.GetAddressBytes();
            if ((b[0] & 0xFE) == 0xFC) return true;
        }
        return false;
    }

    private sealed class IpApiResponse
    {
        public string? Status { get; set; }
        public string? CountryCode { get; set; }
    }
}
