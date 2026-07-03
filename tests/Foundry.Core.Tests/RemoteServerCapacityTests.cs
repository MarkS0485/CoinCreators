using Foundry.Core.Models.Build;
using Xunit;

namespace Foundry.Core.Tests;

/// <summary>
/// The remote build-capacity sizing policy: a Remote box runs <c>floor(min(cores/CoresPerSlot,
/// ram/RamGbPerSlot))</c> concurrent builds (default 8c/8GB per slot  -  a soft target that creates a
/// little contention for throughput), while the in-process Internal box is always exactly 1. These guard
/// the regression where a box reported 0 capacity (cores/RAM never advertised) and so ran nothing.
/// </summary>
public class RemoteServerCapacityTests
{
    private static RemoteServer Remote(int cores, int ramGb) =>
        new() { Kind = RemoteServerKind.Remote, Cores = cores, RamGb = ramGb };

    [Theory]
    [InlineData(24, 58, 3)]   // the target box: floor(min(24/8, 58/8)) = min(3, 7) = 3
    [InlineData(28, 58, 3)]   // a 28-core box still sizes to 3 (RAM is the binder at 7, cores at 3)
    [InlineData(8, 8, 1)]     // exactly one slot
    [InlineData(6, 16, 0)]    // too few cores for a slot  -  intentionally 0 (Internal box still covers it)
    [InlineData(16, 4, 0)]    // too little RAM for a slot  -  intentionally 0
    [InlineData(0, 0, 0)]     // unreported hardware -> 0 (the bug this whole change fixes at the source)
    public void Default_policy_sizes_8c_8gb_per_slot(int cores, int ramGb, int expected)
    {
        var s = Remote(cores, ramGb);

        Assert.Equal(expected, RemoteServer.CapacityFor(s, RemoteServer.DefaultCoresPerSlot, RemoteServer.DefaultRamGbPerSlot));
        // The display/telemetry computed property uses the same default policy.
        Assert.Equal(expected, s.Capacity);
    }

    [Fact]
    public void Internal_box_is_always_capacity_1_regardless_of_hardware()
    {
        var internalBox = new RemoteServer { Kind = RemoteServerKind.Internal, Cores = 0, RamGb = 0 };

        Assert.Equal(1, RemoteServer.CapacityFor(internalBox, 8, 8));
        Assert.Equal(1, internalBox.Capacity);
    }

    [Fact]
    public void Configured_per_slot_values_retune_concurrency()
    {
        var s = Remote(cores: 24, ramGb: 58);

        // Lowering CoresPerSlot to 4 yields min(24/4, 58/4) = min(6, 14) = 6  -  more contention.
        Assert.Equal(6, RemoteServer.CapacityFor(s, coresPerSlot: 4, ramGbPerSlot: 4));
        // Raising it to 16 is more conservative: min(24/16, 58/16) = min(1, 3) = 1.
        Assert.Equal(1, RemoteServer.CapacityFor(s, coresPerSlot: 16, ramGbPerSlot: 16));
    }

    [Fact]
    public void Non_positive_per_slot_values_are_floored_to_one_and_never_divide_by_zero()
    {
        var s = Remote(cores: 24, ramGb: 58);

        // Guard: a misconfigured 0/0 must not throw; it is treated as 1 core + 1 GB per slot.
        Assert.Equal(24, RemoteServer.CapacityFor(s, coresPerSlot: 0, ramGbPerSlot: 0));
    }

    [Fact]
    public void FreeSlots_never_goes_negative()
    {
        var s = Remote(cores: 8, ramGb: 8);   // capacity 1
        s.InFlight = 5;                         // drifted over capacity

        Assert.Equal(0, s.FreeSlots);
    }
}
