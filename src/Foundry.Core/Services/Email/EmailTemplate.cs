using System.Globalization;
using System.Net;
using System.Text;
using Foundry.Core.Models.Business;

namespace Foundry.Core.Services.Email;

/// <summary>
/// Shared, email-client-safe HTML template for every transactional email the platform sends.
/// The look is a faithful port of the on-site invoice/receipt (<c>Views/Orders/Receipt.cshtml</c>):
/// one rounded "sheet" card on a soft neutral page, a two-column sheet header (brand + title on the
/// left, the order/status details on the right), a tidy line-items table with a bold total row, an
/// inset settlement panel, and a muted footer  -  rebuilt with INLINE styles on nested tables so it
/// survives Outlook/Gmail/Apple Mail. Tailwind and external CSS are deliberately not used here; the
/// colours are lifted straight from the site palette (<c>wwwroot/assets/main.css</c>) so a branded
/// email and the on-site document read as the same thing.
///
/// Callers describe an email structurally via <see cref="EmailContent"/>; <see cref="Render"/>
/// returns both an HTML body (for <c>IsBodyHtml=true</c>) and a plaintext alternative. Brand,
/// support address and site URL are always pulled from <see cref="BusinessOptions"/>  -  never
/// hardcoded  -  so an operator override flows through automatically.
/// </summary>
public static class EmailTemplate
{
    // Palette lifted from the site (wwwroot/assets/main.css) so the email matches the receipt/invoice
    // exactly: secondary ink #1a1a1c, sheet = background-1 #fcfcfd, inset panel = background-3 #f4f5f8,
    // stroke-1 #dfe4eb, primary-500 #1366ff. Web-safe font stack only.
    private const string FontStack = "-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,Helvetica,Arial,sans-serif";
    private const string PageBg = "#eceff4";     // soft neutral page so the sheet reads as elevated
    private const string SheetBg = "#fcfcfd";    // the receipt "sheet" card (background-1)
    private const string InkColor = "#1a1a1c";   // primary text (secondary)
    private const string MutedColor = "#6b6b72"; // secondary text (~secondary/60)
    private const string BorderColor = "#dfe4eb"; // stroke-1
    private const string AccentColor = "#1366ff"; // primary-500  -  CTA / links
    private const string PanelBg = "#f4f5f8";    // inset panel (BTC settlement etc.)  -  background-3
    private const string BadgeBg = "#dcfce7";    // green "Paid"-style status badge
    private const string BadgeInk = "#15803d";

    /// <summary>
    /// Renders the structured <paramref name="content"/> into a client-safe HTML body and a
    /// plaintext alternative, branding it from <paramref name="business"/>.
    /// </summary>
    public static RenderedEmail Render(EmailContent content, BusinessOptions business)
    {
        ArgumentNullException.ThrowIfNull(content);
        business ??= new BusinessOptions();

        return new RenderedEmail(
            BuildHtml(content, business),
            BuildText(content, business));
    }

    // ---- HTML ----

    private static string BuildHtml(EmailContent c, BusinessOptions b)
    {
        var brand = Enc(b.Name);
        var tagline = Enc(b.Tagline);
        var support = Enc(b.Email);
        var url = Enc(b.Url);
        var displayUrl = Enc(StripScheme(b.Url));
        var preheader = Enc(c.Preheader ?? c.Heading);

        var sb = new StringBuilder(4096);
        sb.Append("<!DOCTYPE html><html lang=\"en\" xmlns=\"http://www.w3.org/1999/xhtml\"><head>");
        sb.Append("<meta charset=\"utf-8\"/>");
        sb.Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"/>");
        sb.Append("<meta name=\"color-scheme\" content=\"light only\"/>");
        sb.Append("<title>").Append(Enc(c.Title)).Append("</title></head>");
        sb.Append("<body style=\"margin:0;padding:0;background:").Append(PageBg)
          .Append(";font-family:").Append(FontStack).Append(";\">");

        // Hidden preheader  -  improves the inbox preview line without showing in the body.
        sb.Append("<div style=\"display:none;max-height:0;overflow:hidden;opacity:0;\">")
          .Append(preheader).Append("</div>");

