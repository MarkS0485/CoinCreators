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

        /// <summary>Every request seen, in order: (method, absolute path, body)  -  lets a test inspect a sg-rule POST.</summary>
        public List<(HttpMethod Method, string Path, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            LastRequest = request;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, request.RequestUri!.AbsolutePath, LastBody));
            return responder(request);
        }

        /// <summary>The body of the POST to .../sg-rules, or null if no such request was made.</summary>
        public string? SgRulePostBody => Requests
            .Where(r => r.Method == HttpMethod.Post && r.Path.EndsWith("/sg-rules", StringComparison.Ordinal))
            .Select(r => r.Body)
            .FirstOrDefault();
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static (HyperstackProvisioner provisioner, StubHandler handler) Build(
        bool enabled, Func<HttpRequestMessage, HttpResponseMessage> responder, bool setKey = true,
        BreakGlassSshOptions? breakGlass = null, bool assignFloatingIp = false)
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
            AssignFloatingIp = assignFloatingIp,
            BreakGlassSsh = breakGlass ?? new BreakGlassSshOptions(),
            Tiers =
            {
                ["small"] = new HyperstackTier { FlavorName = "n1.cpu.2", Capacity = 2 },
            },
        };

        var handler = new StubHandler(responder);
        var provisioner = new HyperstackProvisioner(
            new StubHttpClientFactory(handler),
            new StaticOptionsMonitor<HyperstackOptions>(opts),
            new TestSecretResolver(),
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
        // NAT-only by default: no floating IP and no sg-rule POST.
        Assert.Contains("\"assign_floating_ip\":false", handler.LastBody);
        Assert.Contains("\"user_data\":", handler.LastBody);
        Assert.Contains("role=forge-build", handler.LastBody);

        // Default options => exactly one call (the create) and NO sg-rule POST.
        Assert.Null(handler.SgRulePostBody);

        // Response parsing (id returned as a number is normalised to a string).
        Assert.Equal("4242", result.BoxId);
        Assert.Equal(CloudBoxStatus.Provisioning, result.Status);
        Assert.Null(result.Ip);
    }

    [Fact]
    public async Task BreakGlassSsh_Enabled_WithCidr_ForcesFloatingIp_And_PostsScopedSgRule()
    {
        const string response = """
            { "instances": [ { "id": 7, "name": "box-ssh", "status": "BUILD" } ] }
            """;
        var (provisioner, handler) = Build(
            enabled: true,
            _ => Json(HttpStatusCode.Created, response),
            breakGlass: new BreakGlassSshOptions { Enabled = true, AllowedCidr = "1.2.3.4/32" });

        await provisioner.ProvisionAsync(
            new CloudBoxSpec("box-ssh", "n1.cpu.2"), null, null, CancellationToken.None);

        // Break-glass SSH forces a floating IP on even though AssignFloatingIp defaults false.
        var createBody = handler.Requests[0].Body;
        Assert.Contains("\"assign_floating_ip\":true", createBody);

        // A scoped port-22 ingress rule was posted to .../sg-rules for that exact CIDR.
        var sg = handler.SgRulePostBody;
        Assert.NotNull(sg);
        Assert.Contains("\"direction\":\"ingress\"", sg);
        Assert.Contains("\"ethertype\":\"IPv4\"", sg);
        Assert.Contains("\"protocol\":\"tcp\"", sg);
        Assert.Contains("\"remote_ip_prefix\":\"1.2.3.4/32\"", sg);
        Assert.Contains("\"port_range_min\":22", sg);
        Assert.Contains("\"port_range_max\":22", sg);

        Assert.EndsWith("/core/virtual-machines/7/sg-rules",
            handler.Requests.Single(r => r.Method == HttpMethod.Post && r.Path.EndsWith("/sg-rules", StringComparison.Ordinal)).Path);
    }

    [Fact]
    public async Task BreakGlassSsh_Enabled_BlankCidr_TreatedAsDisabled_NoFloatingIp_NoSgRule()
    {
        const string response = """
            { "instances": [ { "id": 8, "name": "box-x", "status": "BUILD" } ] }
            """;
        var (provisioner, handler) = Build(
            enabled: true,
            _ => Json(HttpStatusCode.Created, response),
            breakGlass: new BreakGlassSshOptions { Enabled = true, AllowedCidr = "" },
            assignFloatingIp: false);

        await provisioner.ProvisionAsync(
            new CloudBoxSpec("box-x", "n1.cpu.2"), null, null, CancellationToken.None);

        // Blank CIDR => SSH disabled: floating IP follows AssignFloatingIp (false here), no sg-rule.
        Assert.Contains("\"assign_floating_ip\":false", handler.Requests[0].Body);
        Assert.Null(handler.SgRulePostBody);
    }

    [Fact]
    public async Task BreakGlassSsh_Enabled_BlankCidr_StillForcesFloatingIp_WhenAssignFloatingIpTrue()
    {
        const string response = """
            { "instances": [ { "id": 9, "name": "box-y", "status": "BUILD" } ] }
            """;
        var (provisioner, handler) = Build(
            enabled: true,
            _ => Json(HttpStatusCode.Created, response),
            breakGlass: new BreakGlassSshOptions { Enabled = true, AllowedCidr = "" },
            assignFloatingIp: true);

        await provisioner.ProvisionAsync(
            new CloudBoxSpec("box-y", "n1.cpu.2"), null, null, CancellationToken.None);

        // Floating IP follows AssignFloatingIp (true), but still no sg-rule because the CIDR is blank.
        Assert.Contains("\"assign_floating_ip\":true", handler.Requests[0].Body);
        Assert.Null(handler.SgRulePostBody);
    }

    [Fact]
    public async Task BreakGlassSsh_AnyCidr_Refused_WithoutAllowAnySshSource()
    {
        const string response = """
            { "instances": [ { "id": 10, "name": "box-z", "status": "BUILD" } ] }
            """;
        var (provisioner, handler) = Build(
            enabled: true,
            _ => Json(HttpStatusCode.Created, response),
            breakGlass: new BreakGlassSshOptions { Enabled = true, AllowedCidr = "0.0.0.0/0", AllowAnySshSource = false });

        await provisioner.ProvisionAsync(
            new CloudBoxSpec("box-z", "n1.cpu.2"), null, null, CancellationToken.None);

        // Wildcard refused: floating IP is still forced (the CIDR is non-blank) but no rule is posted.
        Assert.Contains("\"assign_floating_ip\":true", handler.Requests[0].Body);
        Assert.Null(handler.SgRulePostBody);
    }

    [Fact]
    public async Task BreakGlassSsh_AnyCidr_Posted_WhenAllowAnySshSource()
    {
        const string response = """
            { "instances": [ { "id": 11, "name": "box-w", "status": "BUILD" } ] }
            """;
        var (provisioner, handler) = Build(
            enabled: true,
            _ => Json(HttpStatusCode.Created, response),
            breakGlass: new BreakGlassSshOptions { Enabled = true, AllowedCidr = "0.0.0.0/0", AllowAnySshSource = true });

        await provisioner.ProvisionAsync(
            new CloudBoxSpec("box-w", "n1.cpu.2"), null, null, CancellationToken.None);

        var sg = handler.SgRulePostBody;
        Assert.NotNull(sg);
        Assert.Contains("\"remote_ip_prefix\":\"0.0.0.0/0\"", sg);
    }

    [Fact]
    public async Task BreakGlassSsh_SgRuleFails_ProvisionStillSucceeds()
    {
        // Create succeeds; the subsequent sg-rule POST returns 500. ProvisionAsync must still return the box.
        HttpResponseMessage Responder(HttpRequestMessage req)
        {
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/sg-rules", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.InternalServerError, "{\"message\":\"boom\"}");
            }
            return Json(HttpStatusCode.Created, """
                { "instances": [ { "id": 12, "name": "box-bg", "status": "BUILD" } ] }
                """);
        }

        var (provisioner, handler) = Build(
            enabled: true,
            Responder,
            breakGlass: new BreakGlassSshOptions { Enabled = true, AllowedCidr = "1.2.3.4/32" });

        var result = await provisioner.ProvisionAsync(
            new CloudBoxSpec("box-bg", "n1.cpu.2"), null, null, CancellationToken.None);

        // Best-effort sg-rule: the 500 did not throw; the provision returned the created box.
        Assert.Equal("12", result.BoxId);
        Assert.NotNull(handler.SgRulePostBody); // the POST was attempted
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
    public async Task Delete_Is_Idempotent_On404_Returns_NotFound()
    {
        var (provisioner, handler) = Build(enabled: true, _ => Json(HttpStatusCode.NotFound, "{}"));

        // Must not throw even though the box is already gone; reports NotFound (idempotent success).
        var outcome = await provisioner.DeleteAsync("gone", CancellationToken.None);

        Assert.Equal(DeleteOutcome.NotFound, outcome);
        Assert.Equal(HttpMethod.Delete, handler.LastRequest!.Method);
    }

    [Fact]
    public async Task Delete_Ok_Returns_Deleted()
    {
        var (provisioner, _) = Build(enabled: true, _ => Json(HttpStatusCode.OK, "{}"));

        var outcome = await provisioner.DeleteAsync("vm-1", CancellationToken.None);

        Assert.Equal(DeleteOutcome.Deleted, outcome);
    }

    [Fact]
    public async Task Delete_While_Building_Returns_NotYetDeletable_NotAnError()
    {
        // The LIVE-observed 400: a VM in BUILD cannot be deleted. The provisioner surfaces this as a distinct,
        // non-fatal outcome (NOT a thrown CloudProvisioningException, NOT a success).
        var (provisioner, _) = Build(enabled: true, _ => Json(
            HttpStatusCode.BadRequest,
            "{\"message\":\"This virtual machine is currently being created and cannot be deleted yet\"}"));

        var outcome = await provisioner.DeleteAsync("vm-building", CancellationToken.None);

        Assert.Equal(DeleteOutcome.NotYetDeletable, outcome);
    }

    [Fact]
    public async Task Delete_Other_400_Still_Throws()
    {
        // A 400 that is NOT the being-created case is still a hard error.
        var (provisioner, _) = Build(enabled: true, _ => Json(
            HttpStatusCode.BadRequest, "{\"message\":\"some unrelated bad request\"}"));

        await Assert.ThrowsAsync<CloudProvisioningException>(() =>
            provisioner.DeleteAsync("vm-x", CancellationToken.None));
    }

    [Fact]
    public async Task List_Returns_All_Boxes_Including_Empty_Labels()
    {
        // The provider drops labels: a live list comes back with labels: []. ListAsync returns all boxes,
        // carrying their name + created_at, and does NOT filter them out for lacking a role label.
        const string response = """
            { "instances": [
                { "id": 1, "name": "forge-small-aaaa", "status": "ACTIVE", "created_at": "2026-06-10T10:00:00Z", "labels": [] },
                { "id": 2, "name": "someone-else", "status": "ACTIVE", "created_at": "2026-06-10T09:00:00Z" }
            ] }
            """;
        var (provisioner, _) = Build(enabled: true, _ => Json(HttpStatusCode.OK, response));

        var boxes = await provisioner.ListAsync("role=forge-build", CancellationToken.None);

        Assert.Equal(2, boxes.Count); // label filter is ignored  -  all boxes returned
        var ours = boxes.Single(b => b.BoxId == "1");
        Assert.Equal("forge-small-aaaa", ours.Name);
        Assert.Equal(new DateTime(2026, 6, 10, 10, 0, 0, DateTimeKind.Utc), ours.CreatedAtUtc);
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
            new TestSecretResolver(),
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

        // Unknown / blank region => global fallback.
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
