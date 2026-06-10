using Foundry.Core.Models;
using Foundry.Core.Services.Pricing;

namespace Foundry.Core.Tests;

/// <summary>
/// Stage 3 pricing plumbing: the £10-per-unsafe-knob override line on <see cref="PricingService"/>.
/// Paid tiers are charged £10 × count; the free Demo tier is never charged.
/// </summary>
public class UnsafeOverridePricingTests
{
    private readonly PricingService _pricing = new();

    [Fact]
    public void UnsafeOverride_Constant_IsTenPounds()
    {
        Assert.Equal(10m, Pricing.UnsafeOverrideGbp);
    }

    [Fact]
    public void PaidTier_AddsTenPoundsPerUnsafeValue()
    {
        // Custom (paid) with 0 modifications but 3 unsafe values -> core tier + £30 override.
        var quote = _pricing.BuildQuote(ProductCode.Custom, modificationCount: 0, MaintenancePlan.None, unsafeValueCount: 3);

        var line = Assert.Single(quote.Lines, l => l.Description == "Unsafe value override (£10 each)");
        Assert.Equal(3, line.Qty);
        Assert.Equal(30m, line.LineGbp);
        Assert.Equal(10m, line.UnitGbp);
    }

    [Fact]
    public void DemoTier_NeverChargesUnsafeOverride()
    {
        var quote = _pricing.BuildQuote(ProductCode.Demo, modificationCount: 0, MaintenancePlan.None, unsafeValueCount: 4);

        Assert.DoesNotContain(quote.Lines, l => l.Description.StartsWith("Unsafe value override"));
        Assert.Equal(0m, quote.TotalGbp);
    }

    [Fact]
    public void NoUnsafeValues_AddsNoOverrideLine()
    {
        var quote = _pricing.BuildQuote(ProductCode.Custom, modificationCount: 1, MaintenancePlan.None, unsafeValueCount: 0);

        Assert.DoesNotContain(quote.Lines, l => l.Description.StartsWith("Unsafe value override"));
    }

    [Fact]
    public void DefaultUnsafeCount_IsZero_BackwardCompatible()
    {
        // Existing callers (no unsafeValueCount argument) must be unchanged.
        var quote = _pricing.BuildQuote(ProductCode.Custom, modificationCount: 2, MaintenancePlan.None);

        Assert.DoesNotContain(quote.Lines, l => l.Description.StartsWith("Unsafe value override"));
    }
}