        // Single outer table, centred, max-width 640  -  matches the on-site receipt's max-w-[760px]
        // content column scaled for email.
        sb.Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"background:")
          .Append(PageBg).Append(";\"><tr><td align=\"center\" style=\"padding:28px 14px;\">");
        sb.Append("<table role=\"presentation\" width=\"600\" cellpadding=\"0\" cellspacing=\"0\" style=\"width:600px;max-width:600px;\">");

        // ---- The "sheet"  -  one rounded card, exactly like Views/Orders/Receipt.cshtml ----
        sb.Append("<tr><td style=\"background:").Append(SheetBg)
          .Append(";border:1px solid ").Append(BorderColor)
          .Append(";border-radius:20px;padding:36px;\">");

        // Sheet header: two columns. LEFT = title + brand identity; RIGHT = details + status badge.
        sb.Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\"><tr>");

        // Left column.
        sb.Append("<td valign=\"top\" style=\"padding-bottom:24px;\">");
        if (!string.IsNullOrWhiteSpace(c.Heading))
        {
            sb.Append("<div style=\"font-size:24px;font-weight:700;line-height:1.2;color:").Append(InkColor)
              .Append(";margin-bottom:6px;\">").Append(Enc(c.Heading)).Append("</div>");
        }
        sb.Append("<div style=\"font-size:13px;line-height:1.5;color:").Append(MutedColor).Append(";\">")
          .Append(brand);
        if (!string.IsNullOrWhiteSpace(b.Tagline)) sb.Append("  -  ").Append(tagline);
        sb.Append("</div>");
        sb.Append("<div style=\"font-size:12px;line-height:1.5;color:").Append(MutedColor).Append(";\">")
          .Append("<a href=\"mailto:").Append(support).Append("\" style=\"color:").Append(MutedColor)
          .Append(";text-decoration:none;\">").Append(support).Append("</a> &middot; ")
          .Append("<a href=\"").Append(url).Append("\" style=\"color:").Append(MutedColor)
          .Append(";text-decoration:none;\">").Append(displayUrl).Append("</a></div>");
        sb.Append("</td>");

        // Right column  -  details stacked + optional status badge (mirrors the receipt's right header).
        if (c.Details.Count > 0 || !string.IsNullOrWhiteSpace(c.StatusBadge))
        {
            sb.Append("<td valign=\"top\" align=\"right\" style=\"padding-bottom:24px;\">");
            foreach (var (k, v) in c.Details)
            {
                sb.Append("<div style=\"font-size:13px;line-height:1.55;\">")
                  .Append("<span style=\"color:").Append(MutedColor).Append(";\">").Append(Enc(k)).Append("</span> ")
                  .Append("<span style=\"color:").Append(InkColor).Append(";font-weight:600;\">").Append(Enc(v)).Append("</span></div>");
            }
            if (!string.IsNullOrWhiteSpace(c.StatusBadge))
            {
                sb.Append("<div style=\"margin-top:8px;\"><span style=\"display:inline-block;background:")
                  .Append(BadgeBg).Append(";color:").Append(BadgeInk)
                  .Append(";font-size:12px;font-weight:600;padding:3px 12px;border-radius:999px;\">")
                  .Append(Enc(c.StatusBadge)).Append("</span></div>");
            }
            sb.Append("</td>");
        }
        sb.Append("</tr></table>");

        // Body paragraphs.
        foreach (var p in c.Paragraphs)
        {
            sb.Append("<p style=\"margin:0 0 14px 0;font-size:15px;line-height:1.6;color:").Append(InkColor)
              .Append(";\">").Append(ParaHtml(p)).Append("</p>");
        }

        // Optional CTA button (bulletproof-ish, table-based).
        if (c.Cta is { } cta && !string.IsNullOrWhiteSpace(cta.Url))
        {
            sb.Append("<table role=\"presentation\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin:8px 0 18px 0;\"><tr><td style=\"border-radius:10px;background:")
              .Append(AccentColor).Append(";\">");
            sb.Append("<a href=\"").Append(Enc(cta.Url))
              .Append("\" style=\"display:inline-block;padding:12px 30px;font-size:15px;font-weight:600;color:#ffffff;text-decoration:none;border-radius:10px;\">")
              .Append(Enc(cta.Label)).Append("</a>");
            sb.Append("</td></tr></table>");
        }

        // Optional "Paid by"/coin block  -  when there are line items, lead with a small muted label row
        // so the body reads like the receipt before the itemised table.
        if (c.LineItems.Count > 0)
        {
            // Line-items table (Description / Amount), border-b rows like the receipt.
            sb.Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin:18px 0 8px 0;font-size:14px;border-collapse:collapse;\">");
            sb.Append("<tr><th align=\"left\" style=\"padding:8px 0;border-bottom:1px solid ").Append(BorderColor)
              .Append(";color:").Append(MutedColor).Append(";font-weight:500;font-size:12px;text-transform:uppercase;letter-spacing:0.4px;\">Description</th>");
            sb.Append("<th align=\"right\" style=\"padding:8px 0;border-bottom:1px solid ").Append(BorderColor)
              .Append(";color:").Append(MutedColor).Append(";font-weight:500;font-size:12px;text-transform:uppercase;letter-spacing:0.4px;\">Amount</th></tr>");
            foreach (var item in c.LineItems)
            {
                sb.Append("<tr><td style=\"padding:10px 0;border-bottom:1px solid ").Append(BorderColor)
                  .Append(";color:").Append(InkColor).Append(";\">").Append(Enc(item.Description)).Append("</td>");
                sb.Append("<td align=\"right\" style=\"padding:10px 0;border-bottom:1px solid ").Append(BorderColor)
                  .Append(";color:").Append(InkColor).Append(";white-space:nowrap;\">").Append(Enc(item.Amount)).Append("</td></tr>");
            }
            sb.Append("</table>");

            if (!string.IsNullOrWhiteSpace(c.TotalLabel))
            {
                sb.Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin:0 0 22px 0;font-size:18px;\">");
                sb.Append("<tr><td style=\"padding:12px 0;color:").Append(InkColor).Append(";font-weight:600;\">")
                  .Append(Enc(c.TotalLabel)).Append("</td>");
                sb.Append("<td align=\"right\" style=\"padding:12px 0;color:").Append(InkColor)
                  .Append(";font-weight:600;white-space:nowrap;\">").Append(Enc(c.TotalValue ?? string.Empty)).Append("</td></tr></table>");
            }
        }

        // Optional inset panel (e.g. Bitcoin settlement details)  -  rounded-16 light panel, like the receipt.
        if (c.Panel is { } panel)
        {
            sb.Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin:8px 0 18px 0;\"><tr><td style=\"background:")
              .Append(PanelBg).Append(";border-radius:16px;padding:18px 20px;\">");
            if (!string.IsNullOrWhiteSpace(panel.Heading))
            {
                sb.Append("<div style=\"font-size:14px;font-weight:600;color:").Append(InkColor).Append(";margin-bottom:6px;\">")
                  .Append(Enc(panel.Heading)).Append("</div>");
            }
            foreach (var line in panel.Lines)
            {
                sb.Append("<div style=\"font-size:13px;line-height:1.6;color:").Append(MutedColor)
                  .Append(";word-break:break-all;\">").Append(ParaHtml(line)).Append("</div>");
            }
            sb.Append("</td></tr></table>");
        }

        foreach (var p in c.Outro)
        {
            sb.Append("<p style=\"margin:18px 0 0 0;font-size:13px;line-height:1.6;color:").Append(MutedColor)
              .Append(";\">").Append(ParaHtml(p)).Append("</p>");
        }

        sb.Append("</td></tr>");

        // Footer  -  outside the sheet, muted, like the page chrome under the receipt.
        sb.Append("<tr><td style=\"padding:20px 36px 4px 36px;\">");
        sb.Append("<div style=\"font-size:12px;line-height:1.6;color:").Append(MutedColor).Append(";\">");
        sb.Append(brand).Append(" &middot; <a href=\"mailto:").Append(support)
          .Append("\" style=\"color:").Append(AccentColor).Append(";text-decoration:none;\">").Append(support).Append("</a>");
        sb.Append(" &middot; <a href=\"").Append(url).Append("\" style=\"color:").Append(AccentColor)
          .Append(";text-decoration:none;\">").Append(displayUrl).Append("</a>");
        sb.Append("</div>");
        sb.Append("<div style=\"font-size:11px;color:#9aa0aa;margin-top:8px;\">")
          .Append(Enc(c.FooterNote ?? "This is a transactional email about your account or order. Please do not reply to this address; contact us at the support address above."))
          .Append("</div>");
        sb.Append("</td></tr>");

        sb.Append("</table></td></tr></table></body></html>");
        return sb.ToString();
    }

    // ---- Plaintext ----

    private static string BuildText(EmailContent c, BusinessOptions b)
    {
        var sb = new StringBuilder(1024);
        sb.Append(b.Name).Append('\n');
        if (!string.IsNullOrWhiteSpace(b.Tagline)) sb.Append(b.Tagline).Append('\n');
        sb.Append(new string('=', Math.Min(48, Math.Max(b.Name.Length, 8)))).Append("\n\n");

        if (!string.IsNullOrWhiteSpace(c.Heading)) sb.Append(c.Heading).Append("\n\n");

        foreach (var p in c.Paragraphs) sb.Append(ParaText(p)).Append("\n\n");

        if (c.Cta is { } cta && !string.IsNullOrWhiteSpace(cta.Url))
            sb.Append(cta.Label).Append(": ").Append(cta.Url).Append("\n\n");

        foreach (var (k, v) in c.Details) sb.Append(k).Append(": ").Append(v).Append('\n');
        if (c.Details.Count > 0) sb.Append('\n');

        if (c.LineItems.Count > 0)
        {
            foreach (var item in c.LineItems)
                sb.Append("  ").Append(item.Description).Append("   -   ").Append(item.Amount).Append('\n');
            if (!string.IsNullOrWhiteSpace(c.TotalLabel))
                sb.Append("  ").Append(c.TotalLabel).Append(": ").Append(c.TotalValue).Append('\n');
            sb.Append('\n');
        }

        if (c.Panel is { } panel)
        {
            if (!string.IsNullOrWhiteSpace(panel.Heading)) sb.Append(panel.Heading).Append('\n');
            foreach (var line in panel.Lines) sb.Append(ParaText(line)).Append('\n');
            sb.Append('\n');
        }

        foreach (var p in c.Outro) sb.Append(ParaText(p)).Append("\n\n");

        sb.Append("---\n");
        sb.Append(b.Name).Append(" . ").Append(b.Email).Append(" . ").Append(StripScheme(b.Url)).Append('\n');
        sb.Append(c.FooterNote ?? "This is a transactional email about your account or order. Please contact us at the support address above.");
        return sb.ToString();
    }

    // ---- helpers ----

    private static string Enc(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);

    // A body paragraph may carry one optional link (label + url) rendered as an anchor.
    private static string ParaHtml(EmailParagraph p)
    {
        if (p.LinkUrl is { Length: > 0 } && p.LinkLabel is { Length: > 0 })
        {
            return Enc(p.Text) + (p.Text.Length > 0 ? " " : string.Empty) +
                   "<a href=\"" + Enc(p.LinkUrl) + "\" style=\"color:" + AccentColor + ";text-decoration:underline;\">" +
                   Enc(p.LinkLabel) + "</a>";
        }
        return Enc(p.Text);
    }

    private static string ParaText(EmailParagraph p)
    {
        if (p.LinkUrl is { Length: > 0 })
        {
            var label = string.IsNullOrEmpty(p.LinkLabel) ? p.LinkUrl : p.LinkLabel;
            return (p.Text.Length > 0 ? p.Text + " " : string.Empty) + label + ": " + p.LinkUrl;
        }
        return p.Text;
    }

    private static string StripScheme(string? url)
    {
        if (string.IsNullOrEmpty(url)) return string.Empty;
        var s = url;
        if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = s[8..];
        else if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) s = s[7..];
        return s.TrimEnd('/');
    }

    internal static string FormatGbp(decimal gbp) =>
        gbp == decimal.Truncate(gbp)
            ? gbp.ToString("GBP#,##0", CultureInfo.InvariantCulture)
            : gbp.ToString("GBP#,##0.00", CultureInfo.InvariantCulture);
}

