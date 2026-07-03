namespace Foundry.Core.Areas.Admin.Models;

/// <summary>
/// View model for the shared admin <c>_AdminPageHeader</c> partial  -  the page title (and optional
/// "back" link) that opens every admin screen. Admin pages had drifted between <c>text-heading-4</c>
/// and <c>text-heading-5</c> titles with ad-hoc back links; this fixes the title to one size and
/// gives detail pages a single back-link convention.
/// </summary>
public sealed class AdminPageHeader
{
    /// <summary>The page title (rendered as the page's single <c>&lt;h1&gt;</c>). Required.</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>Optional short caption shown under the title (one muted line of context).</summary>
    public string? Caption { get; init; }

    /// <summary>Optional back-link label (e.g. "All orders"). When set with <see cref="BackAction"/>, a back link is shown.</summary>
    public string? BackLabel { get; init; }

    /// <summary>Back-link action name. Required for the back link to render.</summary>
    public string? BackAction { get; init; }

    /// <summary>Back-link controller. Defaults to the current controller when omitted.</summary>
    public string? BackController { get; init; }
}
