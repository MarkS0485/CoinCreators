using Foundry.Core.Services.Build.Compile;

namespace Foundry.Core.Tests;

/// <summary>
/// <see cref="CompileOptions.EffectiveLanes"/>  -  the compile box POOL derivation used by the BuildWorker
/// to run one concurrent build lane per box. Verifies the legacy single-box default and the multi-box
/// inheritance/override rules (each lane inherits Enabled/Targets/Timeout and overrides Mode/Jobs/Ssh/image).
/// </summary>
public sealed class CompileOptionsLaneTests
{
    [Fact]
    public void NoBoxes_yields_a_single_lane_that_is_the_options_itself()
    {
        var opts = new CompileOptions { Enabled = true, Mode = "local", Jobs = 4 };

        var lanes = opts.EffectiveLanes();

        Assert.Single(lanes);
        Assert.Same(opts, lanes[0]);
    }

    [Fact]
    public void Boxes_yield_one_lane_each_inheriting_shared_settings()
    {
        var opts = new CompileOptions
        {
            Enabled = true,
            Jobs = 4,
            CommandTimeoutSeconds = 7200,
            Targets = new() { "linux", "windows" },
            AutotoolsDockerImage = "coin-build:focal2",
            Boxes =
            {
                new CompileBox { Name = "norway", Mode = "local", Jobs = 4 },
                new CompileBox
                {
                    Name = "canada",
                    Mode = "ssh",
                    Jobs = 24,
                    Ssh = new SshOptions { Host = "62.169.159.168", User = "ubuntu" },
                },
            },
        };

        var lanes = opts.EffectiveLanes();

        Assert.Equal(2, lanes.Count);

        // Lane 0  -  local Norway, inherits the shared image/targets/timeout/enabled.
        Assert.True(lanes[0].IsLocal);
        Assert.Equal(4, lanes[0].Jobs);
        Assert.True(lanes[0].Enabled);
        Assert.Equal("coin-build:focal2", lanes[0].AutotoolsDockerImage);
        Assert.Equal(7200, lanes[0].CommandTimeoutSeconds);
        Assert.Equal(new[] { "linux", "windows" }, lanes[0].Targets);

        // Lane 1  -  ssh Canada, overrides Jobs + Ssh, still inherits the shared image.
        Assert.True(lanes[1].IsSsh);
        Assert.Equal(24, lanes[1].Jobs);
        Assert.Equal("62.169.159.168", lanes[1].Ssh.Host);
        Assert.Equal("coin-build:focal2", lanes[1].AutotoolsDockerImage);
    }

    [Fact]
    public void Box_with_zero_jobs_inherits_top_level_jobs_and_empty_image_inherits_top_level()
    {
        var opts = new CompileOptions
        {
            Jobs = 8,
            AutotoolsDockerImage = "coin-build:focal2",
            Boxes = { new CompileBox { Name = "b", Mode = "local", Jobs = 0, AutotoolsDockerImage = null } },
        };

        var lane = Assert.Single(opts.EffectiveLanes());

        Assert.Equal(8, lane.Jobs);                              // 0 => inherit
        Assert.Equal("coin-build:focal2", lane.AutotoolsDockerImage); // null => inherit
    }
}
