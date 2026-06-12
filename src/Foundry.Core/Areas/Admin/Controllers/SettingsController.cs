using System.Security.Claims;
using Foundry.Core.Areas.Admin.Models;
using Foundry.Core.Services.Email;
using Foundry.Core.Services.Github;
using Foundry.Core.Services.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Areas.Admin.Controllers;

/// <summary>
/// Operator settings, edited at runtime and persisted to the DB (the <c>AppSetting</c> table) via
/// <see cref="SettingsService"/>. Edits apply live — the DB overlay re-runs and <c>IOptionsMonitor</c>
/// re-binds — with no redeploy. Secrets (SMTP token, optional GitHub PAT override) are stored encrypted
/// and NEVER sent to the view as plaintext: only a "set / not set" flag and a masked placeholder.
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
public class SettingsController(
    SettingsService settings,
    IEmailService email,
    IOptionsMonitor<EmailSettings> emailOptions,
    IOptionsMonitor<Foundry.Core.Models.Business.BusinessOptions> businessOptions,
    IOptionsMonitor<GitHubOptions> gitHubOptions,
    GitHubTokenValidator gitHubTokenValidator,
    ILogger<SettingsController> logger) : Controller
{
    public IActionResult Index()
    {
        return View(BuildViewModel());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(SettingsSaveModel form, CancellationToken ct)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var known = SettingsCatalog.Definitions.ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);
        var changed = 0;

        foreach (var item in form.Items ?? [])
        {
            if (string.IsNullOrWhiteSpace(item.Key) || !known.TryGetValue(item.Key, out var def))
            {
                continue; // ignore unknown / spoofed keys — only catalogue keys are writable
            }

            if (def.IsSecret)
            {
                // "empty = leave unchanged; non-empty = replace"; explicit Clear unsets it.
                if (item.Clear)
                {
                    await settings.SetAsync(def.Key, null, isSecret: true, userId, ct);
                    changed++;
                }
                else if (!string.IsNullOrEmpty(item.NewValue))
                {
                    await settings.SetAsync(def.Key, item.NewValue, isSecret: true, userId, ct);
                    changed++;
                }
            }
            else
            {
                // Normalise by field kind so what we persist round-trips cleanly through the overlay's
                // GetBool/Get readers and matches the effective value shown on reload.
                var value = def.Kind switch
                {
                    // A checkbox posts a hidden "false" plus (when ticked) "true"; the binder may hand us
                    // "true,false". Treat the presence of any "true" token as on, anything else as off,
                    // and ALWAYS store an explicit "true"/"false" so it round-trips.
                    SettingKind.Bool => ParseCheckbox(item.NewValue) ? "true" : "false",
                    SettingKind.Select when !IsAllowedChoice(def, item.NewValue) => def.Placeholder ?? item.NewValue,
                    _ => item.NewValue,
                };
                await settings.SetAsync(def.Key, value, isSecret: false, userId, ct);
                changed++;
            }
        }

        TempData["Message"] = changed > 0
            ? $"Saved {changed} setting(s). Changes apply immediately — no restart needed."
            : "No changes to save.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Send a test email to the signed-in admin using the current (overlaid) Email settings.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendTestEmail(CancellationToken ct)
    {
        var to = User.FindFirstValue(ClaimTypes.Email) ?? User.Identity?.Name;
        if (string.IsNullOrWhiteSpace(to))
        {
            TempData["Error"] = "Could not determine your email address to send a test to.";
            return RedirectToAction(nameof(Index));
        }

        try
        {
            var rendered = Foundry.Core.Services.Email.EmailTemplate.Render(
                new Foundry.Core.Services.Email.EmailContent
                {
                    Title = "Foundry test email",
                    Heading = "Test email",
                    Paragraphs =
                    [
                        "This is a test email from the admin Settings page.",
                        "If you can read this, your SMTP configuration is working correctly.",
                    ],
                    FooterNote = "Sent from the admin Settings page.",
                },
                businessOptions.CurrentValue);

            await email.SendAsync(to, "Foundry test email", rendered.Html, rendered.Text, ct);
            TempData["Message"] = emailOptions.CurrentValue.LogOnly
                ? $"Email is in LogOnly mode — the test to {to} was logged, not sent. Set a real SMTP token and turn LogOnly off for live sends."
                : $"Test email sent to {to}.";
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Settings test email failed.");
            TempData["Error"] = $"Test email failed: {ex.Message}";
        }
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Re-run the least-privilege GitHub PAT scope check against the currently resolved token.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RevalidateGitHubToken(CancellationToken ct)
    {
        var gh = gitHubOptions.CurrentValue;
        var token = settings.GetSecret("GitHub:Token")
                    ?? Environment.GetEnvironmentVariable(gh.TokenEnvVar);
        var status = await gitHubTokenValidator.ValidateAsync(token, gh.Private, ct);

        var scopes = status.GrantedScopes.Length > 0 ? string.Join(", ", status.GrantedScopes) : "(none reported)";
        if (status.Classification == GitHubTokenClassification.Ok)
        {
            TempData["Message"] = $"GitHub PAT check: OK — least-privilege (granted: {scopes}).";
        }
        else
        {
            TempData["Error"] = $"GitHub PAT check: {status.Classification}. {status.Guidance}";
        }
        return RedirectToAction(nameof(Index));
    }

    /// <summary>A checkbox group ("true"/"false", possibly "true,false") is on when any token parses true.</summary>
    private static bool ParseCheckbox(string? posted)
        => !string.IsNullOrEmpty(posted)
           && posted.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Any(t => bool.TryParse(t, out var b) && b);

    /// <summary>True when the posted value is one of the definition's allowed select choices.</summary>
    private static bool IsAllowedChoice(SettingDefinition def, string? posted)
        => def.Choices is not null
           && posted is not null
           && def.Choices.Contains(posted, StringComparer.OrdinalIgnoreCase);

    private SettingsViewModel BuildViewModel()
    {
        var groups = SettingsCatalog.Definitions
            .GroupBy(d => d.Group)
            .Select(g => new SettingsGroupViewModel
            {
                Name = g.Key,
                Items = g.Select(def =>
                {
                    var hasValue = def.IsSecret
                        ? !string.IsNullOrEmpty(settings.GetSecret(def.Key))
                        : !string.IsNullOrEmpty(settings.Get(def.Key));
                    return new SettingItemViewModel
                    {
                        Key = def.Key,
                        Label = def.Label,
                        Group = def.Group,
                        IsSecret = def.IsSecret,
                        Kind = def.Kind,
                        Choices = def.Choices ?? [],
                        HasValue = hasValue,
                        // SECRETS: never surface plaintext — value left empty, masked in the view.
                        // NON-secrets show the EFFECTIVE value (DB overlay over appsettings/env), exactly
                        // what the running app's IOptions sees — so e.g. the GitHub toggle matches config.
                        Value = def.IsSecret ? string.Empty : (settings.Get(def.Key) ?? string.Empty),
                        Placeholder = def.Placeholder,
                    };
                }).ToList(),
            })
            .ToList();

        return new SettingsViewModel { Groups = groups };
    }
}
