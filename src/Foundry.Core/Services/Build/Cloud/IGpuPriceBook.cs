using System.Text.Json;
using System.Text.Json.Serialization;
using Foundry.Core.Services.Settings;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// Prices a build-box candidate by one of TWO Hyperstack cost models:
/// <list type="bullet">
/// <item>A GPU flavour is priced per GPU  -  its vCPU/RAM/disk are free  -  so its hourly cost is
/// <c>gpuCount x PricePerGpuHour(gpu)</c>.</item>
/// <item>A CPU-only flavour (<c>n1-cpu-*</c>, no GPU) is metered: <c>cpu x vCPU-rate + ram x RAM-rate +
/// disk x storage-rate</c>.</item>
/// </list>
/// <see cref="HourlyCostAsync"/> dispatches on <see cref="TierCandidate.IsCpuOnly"/> so callers do not have to
/// know which model applies. Money is <c>decimal</c>. (The name keeps the historical file; the abstraction is
/// the broader <see cref="IFlavorPriceBook"/>.)
/// </summary>
public interface IFlavorPriceBook
{
    /// <summary>The price ($/GPU/hr) for <paramref name="gpu"/> (e.g. <c>RTX-A4000</c>). Never throws  -  falls back to config.</summary>
    Task<decimal> PricePerGpuHourAsync(string gpu, CancellationToken ct);

    /// <summary>
    /// The total hourly cost ($/hr) for <paramref name="candidate"/>, using the GPU model when it carries a GPU
    /// and the metered CPU-only model otherwise. Never throws  -  falls back to config rates so cost maths is
    /// always available (incl. offline / under test).
    /// </summary>
    Task<decimal> HourlyCostAsync(TierCandidate candidate, CancellationToken ct);
}

