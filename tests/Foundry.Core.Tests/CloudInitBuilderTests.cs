using Foundry.Core.Services.Build.Cloud;

namespace Foundry.Core.Tests;

/// <summary>
/// The deterministic <see cref="CloudInitBuilder"/>. Verifies the rendered #cloud-config carries the secret
/// env line at 0600, builds the toolchain container and runs it with all GPUs, shreds the env file after
/// load, and is byte-stable for fixed inputs (a template, not a clock/random producer).
/// </summary>
public class CloudInitBuilderTests
{
    private static CloudInitInputs Sample() => new(
        AgentId: "forge-small-deadbeef",
        HmacSecretBase64: "c2VjcmV0LXNlY3JldC1zZWNyZXQtc2VjcmV0LTMyYg==",
        PortalWssUrl: "wss://portal.example/forge/agent",
        AgentArtifactUrl: "https://portal.example/artifacts/forge-agent?sig=abc",
        BaseBundleUrl: "https://portal.example/artifacts/bases.tar.gz?sig=def",
        AgentArtifactToken: "tok-agent",
        BaseBundleToken: "tok-bundle");

    [Fact]
    public void Output_Is_CloudConfig_With_Secret_At_0600()
    {
        var yaml = new CloudInitBuilder().Build(Sample());

        Assert.StartsWith("#cloud-config", yaml);
        // The agent.env write_files entry is at 0600 and carries the secret + identity env lines.
        Assert.Contains("path: /opt/forge/agent.env", yaml);
        Assert.Contains("permissions: '0600'", yaml);
        Assert.Contains("FORGE_AGENT_SECRET=c2VjcmV0LXNlY3JldC1zZWNyZXQtc2VjcmV0LTMyYg==", yaml);
        Assert.Contains("FORGE_AGENT_ID=forge-small-deadbeef", yaml);
        Assert.Contains("FORGE_PORTAL_URL=wss://portal.example/forge/agent", yaml);
        Assert.Contains("FORGE_BASES=/var/forge/bases", yaml);
        Assert.Contains("FORGE_WORK=/var/forge/work", yaml);
    }

    [Fact]
    public void Output_Builds_Image_And_Runs_With_AllGpus()
    {
        var yaml = new CloudInitBuilder().Build(Sample());

        Assert.Contains("FROM nvidia/cuda:12.8.0-devel-ubuntu24.04", yaml);
        Assert.Contains("docker build -t 'forge-agent:local' /opt/forge", yaml);
        Assert.Contains("docker run -d --restart=on-failure --gpus all --env-file /opt/forge/agent.env", yaml);
        // Bases + work are bind-mounted into the container.
        Assert.Contains("-v '/var/forge/bases':'/var/forge/bases'", yaml);
        Assert.Contains("-v '/var/forge/work':'/var/forge/work'", yaml);
    }

    [Fact]
    public void Output_Fetches_Artifacts_With_BearerToken_And_Shreds_EnvFile()
    {
        var yaml = new CloudInitBuilder().Build(Sample());

        // Artifacts fetched with their own short-lived tokens as bearer headers.
        Assert.Contains("Authorization: Bearer tok-agent", yaml);
        Assert.Contains("Authorization: Bearer tok-bundle", yaml);
        Assert.Contains("'https://portal.example/artifacts/forge-agent?sig=abc'", yaml);
        Assert.Contains("'https://portal.example/artifacts/bases.tar.gz?sig=def'", yaml);
        // The entrypoint shreds (or removes) the env file once loaded.
        Assert.Contains("shred -u \"$ENV_FILE\"", yaml);
    }

    [Fact]
    public void Output_Is_Deterministic_For_FixedInputs()
    {
        var a = new CloudInitBuilder().Build(Sample());
        var b = new CloudInitBuilder().Build(Sample());
        Assert.Equal(a, b);
    }

    [Fact]
    public void Build_Rejects_Missing_Required_Inputs()
    {
        var builder = new CloudInitBuilder();
        Assert.Throws<ArgumentException>(() => builder.Build(Sample() with { AgentId = "" }));
        Assert.Throws<ArgumentException>(() => builder.Build(Sample() with { HmacSecretBase64 = "" }));
    }
}
