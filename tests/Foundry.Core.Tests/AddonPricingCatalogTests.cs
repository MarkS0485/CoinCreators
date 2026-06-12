using Foundry.Core.Models;
using Foundry.Core.Models.Tech;

namespace Foundry.Core.Tests;

/// <summary>
/// Guards the single-source-of-truth contract between pricing and the technology catalog:
/// every sellable <see cref="Pricing.AddonProducts"/> entry must name a real
/// <see cref="TechCatalog"/> item, so the "for sale" view and the catalog can never drift.
/// </summary>
public class AddonPricingCatalogTests
{
    [Fact]
    public void EveryAddonProduct_ResolvesToACatalogItem()
    {
        foreach (var product in Pricing.AddonProducts)
        {
            var item = TechCatalog.All.FirstOrDefault(t => t.Name == product.Name);
            Assert.True(item is not null,
                $"AddonProduct '{product.Name}' has no matching TechCatalog item Name.");
        }
    }

    [Fact]
    public void EveryAddonProduct_IsAJackSuiteItem()
    {
        // The sellable services all belong to the JACK suite group.
        foreach (var product in Pricing.AddonProducts)
        {
            var item = TechCatalog.All.Single(t => t.Name == product.Name);
            Assert.Equal(TechCatalog.GroupJack, item.Group);
        }
    }

    [Fact]
    public void Infrastructure_IsNotSoldStandalone()
    {
        // JACK.Core, JACK.RPCOnly and JACK.Encryption are foundational, not sellable add-ons.
        var names = Pricing.AddonProducts.Select(p => p.Name).ToHashSet();
        Assert.DoesNotContain("JACK.Core", names);
        Assert.DoesNotContain("JACK.RPCOnly", names);
        Assert.DoesNotContain("JACK.Encryption", names);
    }

    [Fact]
    public void EverySellablePlatform_UsesTheTwoPriceSetupModel()
    {
        // Every JACK platform now carries a no-updates / with-updates pair (no per-unit model),
        // both strictly positive — no platform is priced per node or per share any more.
        foreach (var product in Pricing.AddonProducts)
        {
            Assert.True(product.NoUpdatesGbp > 0m, $"{product.Name} should have a positive no-updates price.");
            Assert.True(product.WithUpdatesGbp > product.NoUpdatesGbp,
                $"{product.Name} with-updates price should exceed its no-updates price.");
        }
    }

    [Fact]
    public void StandaloneBasePrices_MatchTheAgreedFigures()
    {
        var expected = new (string Name, decimal NoUpdates, decimal WithUpdates)[]
        {
            ("JACK.WebWallet", 150m, 250m),
            ("JACK.PolyMarket", 500m, 1_250m),
            ("JACK.Exchange", 750m, 1_750m),
            ("JACK.MasternodeHost", 750m, 1_750m),
            ("JACK.MasternodeShares", 650m, 1_500m),
        };

        foreach (var (name, noUpdates, withUpdates) in expected)
        {
            var product = Pricing.AddonProducts.Single(p => p.Name == name);
            Assert.Equal(noUpdates, product.NoUpdatesGbp);
            Assert.Equal(withUpdates, product.WithUpdatesGbp);
        }
    }

    [Fact]
    public void CoinDiscount_IsTwentyFivePercent()
    {
        Assert.Equal(0.25m, Pricing.CoinDiscount);
    }

    [Fact]
    public void WithCoinGbp_Applies25PercentOff()
    {
        // The single source of the "buy a coin, save 25%" computation.
        Assert.Equal(75m, Pricing.WithCoinGbp(100m));
        Assert.Equal(112.50m, Pricing.WithCoinGbp(150m));
    }

    [Fact]
    public void WithCoinDisplays_AreComputedThroughTheDiscountHelper()
    {
        foreach (var product in Pricing.AddonProducts)
        {
            Assert.Equal(Pricing.WithCoinGbp(product.NoUpdatesGbp), product.WithCoinNoUpdatesGbp);
            Assert.Equal(Pricing.WithCoinGbp(product.WithUpdatesGbp), product.WithCoinWithUpdatesGbp);
        }
    }
}
