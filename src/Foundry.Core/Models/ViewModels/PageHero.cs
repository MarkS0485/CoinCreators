namespace Foundry.Core.Models.ViewModels;

/// <summary>
/// View model for the shared <c>_PageHero</c> partial  -  the centered "badge + heading +
/// description" block that opens almost every marketing and docs page. Centralizing it keeps
/// the hero padding scale and column width identical site-wide; only the copy varies per page.
/// </summary>
public sealed class PageHero
{
    /// <summary>The page heading (rendered as the page's single <c>&lt;h1&gt;</c>). Required.</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>Optional eyebrow badge text above the heading.</summary>
    public string? Badge { get; init; }

    /// <summary>Theme badge variant for <see cref="Badge"/> (a <c>badge-*</c> class). Defaults to cyan.</summary>
    public string BadgeClass { get; init; } = "badge-cyan";

    /// <summary>Optional lead paragraph under the heading.</summary>
    public string? Description { get; init; }

    /// <summary>When true, <see cref="Description"/> is emitted as raw HTML (for inline emphasis/links).</summary>
    public bool IsHtmlDescription { get; init; }
}
