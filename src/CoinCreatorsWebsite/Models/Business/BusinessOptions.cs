namespace CoinCreatorsWebsite.Models.Business;

/// <summary>
/// Business identity shown on invoices, receipts, and the Contact form. Bound from the
/// <c>Business</c> configuration section. Defaults are the real go-live values so that
/// documents never show <c>*.example</c> placeholders even before an operator overrides them.
/// </summary>
public sealed class BusinessOptions
{
    public const string SectionName = "Business";

    /// <summary>Trading name shown on documents.</summary>
    public string Name { get; set; } = "CoinGenerators";

    /// <summary>Contact / billing email; the Contact form delivers here.</summary>
    public string Email { get; set; } = "mark@twinscrollgridbalancer.co.uk";

    /// <summary>Public website URL shown on documents.</summary>
    public string Url { get; set; } = "https://coingen.twinscrollgridbalancer.co.uk";

    /// <summary>Short strapline shown under the business name.</summary>
    public string Tagline { get; set; } = "Bespoke cryptocurrency builds";
}
