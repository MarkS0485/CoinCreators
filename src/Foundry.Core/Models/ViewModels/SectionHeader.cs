namespace Foundry.Core.Models.ViewModels;

/// <summary>
/// View model for the shared <c>_SectionHeader</c> partial  -  the centred "badge + h2 + lead"
/// block that introduces a section on almost every marketing/docs page. It was hand-copied 20+
/// times with drifting widths and spacing; centralizing it keeps section intros identical and lets
/// a page scan as a series of clearly-headed bands. Sibling of <see cref="PageHero"/> (which is the
/// once-per-page <c>h1</c> hero); this is the repeatable in-page <c>h2</c> section heading.
/// </summary>
public sealed class SectionHeader
{
    /// <summary>The section heading (rendered as an <c>&lt;h2&gt;</c>). Required.</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>Optional eyebrow badge text above the heading.</summary>
    public string? Badge { get; init; }

    /// <summary>Theme badge variant for <see cref="Badge"/> (a <c>badge-*</c> class). Defaults to cyan.</summary>
    public string BadgeClass { get; init; } = "badge-cyan";

    /// <summary>Optional lead paragraph under the heading.</summary>
    public string? Description { get; init; }

    /// <summary>When true, <see cref="Description"/> is emitted as raw HTML (for inline emphasis/links).</summary>
    public bool IsHtmlDescription { get; init; }

    /// <summary>When true, the block is left-aligned instead of centred (for dense reference sections).</summary>
    public bool AlignLeft { get; init; }
}
