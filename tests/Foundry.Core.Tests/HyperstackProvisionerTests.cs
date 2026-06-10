using System.Net;
using System.Text;
using Foundry.Core.Services.Build.Cloud;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Tests;

/// <summary>
/// Phase 1 cloud build-farm: the <see cref="HyperstackProvisioner"/> REST client. Verifies request
/// building (method, path, api_key header, body fields) and defensive response parsing against recorded
/// sample JSON via a stubbed <see cref="HttpMessageHandler"/>, plus the inert-by-default guard: a disabled
/// or unconfigured provider throws WITHOUT any HTTP call.
/// </summary>
public class HyperstackProvisionerTests
{
    private const string ApiKeyVar = "HYPERSTACK_TEST_KEY";

    /// <summary>Records the last request and returns a canned response. Asserts no call happens when expected.</summary>
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastBody { get; private set; }
        public int CallCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            LastRequest = request;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return responder(request);
        }
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static (HyperstackProvisioner provisioner, StubHandler handler) Build(
        bool enabled, Func<HttpRequestMessage, HttpResponseMessage> responder, bool setKey = true)
    {
        Environment.SetEnvironmentVariable(ApiKeyVar, setKey ? "test-api-key-value" : null);

        var opts = new HyperstackOptions
        {
            Enabled = enabled,
            ApiKeyEnvVar = ApiKeyVar,
            BaseUrl = "https://infrahub-api.example/v1/",
            EnvironmentName = "norway-1",
            ImageName = "ubuntu-24.04",
            KeyName = "forge-key",
            AssignFloatingIp = true,
            Tiers =
            {
                ["small"] = new HyperstackTier { FlavorName = "n1.cpu.2", Capacity = 2 },
            },
        };

        var handler = new StubHandler(responder);
        var provisioner = new HyperstackProvisioner(
            new StubHttpClientFactory(handler),
            new StaticOptionsMonitor<HyperstackOptions>(opts),
            NullLogger<HyperstackProvisioner>.Instance);
        return (provisioner, handler);
    }

    [Fact]
    public async Task Disabled_Throws_WithoutAnyHttpCall()
    {
        var (provisioner, handler) = Build(enabled: false, _ => Json(HttpStatusCode.OK, "{}"));

        await Assert.ThrowsAsync<CloudProvisioningException>(() =>
            provisioner.ProvisionAsync(new CloudBoxSpec("box-a", "n1.cpu.2"), null, null, CancellationToken.None));

        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task Enabled_ButNoApiKey_Throws_WithoutAnyHttpCall()
    {
        var (provisioner, handler) = Build(enabled: true, _ => Json(HttpStatusCode.OK, "{}"), setKey: false);

        await Assert.ThrowsAsync<CloudProvisioningException>(() =>
            provisioner.ListFlavorsAsync(CancellationToken.None));

        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task Provision_BuildsExpectedRequest_And_ParsesResponse()
    {
        const string response = """
            { "instances": [ { "id": 4242, "name": "box-a", "status": "BUILD", "floating_ip": null } ] }
            """;
        var (provisioner, handler) = Build(enabled: true, _ => Json(HttpStatusCode.Created, response));

        var result = await provisioner.ProvisionAsync(
            new CloudBoxSpec("box-a", "n1.cpu.2"),
            userData: "#cloud-config\n",
            labels: ["role=forge-build", "tier=small"],
            CancellationToken.None);

        // Request shape.
        Assert.Equal(1, handler.CallCount);
        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Equal("https://infrahub-api.example/v1/core/virtual-machines", handler.LastRequest.RequestUri!.ToString());
        Assert.True(handler.LastRequest.Headers.TryGetValues("api_key", out var keys));
        Assert.Equal("test-api-key-value", keys!.Single());

        Assert.Contains("\"name\":\"box-a\"", handler.LastBody);
        Assert.Contains("\"environment_name\":\"norway-1\"", handler.LastBody);
        Assert.Contains("\"image_name\":\"ubuntu-24.04\"", handler.LastBody);
        Assert.Contains("\"flavor_name\":\"n1.cpu.2\"", handler.LastBody);
        Assert.Contains("\"key_name\":\"forge-key\"", handler.LastBody);
        Assert.Contains("\"assign_floating_ip\":true", handler.LastBody);
        Assert.Contains("\"user_data\":", handler.LastBody);
        Assert.Contains("role=forge-build", handler.LastBody);

        // Response parsing (id returned as a number is normalised to a string).
        Assert.Equal("4242", result.BoxId);
        Assert.Equal(CloudBoxStatus.Provisioning, result.Status);
        Assert.Null(result.Ip);
    }

    [Fact]
    public async Task Get_ParsesActiveBox_WithFloatingIp()
    {
        const string response = """
            { "instance": { "id": "vm-9", "name": "box-b", "status": "ACTIVE", "floating_ip": "203.0.113.7" } }
            """;
        var (provisioner, handler) = Build(enabled: true, _ => Json(HttpStatusCode.OK, response));

        var result = await provisioner.GetAsync("vm-9", CancellationToken.None);

        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.EndsWith("/core/virtual-machines/vm-9", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.NotNull(result);
        Assert.Equal("vm-9", result!.BoxId);
        Assert.Equal(CloudBoxStatus.Running, result.Status);
        Assert.Equal("203.0.113.7", result.Ip);
    }

    [Fact]
    public async Task Get_NotFound_ReturnsNull()
    {
        var (provisioner, _) = Build(enabled: true, _ => Json(HttpStatusCode.NotFound, "{}"));

        var result = await provisioner.GetAsync("gone", CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task Delete_Is_Idempotent_On404()
    {
        var (provisioner, handler) = Build(enabled: true, _ => Json(HttpStatusCode.NotFound, "{}"));

        // Must not throw even though the box is already gone.
        await provisioner.DeleteAsync("gone", CancellationToken.None);

        Assert.Equal(HttpMethod.Delete, handler.LastRequest!.Method);
    }

    [Fact]
    public async Task ListFlavors_Flattens_GroupedShape()
    {
        const string response = """
            { "data": [ { "flavors": [ { "name": "n1.cpu.2", "cpu": 2, "ram": 8 }, { "name": "n1.cpu.6", "vcpus": 6, "ram_gb": 24 } ] } ] }
            """;
        var (provisioner, _) = Build(enabled: true, _ => Json(HttpStatusCode.OK, response));

        var flavors = await provisioner.ListFlavorsAsync(CancellationToken.None);

        Assert.Equal(2, flavors.Count);
        Assert.Contains(flavors, f => f.Name == "n1.cpu.2" && f.Cpu == 2 && f.RamGb == 8);
        Assert.Contains(flavors, f => f.Name == "n1.cpu.6" && f.Cpu == 6 && f.RamGb == 24);
    }

    [Fact]
    public async Task NonSuccess_Throws_CloudProvisioningException()
    {
        var (provisioner, _) = Build(enabled: true, _ => Json(HttpStatusCode.BadRequest, "{\"message\":\"bad flavor\"}"));

        var ex = await Assert.ThrowsAsync<CloudProvisioningException>(() =>
            provisioner.ProvisionAsync(new CloudBoxSpec("box-a", "bogus"), null, null, CancellationToken.None));
        Assert.Contains("400", ex.Message);
    }

    /// <summary>The locked per-region map (LIVE 2026-06-10) + the locked image, built over a stubbed handler.</summary>
    private static (HyperstackProvisioner provisioner, StubHandler handler) BuildWithRegions(
        Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        Environment.SetEnvironmentVariable(ApiKeyVar, "test-api-key-value");

        var opts = new HyperstackOptions
        {
            Enabled = true,
            ApiKeyEnvVar = ApiKeyVar,
            BaseUrl = "https://infrahub-api.example/v1/",
            // Global values present but DELIBERATELY different so a region-derived value is observable.
            EnvironmentName = "global-env",
            KeyName = "global-key",
            ImageName = "Ubuntu Server 24.04 LTS R570 CUDA 12.8 with Docker",
            AssignFloatingIp = true,
            RegionDefaults =
            {
                ["NORWAY-1"] = new HyperstackRegionDefault { EnvironmentName = "default-NORWAY-1", KeyName = "Norway" },
                ["CANADA-1"] = new HyperstackRegionDefault { EnvironmentName = "default-CANADA-1", KeyName = "canada" },
            },
        };

        var handler = new StubHandler(responder);
        var provisioner = new HyperstackProvisioner(
            new StubHttpClientFactory(handler),
            new StaticOptionsMonitor<HyperstackOptions>(opts),
            NullLogger<HyperstackProvisioner>.Instance);
        return (provisioner, handler);
    }

    [Fact]
    public void ResolveRegion_A6000_Region_Maps_To_Canada_Env_And_Key()
    {
        var opts = new HyperstackOptions
        {
            ImageName = "image-x",
            EnvironmentName = "global-env",
            KeyName = "global-key",
            RegionDefaults =
            {
                ["NORWAY-1"] = new HyperstackRegionDefault { EnvironmentName = "default-NORWAY-1", KeyName = "Norway" },
                ["CANADA-1"] = new HyperstackRegionDefault { EnvironmentName = "default-CANADA-1", KeyName = "canada" },
            },
        };

        var (envCa, keyCa, imageCa) = opts.ResolveRegion("CANADA-1");
        Assert.Equal("default-CANADA-1", envCa);
        Assert.Equal("canada", keyCa);
        Assert.Equal("image-x", imageCa); // falls back to the global image

        var (envNo, keyNo, _) = opts.ResolveRegion("NORWAY-1");
        Assert.Equal("default-NORWAY-1", envNo);
        Assert.Equal("Norway", keyNo);

        // Unknown / blank region ⇒ global fallback.
        var (envG, keyG, _) = opts.ResolveRegion("MARS-1");
        Assert.Equal("global-env", envG);
        Assert.Equal("global-key", keyG);
    }

    [Fact]
    public async Task Provision_A4000_Norway_Region_Sends_Norway_Env_Key_And_LockedImage()
    {
        const string response = """
            { "instances": [ { "id": 1, "name": "box-no", "status": "BUILD" } ] }
            """;
        var (provisioner, handler) = BuildWithRegions(_ => Json(HttpStatusCode.Created, response));

        await provisioner.ProvisionAsync(
            new CloudBoxSpec("box-no", "n3-RTX-A4000x1", Region: "NORWAY-1"), null, null, CancellationToken.None);

        Assert.Contains("\"environment_name\":\"default-NORWAY-1\"", handler.LastBody);
        Assert.Contains("\"key_name\":\"Norway\"", handler.LastBody);
        Assert.Contains("\"image_name\":\"Ubuntu Server 24.04 LTS R570 CUDA 12.8 with Docker\"", handler.LastBody);
    }

    [Fact]
    public async Task Provision_A6000_Canada_Region_Sends_Canada_Env_And_Key()
    {
        const string response = """
            { "instances": [ { "id": 2, "name": "box-ca", "status": "BUILD" } ] }
            """;
        var (provisioner, handler) = BuildWithRegions(_ => Json(HttpStatusCode.Created, response));

        await provisioner.ProvisionAsync(
            new CloudBoxSpec("box-ca", "n3-RTX-A6000x2", Region: "CANADA-1"), null, null, CancellationToken.None);

        Assert.Contains("\"environment_name\":\"default-CANADA-1\"", handler.LastBody);
        Assert.Contains("\"key_name\":\"canada\"", handler.LastBody);
    }
}
