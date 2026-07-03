using Forge.Patches;
using Xunit;

namespace Forge.Patches.Tests;

public sealed class PatchApplierTests
{
    [Fact]
    public void AddedFile_IsCreatedByApply()
    {
        string block = UnifiedDiff.Generate(oldPath: null, newPath: "COIN.md", oldText: "", newText: "# MyCoin\nhello\n")!;
        using var t = new TempTree();
        ApplyResult r = PatchApplier.Apply(block, t.Root);
        Assert.True(r.Success);
        Assert.True(t.Exists("COIN.md"));
        Assert.Equal("# MyCoin\nhello\n", t.Read("COIN.md"));
    }

    [Fact]
    public void UpstreamDrift_AboveTheChange_StillApplies()
    {
        // Patch was generated against this base...
        const string oldBase = "h1\nh2\nTARGET\nt1\nt2\n";
        const string coin = "h1\nh2\nCHANGED\nt1\nt2\n";
        string block = UnifiedDiff.Generate("src/c.cpp", "src/c.cpp", oldBase, coin)!;

        // ...but upstream has since inserted two unrelated lines ABOVE the change.
        using var t = new TempTree();
        t.Write("src/c.cpp", "newA\nnewB\nh1\nh2\nTARGET\nt1\nt2\n");

        ApplyResult r = PatchApplier.Apply(block, t.Root);
        Assert.True(r.Success); // offset search relocates the hunk
        Assert.Equal("newA\nnewB\nh1\nh2\nCHANGED\nt1\nt2\n", t.Read("src/c.cpp"));
    }

    [Fact]
    public void MissingContext_IsRejected_NotForced()
    {
        const string oldBase = "a\nb\nTARGET\nc\nd\n";
        const string coin = "a\nb\nCHANGED\nc\nd\n";
        string block = UnifiedDiff.Generate("f", "f", oldBase, coin)!;

        using var t = new TempTree();
        // Upstream removed/rewrote the context entirely  -  the hunk can't be located.
        t.Write("f", "completely\ndifferent\nupstream\nfile\n");

        ApplyResult r = PatchApplier.Apply(block, t.Root, writeFiles: false);
        Assert.False(r.Success);
        Assert.Single(r.Rejected);
        Assert.Contains("upstream drift", r.Rejected[0].Reason, System.StringComparison.Ordinal);
    }

    [Fact]
    public void FullTree_RoundTrips()
    {
        using var baseTree = new TempTree();
        baseTree.Write("src/chainparams.cpp", "magic=OLD\nport=1\nreward=50\n");
        baseTree.Write("src/Makefile.am", "bin = bitcoind\n");

        using var coinTree = new TempTree();
        coinTree.Write("src/chainparams.cpp", "magic=NEW\nport=9999\nreward=50\n");
        coinTree.Write("src/Makefile.am", "bin = mooncoind\n");
        coinTree.Write("COIN.md", "# MoonCoin\n");          // added file

        string patch = TreePatchSet.CreateFullTree(baseTree.Root, coinTree.Root);
        Assert.NotEqual(0, patch.Length);

        // Apply the coin's patch onto a fresh copy of the base => reproduces the coin tree.
        using var fresh = new TempTree();
        fresh.Write("src/chainparams.cpp", "magic=OLD\nport=1\nreward=50\n");
        fresh.Write("src/Makefile.am", "bin = bitcoind\n");

        Assert.True(PatchApplier.Apply(patch, fresh.Root).Success);
        Assert.Equal(coinTree.Read("src/chainparams.cpp"), fresh.Read("src/chainparams.cpp"));
        Assert.Equal(coinTree.Read("src/Makefile.am"), fresh.Read("src/Makefile.am"));
        Assert.Equal("# MoonCoin\n", fresh.Read("COIN.md"));
    }
}
