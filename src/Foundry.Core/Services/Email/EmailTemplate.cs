using System.Globalization;
using System.Net;
using System.Text;
using Foundry.Core.Models.Business;

namespace Foundry.Core.Services.Email;

/// <summary>
/// Shared, email-client-safe HTML template for every transactional email the platform sends.
/// The look mirrors the on-site invoice/receipt (a clean white content card on a light page,
/// a branded header, a tidy key/value + line-items table, a muted footer) but is rebuilt with
/// INLINE styles on a single outer table so it survives Outlook/Gmail/Apple Mail — Tailwind and
/// any external CSS are deliberately not used here.
///
/// Callers describe an email structurally via <see cref="EmailContent"/>; <see cref="Render"/>
/// returns both an HTML body (for <c>IsBodyHtml=true</c>) and a plaintext alternative. Brand,
/// support address and site URL are always pulled from <see cref="BusinessOptions"/> — never
/// hardcoded — so an operator override flows through automatically.
/// </summary>
public static class EmailTemplate
{
    // Palette derived from the invoice/receipt aesthetic: a dark indigo brand bar, a white card,
    // muted grey supporting text. Web-safe font stack only.
    private const string FontStack = "-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,Helvetica,Arial,sans-serif";
    private const string PageBg = "#f4f5f7";
    private const string BrandBg = "#1e1b4b";   // indigo-950-ish brand bar
    private const string BrandText = "#ffffff";
    private const string CardBg = "#ffffff";
    private const string InkColor = "#1f2937";   // primary text
    private const string MutedColor = "#6b7280"; // secondary text
    private const string BorderColor = "#e5e7eb";
    private const string AccentColor = "#4f46e5"; // CTA / links
    private const string PanelBg = "#f9fafb";    // inset panel (BTC settlement etc.)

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

        // Hidden preheader — improves the inbox preview line without showing in the body.
        sb.Append("<div style=\"display:none;max-height:0;overflow:hidden;opacity:0;\">")
          .Append(preheader).Append("</div>");

