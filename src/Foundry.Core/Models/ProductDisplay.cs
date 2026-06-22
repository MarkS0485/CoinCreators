namespace Foundry.Core.Models;

/// <summary>
/// Friendly, consumer-facing names for the product enums. The enum identifiers
/// (<see cref="ProductCode"/> = Demo/Mirror/Custom, <see cref="CoinTier"/> = Demo/Paid) are stable
/// code/wire values and must NOT change; this is the single place that maps them to the marketing
/// product names shown to humans (checkout, My Orders, admin). Update names here, nowhere else.
/// </summary>
public static class ProductDisplay
{
    /// <summary>Free, branding-only sample build.</summary>
    public const string FreeSample = "Free Sample";

    /// <summary>The paid, template-based "fork a base and tune it" product.</summary>
    public const string CustomiseMyCoin = "Customise My Coin";

    /// <summary>The bespoke, hand-coded build.</summary>
    public const string FullyCustom = "Fully Custom";

    /// <summary>Consumer-facing name for an order's <see cref="ProductCode"/>.</summary>
    public static string Name(ProductCode code) => code switch
    {
        ProductCode.Demo => FreeSample,
        ProductCode.Mirror => CustomiseMyCoin,
        ProductCode.Custom => FullyCustom,
        _ => code.ToString(),
    };

    /// <summary>Consumer-facing name for a coin's <see cref="CoinTier"/>.</summary>
    public static string Name(CoinTier tier) => tier switch
    {
        CoinTier.Demo => FreeSample,
        CoinTier.Paid => CustomiseMyCoin,
        _ => tier.ToString(),
    };
}
