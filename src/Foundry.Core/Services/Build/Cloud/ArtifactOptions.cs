namespace Foundry.Core.Services.Build.Cloud;

/// <summary>
/// Bound from the <c>Artifacts</c> config section. Configures the build-farm artifact-serving endpoint
/// (<c>GET /forge/artifacts/{name}</c>) and the short-lived signed-URL minting a provisioned box uses to
/// fetch its self-contained agent + base bundle on first boot.
///
/// The signing key is NEVER stored in config: only the NAME of the environment variable that holds it
/// (<see cref="SigningKeyEnvVar"/>) is configured  -  the same out-of-band pattern as
/// <c>HyperstackOptions.ApiKeyEnvVar</c> / <c>GitHubOptions.TokenEnvVar</c>. The key is read at call time
/// and never logged. Independent of <c>Hyperstack:Enabled</c>: a booting box hits this endpoint regardless,
/// but it is useless without a valid signed token.
/// </summary>
public sealed class ArtifactOptions
{
    public const string SectionName = "Artifacts";

    /// <summary>
    /// Directory the artifacts are served from. A relative path is resolved against the content root.
    /// Default <c>App_Data/artifacts</c> (gitignored). The published <c>forge-agent</c> lives at
    /// <c>{Directory}/forge-agent/forge-agent</c>; base bundles at <c>{Directory}/base-bundle/&lt;id&gt;.tar.gz</c>.
    /// </summary>
    public string Directory { get; set; } = "App_Data/artifacts";

    /// <summary>
    /// Name of the environment variable holding the artifact-URL signing key (base64 or raw UTF-8, >= 32 bytes
    /// recommended). The key itself is NEVER stored in config, never on a command line, never logged. Read at
    /// call time. When unset, minting and validation both fail closed (no token can be issued or accepted).
    /// </summary>
    public string SigningKeyEnvVar { get; set; } = "FORGE_ARTIFACT_SIGNING_KEY";

    /// <summary>
    /// How long a minted artifact URL/token stays valid. Default 15 minutes  -  long enough for a box to boot
    /// and fetch, short enough that a leaked token expires quickly. Clamped to [1 min, 24 h] at mint time.
    /// </summary>
    public int TtlMinutes { get; set; } = 15;
}
