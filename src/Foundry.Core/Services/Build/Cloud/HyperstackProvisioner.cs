using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Foundry.Core.Services.Settings;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// <see cref="ICloudProvisioner"/> over the NexGen Cloud / Hyperstack infrahub REST API. A THIN wrapper:
/// it builds the documented request bodies, sends them with the <c>api_key</c> header, and parses the
/// responses defensively (every endpoint wraps its payload in a typed envelope so a missing/extra field
/// never throws). It holds no state beyond the injected options + factory.
///
/// INERT BY DEFAULT: when <see cref="HyperstackOptions.Enabled"/> is false (or the API-key env var is
/// unset) every method throws <see cref="CloudProvisioningException"/> WITHOUT making an HTTP call  -  so a
/// default deployment behaves exactly as it does today and can never accidentally provision a box.
///
/// Endpoints used (base <c>https://infrahub-api.nexgencloud.com/v1/</c>):
/// <list type="bullet">
/// <item><c>POST core/virtual-machines</c>  -  create</item>
/// <item><c>GET  core/virtual-machines</c> / <c>core/virtual-machines/{id}</c>  -  list / get</item>
/// <item><c>DELETE core/virtual-machines/{id}</c>  -  terminate</item>
/// <item><c>PUT  core/virtual-machines/{id}/label</c>  -  replace labels</item>
/// <item><c>POST core/virtual-machines/{id}/sg-rules</c>  -  add a port-22 ingress rule (break-glass SSH)</item>
/// <item><c>GET  core/flavors</c>  -  flavours</item>
/// </list>
/// </summary>
public sealed class HyperstackProvisioner(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<HyperstackOptions> options,
    ISecretResolver secrets,
    ILogger<HyperstackProvisioner> logger) : ICloudProvisioner
{
    /// <summary>Named <see cref="HttpClient"/> registered in <c>Program.cs</c> for the Hyperstack API.</summary>
    public const string HttpClientName = "hyperstack-api";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public async Task<CloudBoxResult> ProvisionAsync(
        CloudBoxSpec spec, string? userData, IReadOnlyList<string>? labels, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var opts = Ready();

        // Derive environment_name + key_name + image_name from the SPEC's region (A4000=>NORWAY-1,
        // A6000=>CANADA-1); falls back to the global options when the region is unknown/blank.
        var (environment, key, image) = opts.ResolveRegion(spec.Region);

        var body = new CreateVmRequest
        {
            Name = spec.Name,
            EnvironmentName = environment,
            ImageName = image,
            FlavorName = spec.FlavorName,
            KeyName = key,
            UserData = userData ?? spec.UserData,
            // NAT-only by default: a public IP is only forced when break-glass SSH needs inbound (or the
            // operator set AssignFloatingIp because the provider lacks default egress for private VMs).
            AssignFloatingIp = opts.EffectiveAssignFloatingIp,
            Count = 1,
            Labels = (labels ?? spec.Labels)?.ToList(),
        };

        using var response = await SendAsync(HttpMethod.Post, "core/virtual-machines", body, ct);
        var envelope = await ReadAsync<VmListEnvelope>(response, ct);

        // Create returns the new instance(s); take the first. Be defensive about which field the API uses.
        var vm = envelope.Instances?.FirstOrDefault() ?? envelope.Instance;
        if (vm is null)
        {
            throw new CloudProvisioningException("Hyperstack create returned no virtual-machine in the response.");
        }

        var result = Map(vm);

        // Break-glass SSH (best-effort, after create): if enabled with a valid CIDR, open ONLY port 22 to that
        // single source. A sg-rule failure must NOT fail the provision  -  the box is already up  -  so this is
        // logged and swallowed inside AddSshIngressRuleAsync.
        if (opts.BreakGlassSsh is { Enabled: true } bg
            && !string.IsNullOrWhiteSpace(bg.AllowedCidr)
            && !string.IsNullOrWhiteSpace(result.BoxId))
        {
            await AddSshIngressRuleAsync(result.BoxId, bg.AllowedCidr, ct);
        }

        return result;
    }

    public async Task<bool> AddSshIngressRuleAsync(string boxId, string cidr, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(boxId);
        var opts = Ready();

        var trimmed = cidr?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            // Defensive: enabling break-glass SSH with no CIDR is treated as disabled upstream; never open
            // anything when the source is unknown.
            logger.LogWarning(
                "Break-glass SSH: no AllowedCidr for box {BoxId}; refusing to add any port-22 rule.", boxId);
            return false;
        }

        // Never open 22 to the whole internet unless an operator explicitly opted in.
        if (trimmed == "0.0.0.0/0" && !opts.BreakGlassSsh.AllowAnySshSource)
        {
            logger.LogWarning(
                "Break-glass SSH: AllowedCidr is 0.0.0.0/0 (the whole internet) but AllowAnySshSource is false "
                + "for box {BoxId}; REFUSING to open port 22 to the world. Set a specific CIDR (e.g. x.x.x.x/32).",
                boxId);
            return false;
        }
        if (trimmed == "0.0.0.0/0")
        {
            logger.LogWarning(
                "Break-glass SSH: opening port 22 to 0.0.0.0/0 (the WHOLE INTERNET) on box {BoxId} because "
                + "AllowAnySshSource is set. This box is knowingly internet-exposed on SSH.", boxId);
        }

        var ruleBody = new SgRuleRequest { RemoteIpPrefix = trimmed };
        try
        {
            using var response = await SendAsync(
                HttpMethod.Post, $"core/virtual-machines/{Uri.EscapeDataString(boxId)}/sg-rules", ruleBody, ct);
            logger.LogInformation(
                "Break-glass SSH: opened port 22 ingress on box {BoxId} from {Cidr}.", boxId, trimmed);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (CloudProvisioningException ex)
        {
            // Best-effort: the box is already up; a failed rule must not fail the provision. Surface a warning.
            logger.LogWarning(ex,
                "Break-glass SSH: failed to add port-22 ingress rule to box {BoxId} from {Cidr}; the box is up "
                + "but not reachable over SSH. Add the rule manually if needed.", boxId, trimmed);
            return false;
        }
    }

    public async Task<CloudBoxResult?> GetAsync(string boxId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(boxId);
        Ready();

        using var response = await SendAsync(
            HttpMethod.Get, $"core/virtual-machines/{Uri.EscapeDataString(boxId)}", null, ct, allowNotFound: true);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        var envelope = await ReadAsync<VmListEnvelope>(response, ct);
        var vm = envelope.Instance ?? envelope.Instances?.FirstOrDefault();
        return vm is null ? null : Map(vm);
    }

    public async Task<IReadOnlyList<CloudBoxResult>> ListAsync(string? labelFilter, CancellationToken ct)
    {
        Ready();

        // NOTE: the provider DROPS key=value labels (a create returns 200 but the VM comes back with labels: []),
        // so a label/search filter can never reliably match our boxes. We list the WHOLE (small) account and let
        // the caller filter client-side by NAME PREFIX (forge-...). The labelFilter argument is retained for
        // interface compatibility but is no longer used to scope the request or the result.
        using var response = await SendAsync(HttpMethod.Get, "core/virtual-machines", null, ct);
        var envelope = await ReadAsync<VmListEnvelope>(response, ct);
        return (envelope.Instances ?? (envelope.Instance is null ? [] : [envelope.Instance]))
            .Select(Map)
            .ToList();
    }

    public async Task<DeleteOutcome> DeleteAsync(string boxId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(boxId);
        Ready();

        try
        {
            using var response = await SendAsync(
                HttpMethod.Delete, $"core/virtual-machines/{Uri.EscapeDataString(boxId)}", null, ct, allowNotFound: true);
            // 404 => already gone: deletion is idempotent, so a missing box is success.
            return response.StatusCode == HttpStatusCode.NotFound ? DeleteOutcome.NotFound : DeleteOutcome.Deleted;
        }
        catch (CloudProvisioningException ex) when (IsNotYetDeletable(ex.Message))
        {
            // LIVE-observed: a VM in BUILD/CREATING cannot be deleted  -  the API returns HTTP 400 with a message
            // like "currently being created and cannot be deleted yet". This is NON-fatal and transient: surface
            // it so the caller leaves the box (and its DB row) for a later cycle, once it reaches ACTIVE.
            logger.LogInformation(
                "Hyperstack delete of box {BoxId} rejected: the box is still being created and cannot be deleted "
                + "yet; leaving it for a later cycle.", boxId);
            return DeleteOutcome.NotYetDeletable;
        }
    }

    /// <summary>
    /// Does a failed-delete message indicate the box is still being created (HTTP 400, "...being created and
    /// cannot be deleted yet...")? The <see cref="SendAsync"/> failure message carries the status code and body.
    /// </summary>
    private static bool IsNotYetDeletable(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }
        var m = message.ToLowerInvariant();
        return m.Contains("400")
            && (m.Contains("being created") || m.Contains("cannot be deleted"));
    }

    public async Task UpdateLabelsAsync(string boxId, IReadOnlyList<string> labels, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(boxId);
        ArgumentNullException.ThrowIfNull(labels);
        Ready();

        var body = new UpdateLabelsRequest { Labels = labels.ToList() };
        using var response = await SendAsync(
            HttpMethod.Put, $"core/virtual-machines/{Uri.EscapeDataString(boxId)}/label", body, ct);
    }

    public async Task<IReadOnlyList<CloudFlavor>> ListFlavorsAsync(CancellationToken ct)
    {
        Ready();

        using var response = await SendAsync(HttpMethod.Get, "core/flavors", null, ct);
        var envelope = await ReadAsync<FlavorListEnvelope>(response, ct);

        // Flavors come back either as a flat list or grouped by region (data[].flavors[]). Flatten both.
        var flat = new List<CloudFlavor>();
        if (envelope.Flavors is { Count: > 0 })
        {
            flat.AddRange(envelope.Flavors.Select(MapFlavor));
        }
        if (envelope.Data is { Count: > 0 })
        {
            foreach (var group in envelope.Data)
            {
                if (group.Flavors is { Count: > 0 })
                {
                    flat.AddRange(group.Flavors.Select(MapFlavor));
                }
            }
        }
        return flat;
    }

    public async Task<FlavorAvailability> GetFlavorAvailabilityAsync(
        string flavorName, string? region, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(flavorName);
        Ready();

        using var response = await SendAsync(HttpMethod.Get, "core/flavors", null, ct);
        var envelope = await ReadAsync<FlavorListEnvelope>(response, ct);

        // Find the named flavour (optionally region-scoped). Flavours arrive flat or grouped by region.
        FlavorDto? match = null;
        if (envelope.Flavors is { Count: > 0 })
        {
            match = envelope.Flavors.FirstOrDefault(f => MatchesFlavor(f, flavorName, region));
        }
        if (match is null && envelope.Data is { Count: > 0 })
        {
            foreach (var group in envelope.Data)
            {
                // A group may carry its own region; match the group region too when the flavour omits one.
                var groupRegion = region is null || string.IsNullOrWhiteSpace(group.EffectiveRegion)
                    ? region
                    : (RegionMatches(group.EffectiveRegion, region) ? null : "__no_match__");
                if (groupRegion == "__no_match__")
                {
                    continue;
                }
                match = group.Flavors?.FirstOrDefault(f => MatchesFlavor(f, flavorName, groupRegion));
                if (match is not null)
                {
                    break;
                }
            }
        }

        if (match?.StockAvailable is not { } stock)
        {
            return FlavorAvailability.Unknown;
        }
        return stock ? FlavorAvailability.InStock : FlavorAvailability.OutOfStock;
    }

    // ---- internals ----

    private static bool MatchesFlavor(FlavorDto f, string flavorName, string? region)
    {
        if (!string.Equals(f.Name, flavorName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (string.IsNullOrWhiteSpace(region) || string.IsNullOrWhiteSpace(f.Region))
        {
            return true;
        }
        return RegionMatches(f.Region, region);
    }

    private static bool RegionMatches(string? a, string? b)
        => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Guard every public method: confirm the provider is enabled and the API key is present BEFORE any
    /// HTTP work. Throws <see cref="CloudProvisioningException"/> when off  -  the inert default.
    /// </summary>
    private HyperstackOptions Ready()
    {
        var opts = options.CurrentValue;
        if (!opts.Enabled)
        {
            throw new CloudProvisioningException(
                "Hyperstack provisioning is disabled (Hyperstack:Enabled is false). No cloud call was made.");
        }
        if (!secrets.TryResolve("Hyperstack:ApiKey", opts.ApiKeyEnvVar, out _, out var error))
        {
            throw new CloudProvisioningException($"Hyperstack provisioning is misconfigured: {error}.");
        }
        return opts;
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, object? body, CancellationToken ct, bool allowNotFound = false)
    {
        var opts = options.CurrentValue;
        var apiKey = secrets.Resolve("Hyperstack:ApiKey", opts.ApiKeyEnvVar)!; // already validated by Ready()

        var baseUrl = string.IsNullOrWhiteSpace(opts.BaseUrl) ? HyperstackOptions.DefaultBaseUrl : opts.BaseUrl;
        if (!baseUrl.EndsWith('/'))
        {
            baseUrl += "/";
        }

        using var request = new HttpRequestMessage(method, new Uri(new Uri(baseUrl), path));
        // The API key authenticates the request only; it is never logged.
        request.Headers.TryAddWithoutValidation("api_key", apiKey);
        if (body is not null)
        {
            var jsonBody = JsonSerializer.Serialize(body, Json);
            request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        }

        HttpResponseMessage response;
        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            response = await client.SendAsync(request, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Hyperstack {Method} {Path} could not reach the API.", method, path);
            throw new CloudProvisioningException($"Hyperstack {method} {path} failed to reach the API.", ex);
        }

        if (allowNotFound && response.StatusCode == HttpStatusCode.NotFound)
        {
            return response;
        }

        if (!response.IsSuccessStatusCode)
        {
            var detail = await SafeReadBodyAsync(response, ct);
            response.Dispose();
            logger.LogWarning("Hyperstack {Method} {Path} returned {Status}.", method, path, (int)response.StatusCode);
            throw new CloudProvisioningException(
                $"Hyperstack {method} {path} returned {(int)response.StatusCode}: {detail}");
        }

        return response;
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct) where T : new()
    {
        var stream = await response.Content.ReadAsStreamAsync(ct);
        try
        {
            var parsed = await JsonSerializer.DeserializeAsync<T>(stream, Json, ct);
            return parsed ?? new T();
        }
        catch (JsonException ex)
        {
            throw new CloudProvisioningException("Hyperstack returned a response that could not be parsed.", ex);
        }
    }

    private static async Task<string> SafeReadBodyAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            return text.Length > 500 ? text[..500] : text;
        }
        catch
        {
            return "(no body)";
        }
    }

    private static CloudBoxResult Map(VmDto vm)
        => new(
            BoxId: vm.Id ?? string.Empty,
            Ip: FirstIp(vm),
            Status: MapStatus(vm.Status ?? vm.PowerState),
            Name: vm.Name,
            CreatedAtUtc: ParseCreatedAt(vm.CreatedAt),
            // Labels are kept for diagnostics only: the provider currently DROPS key=value labels on create
            // (a 200 create comes back with labels: []), so nothing load-bearing may depend on reading them back.
            Labels: vm.Labels is { Count: > 0 } ? vm.Labels.ToList() : null);

    /// <summary>Parse the provider <c>created_at</c> timestamp into a UTC instant, or null when absent/unparseable.</summary>
    private static DateTime? ParseCreatedAt(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }
        // The provider may or may not carry an explicit zone on created_at. AssumeUniversal covers a bare
        // timestamp (treat as UTC); an explicit offset/Z is honoured and converted to UTC below.
        if (DateTime.TryParse(
                raw, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            return DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
        }
        return null;
    }

    private static string? FirstIp(VmDto vm)
    {
        if (!string.IsNullOrWhiteSpace(vm.FloatingIp))
        {
            return vm.FloatingIp;
        }
        if (!string.IsNullOrWhiteSpace(vm.FixedIp))
        {
            return vm.FixedIp;
        }
        return null;
    }

    private static CloudBoxStatus MapStatus(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return CloudBoxStatus.Unknown;
        }
        return raw.Trim().ToUpperInvariant() switch
        {
            "ACTIVE" or "RUNNING" => CloudBoxStatus.Running,
            "BUILD" or "BUILDING" or "CREATING" or "PROVISIONING" or "REBUILD" => CloudBoxStatus.Provisioning,
            "SHUTOFF" or "STOPPED" or "SUSPENDED" => CloudBoxStatus.Stopped,
            "DELETING" or "DELETED" or "SOFT_DELETED" => CloudBoxStatus.Deleting,
            "ERROR" or "FAILED" => CloudBoxStatus.Error,
            _ => CloudBoxStatus.Unknown,
        };
    }

    private static CloudFlavor MapFlavor(FlavorDto f)
        => new(f.Name ?? string.Empty, f.Cpu ?? f.Vcpus, f.RamGb ?? f.Ram);

    // ---- wire DTOs (defensive: optional/forward-compatible fields, multiple known shapes) ----

    private sealed class CreateVmRequest
    {
        [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
        [JsonPropertyName("environment_name")] public string EnvironmentName { get; set; } = string.Empty;
        [JsonPropertyName("image_name")] public string ImageName { get; set; } = string.Empty;
        [JsonPropertyName("flavor_name")] public string FlavorName { get; set; } = string.Empty;
        [JsonPropertyName("key_name")] public string KeyName { get; set; } = string.Empty;
        [JsonPropertyName("user_data")] public string? UserData { get; set; }
        [JsonPropertyName("assign_floating_ip")] public bool AssignFloatingIp { get; set; }
        [JsonPropertyName("count")] public int Count { get; set; } = 1;
        [JsonPropertyName("labels")] public List<string>? Labels { get; set; }
    }

    private sealed class UpdateLabelsRequest
    {
        [JsonPropertyName("labels")] public List<string> Labels { get; set; } = [];
    }

    /// <summary>A single port-22 (tcp) ingress security-group rule scoped to one source CIDR (break-glass SSH).</summary>
    private sealed class SgRuleRequest
    {
        [JsonPropertyName("direction")] public string Direction { get; set; } = "ingress";
        [JsonPropertyName("ethertype")] public string Ethertype { get; set; } = "IPv4";
        [JsonPropertyName("protocol")] public string Protocol { get; set; } = "tcp";
        [JsonPropertyName("remote_ip_prefix")] public string RemoteIpPrefix { get; set; } = string.Empty;
        [JsonPropertyName("port_range_min")] public int PortRangeMin { get; set; } = 22;
        [JsonPropertyName("port_range_max")] public int PortRangeMax { get; set; } = 22;
    }

    private sealed class VmListEnvelope
    {
        [JsonPropertyName("instances")] public List<VmDto>? Instances { get; set; }
        [JsonPropertyName("instance")] public VmDto? Instance { get; set; }
    }

    private sealed class VmDto
    {
        [JsonPropertyName("id")] public JsonElement? IdRaw { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("status")] public string? Status { get; set; }
        [JsonPropertyName("power_state")] public string? PowerState { get; set; }
        [JsonPropertyName("floating_ip")] public string? FloatingIp { get; set; }
        [JsonPropertyName("fixed_ip")] public string? FixedIp { get; set; }
        [JsonPropertyName("created_at")] public string? CreatedAt { get; set; }
        [JsonPropertyName("labels")] public List<string>? Labels { get; set; }

        /// <summary>The id as a normalised string  -  the API has returned it as either a number or a string.</summary>
        [JsonIgnore]
        public string? Id => IdRaw switch
        {
            { ValueKind: JsonValueKind.Number } e when e.TryGetInt64(out var n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture),
            { ValueKind: JsonValueKind.String } e => e.GetString(),
            _ => null,
        };
    }

    private sealed class FlavorListEnvelope
    {
        [JsonPropertyName("flavors")] public List<FlavorDto>? Flavors { get; set; }
        [JsonPropertyName("data")] public List<FlavorGroup>? Data { get; set; }
    }

    private sealed class FlavorGroup
    {
        [JsonPropertyName("flavors")] public List<FlavorDto>? Flavors { get; set; }
        [JsonPropertyName("region")] public string? Region { get; set; }
        [JsonPropertyName("region_name")] public string? RegionName { get; set; }

        [JsonIgnore]
        public string? EffectiveRegion => string.IsNullOrWhiteSpace(Region) ? RegionName : Region;
    }

    private sealed class FlavorDto
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("cpu")] public int? Cpu { get; set; }
        [JsonPropertyName("vcpus")] public int? Vcpus { get; set; }
        [JsonPropertyName("ram")] public int? Ram { get; set; }
        [JsonPropertyName("ram_gb")] public int? RamGb { get; set; }
        [JsonPropertyName("region")] public string? RegionRaw { get; set; }
        [JsonPropertyName("region_name")] public string? RegionName { get; set; }
        [JsonPropertyName("stock_available")] public bool? StockAvailable { get; set; }

        [JsonIgnore]
        public string? Region => string.IsNullOrWhiteSpace(RegionRaw) ? RegionName : RegionRaw;
    }
}
