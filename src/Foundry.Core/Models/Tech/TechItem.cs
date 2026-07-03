namespace Foundry.Core.Models.Tech;

/// <summary>
/// Lifecycle status of a package in the platform. Drives the status badge on the
/// Technology hub and detail pages.
/// </summary>
public enum TechStatus
{
    /// <summary>Running in production today.</summary>
    Live,

    /// <summary>Actively being built  -  not yet shipped.</summary>
    InDevelopment,

    /// <summary>On the roadmap; design known, build not started.</summary>
    Planned
}

/// <summary>
/// One package in the platform, as presented on the public Technology section. This is a
/// pure content record  -  all the prose lives in <see cref="TechCatalog"/>, so the owner can
/// refine copy in exactly one place. A single detail-view template renders any item.
/// </summary>
/// <param name="Id">URL slug, lower-case (e.g. <c>"coingenerators"</c>). Used in the route.</param>
/// <param name="Name">Public product name (e.g. <c>"CoinCreators"</c>).</param>
/// <param name="Codename">Engineering codename (e.g. <c>"Foundry.Core"</c>); may be empty.</param>
/// <param name="Group">Which part of the platform this belongs to (e.g. "The foundry").</param>
/// <param name="Status">Lifecycle status  -  drives the badge.</param>
/// <param name="Tagline">One-line summary shown under the name.</param>
/// <param name="WhatItIs">"What it is"  -  one or more paragraphs.</param>
/// <param name="WhatItDoes">"What it does"  -  bullet points.</param>
/// <param name="HowItWorks">"How it works"  -  one or more paragraphs (high level).</param>
/// <param name="PartOf">Optional one-line note on what larger thing this is part of.</param>
/// <param name="RelatedIds">Slugs of related items to cross-link to.</param>
public sealed record TechItem(
    string Id,
    string Name,
    string Codename,
    string Group,
    TechStatus Status,
    string Tagline,
    string[] WhatItIs,
    string[] WhatItDoes,
    string[] HowItWorks,
    string PartOf = "",
    string[]? RelatedIds = null)
{
    /// <summary>Related slugs, never null (empty array when none).</summary>
    public string[] RelatedIds { get; init; } = RelatedIds ?? [];

    /// <summary>Human-readable status label for the badge.</summary>
    public string StatusLabel => Status switch
    {
        TechStatus.Live => "Live",
        TechStatus.InDevelopment => "In development",
        TechStatus.Planned => "Planned",
        _ => ""
    };

    /// <summary>Theme badge class for the status (green = live, cyan = in dev, gray = planned).</summary>
    public string StatusBadgeClass => Status switch
    {
        TechStatus.Live => "badge-green",
        TechStatus.InDevelopment => "badge-cyan",
        TechStatus.Planned => "badge-gray",
        _ => "badge-gray"
    };
}
