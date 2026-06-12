using Foundry.Core.Models.ViewModels;

namespace Foundry.Core.Tests;

/// <summary>
/// The shared <c>_PageHero</c> and <c>_EmptyState</c> partials are driven by these small DTOs. The
/// tests pin their defaults so a view that omits optional fields renders the expected minimal shape
/// (e.g. a hero with no badge, an empty-state CTA that falls back to "#").
/// </summary>
public class PageViewModelTests
{
    [Fact]
    public void PageHero_Defaults_AreSafe()
    {
        var hero = new PageHero { Title = "Pricing" };

        Assert.Equal("Pricing", hero.Title);
        Assert.Null(hero.Badge);
        Assert.Null(hero.Description);
        Assert.False(hero.IsHtmlDescription);
        Assert.Equal("badge-cyan", hero.BadgeClass);
    }

    [Fact]
    public void PageHero_CarriesProvidedValues()
    {
        var hero = new PageHero
        {
            Title = "Coin options",
            Badge = "Growing fast",
            BadgeClass = "badge-green",
            Description = "Pick a base.",
            IsHtmlDescription = true,
        };

        Assert.Equal("Growing fast", hero.Badge);
        Assert.Equal("badge-green", hero.BadgeClass);
        Assert.True(hero.IsHtmlDescription);
    }

    [Fact]
    public void EmptyState_Defaults_AreSafe()
    {
        var empty = new EmptyState();

        Assert.Equal(string.Empty, empty.Message);
        Assert.Equal(string.Empty, empty.CtaText);
        Assert.Equal("#", empty.CtaHref);
    }

    [Fact]
    public void EmptyState_CarriesProvidedValues()
    {
        var empty = new EmptyState
        {
            Message = "You have no orders yet.",
            CtaText = "Build a coin.",
            CtaHref = "/Coins/Submit",
        };

        Assert.Equal("You have no orders yet.", empty.Message);
        Assert.Equal("Build a coin.", empty.CtaText);
        Assert.Equal("/Coins/Submit", empty.CtaHref);
    }
}
