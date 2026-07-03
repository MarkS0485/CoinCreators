using Foundry.Core.Models;
using Foundry.Core.Models.Business;
using Foundry.Core.Services.Email;

namespace Foundry.Core.Tests;

/// <summary>
/// The shared HTML email template + order/identity builders + the MailKit message construction:
/// every platform email is a branded, client-safe HTML email with a non-empty plaintext fallback,
/// pulls brand/support/url from <see cref="BusinessOptions"/>, renders real order data on receipts,
/// and the sender always attaches a plaintext alternative to the HTML body.
/// </summary>
public class EmailTemplateTests
{
    private static BusinessOptions Business() => new()
    {
        Name = "CoinGenerators",
        Email = "support@coincreators.co.uk",
        Url = "https://coincreators.co.uk/foundary",
        Tagline = "Bespoke cryptocurrency builds",
    };

    [Fact]
    public void Render_ProducesHtmlAndNonEmptyPlaintext()
    {
        var rendered = EmailTemplate.Render(new EmailContent
        {
            Title = "Hello",
            Heading = "Welcome",
            Paragraphs = ["This is a test email body."],
        }, Business());

        // HTML body: a real, client-safe document built on a single outer table with inline styles.
        Assert.StartsWith("<!DOCTYPE html>", rendered.Html);
        Assert.Contains("<table", rendered.Html);
        Assert.Contains("style=\"", rendered.Html);
        Assert.Contains("This is a test email body.", rendered.Html);
        Assert.DoesNotContain("class=\"", rendered.Html); // no Tailwind / external CSS classes

        // Plaintext alternative is present and carries the body.
        Assert.False(string.IsNullOrWhiteSpace(rendered.Text));
        Assert.Contains("This is a test email body.", rendered.Text);
    }

    [Fact]
    public void Render_IncludesBrandSupportAndUrlFromOptions()
    {
        var b = Business();
        var rendered = EmailTemplate.Render(new EmailContent
        {
            Title = "t",
            Heading = "h",
            Paragraphs = ["body"],
        }, b);

        foreach (var body in new[] { rendered.Html, rendered.Text })
        {
            Assert.Contains(b.Name, body);
            Assert.Contains(b.Email, body);
            // The site URL appears with its scheme stripped for display.
            Assert.Contains("coincreators.co.uk/foundary", body);
        }
        Assert.Contains(b.Tagline, rendered.Html);
    }

    [Fact]
    public void Render_HtmlEncodesUntrustedContent()
    {
        var rendered = EmailTemplate.Render(new EmailContent
        {
            Title = "t",
            Heading = "h",
            Paragraphs = ["<script>alert(1)</script>"],
        }, Business());

        Assert.DoesNotContain("<script>alert(1)</script>", rendered.Html);
        Assert.Contains("&lt;script&gt;", rendered.Html);
    }

    [Fact]
    public void Render_CtaButtonAppearsInBothBodies()
    {
        var rendered = EmailTemplate.Render(new EmailContent
        {
            Title = "t",
            Heading = "h",
            Cta = new EmailCta("Confirm your email", "https://example.test/confirm?code=abc"),
        }, Business());

        Assert.Contains("Confirm your email", rendered.Html);
        Assert.Contains("https://example.test/confirm?code=abc", rendered.Html);
        Assert.Contains("https://example.test/confirm?code=abc", rendered.Text);
    }

    [Fact]
    public void Receipt_RendersRealOrderDataIncludingTotal()
    {
        var order = new Order
        {
            OrderNumber = "CG-2026-0007",
            InvoiceNumber = "INV-2026-0007",
            ReceiptNumber = "RCP-2026-0007",
            Status = OrderStatus.Paid,
            PaidUtc = new DateTime(2026, 6, 11, 9, 30, 0, DateTimeKind.Utc),
            Coin = PaymentCoin.Bitcoin,
            BtcGbpRateUsed = 50_000m,
            ExpectedSatoshis = 3_000_000,
            TxId = "deadbeefcafe",
            TotalGbp = 1_500m,
            SubtotalGbp = 1_500m,
        };
        order.SetLines(new[]
        {
            new OrderLine { Description = "Custom coin build", UnitGbp = 1_000m, Qty = 1, LineGbp = 1_000m },
            new OrderLine { Description = "Maintenance (monthly)", UnitGbp = 500m, Qty = 1, LineGbp = 500m },
        });

        var content = OrderEmail.Receipt(order, "buyer@example.test");
        var rendered = EmailTemplate.Render(content, Business());

        // Real order identifiers + line items + the actual total all appear.
        Assert.Contains("CG-2026-0007", rendered.Html);
        Assert.Contains("INV-2026-0007", rendered.Html);
        Assert.Contains("RCP-2026-0007", rendered.Html);
        Assert.Contains("Custom coin build", rendered.Html);
        Assert.Contains("Maintenance (monthly)", rendered.Html);
        Assert.Contains("1,500", rendered.Html);           // total paid, formatted like the on-site receipt (GBP is HTML-encoded)
        Assert.Contains("buyer@example.test", rendered.Html);
        Assert.Contains("deadbeefcafe", rendered.Html);    // settlement tx
        Assert.Contains("GBP1,500", rendered.Text);          // plaintext keeps the literal GBP
    }

