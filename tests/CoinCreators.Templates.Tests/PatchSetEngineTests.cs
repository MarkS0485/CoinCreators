using CoinCreators.Templates;
using Xunit;

namespace CoinCreators.Templates.Tests;

public sealed class PatchSetEngineTests
{
    private const string TwoRegions =
        "class CMainParams {\n    int foo = 1;\n    hrp = \"bc\";\n};\n" +
        "class CTestNetParams {\n    int foo = 1;\n    hrp = \"tb\";\n};\n";

    [Fact]
    public void global_once_replaces_a_unique_anchor()
    {
        string result = PatchSetEngine.ReplaceGlobalOnce("a X b", "X", "Y");
        Assert.Equal("a Y b", result);
    }

    [Fact]
    public void global_once_throws_when_anchor_missing()
    {
        Assert.Throws<PatchAnchorException>(() => PatchSetEngine.ReplaceGlobalOnce("a b", "X", "Y"));
    }

    [Fact]
    public void global_once_throws_when_anchor_ambiguous()
    {
        Assert.Throws<PatchAnchorException>(() => PatchSetEngine.ReplaceGlobalOnce("X X", "X", "Y"));
    }

    [Fact]
    public void region_scope_keeps_edit_out_of_the_next_class()
    {
        string result = PatchSetEngine.ReplaceInRegion(TwoRegions, "class CMainParams", "int foo = 1;", "int foo = 2;");

        // CMainParams changed; CTestNetParams left intact even though it has the same line.
        Assert.Contains("class CMainParams {\n    int foo = 2;", result, StringComparison.Ordinal);
        Assert.Contains("class CTestNetParams {\n    int foo = 1;", result, StringComparison.Ordinal);
    }

    [Fact]
    public void region_scope_throws_when_anchor_absent_in_region()
    {
        // "tb" exists only in the testnet region, so scoping to CMainParams must fail loud.
        Assert.Throws<PatchAnchorException>(() =>
            PatchSetEngine.ReplaceInRegion(TwoRegions, "class CMainParams", "hrp = \"tb\";", "hrp = \"x\";"));
    }

    [Fact]
    public void region_regex_replaces_once_in_region()
    {
        string result = PatchSetEngine.ReplaceInRegionRegex(
            TwoRegions, "class CTestNetParams", "int foo = \\d+;", "int foo = 9;");

        Assert.Contains("class CTestNetParams {\n    int foo = 9;", result, StringComparison.Ordinal);
        Assert.Contains("class CMainParams {\n    int foo = 1;", result, StringComparison.Ordinal);
    }
}
