using Foundry.Core.Services.Build.Cloud;

namespace Foundry.Core.Tests;

/// <summary>
/// The deterministic <see cref="CloudInitBuilder"/>. Verifies the rendered #cloud-config carries the secret
/// env line at 0600, builds the toolchain container and runs it with all GPUs, shreds the env file after
/// load, and is byte-stable for fixed inputs (a template, not a clock/random producer).
/// </summary>
public class CloudInitBuilderTests
{
    private static readonly IReadOnlyList<CloudInitBaseEntry> SampleBases = new[]
    {
        new CloudInitBaseEntry("Bitcoin", "https://github.com/bitcoin/bitcoin.git", "v29.1", "fd784f27", "Bitcoin"),
        // A commit-only base (no tag): the script must clone shallow and best-effort checkout the commit.
        new CloudInitBaseEntry("Verge", "https://github.com/vergecurrency/verge.git", null, "b6d20b42", "Verge"),
    };

    private static CloudInitInputs Sample() => new(
        AgentId: "forge-small-deadbeef",
        HmacSecretBase64: "c2VjcmV0LXNlY3JldC1zZWNyZXQtc2VjcmV0LTMyYg==",
        PortalWssUrl: "wss://portal.example/forge/agent",
        AgentArtifactUrl: "https://portal.example/artifacts/forge-agent?sig=abc",
        BaseBundleUrl: "https://portal.example/artifacts/bases.tar.gz?sig=def",
        AgentArtifactToken: "tok-agent",
        BaseBundleToken: "tok-bundle",
        Bases: SampleBases);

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
    public void CloneBases_Has_Bundle_FastPath_Then_PerBase_Clone_Fallback()
    {
        var yaml = new CloudInitBuilder().Build(Sample());

        // The boot script is written and run before the agent container starts.
        Assert.Contains("path: /opt/forge/clone-bases.sh", yaml);
        Assert.Contains("bash /opt/forge/clone-bases.sh", yaml);

        // Fast path: curl the signed bundle (with its bearer token) and extract it into FORGE_BASES.
        Assert.Contains("Authorization: Bearer tok-bundle", yaml);
        Assert.Contains("'https://portal.example/artifacts/bases.tar.gz?sig=def'", yaml);
        Assert.Contains("tar -xzf /opt/forge/bases.tar.gz -C \"$FORGE_BASES\"", yaml);

        // Fallback: a per-base shallow git clone for EVERY manifest base, at the right tag, into the right subdir.
        Assert.Contains("if [ \"$bundle_ok\" -ne 1 ]; then", yaml);
        Assert.Contains("git clone --depth 1 --branch 'v29.1' 'https://github.com/bitcoin/bitcoin.git' \"$FORGE_BASES\"/'Bitcoin'", yaml);
        // A commit-only base has no --branch (plain shallow clone) and a best-effort commit checkout.
        Assert.Contains("git clone --depth 1 'https://github.com/vergecurrency/verge.git' \"$FORGE_BASES\"/'Verge'", yaml);
        Assert.Contains("checkout 'b6d20b42'", yaml);
        Assert.Contains("checkout 'fd784f27'", yaml);
    }

    [Fact]
    public void CloneBases_Is_Idempotent_And_Continues_On_Failure()
    {
        var yaml = new CloudInitBuilder().Build(Sample());

        // Idempotent skip: an already-populated target dir is left untouched.
        Assert.Contains("is_populated", yaml);
        Assert.Contains("(already populated)", yaml);

        // Robustness: set -u, bounded retries, and a continue-past-failure path so one bad repo doesn't abort.
        Assert.Contains("set -u", yaml);
        Assert.Contains("for attempt in 1 2 3; do", yaml);
        Assert.Contains("after 3 attempts; continuing", yaml);

        // A completion marker is written.
        Assert.Contains("touch /var/forge/bases-ready", yaml);
    }

    [Fact]
    public void CloneBases_Renders_Without_Bases_As_BundleOnly()
    {
        var yaml = new CloudInitBuilder().Build(Sample() with { Bases = null });

        // The bundle fast-path is always present; with no manifest there are simply no per-base clones.
        Assert.Contains("tar -xzf /opt/forge/bases.tar.gz", yaml);
        Assert.DoesNotContain("git clone", yaml);
        Assert.Contains("touch /var/forge/bases-ready", yaml);
    }

    [Fact]
    public void Build_Rejects_Missing_Required_Inputs()
    {
        var builder = new CloudInitBuilder();
        Assert.Throws<ArgumentException>(() => builder.Build(Sample() with { AgentId = "" }));
        Assert.Throws<ArgumentException>(() => builder.Build(Sample() with { HmacSecretBase64 = "" }));
    }
}
