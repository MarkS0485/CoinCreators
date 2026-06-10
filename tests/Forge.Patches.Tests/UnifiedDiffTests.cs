using Forge.Patches;
using Xunit;

namespace Forge.Patches.Tests;

public sealed class UnifiedDiffTests
{
    [Fact]
    public void IdenticalText_ProducesNoDiff()
    {
        Assert.Null(UnifiedDiff.Generate("a.txt", "a.txt", "x\ny\nz\n", "x\ny\nz\n"));
    }

    [Fact]
    public void Modification_RoundTripsThroughApplier()
    {
        const string baseText = "alpha\nbeta\ngamma\ndelta\nepsilon\n";
        const string coinText = "alpha\nBETA\ngamma\ndelta\nepsilon\n";

        string? block = UnifiedDiff.Generate("src/x.txt", "src/x.txt", baseText, coinText);
        Assert.NotNull(block);
        Assert.Contains("@@", block, System.StringComparison.Ordinal);
        Assert.Contains("-beta", block, System.StringComparison.Ordinal);
        Assert.Contains("+BETA", block, System.StringComparison.Ordinal);

        // Apply the block onto a fresh copy of the base and confirm it reproduces the coin text.
        using var t = new TempTree();
        t.Write("src/x.txt", baseText);
        ApplyResult r = PatchApplier.Apply(block!, t.Root);
        Assert.True(r.Success);
        Assert.Equal(coinText, t.Read("src/x.txt"));
    }

    [Fact]
    public void NoTrailingNewline_IsPreservedAcrossRoundTrip()
    {
        const string baseText = "one\ntwo\nthree";   // no final newline
        const string coinText = "one\nTWO\nthree";   // no final newline
        string? block = UnifiedDiff.Generate("f", "f", baseText, coinText);
        Assert.NotNull(block);
        Assert.Contains("No newline at end of file", block, System.StringComparison.Ordinal);

        using var t = new TempTree();
        t.Write("f", baseText);
        Assert.True(PatchApplier.Apply(block!, t.Root).Success);
        Assert.Equal(coinText, t.Read("f"));
    }
}
