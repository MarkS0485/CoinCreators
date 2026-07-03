using Microsoft.AspNetCore.Razor.TagHelpers;

namespace Foundry.Core.TagHelpers;

/// <summary>
/// The one true public-site card surface. Replaces the
/// <c>bg-background-1 dark:bg-background-6 rounded-[20px] p-8</c> markup that was hand-copied
/// across 50+ marketing/docs views (and had quietly drifted to <c>p-6</c>/<c>rounded-2xl</c>
/// variants). Usage:
/// <code>
///   &lt;ui-card class="col-span-12 md:col-span-4 space-y-3"&gt; ... &lt;/ui-card&gt;
///   &lt;ui-card alt pad="p-8 lg:p-10"&gt; ... &lt;/ui-card&gt;   (alt = the muted bg-background-3 surface)
/// </code>
/// Any extra classes (column span, spacing) pass straight through on <c>class</c>; the surface,
/// radius and padding come from here so every card matches. Inner markup (titles, badges) is the
/// caller's  -  this is only the wrapper.
/// </summary>
[HtmlTargetElement("ui-card")]
public sealed class UiCardTagHelper : TagHelper
{
    /// <summary>Padding utilities for the card. Defaults to the canonical <c>p-8</c>.</summary>
    public string Pad { get; set; } = "p-8";

    /// <summary>When set, uses the muted alt surface (<c>bg-background-3 dark:bg-background-8</c>).</summary>
    public bool Alt { get; set; }

    /// <inheritdoc />
    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);

        output.TagName = "div";

        var surface = Alt
            ? "bg-background-3 dark:bg-background-8"
            : "bg-background-1 dark:bg-background-6";
        var baseClasses = $"{surface} rounded-[20px] {Pad}";

        var existing = output.Attributes["class"]?.Value?.ToString();
        output.Attributes.SetAttribute("class",
            string.IsNullOrEmpty(existing) ? baseClasses : $"{baseClasses} {existing}");
    }
}