        // Single outer table, centred, max-width 600.
        sb.Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"background:")
          .Append(PageBg).Append(";\"><tr><td align=\"center\" style=\"padding:24px 12px;\">");
        sb.Append("<table role=\"presentation\" width=\"600\" cellpadding=\"0\" cellspacing=\"0\" style=\"width:600px;max-width:600px;\">");

        // Brand header.
        sb.Append("<tr><td style=\"background:").Append(BrandBg).Append(";border-radius:12px 12px 0 0;padding:24px 32px;\">");
        sb.Append("<div style=\"font-size:22px;font-weight:700;color:").Append(BrandText).Append(";letter-spacing:0.2px;\">")
          .Append(brand).Append("</div>");
        sb.Append("<div style=\"font-size:13px;color:#c7d2fe;margin-top:2px;\">").Append(tagline).Append("</div>");
        sb.Append("</td></tr>");

        // White content card.
        sb.Append("<tr><td style=\"background:").Append(CardBg)
          .Append(";padding:32px;border-left:1px solid ").Append(BorderColor)
          .Append(";border-right:1px solid ").Append(BorderColor).Append(";\">");

        if (!string.IsNullOrWhiteSpace(c.Heading))
        {
            sb.Append("<h1 style=\"margin:0 0 16px 0;font-size:20px;font-weight:600;color:").Append(InkColor)
              .Append(";\">").Append(Enc(c.Heading)).Append("</h1>");
        }

        foreach (var p in c.Paragraphs)
        {
            sb.Append("<p style=\"margin:0 0 14px 0;font-size:15px;line-height:1.55;color:").Append(InkColor)
              .Append(";\">").Append(ParaHtml(p)).Append("</p>");
        }

        // Optional CTA button (bulletproof-ish, table-based).
        if (c.Cta is { } cta && !string.IsNullOrWhiteSpace(cta.Url))
        {
            sb.Append("<table role=\"presentation\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin:8px 0 18px 0;\"><tr><td style=\"border-radius:8px;background:")
              .Append(AccentColor).Append(";\">");
            sb.Append("<a href=\"").Append(Enc(cta.Url))
              .Append("\" style=\"display:inline-block;padding:12px 28px;font-size:15px;font-weight:600;color:#ffffff;text-decoration:none;border-radius:8px;\">")
              .Append(Enc(cta.Label)).Append("</a>");
            sb.Append("</td></tr></table>");
        }

        // Optional key/value detail table (order number, date, status, …).
        if (c.Details.Count > 0)
        {
            sb.Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin:4px 0 18px 0;font-size:14px;\">");
            foreach (var (k, v) in c.Details)
            {
                sb.Append("<tr><td style=\"padding:6px 16px 6px 0;color:").Append(MutedColor)
                  .Append(";white-space:nowrap;\">").Append(Enc(k)).Append("</td>");
                sb.Append("<td style=\"padding:6px 0;color:").Append(InkColor).Append(";font-weight:600;\">")
                  .Append(Enc(v)).Append("</td></tr>");
            }
            sb.Append("</table>");
        }

        // Optional line-items table (the invoice/receipt items).
        if (c.LineItems.Count > 0)
        {
            sb.Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin:4px 0 8px 0;font-size:14px;border-collapse:collapse;\">");
            sb.Append("<tr><th align=\"left\" style=\"padding:8px 0;border-bottom:1px solid ").Append(BorderColor)
              .Append(";color:").Append(MutedColor).Append(";font-weight:500;font-size:12px;text-transform:uppercase;letter-spacing:0.4px;\">Description</th>");
            sb.Append("<th align=\"right\" style=\"padding:8px 0;border-bottom:1px solid ").Append(BorderColor)
              .Append(";color:").Append(MutedColor).Append(";font-weight:500;font-size:12px;text-transform:uppercase;letter-spacing:0.4px;\">Amount</th></tr>");
            foreach (var item in c.LineItems)
            {
                sb.Append("<tr><td style=\"padding:8px 0;border-bottom:1px solid ").Append(BorderColor)
                  .Append(";color:").Append(InkColor).Append(";\">").Append(Enc(item.Description)).Append("</td>");
                sb.Append("<td align=\"right\" style=\"padding:8px 0;border-bottom:1px solid ").Append(BorderColor)
                  .Append(";color:").Append(InkColor).Append(";white-space:nowrap;\">").Append(Enc(item.Amount)).Append("</td></tr>");
            }
            sb.Append("</table>");

            if (!string.IsNullOrWhiteSpace(c.TotalLabel))
            {
                sb.Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin:0 0 18px 0;font-size:16px;\">");
                sb.Append("<tr><td style=\"padding:10px 0;color:").Append(InkColor).Append(";font-weight:700;\">")
                  .Append(Enc(c.TotalLabel)).Append("</td>");
                sb.Append("<td align=\"right\" style=\"padding:10px 0;color:").Append(InkColor)
                  .Append(";font-weight:700;white-space:nowrap;\">").Append(Enc(c.TotalValue ?? string.Empty)).Append("</td></tr></table>");
            }
        }

        // Optional inset panel (e.g. Bitcoin settlement details).
        if (c.Panel is { } panel)
        {
            sb.Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin:8px 0 18px 0;\"><tr><td style=\"background:")
              .Append(PanelBg).Append(";border:1px solid ").Append(BorderColor).Append(";border-radius:10px;padding:16px 18px;\">");
            if (!string.IsNullOrWhiteSpace(panel.Heading))
            {
                sb.Append("<div style=\"font-size:14px;font-weight:600;color:").Append(InkColor).Append(";margin-bottom:6px;\">")
                  .Append(Enc(panel.Heading)).Append("</div>");
            }
            foreach (var line in panel.Lines)
            {
                sb.Append("<div style=\"font-size:13px;line-height:1.5;color:").Append(MutedColor)
                  .Append(";word-break:break-all;\">").Append(ParaHtml(line)).Append("</div>");
            }
            sb.Append("</td></tr></table>");
        }

        foreach (var p in c.Outro)
        {
            sb.Append("<p style=\"margin:14px 0 0 0;font-size:13px;line-height:1.55;color:").Append(MutedColor)
              .Append(";\">").Append(ParaHtml(p)).Append("</p>");
        }

        sb.Append("</td></tr>");

        // Footer.
        sb.Append("<tr><td style=\"background:").Append(CardBg)
          .Append(";border:1px solid ").Append(BorderColor)
          .Append(";border-top:none;border-radius:0 0 12px 12px;padding:20px 32px;\">");
        sb.Append("<div style=\"font-size:12px;line-height:1.6;color:").Append(MutedColor).Append(";\">");
        sb.Append(brand).Append(" &middot; <a href=\"mailto:").Append(support)
          .Append("\" style=\"color:").Append(AccentColor).Append(";text-decoration:none;\">").Append(support).Append("</a>");
        sb.Append(" &middot; <a href=\"").Append(url).Append("\" style=\"color:").Append(AccentColor)
          .Append(";text-decoration:none;\">").Append(displayUrl).Append("</a>");
        sb.Append("</div>");
        sb.Append("<div style=\"font-size:11px;color:#9ca3af;margin-top:8px;\">")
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
                sb.Append("  ").Append(item.Description).Append("  —  ").Append(item.Amount).Append('\n');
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
        sb.Append(b.Name).Append(" · ").Append(b.Email).Append(" · ").Append(StripScheme(b.Url)).Append('\n');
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
            ? gbp.ToString("£#,##0", CultureInfo.InvariantCulture)
            : gbp.ToString("£#,##0.00", CultureInfo.InvariantCulture);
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

    /// <summary>Key/value rows (order number, date, status, …).</summary>
    public IReadOnlyList<(string Key, string Value)> Details { get; init; } = [];

    public IReadOnlyList<EmailLineItem> LineItems { get; init; } = [];
    public string? TotalLabel { get; init; }
    public string? TotalValue { get; init; }

    public EmailPanel? Panel { get; init; }

    /// <summary>Muted paragraphs after the main content (e.g. "Thank you for your order.").</summary>
    public IReadOnlyList<EmailParagraph> Outro { get; init; } = [];

    /// <summary>Overrides the default transactional footer note.</summary>
    public string? FooterNote { get; init; }
}
