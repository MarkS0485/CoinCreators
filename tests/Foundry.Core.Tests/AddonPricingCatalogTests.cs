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
    public void PerUnitProducts_CarryAUnitNote()
    {
        // The per-node and per-share models read as "from {price} {UnitNote}".
        var host = Pricing.AddonProducts.Single(p => p.Name == "JACK.MasternodeHost");
        Assert.True(host.IsPerUnit);
        Assert.Equal("per node / month", host.UnitNote);
        Assert.Equal(4m, host.NoUpdatesGbp);

        var shares = Pricing.AddonProducts.Single(p => p.Name == "JACK.MasternodeShares");
        Assert.True(shares.IsPerUnit);
        Assert.Equal("per share", shares.UnitNote);
        Assert.Equal(25m, shares.NoUpdatesGbp);
    }

    [Fact]
    public void SetupModelProducts_HaveNoUnitNote()
    {
        foreach (var name in new[] { "JACK.WebWallet", "JACK.Exchange", "JACK.PolyMarket" })
        {
            var product = Pricing.AddonProducts.Single(p => p.Name == name);
            Assert.False(product.IsPerUnit);
            Assert.Equal(string.Empty, product.UnitNote);
        }
    }
}