/// <summary>The two bodies produced by <see cref="EmailTemplate.Render"/>.</summary>
public readonly record struct RenderedEmail(string Html, string Text);

/// <summary>One body/footer paragraph, optionally carrying a single inline link.</summary>
public readonly record struct EmailParagraph(string Text, string? LinkLabel = null, string? LinkUrl = null)
{
    public static implicit operator EmailParagraph(string text) => new(text);
}

/// <summary>A call-to-action button.</summary>
public readonly record struct EmailCta(string Label, string Url);

/// <summary>One line on an emailed invoice/receipt.</summary>
public readonly record struct EmailLineItem(string Description, string Amount);

/// <summary>An inset panel (e.g. the Bitcoin settlement block on a receipt).</summary>
public sealed class EmailPanel
{
    public string? Heading { get; init; }
    public IReadOnlyList<EmailParagraph> Lines { get; init; } = [];
}

/// <summary>
/// Structured description of an email. Callers fill in only the parts they need; the template
/// lays them out consistently. <see cref="Title"/> is the document/&lt;title&gt; line,
/// <see cref="Heading"/> the in-card H1.
/// </summary>
public sealed class EmailContent
{
    public required string Title { get; init; }
    public required string Heading { get; init; }

    /// <summary>Inbox preview line; falls back to the heading.</summary>
    public string? Preheader { get; init; }

    public IReadOnlyList<EmailParagraph> Paragraphs { get; init; } = [];
    public EmailCta? Cta { get; init; }

    /// <summary>Key/value rows (order number, date, status, ...) shown top-right of the sheet header.</summary>
    public IReadOnlyList<(string Key, string Value)> Details { get; init; } = [];

    /// <summary>Optional green pill under the header details, e.g. "Paid"  -  mirrors the receipt's status badge.</summary>
    public string? StatusBadge { get; init; }

    public IReadOnlyList<EmailLineItem> LineItems { get; init; } = [];
    public string? TotalLabel { get; init; }
    public string? TotalValue { get; init; }

    public EmailPanel? Panel { get; init; }

    /// <summary>Muted paragraphs after the main content (e.g. "Thank you for your order.").</summary>
    public IReadOnlyList<EmailParagraph> Outro { get; init; } = [];

    /// <summary>Overrides the default transactional footer note.</summary>
    public string? FooterNote { get; init; }
}