/// <summary>
/// <see cref="IFlavorPriceBook"/> over the Hyperstack <c>GET /pricebook</c> endpoint, cached in-memory with a
/// short TTL. The pricebook lists entries of <c>name</c> + <c>value</c>; this maps GPU names -> per-GPU price and
/// the three CPU-only rate names (<c>vCPU (cpu-only-flavors)</c>, <c>RAM (cpu-only-flavors)</c>,
/// <c>hypervisor-local-storage (cpu-only-flavors)</c>) -> metered rates.
///
/// ALWAYS SAFE: when the provider is disabled, the API key is missing, or the live call fails, it falls back to
/// <see cref="HyperstackOptions.FallbackGpuPrices"/> / <see cref="HyperstackOptions.FallbackCpuOnlyRates"/>
/// (A4000=$0.15, A6000=$0.50; vCPU=$0.05, RAM=$0.025/GB, disk=$0.000483871/GB) so cost maths is always
/// available  -  including under test, where the provider is off. No live HTTP happens while disabled.
/// </summary>
public sealed class HyperstackGpuPriceBook(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<HyperstackOptions> options,
    ISecretResolver secrets,
    TimeProvider clock,
    ILogger<HyperstackGpuPriceBook> logger) : IFlavorPriceBook, IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // Live pricebook entry names for the CPU-only metered rates.
    private const string VCpuRateKey = "vCPU (cpu-only-flavors)";
    private const string RamRateKey = "RAM (cpu-only-flavors)";
    private const string DiskRateKey = "hypervisor-local-storage (cpu-only-flavors)";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Dictionary<string, decimal>? _cache;
    private DateTimeOffset _cacheUntil = DateTimeOffset.MinValue;

    /// <summary>Disposes the concurrency gate (the DI container disposes this singleton at shutdown).</summary>
    public void Dispose() => _gate.Dispose();

    public async Task<decimal> PricePerGpuHourAsync(string gpu, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gpu);
        var opts = options.CurrentValue;

        var live = await TryGetLivePricesAsync(opts, ct);
        if (live is not null && TryLookup(live, gpu, out var livePrice))
        {
            return livePrice;
        }

        // Fallback config map  -  always present so cost maths never fails.
        if (TryLookup(opts.FallbackGpuPrices, gpu, out var fallback))
        {
            return fallback;
        }

        logger.LogWarning("No price found for GPU {Gpu} (live pricebook and fallback both missing it); using 0.", gpu);
        return 0m;
    }

    public async Task<decimal> HourlyCostAsync(TierCandidate candidate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        // GPU model: per-GPU price x count (vCPU/RAM/disk are free on a GPU flavour).
        if (!candidate.IsCpuOnly)
        {
            var pricePerGpu = await PricePerGpuHourAsync(candidate.Gpu, ct);
            return pricePerGpu * candidate.GpuCount;
        }

        // CPU-only model: metered vCPU + RAM + disk.
        var (vcpuRate, ramRate, diskRate) = await ResolveCpuOnlyRatesAsync(options.CurrentValue, ct);
        return candidate.Cores * vcpuRate
            + candidate.RamGb * ramRate
            + candidate.DiskGb * diskRate;
    }

    /// <summary>The three CPU-only metered rates, preferring live pricebook values and falling back to config.</summary>
    private async Task<(decimal VCpu, decimal Ram, decimal Disk)> ResolveCpuOnlyRatesAsync(HyperstackOptions opts, CancellationToken ct)
    {
        var fallback = opts.FallbackCpuOnlyRates;
        var live = await TryGetLivePricesAsync(opts, ct);

        var vcpu = live is not null && TryLookup(live, VCpuRateKey, out var v) ? v : fallback.VCpu;
        var ram = live is not null && TryLookup(live, RamRateKey, out var r) ? r : fallback.RamGb;
        var disk = live is not null && TryLookup(live, DiskRateKey, out var d) ? d : fallback.DiskGb;
        return (vcpu, ram, disk);
    }

    private static bool TryLookup(IReadOnlyDictionary<string, decimal> prices, string key, out decimal price)
    {
        // Exact, then case-insensitive, then a contains-match (pricebook names sometimes carry a suffix).
        if (prices.TryGetValue(key, out price))
        {
            return true;
        }
        foreach (var (name, value) in prices)
        {
            if (string.Equals(name, key, StringComparison.OrdinalIgnoreCase)
                || name.Contains(key, StringComparison.OrdinalIgnoreCase)
                || key.Contains(name, StringComparison.OrdinalIgnoreCase))
            {
                price = value;
                return true;
            }
        }
        price = 0m;
        return false;
    }

    /// <summary>Live pricebook with TTL cache; returns null (no live data) when disabled or on any failure.</summary>
    private async Task<Dictionary<string, decimal>?> TryGetLivePricesAsync(HyperstackOptions opts, CancellationToken ct)
    {
        // INERT when disabled / unconfigured: never touch the network.
        if (!opts.Enabled || secrets.Resolve("Hyperstack:ApiKey", opts.ApiKeyEnvVar) is null)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        if (_cache is not null && now < _cacheUntil)
        {
            return _cache;
        }

        await _gate.WaitAsync(ct);
        try
        {
            if (_cache is not null && now < _cacheUntil)
            {
                return _cache;
            }

            var apiKey = secrets.Resolve("Hyperstack:ApiKey", opts.ApiKeyEnvVar);
            if (apiKey is null)
            {
                return null;
            }

            var baseUrl = string.IsNullOrWhiteSpace(opts.BaseUrl) ? HyperstackOptions.DefaultBaseUrl : opts.BaseUrl;
            if (!baseUrl.EndsWith('/'))
            {
                baseUrl += "/";
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(baseUrl), "pricebook"));
            request.Headers.TryAddWithoutValidation("api_key", apiKey); // auth only; never logged

            var client = httpClientFactory.CreateClient(HyperstackProvisioner.HttpClientName);
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Hyperstack GET pricebook returned {Status}; using fallback prices.", (int)response.StatusCode);
                return null;
            }

            var stream = await response.Content.ReadAsStreamAsync(ct);
            var envelope = await JsonSerializer.DeserializeAsync<PriceBookEnvelope>(stream, Json, ct);
            var entries = envelope?.Data ?? envelope?.Pricebook ?? envelope?.Items;
            if (entries is null or { Count: 0 })
            {
                return null;
            }

            var map = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                if (!string.IsNullOrWhiteSpace(entry.Name) && entry.AsDecimal() is { } value)
                {
                    map[entry.Name.Trim()] = value;
                }
            }
            if (map.Count == 0)
            {
                return null;
            }

            _cache = map;
            _cacheUntil = now.AddSeconds(Math.Max(1, opts.PriceBookCacheSeconds));
            return map;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Hyperstack pricebook fetch failed; using fallback prices.");
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---- wire DTOs (defensive: the pricebook is wrapped under one of a few known keys; value may be string or number) ----

    private sealed class PriceBookEnvelope
    {
        [JsonPropertyName("data")] public List<PriceEntry>? Data { get; set; }
        [JsonPropertyName("pricebook")] public List<PriceEntry>? Pricebook { get; set; }
        [JsonPropertyName("items")] public List<PriceEntry>? Items { get; set; }
    }

    private sealed class PriceEntry
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("value")] public JsonElement? Value { get; set; }

        /// <summary>The value as a decimal  -  the API has returned it as either a number or a numeric string.</summary>
        public decimal? AsDecimal() => Value switch
        {
            { ValueKind: JsonValueKind.Number } e when e.TryGetDecimal(out var d) => d,
            { ValueKind: JsonValueKind.String } e when decimal.TryParse(
                e.GetString(), System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var d) => d,
            _ => null,
        };
    }
}
