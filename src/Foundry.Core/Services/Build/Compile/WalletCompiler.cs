using System.Text;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Build.Compile;

/// <summary>One packaged wallet artifact produced for a platform.</summary>
/// <param name="Platform">Normalised platform key (<c>linux</c>/<c>windows</c>/<c>macos</c>).</param>
/// <param name="FileName">The packaged file name written into the artifact dir (e.g. <c>moond-linux-x64.tar.gz</c>).</param>
/// <param name="FullPath">Absolute path of the written package.</param>
/// <param name="SizeBytes">Package size.</param>
public readonly record struct CompiledArtifact(string Platform, string FileName, string FullPath, long SizeBytes);

/// <summary>
/// Compiles a generated coin source tree into per-platform wallet packages using CLI tools via
/// <see cref="ProcessRunner"/>  -  never NuGet build libraries. Two modes (see <see cref="CompileOptions"/>):
///
///  - <b>local</b>: run <c>cmake</c>/<c>make</c> on this box for the host platform only (best-effort  -
///    typically the Linux daemon, mirroring the box-build cmake recipe), then tar.gz the produced binaries.
///  - <b>ssh</b> (primary): <c>scp</c> the source to the build box, run the box-build recipe per target
///    with <c>-j{Jobs}</c>, then <c>scp</c> the packaged artifact back.
///
/// GRACEFUL DEGRADATION is the contract: missing toolchain, missing <c>ssh</c>/<c>scp</c>, an
/// unreachable box, or a failed target each yield a clear log line and are simply skipped  -  the method
/// returns whatever it managed to build (possibly nothing) and never throws for a build failure.
/// </summary>
public sealed class WalletCompiler(
    ProcessRunner runner,
    IOptionsMonitor<CompileOptions> options)
{
    /// <summary>
    /// Compile <paramref name="sourceDir"/> into per-platform packages written under
    /// <paramref name="artifactDir"/>, named <c>{binaryName}-{platform}-x64.{ext}</c>. Returns the
    /// packages produced (empty when disabled/unavailable). Never throws for a build failure.
    /// </summary>
    public Task<IReadOnlyList<CompiledArtifact>> CompileAsync(
        string sourceDir, string artifactDir, string binaryName, StringBuilder log, CancellationToken ct)
        => CompileAsync(options.CurrentValue, sourceDir, artifactDir, binaryName, log, ct);

    /// <summary>
    /// As <see cref="CompileAsync(string,string,string,StringBuilder,CancellationToken)"/> but with an
    /// EXPLICIT options snapshot  -  used by the parallel box-pool so each lane can target a different box
    /// (one <c>local</c>, one <c>ssh</c>) from the same shared config.
    /// </summary>
    public async Task<IReadOnlyList<CompiledArtifact>> CompileAsync(
        CompileOptions opts, string sourceDir, string artifactDir, string binaryName, StringBuilder log, CancellationToken ct)
    {
        if (!opts.Enabled)
        {
            log.AppendLine("Compile: disabled (Compile:Enabled=false)  -  skipping wallet compilation.");
            return [];
        }
        if (!Directory.Exists(sourceDir))
        {
            log.AppendLine($"Compile: source dir '{sourceDir}' is missing  -  cannot compile.");
            return [];
        }

        var targets = (opts.Targets ?? [])
            .Select(NormalisePlatform)
            .Where(p => p is not null)
            .Select(p => p!)
            .Distinct()
            .ToList();
        if (targets.Count == 0)
        {
            log.AppendLine("Compile: no valid targets configured  -  nothing to compile.");
            return [];
        }

        Directory.CreateDirectory(artifactDir);

        if (opts.IsSsh)
        {
            return await CompileViaSshAsync(sourceDir, artifactDir, binaryName, targets, opts, log, ct);
        }
        if (opts.IsLocal)
        {
            return await CompileLocallyAsync(sourceDir, artifactDir, binaryName, targets, opts, log, ct);
        }

        log.AppendLine($"Compile: unknown Mode '{opts.Mode}' (expected 'local' or 'ssh')  -  skipping.");
        return [];
    }

    // ---------------------------------------------------------------- local ----

    /// <summary>
    /// Best-effort local build of the HOST platform only, mirroring the box-build-linux cmake recipe:
    /// <c>cmake -B build -S . -DBUILD_GUI=OFF -DENABLE_WALLET=OFF -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF</c>
    /// then <c>cmake --build build -j{Jobs} --target {binaryName}d</c>, packaged as a tar.gz. Cross
    /// targets (Windows/macOS) need the box's toolchains, so they are skipped here with a clear note.
    /// </summary>
    private async Task<IReadOnlyList<CompiledArtifact>> CompileLocallyAsync(
        string sourceDir, string artifactDir, string binaryName, List<string> targets, CompileOptions opts,
        StringBuilder log, CancellationToken ct)
    {
        var host = HostPlatform();
        var produced = new List<CompiledArtifact>();

        // cmake must be present for the local path.
        var cmakeCheck = await runner.RunAsync("cmake", ["--version"], timeoutSeconds: 30, ct: ct);
        if (!cmakeCheck.Started)
        {
            log.AppendLine("Compile(local): 'cmake' not installed/on PATH  -  skipping local compilation (configure SSH mode for full builds).");
            return [];
        }

        var isCmake = File.Exists(Path.Combine(sourceDir, "CMakeLists.txt"));

        foreach (var target in targets)
        {
            CompiledArtifact? art = null;
            if (target == host)
            {
                // Native host build: modern cmake bases on the host, autotools bases in the focal container.
                art = isCmake
                    ? await CompileCmakeHostAsync(sourceDir, artifactDir, binaryName, target, opts, log, ct)
                    : await CompileAutotoolsInDockerAsync(sourceDir, artifactDir, binaryName, target, opts, log, ct);
            }
            else if (target == "windows" && host == "linux")
            {
                // Cross-compile for Windows via the Bitcoin depends system + mingw-w64.
                art = await CrossCompileWindowsAsync(sourceDir, artifactDir, binaryName, isCmake, opts, log, ct);
            }
            else
            {
                log.AppendLine($"Compile(local): target '{target}' needs the build box's cross-toolchain  -  skipped (host is '{host}').");
            }

            if (art is not null) produced.Add(art.Value);
        }

        return produced;
    }

    /// <summary>
    /// Native host build of a modern cmake base (daemon + cli + tx; GUI/wallet/tests/bench off), packaged
    /// as a tar.gz. Builds the DEFAULT targets (Forge keeps the upstream daemon target name). Null on failure.
    /// </summary>
    private async Task<CompiledArtifact?> CompileCmakeHostAsync(
        string sourceDir, string artifactDir, string binaryName, string target, CompileOptions opts,
        StringBuilder log, CancellationToken ct)
    {
        var buildDir = Path.Combine(sourceDir, "build");

        var configure = await runner.RunAsync("cmake",
            ["-B", buildDir, "-S", sourceDir,
             "-DBUILD_GUI=OFF", "-DENABLE_WALLET=OFF", "-DBUILD_TESTS=OFF", "-DBUILD_BENCH=OFF"],
            workingDir: sourceDir, timeoutSeconds: opts.CommandTimeoutSeconds, ct: ct);
        if (!configure.Success)
        {
            log.AppendLine($"Compile(local): cmake configure failed ({configure.Summary})  -  skipping '{target}'.");
            return null;
        }

        var build = await runner.RunAsync("cmake",
            ["--build", buildDir, "-j", opts.Jobs.ToString()],
            workingDir: sourceDir, timeoutSeconds: opts.CommandTimeoutSeconds, ct: ct);
        if (!build.Success)
        {
            log.AppendLine($"Compile(local): cmake build failed ({build.Summary})  -  skipping '{target}'.");
            return null;
        }

        var binDir = Path.Combine(buildDir, "bin");
        if (!Directory.Exists(binDir))
        {
            log.AppendLine($"Compile(local): expected bin dir '{binDir}' missing after build  -  skipping '{target}'.");
            return null;
        }

        var pkgName = PackageName(binaryName, target, isWindows: false);
        var pkgPath = Path.Combine(artifactDir, pkgName);
        if (File.Exists(pkgPath)) File.Delete(pkgPath);
        var tar = await runner.RunAsync("tar", ["-czf", pkgPath, "-C", binDir, "."],
            timeoutSeconds: opts.CommandTimeoutSeconds, ct: ct);
        if (!tar.Success || !File.Exists(pkgPath))
        {
            log.AppendLine($"Compile(local): packaging failed for '{target}' ({tar.Summary}).");
            return null;
        }

        var size = new FileInfo(pkgPath).Length;
        log.AppendLine($"Compile(local): built + packaged '{target}' -> {pkgName} ({size:N0} bytes).");
        return new CompiledArtifact(target, pkgName, pkgPath, size);
    }

    /// <summary>
    /// Cross-compile a Windows (x86_64) wallet from a Linux host using the Bitcoin <c>depends</c> system +
    /// mingw-w64 (matching box-build-windows). Builds depends for the mingw HOST (daemon-only: no Qt/QR/
    /// UPnP/NAT-PMP/ZMQ/USDT  -  long, cached under <c>depends/&lt;triplet&gt;</c>), then cross-builds either
    /// via the depends cmake toolchain (cmake bases) or the depends <c>config.site</c> (autotools bases),
    /// and zips the produced <c>.exe</c>s. Best-effort: null (clear log) when mingw/depends/build fail.
    /// </summary>
    private async Task<CompiledArtifact?> CrossCompileWindowsAsync(
        string sourceDir, string artifactDir, string binaryName, bool isCmake, CompileOptions opts,
        StringBuilder log, CancellationToken ct)
    {
        const string Triplet = "x86_64-w64-mingw32";

        if (!Directory.Exists(Path.Combine(sourceDir, "depends")))
        {
            log.AppendLine("Compile(local): windows  -  source has no depends/ dir; skipped.");
            return null;
        }

        var pkgName = PackageName(binaryName, "windows", isWindows: true);
        var pkgPath = Path.Combine(artifactDir, pkgName);
        if (File.Exists(pkgPath)) File.Delete(pkgPath);

        // depends (daemon-only) cross-build for the mingw HOST, shared by both routes.
        var dependsMake =
            $"make -C depends HOST={Triplet} NO_QT=1 NO_QR=1 NO_UPNP=1 NO_NATPMP=1 NO_ZMQ=1 NO_USDT=1 -j{opts.Jobs}";

        ProcessResult run;
        if (isCmake)
        {
            // Modern cmake base -> cross-compile on the HOST (its mingw GCC is new enough for modern code).
            var mingw = await runner.RunAsync($"{Triplet}-g++", ["--version"], timeoutSeconds: 30, ct: ct);
            if (!mingw.Started)
            {
                log.AppendLine($"Compile(local): windows  -  host mingw ({Triplet}-g++) not installed; skipped.");
                return null;
            }
            var recipe =
                $"set -e; cd '{sourceDir}'; {dependsMake}; " +
                $"cmake -B build-win -S . --toolchain \"$PWD/depends/{Triplet}/toolchain.cmake\" -DBUILD_GUI=OFF -DENABLE_WALLET=OFF -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF; " +
                $"cmake --build build-win -j{opts.Jobs}; " +
                "exes=$(ls build-win/bin/*.exe 2>/dev/null); [ -n \"$exes\" ] || { echo 'no .exe produced' 1>&2; exit 9; }; " +
                $"(cd build-win/bin && zip -j '{pkgPath}' *.exe)";
            log.AppendLine($"Compile(local): windows cross-compile (host mingw {Triplet})  -  depends + daemon (long stage)...");
            run = await runner.RunAsync("bash", ["-lc", recipe],
                workingDir: sourceDir, timeoutSeconds: opts.CommandTimeoutSeconds, ct: ct);
        }
        else
        {
            // Autotools base -> cross-compile INSIDE the docker image: its older mingw GCC is lenient
            // enough for old Bitcoin code that the modern host GCC rejects (e.g. missing transitive
            // includes for std::max). Uses the depends config.site, binaries land in src/.
            var image = opts.AutotoolsDockerImage;
            if (string.IsNullOrWhiteSpace(image))
            {
                log.AppendLine("Compile(local): windows autotools  -  no AutotoolsDockerImage configured; skipped.");
                return null;
            }
            var dockerCheck = await runner.RunAsync("docker", ["--version"], timeoutSeconds: 30, ct: ct);
            if (!dockerCheck.Started)
            {
                log.AppendLine("Compile(local): windows autotools needs docker, but 'docker' is not on PATH  -  skipped.");
                return null;
            }
            var recipe = AutotoolsWindowsBody(pkgName, opts.Jobs, Triplet, dependsMake);
            log.AppendLine($"Compile(local): windows cross-compile (docker {image}, mingw {Triplet})  -  depends + daemon (long stage)...");
            run = await runner.RunAsync("docker",
                ["run", "--rm", "--user", "1000:1000", "-e", "HOME=/tmp",
                 "-v", $"{sourceDir}:/src", "-v", $"{artifactDir}:/out", image, "bash", "-lc", recipe],
                timeoutSeconds: opts.CommandTimeoutSeconds, ct: ct);
        }

        if (!run.Success || !File.Exists(pkgPath))
        {
            log.AppendLine($"Compile(local): windows cross-compile failed ({run.Summary}): {Tail(run.StdErr)}");
            return null;
        }

        var size = new FileInfo(pkgPath).Length;
        log.AppendLine($"Compile(local): built + packaged 'windows' -> {pkgName} ({size:N0} bytes).");
        return new CompiledArtifact("windows", pkgName, pkgPath, size);
    }

    /// <summary>
    /// Compile an AUTOTOOLS coin source (older Bitcoin forks) inside the configured docker image
    /// (<see cref="CompileOptions.AutotoolsDockerImage"/>, default <c>coin-build:focal</c>), which carries
    /// the boost1.71/bdb-era toolchain the host lacks. Mirrors the proven box recipe
    /// (<c>autogen -> configure --without-gui --disable-wallet --disable-tests --disable-bench -> make</c>),
    /// then packages the daemon + cli + tx (which land in <c>src/</c>) as a tar.gz. Best-effort: returns
    /// null (with a clear log line) when docker/the image is unavailable or the build fails.
    /// </summary>
    private async Task<CompiledArtifact?> CompileAutotoolsInDockerAsync(
        string sourceDir, string artifactDir, string binaryName, string target, CompileOptions opts,
        StringBuilder log, CancellationToken ct)
    {
        var image = opts.AutotoolsDockerImage;
        if (string.IsNullOrWhiteSpace(image))
        {
            log.AppendLine("Compile(local): autotools coin but no AutotoolsDockerImage configured  -  skipped.");
            return null;
        }

        var dockerCheck = await runner.RunAsync("docker", ["--version"], timeoutSeconds: 30, ct: ct);
        if (!dockerCheck.Started)
        {
            log.AppendLine("Compile(local): autotools coin needs docker, but 'docker' is not on PATH  -  skipped.");
            return null;
        }

        var pkgName = PackageName(binaryName, target, isWindows: false);
        var pkgPath = Path.Combine(artifactDir, pkgName);
        if (File.Exists(pkgPath)) File.Delete(pkgPath); // idempotent replace

        // Daemon-name-agnostic autotools build inside the container (see AutotoolsLinuxBody).
        var recipe = AutotoolsLinuxBody(pkgName, opts.Jobs);

        log.AppendLine($"Compile(local): autotools coin -> building in {image} (-j{opts.Jobs})...");
        // Run as the host's ubuntu user (uid/gid 1000) with a writable HOME so build artifacts under the
        // mounted /src stay host-owned (not root)  -  otherwise the work dir can't be cleaned on the host.
        var run = await runner.RunAsync("docker",
            ["run", "--rm", "--user", "1000:1000", "-e", "HOME=/tmp",
             "-v", $"{sourceDir}:/src", "-v", $"{artifactDir}:/out", image, "bash", "-lc", recipe],
            timeoutSeconds: opts.CommandTimeoutSeconds, ct: ct);

        if (!run.Success || !File.Exists(pkgPath))
        {
            log.AppendLine($"Compile(local): docker autotools build failed for '{target}' ({run.Summary}): {Tail(run.StdErr)}");
            return null;
        }

        var size = new FileInfo(pkgPath).Length;
        log.AppendLine($"Compile(local): built + packaged '{target}' in {image} -> {pkgName} ({size:N0} bytes).");
        return new CompiledArtifact(target, pkgName, pkgPath, size);
    }

    // ------------------------------------------------------------------ ssh ----

    /// <summary>
    /// Offload compilation to the build box: tar the source, <c>scp</c> it up, run the configured
    /// remote build command (or a built-in cmake recipe) per target with <c>-j{Jobs}</c>, then
    /// <c>scp</c> the packaged artifact back into <paramref name="artifactDir"/>.
    /// </summary>
    private async Task<IReadOnlyList<CompiledArtifact>> CompileViaSshAsync(
        string sourceDir, string artifactDir, string binaryName, List<string> targets, CompileOptions opts,
        StringBuilder log, CancellationToken ct)
    {
        var ssh = opts.Ssh;
        if (!ssh.IsConfigured)
        {
            log.AppendLine("Compile(ssh): no build box Host configured  -  skipping (set Compile:Ssh:Host).");
            return [];
        }

        // ssh/scp must be present locally.
        var sshCheck = await runner.RunAsync("ssh", ["-V"], timeoutSeconds: 30, ct: ct);
        if (!sshCheck.Started)
        {
            log.AppendLine("Compile(ssh): 'ssh' not installed/on PATH  -  skipping SSH compilation.");
            return [];
        }

        var target0Tag = Guid.NewGuid().ToString("N")[..8];
        var remoteBase = $"{ssh.RemoteWorkDir.TrimEnd('/')}/{binaryName}-{target0Tag}";
        var remoteSrc = $"{remoteBase}/src";
        var remoteOut = $"{remoteBase}/out";

        // Detect the build system on the host (the whole tree is shipped up either way) so the remote
        // recipe matches: modern cmake bases vs older autotools forks.
        var isCmake = File.Exists(Path.Combine(sourceDir, "CMakeLists.txt"));

        var sshArgs = SshBaseArgs(ssh);
        var scpArgs = ScpBaseArgs(ssh);
        var remoteSpec = $"{ssh.User}@{ssh.Host}";

        // 1) Prepare the remote dirs.
        if (!await RunRemoteAsync(sshArgs, remoteSpec, $"mkdir -p '{remoteSrc}' '{remoteOut}'", opts, log, ct))
        {
            log.AppendLine("Compile(ssh): could not reach the build box / create remote dirs  -  skipping.");
            return [];
        }

        // 2) tar the source locally and scp it up (one round trip, robust to many small files).
        var localTar = Path.Combine(Path.GetTempPath(), $"cc-src-{target0Tag}.tar.gz");
        try
        {
            var tarUp = await runner.RunAsync("tar", ["-czf", localTar, "-C", sourceDir, "."],
                timeoutSeconds: opts.CommandTimeoutSeconds, ct: ct);
            if (!tarUp.Success || !File.Exists(localTar))
            {
                log.AppendLine($"Compile(ssh): could not tar the source ({tarUp.Summary})  -  skipping.");
                return [];
            }

            var remoteTar = $"{remoteBase}/src.tar.gz";
            var scpUp = await runner.RunAsync("scp",
                [.. scpArgs, localTar, $"{remoteSpec}:{remoteTar}"],
                timeoutSeconds: opts.CommandTimeoutSeconds, ct: ct);
            if (!scpUp.Success)
            {
                log.AppendLine($"Compile(ssh): scp source up failed ({scpUp.Summary}): {Tail(scpUp.StdErr)}  -  skipping.");
                return [];
            }

            // Unpack on the box.
            if (!await RunRemoteAsync(sshArgs, remoteSpec,
                    $"tar -xzf '{remoteTar}' -C '{remoteSrc}'", opts, log, ct))
            {
                log.AppendLine("Compile(ssh): could not unpack source on the build box  -  skipping.");
                return [];
            }

            // 3) Build each target, then scp the package back.
            var produced = new List<CompiledArtifact>();
            foreach (var target in targets)
            {
                var isWindows = target == "windows";
                var remoteScript = BuildRemoteScript(opts, binaryName, target, isCmake, remoteSrc, remoteOut);
                log.AppendLine($"Compile(ssh): building '{target}' ({(isCmake ? "cmake" : "autotools")}) on {ssh.Host} (-j{opts.Jobs})...");

                var built = await RunRemoteAsync(sshArgs, remoteSpec, remoteScript, opts, log, ct);
                if (!built)
                {
                    log.AppendLine($"Compile(ssh): remote build of '{target}' failed  -  skipping this platform.");
                    continue;
                }

                // The remote recipe writes exactly one package per target: $OUT/{binaryName}-{target}-x64.{ext}
                var pkgName = PackageName(binaryName, target, isWindows);
                var remotePkg = $"{remoteOut}/{pkgName}";
                var localPkg = Path.Combine(artifactDir, pkgName);
                if (File.Exists(localPkg)) File.Delete(localPkg); // idempotent replace

                var scpDown = await runner.RunAsync("scp",
                    [.. scpArgs, $"{remoteSpec}:{remotePkg}", localPkg],
                    timeoutSeconds: opts.CommandTimeoutSeconds, ct: ct);
                if (!scpDown.Success || !File.Exists(localPkg))
                {
                    log.AppendLine($"Compile(ssh): scp '{target}' artifact back failed ({scpDown.Summary}): {Tail(scpDown.StdErr)}");
                    continue;
                }

                var size = new FileInfo(localPkg).Length;
                log.AppendLine($"Compile(ssh): retrieved '{target}' -> {pkgName} ({size:N0} bytes).");
                produced.Add(new CompiledArtifact(target, pkgName, localPkg, size));
            }

            // 4) Best-effort remote cleanup (don't fail on this).
            await RunRemoteAsync(sshArgs, remoteSpec, $"rm -rf '{remoteBase}'", opts, log, ct);

            return produced;
        }
        finally
        {
            try { if (File.Exists(localTar)) File.Delete(localTar); } catch { /* best effort */ }
        }
    }

    /// <summary>
    /// The remote shell snippet that compiles one target on the build box and writes a single package to
    /// <c>{remoteOut}/{pkg}</c>. MIRRORS the local recipes (<see cref="CompileCmakeHostAsync"/>,
    /// <see cref="CompileAutotoolsInDockerAsync"/>, <see cref="CrossCompileWindowsAsync"/>)  -  the box is
    /// provisioned identically (<c>deploy/server-setup.sh</c>: host cmake/mingw + the <c>coin-build:focal2</c>
    /// autotools image), so the same four recipes apply. Recipes use ABSOLUTE paths and explicit binary
    /// names (no <c>$</c>-expansion, no loop vars) so the ssh->bash->docker->bash hops stay quoting-safe. An
    /// operator <see cref="SshOptions.RemoteBuildCommand"/> still overrides the LINUX route if set.
    /// </summary>
    private static string BuildRemoteScript(
        CompileOptions opts, string binaryName, string target, bool isCmake, string remoteSrc, string remoteOut)
    {
        const string Triplet = "x86_64-w64-mingw32";
        var isWindows = target == "windows";
        var pkg = PackageName(binaryName, target, isWindows);
        var outPkg = $"{remoteOut}/{pkg}";
        var jobs = opts.Jobs;
        var image = opts.AutotoolsDockerImage;
        // Build the FULL dependency set INCLUDING Qt (the GUI) + the wallet libs  -  we ship GUI wallets,
        // not a headless daemon (was NO_QT=1 daemon-only, ENABLE_WALLET=OFF). QR/UPnP/NAT-PMP/ZMQ/USDT
        // stay off to bound the (already long) Qt cross-build.
        var dependsMake =
            $"make -C depends HOST={Triplet} NO_QR=1 NO_UPNP=1 NO_NATPMP=1 NO_ZMQ=1 NO_USDT=1 -j{jobs}";

        if (!isWindows && !string.IsNullOrWhiteSpace(opts.Ssh.RemoteBuildCommand))
        {
            // Operator-supplied recipe (e.g. wraps a box-build script). It must write $OUT/$PKG.
            var exports =
                $"export SRC='{remoteSrc}'; export OUT='{remoteOut}'; export TARGET='{target}'; " +
                $"export JOBS='{jobs}'; export BINARY='{binaryName}'; export PKG='{pkg}'; ";
            return exports + opts.Ssh.RemoteBuildCommand;
        }

        // --- linux, modern cmake base: build self-contained via the depends system (so it brings its own
        //     Qt + wallet libs  -  no reliance on host Qt/lib versions), GUI + wallet ON, tar build/bin. ---
        if (target == "linux" && isCmake)
        {
            const string LinuxTriplet = "x86_64-pc-linux-gnu";
            var dependsLinux =
                $"make -C depends HOST={LinuxTriplet} NO_QR=1 NO_UPNP=1 NO_NATPMP=1 NO_ZMQ=1 NO_USDT=1 -j{jobs}";
            return
                $"set -e; cd '{remoteSrc}'; {dependsLinux}; " +
                $"cmake -B build -S . --toolchain '{remoteSrc}/depends/{LinuxTriplet}/toolchain.cmake' " +
                "-DBUILD_GUI=ON -DENABLE_WALLET=ON -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF; " +
                $"cmake --build build -j{jobs}; " +
                $"tar -czf '{outPkg}' -C build/bin .";
        }

        // --- linux, autotools fork: build inside the focal image (boost1.71/bdb/OpenSSL1.1). ---
        if (target == "linux")
        {
            // Daemon-name-agnostic body, SINGLE-quoted so its $(...)/"$d" reach the container's bash intact.
            return
                "set -e; docker run --rm --user 1000:1000 -e HOME=/tmp " +
                $"-v '{remoteSrc}':/src -v '{remoteOut}':/out {image} bash -lc '{AutotoolsLinuxBody(pkg, jobs)}'";
        }

        // --- windows, modern cmake base: depends (now incl. Qt + wallet) + mingw toolchain, zip the .exes
        //     (bitcoin-qt.exe, the daemon, cli + tx all land in build-win/bin and are zipped together). ---
        if (target == "windows" && isCmake)
        {
            return
                $"set -e; cd '{remoteSrc}'; {dependsMake}; " +
                $"cmake -B build-win -S . --toolchain '{remoteSrc}/depends/{Triplet}/toolchain.cmake' " +
                "-DBUILD_GUI=ON -DENABLE_WALLET=ON -DBUILD_TESTS=OFF -DBUILD_BENCH=OFF; " +
                $"cmake --build build-win -j{jobs}; " +
                $"(cd build-win/bin && zip -j '{outPkg}' *.exe)";
        }

        // --- windows, autotools fork: depends + mingw INSIDE the focal image (lenient GCC9). ---
        if (target == "windows")
        {
            return
                "set -e; docker run --rm --user 1000:1000 -e HOME=/tmp " +
                $"-v '{remoteSrc}':/src -v '{remoteOut}':/out {image} bash -lc '{AutotoolsWindowsBody(pkg, jobs, Triplet, dependsMake)}'";
        }

        return $"echo 'no recipe for {target}' 1>&2; exit 42";
    }

    private async Task<bool> RunRemoteAsync(
        IReadOnlyList<string> sshArgs, string remoteSpec, string remoteCommand, CompileOptions opts,
        StringBuilder log, CancellationToken ct)
    {
        // Pass the whole command as a SINGLE ssh argument. ssh joins all post-host argv with spaces into
        // one remote command string and runs it via the user's shell ($SHELL -c "<cmd>"), so the recipe's
        // own quoting is preserved. (Passing "bash","-lc",cmd as separate argv is WRONG: ssh concatenates
        // them, the remote shell re-splits, and `bash -lc` then takes only the first token as its script  -
        // e.g. `mkdir -p '/a' '/b'` degrades to `mkdir` -> "missing operand".) docker/cmake/make/mingw all
        // live in /usr/bin (on the default non-login PATH), so a login shell is not required.
        var args = new List<string>(sshArgs) { remoteSpec, remoteCommand };
        var r = await runner.RunAsync("ssh", args, timeoutSeconds: opts.CommandTimeoutSeconds, ct: ct);
        if (!r.Started)
        {
            log.AppendLine("Compile(ssh): 'ssh' could not be launched.");
            return false;
        }
        if (!r.Success)
        {
            log.AppendLine($"Compile(ssh): remote command failed ({r.Summary}): {Tail(r.StdErr)}");
        }
        return r.Success;
    }

    private static List<string> SshBaseArgs(SshOptions ssh)
    {
        var args = new List<string>
        {
            "-o", "BatchMode=yes",
            "-o", "StrictHostKeyChecking=accept-new",
            "-p", ssh.Port.ToString(),
        };
        if (!string.IsNullOrWhiteSpace(ssh.KeyPath))
        {
            args.Add("-i");
            args.Add(ssh.KeyPath);
        }
        return args;
    }

    private static List<string> ScpBaseArgs(SshOptions ssh)
    {
        // scp uses -P (capital) for the port, unlike ssh's -p.
        var args = new List<string>
        {
            "-o", "BatchMode=yes",
            "-o", "StrictHostKeyChecking=accept-new",
            "-P", ssh.Port.ToString(),
        };
        if (!string.IsNullOrWhiteSpace(ssh.KeyPath))
        {
            args.Add("-i");
            args.Add(ssh.KeyPath);
        }
        return args;
    }

    /// <summary>Package file name: <c>{binary}-{platform}-x64.{ext}</c> (.zip for Windows, .tar.gz otherwise).</summary>
    internal static string PackageName(string binaryName, string platform, bool isWindows)
        => $"{binaryName}-{platform}-x64.{(isWindows ? "zip" : "tar.gz")}";

    // ---- shared autotools recipe bodies (run inside the focal image; cwd=/src; write /out/{pkg}) ----
    //
    // DAEMON-NAME-AGNOSTIC. Forge keeps each base's UPSTREAM binary name (litecoind/monacoind/...), so we must
    // NOT hard-code `src/{coin}d`. Instead build the default `all` target with `make -k` (keep going past
    // per-fork test_util/bench helpers that compile even under --disable-tests and carry compile errors we
    // don't ship), then DISCOVER the actual daemon/cli/tx in src/ by suffix and package those.
    //
    // QUOTING CONTRACT: these bodies use ONLY double quotes (never single quotes). The local path passes the
    // body as a standalone argv element to `docker ... bash -lc <body>` (quotes are literal). The ssh path
    // wraps the body in SINGLE quotes  -  `bash -lc '<body>'`  -  so the remote login shell forwards it verbatim
    // to the container's bash (its `$(...)`/`"$d"` are interpreted in the container, not the remote shell).

    /// <summary>Linux autotools build -> daemon/cli/tx discovered by suffix, packaged as <c>/out/{pkg}</c> (tar.gz).</summary>
    private static string AutotoolsLinuxBody(string pkg, int jobs) =>
        // distclean first: cheap hygiene in case the work tree carries any prior build state.
        // CRITICAL: the daemon/cli/tx discovery below excludes test/bench/fuzz UTILITIES by their real
        // `test_`/`bench_`/`fuzz_` PREFIX  -  NOT the substring "test", which would wrongly drop a coin whose
        // own name contains "test" (e.g. binary `testcoin00002d`) and report "no daemon binary produced".
        "set -e; cd /src; make distclean 2>/dev/null || true; if [ -f autogen.sh ]; then ./autogen.sh; fi; " +
        "./configure --without-gui --disable-wallet --disable-tests --disable-bench; " +
        $"make -k -j{jobs} || true; " +
        "d=$(find src -maxdepth 1 -type f -perm -u+x -name \"*d\" ! -name \"*.*\" ! -name \"test_*\" ! -name \"bench_*\" ! -name \"fuzz_*\" | head -1); " +
        // Race/OOM guard: if the parallel build didn't yield a daemon, finish SINGLE-THREADED (reuses the
        // already-built objects, lower memory, no -j ordering races), then re-discover. Cheap on success.
        "[ -n \"$d\" ] || { make -k -j1 || true; d=$(find src -maxdepth 1 -type f -perm -u+x -name \"*d\" ! -name \"*.*\" ! -name \"test_*\" ! -name \"bench_*\" ! -name \"fuzz_*\" | head -1); }; " +
        "rm -rf /out/_pkg; mkdir -p /out/_pkg; " +
        "[ -n \"$d\" ] && cp \"$d\" /out/_pkg/ || true; " +
        "c=$(find src -maxdepth 1 -type f -perm -u+x -name \"*-cli\" ! -name \"test_*\" | head -1); [ -n \"$c\" ] && cp \"$c\" /out/_pkg/ || true; " +
        "t=$(find src -maxdepth 1 -type f -perm -u+x -name \"*-tx\" ! -name \"test_*\" | head -1); [ -n \"$t\" ] && cp \"$t\" /out/_pkg/ || true; " +
        "ls /out/_pkg/*d >/dev/null 2>&1 || { echo \"no daemon binary produced\" 1>&2; exit 7; }; " +
        $"tar -czf /out/{pkg} -C /out/_pkg .; rm -rf /out/_pkg";

    /// <summary>Windows autotools cross-build (depends + mingw) -> daemon/cli/tx .exes zipped as <c>/out/{pkg}</c>.</summary>
    private static string AutotoolsWindowsBody(string pkg, int jobs, string triplet, string dependsMake) =>
        // distclean first wipes any prior native (linux) pass in the same tree before the mingw cross-build.
        // Same discovery caveat as the linux body: exclude test/bench by PREFIX, never the substring "test".
        $"set -e; cd /src; make distclean 2>/dev/null || true; {dependsMake}; if [ -f autogen.sh ]; then ./autogen.sh; fi; " +
        $"CONFIG_SITE=/src/depends/{triplet}/share/config.site ./configure --prefix=/ --without-gui --disable-wallet --disable-tests --disable-bench; " +
        $"make -k -j{jobs} || true; " +
        "d=$(find src -maxdepth 1 -type f -name \"*d.exe\" ! -name \"test_*\" ! -name \"bench_*\" ! -name \"fuzz_*\" | head -1); " +
        // Race/OOM guard: single-threaded finish if the parallel cross-build didn't link the daemon exe.
        "[ -n \"$d\" ] || { make -k -j1 || true; d=$(find src -maxdepth 1 -type f -name \"*d.exe\" ! -name \"test_*\" ! -name \"bench_*\" ! -name \"fuzz_*\" | head -1); }; " +
        "rm -rf /out/_pkg; mkdir -p /out/_pkg; " +
        "[ -n \"$d\" ] && cp \"$d\" /out/_pkg/ || true; " +
        "c=$(find src -maxdepth 1 -type f -name \"*-cli.exe\" | head -1); [ -n \"$c\" ] && cp \"$c\" /out/_pkg/ || true; " +
        "t=$(find src -maxdepth 1 -type f -name \"*-tx.exe\" | head -1); [ -n \"$t\" ] && cp \"$t\" /out/_pkg/ || true; " +
        "ls /out/_pkg/*d.exe >/dev/null 2>&1 || { echo \"no daemon exe produced\" 1>&2; exit 9; }; " +
        $"(cd /out/_pkg && zip -j /out/{pkg} *.exe); rm -rf /out/_pkg";

    private static string? NormalisePlatform(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return raw.Trim().ToLowerInvariant() switch
        {
            "linux" or "lin" => "linux",
            "windows" or "win" or "win64" => "windows",
            "macos" or "mac" or "osx" or "darwin" => "macos",
            _ => null,
        };
    }

    private static string HostPlatform()
    {
        if (OperatingSystem.IsWindows()) return "windows";
        if (OperatingSystem.IsMacOS()) return "macos";
        return "linux";
    }

    private static string Tail(string s, int max = 400)
    {
        s = s.Trim();
        return s.Length <= max ? s : "..." + s[^max..];
    }
}
