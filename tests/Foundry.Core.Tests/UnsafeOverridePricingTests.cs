using Foundry.Core.Models;
using Foundry.Core.Services.Pricing;

namespace Foundry.Core.Tests;

/// <summary>
/// The self-serve coin-build pricing model: Demo is free; a Base coin is GBP25 + GBP5 per modification group
/// (linear); the GBP10-per-unsafe-knob override applies on paid builds only. There is no "mandatory wallet
/// mirror" line  -  the GBP25 IS the base coin. Bespoke Custom builds (GBP1,000+) are priced via BuildCustomQuote.
/// </summary>
public class UnsafeOverridePricingTests
{
    private readonly PricingService _pricing = new();

    [Fact]
    public void UnsafeOverride_Constant_IsTenPounds() => Assert.Equal(10m, Pricing.UnsafeOverrideGbp);

    [Fact]
    public void Demo_IsFree_AndNeverChargesUnsafeOverride()
    {
        var quote = _pricing.BuildQuote(ProductCode.Demo, modificationCount: 0, MaintenancePlan.None, unsafeValueCount: 4);

        Assert.Equal(0m, quote.TotalGbp);
        Assert.DoesNotContain(quote.Lines, l => l.Description.StartsWith("Unsafe value override"));
    }

    [Theory]
    [InlineData(0, 25)]   // GBP25 base clone
    [InlineData(1, 30)]   // + GBP5
    [InlineData(3, 40)]   // + GBP15
    [InlineData(10, 75)]  // linear, unbounded
    public void BaseCoin_Is25PlusFivePerModificationGroup(int groups, decimal expected)
    {
        Assert.Equal(expected, _pricing.BuildQuote(ProductCode.Mirror, groups, MaintenancePlan.None).TotalGbp);
    }

    [Fact]
    public void BaseCoin_ModificationLine_IsFivePoundsEach()
    {
        var quote = _pricing.BuildQuote(ProductCode.Mirror, modificationCount: 3, MaintenancePlan.None);

        var mods = Assert.Single(quote.Lines, l => l.Description.StartsWith("Modifications"));
        Assert.Equal(3, mods.Qty);
        Assert.Equal(5m, mods.UnitGbp);
        Assert.Equal(15m, mods.LineGbp);
    }

    [Fact]
    public void PaidBuild_AddsTenPoundsPerUnsafeValue()
    {
        // Base coin (GBP25), 0 mods, 3 unsafe values -> GBP25 + GBP30 = GBP55.
        var quote = _pricing.BuildQuote(ProductCode.Mirror, modificationCount: 0, MaintenancePlan.None, unsafeValueCount: 3);

        var line = Assert.Single(quote.Lines, l => l.Description == "Unsafe value override (GBP10 each)");
        Assert.Equal(3, line.Qty);
        Assert.Equal(30m, line.LineGbp);
        Assert.Equal(55m, quote.TotalGbp);
    }

    [Fact]
    public void NoMandatoryWalletMirrorLine_OnAnyBuild()
    {
        var demo = _pricing.BuildQuote(ProductCode.Demo, 0, MaintenancePlan.None);
        var baseCoin = _pricing.BuildQuote(ProductCode.Mirror, 2, MaintenancePlan.None);

        Assert.DoesNotContain(demo.Lines, l => l.Description == Pricing.WalletMirrorLineDescription);
        Assert.DoesNotContain(baseCoin.Lines, l => l.Description == Pricing.WalletMirrorLineDescription);
    }

    [Fact]
    public void WhitelabelDiscount_AppliesToBaseCoin()
    {
        // GBP25 base + GBP5 mod = GBP30; 30% off = GBP21.
        var quote = _pricing.BuildQuote(ProductCode.Mirror, modificationCount: 1, MaintenancePlan.None, discountPercent: 30);

        Assert.Equal(21m, quote.TotalGbp);
    }

    [Fact]
    public void NoUnsafeValues_AddsNoOverrideLine()
    {
        var quote = _pricing.BuildQuote(ProductCode.Mirror, modificationCount: 1, MaintenancePlan.None, unsafeValueCount: 0);

        Assert.DoesNotContain(quote.Lines, l => l.Description.StartsWith("Unsafe value override"));
    }
}
