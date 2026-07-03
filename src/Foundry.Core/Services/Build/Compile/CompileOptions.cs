namespace Foundry.Core.Services.Build.Compile;

/// <summary>
/// Bound from the <c>Compile</c> config section. Controls post-build wallet compilation: turn the
/// generated coin source into per-platform wallet downloads, either LOCALLY (run cmake/make on this
/// box when a toolchain is present) or over SSH to a dedicated build box (scp source out, run the
/// box-build recipe with <c>-j{Jobs}</c>, scp artifacts back).
///
/// DISABLED BY DEFAULT (<see cref="Enabled"/> = false). When disabled, or when the toolchain/box is
/// unavailable, the step performs a CLEAR-LOGGED no-op and NEVER fails the build. The SSH path is the
/// primary route (full Win/macOS cross-compile needs the box); local is best-effort (typically the
/// Linux daemon only).
/// </summary>
public sealed class CompileOptions
{
    public const string SectionName = "Compile";

    /// <summary>Master switch. Default <c>false</c>  -  the compile step no-ops until an operator turns it on.</summary>
    public bool Enabled { get; set; }

    /// <summary>"local" (cmake/make on this box) or "ssh" (offload to a build box). Default "ssh".</summary>
    public string Mode { get; set; } = "ssh";

    /// <summary>Parallel build jobs (<c>cmake --build -j{Jobs}</c> / box recipe). Mark runs <c>-j128</c> on the big box.</summary>
    public int Jobs { get; set; } = 4;

    /// <summary>
    /// Platforms to produce. Local mode realistically only yields the host (e.g. "linux"); Windows/
    /// macOS need the build box's cross-toolchains. Unknown/unsupported targets are skipped + logged.
    /// </summary>
    public List<string> Targets { get; set; } = new() { "linux", "windows", "macos" };

    /// <summary>How long each compile sub-process may run before being killed. Default 2h (genesis mining + full build).</summary>
    public int CommandTimeoutSeconds { get; set; } = 7200;

    /// <summary>
    /// Docker image used (local mode) to compile AUTOTOOLS coin sources that the host toolchain can't
    /// build (older Bitcoin forks needing boost1.71/bdb etc.). Empty disables the docker path (autotools
    /// coins are then skipped on the host). Default <c>coin-build:focal</c> (Ubuntu 20.04 + autotools
    /// toolchain). Modern cmake bases still build directly on the host.
    /// </summary>
    public string AutotoolsDockerImage { get; set; } = "coin-build:focal";

    /// <summary>SSH build-box connection + remote layout (used when <see cref="Mode"/> is "ssh").</summary>
    public SshOptions Ssh { get; set; } = new();

    /// <summary>
    /// Optional build-box POOL for parallel compilation across several machines. When non-empty, the
    /// BuildWorker runs one concurrent compile lane per box (e.g. box[0] = this host <c>local</c>,
    /// box[1] = a remote <c>ssh</c> box)  -  roughly Nx throughput on the compile bottleneck. When empty,
    /// behaviour is exactly as before: a single box derived from the top-level <see cref="Mode"/>/<see cref="Ssh"/>.
    /// Each box is provisioned identically (see <c>deploy/server-setup.sh</c>) so it runs the SAME recipes.
    /// </summary>
    public List<CompileBox> Boxes { get; set; } = new();

    public bool IsSsh => string.Equals(Mode, "ssh", StringComparison.OrdinalIgnoreCase);
    public bool IsLocal => string.Equals(Mode, "local", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The concrete set of build lanes for this cycle, as fully-resolved <see cref="CompileOptions"/>
    /// snapshots (one per lane). If <see cref="Boxes"/> is configured, each box becomes a snapshot that
    /// inherits the shared settings (Enabled/Targets/Timeout) and overrides Mode/Jobs/Ssh/image. Otherwise
    /// the single implicit lane is this options object itself (legacy single-box behaviour).
    /// </summary>
    public IReadOnlyList<CompileOptions> EffectiveLanes()
    {
        if (Boxes.Count == 0)
        {
            return new[] { this };
        }
        return Boxes.Select(b => new CompileOptions
        {
            Enabled = Enabled,
            Mode = b.Mode,
            Jobs = b.Jobs > 0 ? b.Jobs : Jobs,
            Targets = Targets,
            CommandTimeoutSeconds = CommandTimeoutSeconds,
            AutotoolsDockerImage = string.IsNullOrWhiteSpace(b.AutotoolsDockerImage) ? AutotoolsDockerImage : b.AutotoolsDockerImage,
            Ssh = b.Ssh ?? new SshOptions(),
        }).ToList();
    }
}

/// <summary>
/// One machine in the compile <see cref="CompileOptions.Boxes"/> pool. A box is either this host
/// (<c>Mode=local</c>) or a remote build box reached over SSH (<c>Mode=ssh</c>, fill <see cref="Ssh"/>).
/// </summary>
public sealed class CompileBox
{
    /// <summary>Display/label name (e.g. <c>norway-internal</c>, <c>canada</c>).</summary>
    public string Name { get; set; } = "box";

    /// <summary>"local" (build on this host) or "ssh" (offload to <see cref="Ssh"/>).</summary>
    public string Mode { get; set; } = "local";

    /// <summary>Parallel jobs for this box (sized to its cores). 0 => inherit the top-level Jobs.</summary>
    public int Jobs { get; set; }

    /// <summary>Autotools docker image on this box. Empty => inherit the top-level image.</summary>
    public string? AutotoolsDockerImage { get; set; }

    /// <summary>SSH connection (only used when <see cref="Mode"/> is "ssh").</summary>
    public SshOptions Ssh { get; set; } = new();
}

/// <summary>SSH/scp connection details + the remote build-box layout the box-build scripts expect.</summary>
public sealed class SshOptions
{
    /// <summary>Build-box hostname / IP. Empty disables the SSH path (graceful no-op).</summary>
    public string Host { get; set; } = string.Empty;

    /// <summary>SSH user (e.g. <c>ubuntu</c>).</summary>
    public string User { get; set; } = "ubuntu";

    /// <summary>SSH port. Default 22.</summary>
    public int Port { get; set; } = 22;

    /// <summary>Path to the private key used for <c>ssh -i</c>/<c>scp -i</c>. Empty falls back to the agent/default key.</summary>
    public string KeyPath { get; set; } = string.Empty;

    /// <summary>Remote working directory under which per-build source + output dirs are created (e.g. <c>/home/ubuntu/cc-web</c>).</summary>
    public string RemoteWorkDir { get; set; } = "/home/ubuntu/cc-web";

    /// <summary>
    /// Remote command that compiles the source at <c>$SRC</c> for one <c>$TARGET</c> and writes
    /// packaged artifacts to <c>$OUT</c>, honouring <c>$JOBS</c>. If set, this OVERRIDES the built-in
    /// local-Linux cmake recipe used over SSH  -  point it at the box-build script
    /// (see <c>D:\Claude\Forge\_scripts\box-build-*.sh</c>). The step exports SRC/OUT/TARGET/JOBS
    /// then runs this via <c>bash -lc</c>.
    /// </summary>
    public string? RemoteBuildCommand { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host);
}