    [Fact]
    public void Receipt_FreeOrder_ShowsNoBitcoinRequired()
    {
        var order = new Order
        {
            OrderNumber = "CG-2026-0001",
            InvoiceNumber = "INV-2026-0001",
            ReceiptNumber = "RCP-2026-0001",
            Status = OrderStatus.Paid,
            PaidUtc = DateTime.UtcNow,
            TotalGbp = 0m,
        };
        order.SetLines(new[] { new OrderLine { Description = "Free demo", LineGbp = 0m } });

        var rendered = EmailTemplate.Render(OrderEmail.Receipt(order, "demo@example.test"), Business());

        Assert.Contains("0", rendered.Text);
        Assert.Contains("GBP0", rendered.Text);
        Assert.Contains("no Bitcoin payment was required", rendered.Html);
    }

    [Fact]
    public void Invoice_RendersAmountDueAndDepositAddress()
    {
        var order = new Order
        {
            OrderNumber = "CG-2026-0008",
            InvoiceNumber = "INV-2026-0008",
            Status = OrderStatus.AwaitingPayment,
            CreatedUtc = new DateTime(2026, 6, 11, 0, 0, 0, DateTimeKind.Utc),
            Coin = PaymentCoin.Bitcoin,
            BtcGbpRateUsed = 50_000m,
            ExpectedSatoshis = 3_000_000,
            TotalGbp = 1_500m,
        };
        order.SetLines(new[] { new OrderLine { Description = "Custom coin build", LineGbp = 1_500m } });

        var rendered = EmailTemplate.Render(
            OrderEmail.Invoice(order, "buyer@example.test", "bc1qexampleaddress"), Business());

        Assert.Contains("INV-2026-0008", rendered.Html);
        Assert.Contains("1,500", rendered.Html); // GBP is HTML-encoded in the HTML body
        Assert.Contains("GBP1,500", rendered.Text);
        Assert.Contains("bc1qexampleaddress", rendered.Html);
        Assert.Contains("0.03", rendered.Html); // 3,000,000 sat = 0.03 BTC
    }

    [Fact]
    public void IdentityContent_WrapsConfirmLinkAsCta()
    {
        var content = MailKitEmailService.BuildIdentityContent(
            "Confirm your email",
            "Please confirm your account by <a href='https://site.test/confirm?code=XYZ&amp;u=1'>clicking here</a>.");

        Assert.NotNull(content.Cta);
        Assert.Equal("Confirm your email", content.Cta!.Value.Label);
        // The HTML-encoded href is decoded back to the real link.
        Assert.Equal("https://site.test/confirm?code=XYZ&u=1", content.Cta.Value.Url);
    }

    [Fact]
    public void IdentityContent_UsesResetCopyForPasswordSubject()
    {
        var content = MailKitEmailService.BuildIdentityContent(
            "Reset your password",
            "Please reset your password by <a href='https://site.test/reset?code=abc'>clicking here</a>.");

        Assert.NotNull(content.Cta);
        Assert.Equal("Reset your password", content.Cta!.Value.Label);
        Assert.Equal("https://site.test/reset?code=abc", content.Cta.Value.Url);
    }

    [Fact]
    public void BuildMessage_SetsHtmlBodyAndPlaintextAlternate()
    {
        var rendered = EmailTemplate.Render(new EmailContent
        {
            Title = "t",
            Heading = "h",
            Paragraphs = ["hello there"],
        }, Business());

        var settings = new EmailSettings { FromName = "CoinGenerators", FromAddress = "no-reply@coincreators.co.uk" };
        var msg = new EmailMessage
        {
            To = new[] { "to@example.test" },
            Subject = "Subject line",
            HtmlBody = rendered.Html,
            PlainText = rendered.Text,
        };

        var mime = MailKitEmailService.BuildMessage(msg, new[] { "to@example.test" }, settings);

        Assert.Equal("Subject line", mime.Subject);
        Assert.False(string.IsNullOrWhiteSpace(mime.HtmlBody));
        Assert.False(string.IsNullOrWhiteSpace(mime.TextBody)); // the plaintext alternate is attached
        Assert.Contains("hello there", mime.HtmlBody);
        Assert.Contains("hello there", mime.TextBody);
    }

    [Fact]
    public void BuildMessage_DerivesPlaintextFromHtmlWhenNoneSupplied()
    {
        var settings = new EmailSettings { FromName = "X", FromAddress = "x@x.test" };
        var msg = new EmailMessage
        {
            To = new[] { "to@example.test" },
            Subject = "s",
            HtmlBody = "<p>only html</p>",
            PlainText = null,
        };

        var mime = MailKitEmailService.BuildMessage(msg, new[] { "to@example.test" }, settings);

        Assert.False(string.IsNullOrWhiteSpace(mime.TextBody));
        Assert.Contains("only html", mime.TextBody);
    }
}
