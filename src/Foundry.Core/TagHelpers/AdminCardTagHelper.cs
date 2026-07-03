using Microsoft.AspNetCore.Razor.TagHelpers;

namespace Foundry.Core.TagHelpers;

/// <summary>
/// The one true admin card surface. Standardises the
/// <c>bg-background-1 dark:bg-background-6 rounded-[20px]</c> card used on every admin screen,
/// which had drifted (some <c>p-5</c>, some <c>p-6</c>, some <c>rounded-2xl</c>, some with a border
/// and some without, some tables left bare with no card at all). Usage:
/// <code>
///   &lt;admin-card title="Recent orders"&gt; ...table... &lt;/admin-card&gt;   (renders a header bar + padded body)
///   &lt;admin-card class="col-span-12 md:col-span-4"&gt; ...KPI... &lt;/admin-card&gt;  (no title = padded surface)
/// </code>
/// With a <c>title</c> the card gets the standard header bar + a separately-padded body; without one
/// the children sit directly inside the padded surface. Extra classes (column span) pass through on
/// <c>class</c>. Children are emitted untouched (wrapped via pre/post content), so any markup works.
/// </summary>
[HtmlTargetElement("admin-card")]
public sealed class AdminCardTagHelper : TagHelper
{
    /// <summary>Optional header-bar title. When set, renders the standard bordered header above the body.</summary>
    public string? Title { get; set; }

    /// <summary>Padding utilities for the card body. Defaults to the canonical admin <c>p-6</c>.</summary>
    public string Pad { get; set; } = "p-6";

    /// <inheritdoc />
    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);

        output.TagName = "div";

        const string baseClasses = "bg-background-1 dark:bg-background-6 rounded-[20px] overflow-hidden";
        var existing = output.Attributes["class"]?.Value?.ToString();

        if (string.IsNullOrWhiteSpace(Title))
        {
            // No header bar: pad the surface directly and let the children sit inside it.
            var cls = $"{baseClasses} {Pad}";
            output.Attributes.SetAttribute("class",
                string.IsNullOrEmpty(existing) ? cls : $"{cls} {existing}");
            return;
        }

        // Header bar + separately-padded body. Children are wrapped, never re-encoded.
        output.Attributes.SetAttribute("class",
            string.IsNullOrEmpty(existing) ? baseClasses : $"{baseClasses} {existing}");

        var header =
            "<div class=\"px-6 py-4 border-b border-stroke-1 dark:border-stroke-8\">" +
            "<h2 class=\"text-tagline-1 font-medium text-secondary dark:text-accent\">" +
            System.Net.WebUtility.HtmlEncode(Title) +
            "</h2></div>";

        output.PreContent.SetHtmlContent($"{header}<div class=\"{Pad}\">");
        output.PostContent.SetHtmlContent("</div>");
    }
}
