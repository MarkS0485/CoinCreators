using System.Diagnostics;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Foundry.Core.Models;
using Foundry.Core.Models.Business;
using Foundry.Core.Services.Email;

namespace Foundry.Core.Controllers;

public class HomeController(
    IEmailService email,
    IOptions<BusinessOptions> businessOptions,
    ILogger<HomeController> logger) : Controller
{
    private readonly BusinessOptions _business = businessOptions.Value;

    public IActionResult Index()
    {
        return View();
    }

    public IActionResult Features()
    {
        return View();
    }

    public IActionResult Pricing()
    {
        return View();
    }

    public IActionResult About()
    {
        return View();
    }

    [HttpGet]
    public IActionResult Contact()
    {
        return View(new ContactFormModel());
    }

    // Real server-side contact endpoint: validates, emails the configured Business address
    // via the same MailKit sender Identity uses, and re-renders the themed Contact page with
    // a success/error message. Replaces the old static mailto: form.
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("contact")]
    public async Task<IActionResult> Contact(ContactFormModel form, CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            return View(form);
        }

        var subject = string.IsNullOrWhiteSpace(form.Subject)
            ? $"[{form.EnquiryType}] Contact form message from {form.FullName}"
            : $"[{form.EnquiryType}] {form.Subject}";

        var rendered = EmailTemplate.Render(new EmailContent
        {
            Title = subject,
            Heading = "New contact form message",
            Preheader = $"[{form.EnquiryType}] From {form.FullName}: {form.Subject}",
            Details =
            [
                ("Enquiry type", form.EnquiryType),
                ("From", $"{form.FullName} <{form.Email}>"),
                ("Subject", form.Subject),
            ],
            Paragraphs = SplitParagraphs(form.Message),
            FooterNote = "This message was submitted through the website contact form.",
        }, _business);

        try
        {
            await email.SendAsync(
                to: _business.Email,
                subject: subject,
                htmlBody: rendered.Html,
                plainText: rendered.Text,
                ct: ct);

            TempData["ContactSuccess"] = "Thanks  -  your message has been sent. We'll get back to you shortly.";
            return RedirectToAction(nameof(Contact));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Contact form send failed for {Email}", form.Email);
            ModelState.AddModelError(string.Empty,
                "Sorry  -  we couldn't send your message right now. Please try again later or email us directly.");
            return View(form);
        }
    }

    // Split a free-text message into paragraphs on blank lines so the templated email keeps the
    // sender's structure (each line break becomes its own paragraph at minimum).
    private static IReadOnlyList<EmailParagraph> SplitParagraphs(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [new EmailParagraph("(no message)")];
        }
        return text
            .Replace("\r\n", "\n")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => new EmailParagraph(line))
            .ToList();
    }

    public IActionResult Security()
    {
        return View();
    }

    public IActionResult Faq()
    {
        return View();
    }

    public IActionResult Updates()
    {
        return View();
    }

    // Public release notes / changelog  -  versioned entries, current version = 1.0.0 RC1.
    public IActionResult Changelog()
    {
        return View();
    }

    // Forward-looking roadmap  -  where CoinCreators (powered by Forge) is now and what's next.
    public IActionResult Roadmap()
    {
        return View();
    }

    // "How we use Git"  -  the private-repo build/rebuild workflow, forking, and CI.
    public IActionResult GitWorkflow()
    {
        return View();
    }

    // The software stack behind the platform: CoinCreators (this site) and Forge (the generator
    // library). Identity/status come from TechCatalog.
    public IActionResult Software()
    {
        return View();
    }

    public IActionResult Privacy()
    {
        // The data controller's contact address is the configured Business email (single source of truth).
        ViewData["BusinessEmail"] = _business.Email;
        return View();
    }

    public IActionResult Terms()
    {
        return View();
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }
}

/// <summary>Bound model for the public Contact form (server-side, antiforgery-protected).</summary>
public sealed class ContactFormModel
{
    [Required, Display(Name = "Your name"), StringLength(120)]
    public string FullName { get; set; } = "";

    [Required, EmailAddress, Display(Name = "Email address"), StringLength(200)]
    public string Email { get; set; } = "";

    [Required, Display(Name = "Enquiry type"), StringLength(20)]
    public string EnquiryType { get; set; } = "Sales";

    [Required, Display(Name = "Subject"), StringLength(200)]
    public string Subject { get; set; } = "";

    [Required, Display(Name = "Message"), StringLength(5000)]
    public string Message { get; set; } = "";
}
