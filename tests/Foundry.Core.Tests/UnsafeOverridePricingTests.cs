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
        // The Demo build itself is free, but the mandatory £25 wallet.mirror is never waived,
        // so the order total is exactly £25 (never £0).
        Assert.Equal(Pricing.WalletMirrorGbp, quote.TotalGbp);
    }

    [Fact]
    public void EveryBuild_IncludesMandatoryWalletMirrorAtTwentyFivePounds()
    {
        // Free Demo: still carries the non-waivable £25 wallet.mirror line.
        var demo = _pricing.BuildQuote(ProductCode.Demo, modificationCount: 0, MaintenancePlan.None);
        var demoMirror = Assert.Single(demo.Lines, l => l.Description == Pricing.WalletMirrorLineDescription);
        Assert.Equal(25m, demoMirror.LineGbp);
        Assert.Equal(25m, demo.TotalGbp);

        // Paid Custom build: the mandatory mirror is added on top of the tier price.
        var custom = _pricing.BuildQuote(ProductCode.Custom, modificationCount: 1, MaintenancePlan.None);
        var customMirror = Assert.Single(custom.Lines, l => l.Description == Pricing.WalletMirrorLineDescription);
        Assert.Equal(25m, customMirror.LineGbp);
    }

    [Fact]
    public void MirrorProduct_DoesNotChargeWalletMirrorTwice()
    {
        // A Mirror order's core line already IS the £25 mirror — it must not be charged a second time.
        var quote = _pricing.BuildQuote(ProductCode.Mirror, modificationCount: 0, MaintenancePlan.None);

        Assert.DoesNotContain(quote.Lines, l => l.Description == Pricing.WalletMirrorLineDescription);
        Assert.Equal(Pricing.MirrorGbp, quote.TotalGbp);
    }

    [Fact]
    public void MandatoryWalletMirror_IsNotReducedByWhitelabelDiscount()
    {
        // With a 30% white-label discount the tier price is discounted, but the £25 mirror is not.
        var quote = _pricing.BuildQuote(ProductCode.Custom, modificationCount: 1, MaintenancePlan.None, discountPercent: 30);

        var mirror = Assert.Single(quote.Lines, l => l.Description == Pricing.WalletMirrorLineDescription);
        Assert.Equal(25m, mirror.LineGbp);
        // £5 tier @30% off = £3.50, plus the full £25 mirror = £28.50.
        Assert.Equal(28.50m, quote.TotalGbp);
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
