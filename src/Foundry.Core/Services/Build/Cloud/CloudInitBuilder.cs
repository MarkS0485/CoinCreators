using System.Text;

namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// One base repo the boot script clones onto the box when the bundle fast-path is unavailable: the upstream
/// repo + tag (+ optional commit) and the subdir under <c>FORGE_BASES</c> to clone into (matches the agent's
/// <c>BaseTreeResolver</c> layout). Mirrors <see cref="BaseRepoManifestEntry"/>; kept separate so the cloud
/// layer has no dependency on the build engine's manifest type.
/// </summary>
/// <param name="Name">The base name (for logging in the script).</param>
/// <param name="Repo">Upstream git repo URL (public  -  no credentials are ever baked in).</param>
/// <param name="Tag">Tag to shallow-clone, or null when pinned by commit only.</param>
/// <param name="Commit">Pinned commit (best-effort checkout), or null.</param>
/// <param name="TargetSubdir">Folder under <c>FORGE_BASES</c> to clone into.</param>
public sealed record CloudInitBaseEntry(string Name, string Repo, string? Tag, string? Commit, string TargetSubdir);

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
    /// <summary>Builds the <c>#cloud-config</c> YAML for one box. Deterministic: same inputs => same output.</summary>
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

        // clone-bases.sh: get ALL bases onto the box so it can build ANY order. FIRST try the signed
        // base-bundle fast-path (one tarball with every base in the right subdir); on any failure FALL BACK
        // to cloning each manifest base individually. Idempotent, retried, and continues past a bad repo so
        // one failure never aborts the rest. These are PUBLIC upstream repos  -  no credentials are baked in.
        var cloneBases = BuildCloneBasesScript(inputs, basesDir);

        var sb = new StringBuilder();
        sb.Append("#cloud-config\n");
        sb.Append("write_files:\n");
        AppendWriteFile(sb, "/opt/forge/Dockerfile", "0644", dockerfile);
        AppendWriteFile(sb, "/opt/forge/entrypoint.sh", "0755", entrypoint);
        AppendWriteFile(sb, "/opt/forge/agent.env", "0600", agentEnv);
        AppendWriteFile(sb, "/opt/forge/clone-bases.sh", "0755", cloneBases);
        sb.Append("runcmd:\n");
        sb.Append($"  - mkdir -p /opt/forge {Sq(basesDir)} {Sq(workDir)} /var/forge\n");
        sb.Append($"  - {fetchAgent}\n");
        // Populate ALL bases (bundle fast-path, else per-base clones) BEFORE the agent container starts, so
        // the agent finds every base under the bind-mounted FORGE_BASES regardless of which order triggered it.
        sb.Append("  - bash /opt/forge/clone-bases.sh\n");
        sb.Append($"  - docker build -t {Sq(imageTag)} /opt/forge\n");
        sb.Append(
            $"  - docker run -d --restart=on-failure --gpus all --env-file /opt/forge/agent.env "
            + $"-v {Sq(basesDir)}:{Sq(basesDir)} -v {Sq(workDir)}:{Sq(workDir)} {Sq(imageTag)}\n");
        return sb.ToString();
    }

    /// <summary>
    /// The on-box <c>clone-bases.sh</c>: a robust (<c>set -u</c>, retries, continue-on-error) bash script that
    /// fills <c>FORGE_BASES</c> with EVERY base. It first curls the signed base-bundle and extracts it; if that
    /// fails (missing / non-200 / bad tar) it falls back to a per-base shallow <c>git clone</c> at the pinned
    /// tag (best-effort <c>git checkout</c> of the commit), skipping any base whose target dir is already
    /// populated. A marker is written to <c>/var/forge/bases-ready</c> on completion.
    /// </summary>
    private static string BuildCloneBasesScript(CloudInitInputs inputs, string basesDir)
    {
        var bundleAuth = Sq("Authorization: Bearer " + inputs.BaseBundleToken);
        var bundleUrl = Sq(inputs.BaseBundleUrl);
        var basesQ = Sq(basesDir);

        var lines = new List<string>
        {
            "#!/usr/bin/env bash",
            // No 'set -e': we must CONTINUE past an individual base failure. 'set -u' catches unset-var bugs.
            "set -u",
            $"FORGE_BASES={basesQ}",
            "LOG=/var/forge/bases.log",
            "mkdir -p \"$FORGE_BASES\" /var/forge",
            "echo \"clone-bases starting $(date -u +%FT%TZ)\" | tee -a \"$LOG\"",
            "",
            "# A directory counts as populated if it exists and is non-empty.",
            "is_populated() { [ -d \"$1\" ] && [ -n \"$(ls -A \"$1\" 2>/dev/null)\" ]; }",
            "",
            "# --- Fast path: the signed base-bundle (all bases, correct subdir layout) ---",
            "bundle_ok=0",
            "for attempt in 1 2 3; do",
            $"  if curl -fsSL -H {bundleAuth} -o /opt/forge/bases.tar.gz {bundleUrl}; then",
            "    if tar -xzf /opt/forge/bases.tar.gz -C \"$FORGE_BASES\"; then",
            "      bundle_ok=1",
            "      echo \"base-bundle extracted (attempt $attempt)\" | tee -a \"$LOG\"",
            "      break",
            "    fi",
            "  fi",
            "  echo \"base-bundle attempt $attempt failed\" | tee -a \"$LOG\"",
            "  sleep 5",
            "done",
            "rm -f /opt/forge/bases.tar.gz 2>/dev/null || true",
            "",
            "# --- Fallback: clone each base individually (bundle missing or failed) ---",
            "if [ \"$bundle_ok\" -ne 1 ]; then",
            "  echo \"base-bundle unavailable; cloning bases individually\" | tee -a \"$LOG\"",
        };

        foreach (var b in inputs.Bases ?? [])
        {
            lines.AddRange(EmitCloneBase(b));
        }

        lines.AddRange(new[]
        {
            "fi",
            "",
            "echo \"clone-bases done $(date -u +%FT%TZ)\" | tee -a \"$LOG\"",
            "touch /var/forge/bases-ready",
        });

        return string.Join('\n', lines);
    }

    /// <summary>Emit the per-base clone block: idempotent skip, up to 3 clone retries, best-effort commit checkout, continue-on-failure.</summary>
    private static IEnumerable<string> EmitCloneBase(CloudInitBaseEntry b)
    {
        // Build the destination path safely: $FORGE_BASES stays shell-expandable, the subdir is single-quoted.
        var dest = "\"$FORGE_BASES\"/" + Sq(b.TargetSubdir);
        var repo = Sq(b.Repo);
        var name = Sq(b.Name);
        // git clone args: shallow, at the tag when present (else a plain shallow clone for commit-only pins).
        var cloneCmd = string.IsNullOrWhiteSpace(b.Tag)
            ? $"git clone --depth 1 {repo} {dest}"
            : $"git clone --depth 1 --branch {Sq(b.Tag)} {repo} {dest}";

        var block = new List<string>
        {
            $"  # base {b.Name}",
            $"  if is_populated {dest}; then",
            $"    echo \"skip {name} (already populated)\" | tee -a \"$LOG\"",
            "  else",
            "    cloned=0",
            "    for attempt in 1 2 3; do",
            $"      rm -rf {dest} 2>/dev/null || true",
            $"      if {cloneCmd}; then cloned=1; break; fi",
            $"      echo \"clone {name} attempt $attempt failed\" | tee -a \"$LOG\"",
            "      sleep 5",
            "    done",
            "    if [ \"$cloned\" -eq 1 ]; then",
        };

        if (!string.IsNullOrWhiteSpace(b.Commit))
        {
            block.Add($"      git -C {dest} checkout {Sq(b.Commit)} 2>/dev/null || echo \"commit pin for {name} not reachable in shallow clone (tag is sufficient)\" | tee -a \"$LOG\"");
        }

        block.AddRange(new[]
        {
            $"      echo \"cloned {name}\" | tee -a \"$LOG\"",
            "    else",
            $"      echo \"FAILED {name} after 3 attempts; continuing\" | tee -a \"$LOG\"",
            "    fi",
            "  fi",
        });

        return block;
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

    /// <summary>Single-quote a value for safe use as a shell argument (POSIX: wrap in '...', escape embedded ').</summary>
    private static string Sq(string? value)
    {
        var v = value ?? string.Empty;
        return "'" + v.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }

    /// <summary>
    /// Quote a value for the RHS of an <c>env-file</c> line. docker's <c>--env-file</c> takes the value
    /// VERBATIM (no quote stripping, no expansion), so the safe form is the raw value with any newlines
    /// stripped  -  a secret/URL/path never legitimately contains one.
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
/// <param name="HmacSecretBase64">Base64 of the per-box HMAC secret (>= 32 bytes), goes only in user_data.</param>
/// <param name="PortalWssUrl">The portal's Forge agent WSS endpoint the box dials (<c>FORGE_PORTAL_URL</c>).</param>
/// <param name="AgentArtifactUrl">Short-lived signed URL for the self-contained Forge.Agent binary.</param>
/// <param name="BaseBundleUrl">Short-lived signed URL for the base-tree bundle tarball.</param>
/// <param name="AgentArtifactToken">Short-lived bearer token presented when fetching <see cref="AgentArtifactUrl"/>.</param>
/// <param name="BaseBundleToken">Short-lived bearer token presented when fetching <see cref="BaseBundleUrl"/>.</param>
/// <param name="BasesDir">On-box base-tree mount (default <c>/var/forge/bases</c>)  -  <c>FORGE_BASES</c>.</param>
/// <param name="WorkDir">On-box scratch/work mount (default <c>/var/forge/work</c>)  -  <c>FORGE_WORK</c>.</param>
/// <param name="DockerImageTag">Local tag for the built toolchain image (default <c>forge-agent:local</c>).</param>
/// <param name="Bases">
/// The full base-repo manifest. Every provisioned box gets ALL bases so it can build any order, not just the
/// triggering one: the boot script first tries the signed base-bundle, then falls back to cloning each entry
/// here into its subdir under <c>FORGE_BASES</c>. Empty => no fallback clones (bundle-only).
/// </param>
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
    string DockerImageTag = "forge-agent:local",
    IReadOnlyList<CloudInitBaseEntry>? Bases = null);
