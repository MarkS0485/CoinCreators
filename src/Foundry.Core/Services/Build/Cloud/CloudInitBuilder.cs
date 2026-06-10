using System.Text;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// The cloud-init <c>#cloud-config</c> a freshly provisioned build box runs on first boot. Inputs for one
/// box: its agent id, per-box HMAC secret, the portal WSS endpoint, the short-lived signed artifact URLs +
/// token, and the on-box paths. The host image already carries the NVIDIA driver + CUDA + Docker, so the
/// box only has to: fetch the self-contained Forge.Agent + base-tree bundle from the portal's short-lived
/// signed URLs (each with its own bearer token), build the toolchain container from
/// the embedded Dockerfile, then run the agent with the secret loaded from a 0600 env file it shreds on
/// start. The artifact-serving endpoint and the agent publish are produced elsewhere (their URLs/token are
/// passed in here).
/// </summary>
public sealed class CloudInitBuilder
{
    /// <summary>Builds the <c>#cloud-config</c> YAML for one box. Deterministic: same inputs ⇒ same output.</summary>
    public string Build(CloudInitInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentException.ThrowIfNullOrWhiteSpace(inputs.AgentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(inputs.HmacSecretBase64);

        var basesDir = Default(inputs.BasesDir, "/var/forge/bases");
        var workDir = Default(inputs.WorkDir, "/var/forge/work");
        var imageTag = Default(inputs.DockerImageTag, "forge-agent:local");

        // The embedded Dockerfile: the host already has docker + the NVIDIA stack, so this only adds the
        // C++ build toolchain the coin daemons need, then copies in the fetched agent binary.
        var dockerfile = string.Join('\n',
            "FROM nvidia/cuda:12.8.0-devel-ubuntu24.04",
            "ENV DEBIAN_FRONTEND=noninteractive",
            "RUN apt-get update && apt-get install -y --no-install-recommends \\",
            "      git build-essential cmake pkg-config libssl-dev libboost-all-dev \\",
            "      libevent-dev libdb++-dev libsqlite3-dev curl ca-certificates \\",
            "    && rm -rf /var/lib/apt/lists/*",
            $"RUN mkdir -p {basesDir} {workDir} /opt/forge",
            "COPY forge-agent /usr/local/bin/forge-agent",
            "COPY entrypoint.sh /opt/forge/entrypoint.sh",
            "RUN chmod +x /usr/local/bin/forge-agent /opt/forge/entrypoint.sh",
            "ENTRYPOINT [\"/opt/forge/entrypoint.sh\"]");

        // The entrypoint sources then immediately shreds the env file so the secret never lingers on disk,
        // then exec's the agent (PID 1 inside the container).
        var entrypoint = string.Join('\n',
            "#!/usr/bin/env bash",
            "set -euo pipefail",
            "ENV_FILE=/opt/forge/agent.env",
            "if [ -f \"$ENV_FILE\" ]; then",
            "  set -a",
            "  # shellcheck disable=SC1090",
            "  . \"$ENV_FILE\"",
            "  set +a",
            "  shred -u \"$ENV_FILE\" 2>/dev/null || rm -f \"$ENV_FILE\"",
            "fi",
            "exec /usr/local/bin/forge-agent");

        // The agent env file: the per-box secret + identity + portal endpoint + on-box mount paths. Written
        // with permissions 0600 and shredded by the entrypoint once loaded.
        var agentEnv = string.Join('\n',
            $"FORGE_PORTAL_URL={ShellEnvValue(inputs.PortalWssUrl)}",
            $"FORGE_AGENT_SECRET={ShellEnvValue(inputs.HmacSecretBase64)}",
            $"FORGE_AGENT_ID={ShellEnvValue(inputs.AgentId)}",
            $"FORGE_BASES={ShellEnvValue(basesDir)}",
            $"FORGE_WORK={ShellEnvValue(workDir)}");

        // The runcmd steps: fetch artifacts with their short-lived bearer tokens, build the container, and run
        // it with all GPUs and the work/bases volumes mounted. Each token is bound to its own artifact name, so
        // the agent and the bundle each carry their own token.
        var fetchAgent = $"curl -fsSL -H {Sq("Authorization: Bearer " + inputs.AgentArtifactToken)} "
                         + $"-o /opt/forge/forge-agent {Sq(inputs.AgentArtifactUrl)}";
        var fetchBundle = $"curl -fsSL -H {Sq("Authorization: Bearer " + inputs.BaseBundleToken)} "
                          + $"-o /opt/forge/bases.tar.gz {Sq(inputs.BaseBundleUrl)}";

        var sb = new StringBuilder();
        sb.Append("#cloud-config\n");
        sb.Append("write_files:\n");
        AppendWriteFile(sb, "/opt/forge/Dockerfile", "0644", dockerfile);
        AppendWriteFile(sb, "/opt/forge/entrypoint.sh", "0755", entrypoint);
        AppendWriteFile(sb, "/opt/forge/agent.env", "0600", agentEnv);
        sb.Append("runcmd:\n");
        sb.Append($"  - mkdir -p /opt/forge {Sq(basesDir)} {Sq(workDir)}\n");
        sb.Append($"  - {fetchAgent}\n");
        sb.Append($"  - {fetchBundle}\n");
        sb.Append($"  - tar -xzf /opt/forge/bases.tar.gz -C {Sq(basesDir)}\n");
        sb.Append($"  - docker build -t {Sq(imageTag)} /opt/forge\n");
        sb.Append(
            $"  - docker run -d --restart=on-failure --gpus all --env-file /opt/forge/agent.env "
            + $"-v {Sq(basesDir)}:{Sq(basesDir)} -v {Sq(workDir)}:{Sq(workDir)} {Sq(imageTag)}\n");
        return sb.ToString();
    }

    private static string Default(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value;

    /// <summary>Emit one cloud-init <c>write_files</c> entry: literal block content at the given permissions.</summary>
    private static void AppendWriteFile(StringBuilder sb, string path, string permissions, string content)
    {
        sb.Append($"  - path: {path}\n");
        sb.Append($"    permissions: '{permissions}'\n");
        // A literal block scalar ('|') preserves the embedded newlines; indent every line by 6 spaces.
        sb.Append("    content: |\n");
        foreach (var line in content.Split('\n'))
        {
            sb.Append("      ");
            sb.Append(line);
            sb.Append('\n');
        }
    }

    /// <summary>Single-quote a value for safe use as a shell argument (POSIX: wrap in '…', escape embedded ').</summary>
    private static string Sq(string? value)
    {
        var v = value ?? string.Empty;
        return "'" + v.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }

    /// <summary>
    /// Quote a value for the RHS of an <c>env-file</c> line. docker's <c>--env-file</c> takes the value
    /// VERBATIM (no quote stripping, no expansion), so the safe form is the raw value with any newlines
    /// stripped — a secret/URL/path never legitimately contains one.
    /// </summary>
    private static string ShellEnvValue(string? value)
        => (value ?? string.Empty)
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal);
}

/// <summary>
/// The inputs for one box's cloud-init. The artifact URLs + token are short-lived, portal-signed values
/// supplied by the orchestrator (the endpoint that serves them is produced elsewhere). The secret is the
/// base64 of the per-box HMAC secret the portal minted and registered in <c>ICloudAgentSecretStore</c>.
/// </summary>
/// <param name="AgentId">The agent id the box presents in its Forge Hello (also its VM/box name).</param>
/// <param name="HmacSecretBase64">Base64 of the per-box HMAC secret (≥ 32 bytes), goes only in user_data.</param>
/// <param name="PortalWssUrl">The portal's Forge agent WSS endpoint the box dials (<c>FORGE_PORTAL_URL</c>).</param>
/// <param name="AgentArtifactUrl">Short-lived signed URL for the self-contained Forge.Agent binary.</param>
/// <param name="BaseBundleUrl">Short-lived signed URL for the base-tree bundle tarball.</param>
/// <param name="AgentArtifactToken">Short-lived bearer token presented when fetching <see cref="AgentArtifactUrl"/>.</param>
/// <param name="BaseBundleToken">Short-lived bearer token presented when fetching <see cref="BaseBundleUrl"/>.</param>
/// <param name="BasesDir">On-box base-tree mount (default <c>/var/forge/bases</c>) — <c>FORGE_BASES</c>.</param>
/// <param name="WorkDir">On-box scratch/work mount (default <c>/var/forge/work</c>) — <c>FORGE_WORK</c>.</param>
/// <param name="DockerImageTag">Local tag for the built toolchain image (default <c>forge-agent:local</c>).</param>
public sealed record CloudInitInputs(
    string AgentId,
    string HmacSecretBase64,
    string PortalWssUrl,
    string AgentArtifactUrl,
    string BaseBundleUrl,
    string AgentArtifactToken,
    string BaseBundleToken,
    string BasesDir = "/var/forge/bases",
    string WorkDir = "/var/forge/work",
    string DockerImageTag = "forge-agent:local");
