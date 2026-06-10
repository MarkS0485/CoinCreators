using System.Diagnostics;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using CoinCreatorsWebsite.Models;
using CoinCreatorsWebsite.Models.Business;
using CoinCreatorsWebsite.Services.Email;

namespace CoinCreatorsWebsite.Controllers;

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
    public async Task<IActionResult> Contact(ContactFormModel form, CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            return View(form);
        }

        var subject = string.IsNullOrWhiteSpace(form.Subject)
            ? $"Contact form message from {form.FullName}"
            : $"[Contact] {form.Subject}";

        var html =
            $"<p><strong>From:</strong> {System.Net.WebUtility.HtmlEncode(form.FullName)} " +
            $"&lt;{System.Net.WebUtility.HtmlEncode(form.Email)}&gt;</p>" +
            $"<p><strong>Subject:</strong> {System.Net.WebUtility.HtmlEncode(form.Subject)}</p>" +
            $"<hr/><p>{System.Net.WebUtility.HtmlEncode(form.Message).Replace("\n", "<br/>")}</p>";

        try
        {
            await email.SendAsync(
                to: _business.Email,
                subject: subject,
                htmlBody: html,
                plainText: $"From: {form.FullName} <{form.Email}>\nSubject: {form.Subject}\n\n{form.Message}",
                ct: ct);

            TempData["ContactSuccess"] = "Thanks — your message has been sent. We'll get back to you shortly.";
            return RedirectToAction(nameof(Contact));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Contact form send failed for {Email}", form.Email);
            ModelState.AddModelError(string.Empty,
                "Sorry — we couldn't send your message right now. Please try again later or email us directly.");
            return View(form);
        }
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

    // Public release notes / changelog — versioned entries, current version = v0.9.98.
    public IActionResult Changelog()
    {
        return View();
    }

    // Forward-looking roadmap — where CoinGenerators (powered by Forge) is now and what's next.
    public IActionResult Roadmap()
    {
        return View();
    }

    // "How we use Git" — the private-repo build/rebuild workflow, forking, and CI.
    public IActionResult GitWorkflow()
    {
        return View();
    }

    // Additional software (web wallet / stake-pool & masternode / exchange / prediction market).
    public IActionResult OtherSoftware()
    {
        return View();
    }

    // The software stack behind the platform, by name: CoinCreators (this site),
    // Forge (the generator library), and the JACK suite (JACK.FrontEnd over JACK.Core).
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

    [Required, Display(Name = "Subject"), StringLength(200)]
    public string Subject { get; set; } = "";

    [Required, Display(Name = "Message"), StringLength(5000)]
    public string Message { get; set; } = "";
}
