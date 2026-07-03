using System.Security.Claims;
using Foundry.Core.Areas.Admin.Services;
using Foundry.Core.Models;
using Foundry.Core.Models.Setup;
using Foundry.Core.Services.Email;
using Foundry.Core.Services.Github;
using Foundry.Core.Services.Payments;
using Foundry.Core.Services.Settings;
using Foundry.Core.Services.Setup;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Controllers;

/// <summary>
/// The first-run setup wizard. NOT in an Area and NOT <c>[Authorize]</c>  -  on a fresh install no admin exists
/// yet, so the wizard must be reachable anonymously (the <see cref="Foundry.Core.Services.Web.FirstRunGateMiddleware"/>
/// funnels everything here until setup is complete).
///
/// SELF-SEALING: <see cref="OnActionExecutionAsync"/> 404s every action once <see cref="ISetupStateService"/>
/// reports complete, so the wizard vanishes the moment the site goes live. For the steps AFTER the admin account
/// is created, if an admin already exists but the caller is not an authenticated admin, the wizard bounces them
/// to the Identity login  -  so a second visitor can't drive someone else's half-finished setup.
///
/// Progress is persisted as you go (each POST writes its settings), so a refresh resumes where it left off.
/// </summary>
public sealed class SetupController(
    SettingsService settings,
    ISetupStateService setupState,
    IReadinessChecks readiness,
    UserManager<IdentityUser> userManager,
    RoleManager<IdentityRole> roleManager,
    SignInManager<IdentityUser> signInManager,
    IEmailService email,
    IOptionsMonitor<EmailSettings> emailOptions,
    IOptionsMonitor<Foundry.Core.Models.Business.BusinessOptions> businessOptions,
    IOptionsMonitor<GitHubOptions> gitHubOptions,
    GitHubTokenValidator gitHubTokenValidator,
    ISecretResolver secrets,
    ILogger<SetupController> logger) : Controller
{
    // ---- Self-sealing + post-admin step gating ----

    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        // Once setup is complete the wizard does not exist.
        if (await setupState.IsCompleteAsync(HttpContext.RequestAborted))
        {
            context.Result = NotFound();
            return;
        }

        // Steps from Business onward run AFTER an admin exists. If one does and the caller is not a signed-in
        // admin, send them to login  -  only the operator continues the wizard.
        var action = (context.ActionDescriptor as Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor)?.ActionName ?? string.Empty;
        if (RequiresAdmin(action) && await setupState.AnyAdminExistsAsync(HttpContext.RequestAborted))
        {
            var isAdmin = User.Identity?.IsAuthenticated == true && User.IsInRole(AdminOptions.RoleName);
            if (!isAdmin)
            {
                context.Result = Redirect($"/Identity/Account/Login?returnUrl={Uri.EscapeDataString(Request.Path + Request.QueryString)}");
                return;
            }
        }

        await next();
    }

    /// <summary>The Welcome + Admin steps run pre-admin; everything after requires the signed-in operator.</summary>
    private static bool RequiresAdmin(string action) => action switch
    {
        nameof(Index) or nameof(Welcome) or nameof(Admin) => false,
        _ => true,
    };

    // ---- Step 1: Welcome ----

    public IActionResult Index() => RedirectToAction(nameof(Welcome));

    [HttpGet]
    public async Task<IActionResult> Welcome(CancellationToken ct)
    {
        var report = await readiness.EvaluateAsync(ct);
        return View(report);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Begin() => RedirectToAction(nameof(Admin));

    // ---- Step 2: Admin account ----

    [HttpGet]
    public async Task<IActionResult> Admin(CancellationToken ct)
    {
        // If an admin already exists (and we got here as that admin), skip straight on.
        if (await setupState.AnyAdminExistsAsync(ct))
        {
            return RedirectToAction(nameof(Business));
        }
        return View(new SetupAdminModel());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Admin(SetupAdminModel form, CancellationToken ct)
    {
        // Backstop against anonymous takeover: once ANY admin exists, this step may only be driven by an
        // already-signed-in admin. The GET redirects away and OnActionExecutionAsync gates later steps,
        // but the first-admin POST must refuse too  -  otherwise a mis-reported "setup incomplete" flag
        // (cache bug, settings rollback, fresh DB on a live box) would reopen anonymous admin creation.
        if (await setupState.AnyAdminExistsAsync(ct))
        {
            var alreadyAdmin = User.Identity?.IsAuthenticated == true && User.IsInRole(AdminOptions.RoleName);
            if (!alreadyAdmin)
            {
                return Redirect($"/Identity/Account/Login?returnUrl={Uri.EscapeDataString("/Setup/Admin")}");
            }
            return RedirectToAction(nameof(Business)); // existing admin re-running the step: nothing to create
        }

        if (!ModelState.IsValid)
        {
            return View(form);
        }
        if (!string.Equals(form.Password, form.ConfirmPassword, StringComparison.Ordinal))
        {
            ModelState.AddModelError(nameof(form.ConfirmPassword), "The passwords do not match.");
            return View(form);
        }

        // Ensure the Admin role exists (mirror AdminSeeder) before assigning it.
        if (!await roleManager.RoleExistsAsync(AdminOptions.RoleName))
        {
            await roleManager.CreateAsync(new IdentityRole(AdminOptions.RoleName));
        }

        var user = await userManager.FindByEmailAsync(form.Email!);
        if (user is null)
        {
            user = new IdentityUser { UserName = form.Email, Email = form.Email, EmailConfirmed = true };
            var created = await userManager.CreateAsync(user, form.Password!);
            if (!created.Succeeded)
            {
                foreach (var e in created.Errors)
                {
                    ModelState.AddModelError(string.Empty, e.Description);
                }
                return View(form);
            }
        }
        else if (!user.EmailConfirmed)
        {
            user.EmailConfirmed = true;
            await userManager.UpdateAsync(user);
        }

        if (!await userManager.IsInRoleAsync(user, AdminOptions.RoleName))
        {
            await userManager.AddToRoleAsync(user, AdminOptions.RoleName);
        }

        // Append the email to the Admin:Emails allowlist so AdminSeeder keeps reconciling it on later boots.
        await AppendAdminEmailAsync(form.Email!, ct);

        await signInManager.SignInAsync(user, isPersistent: true);
        logger.LogInformation("First-run setup: created/assigned the first Admin account.");
        return RedirectToAction(nameof(Business));
    }

    // ---- Step 3: Business identity ----

    [HttpGet]
    public IActionResult Business()
    {
        var b = businessOptions.CurrentValue;
        return View(new SetupBusinessModel
        {
            Name = b.Name,
            Email = b.Email,
            Url = b.Url,
            Tagline = b.Tagline,
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Business(SetupBusinessModel form, CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            return View(form);
        }
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        await settings.SetAsync("Business:Name", form.Name?.Trim(), isSecret: false, userId, ct);
        await settings.SetAsync("Business:Email", form.Email?.Trim(), isSecret: false, userId, ct);
        await settings.SetAsync("Business:Url", form.Url?.Trim(), isSecret: false, userId, ct);
        await settings.SetAsync("Business:Tagline", form.Tagline?.Trim(), isSecret: false, userId, ct);
        return RedirectToAction(nameof(Email));
    }

    // ---- Step 4: Email / SMTP ----

    [HttpGet]
    public IActionResult Email()
    {
        var e = emailOptions.CurrentValue;
        return View(new SetupEmailModel
        {
            Host = e.Host,
            Port = e.Port,
            FromAddress = e.FromAddress,
            FromName = e.FromName,
            Username = e.Username,
            UseStartTls = e.UseStartTls,
            LogOnly = e.LogOnly,
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [ActionName("Email")]
    public async Task<IActionResult> EmailPost(SetupEmailModel form, string? action, CancellationToken ct)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);

        // "Skip" keeps the current (LogOnly) configuration and moves on.
        if (string.Equals(action, "skip", StringComparison.OrdinalIgnoreCase))
        {
            await settings.SetAsync("Email:LogOnly", "true", isSecret: false, userId, ct);
            return RedirectToAction(nameof(Payments));
        }

        await settings.SetAsync("Email:Host", form.Host?.Trim(), isSecret: false, userId, ct);
        await settings.SetAsync("Email:Port", form.Port.ToString(), isSecret: false, userId, ct);
        await settings.SetAsync("Email:FromAddress", form.FromAddress?.Trim(), isSecret: false, userId, ct);
        await settings.SetAsync("Email:FromName", form.FromName?.Trim(), isSecret: false, userId, ct);
        await settings.SetAsync("Email:Username", form.Username?.Trim(), isSecret: false, userId, ct);
        await settings.SetAsync("Email:UseStartTls", form.UseStartTls ? "true" : "false", isSecret: false, userId, ct);
        await settings.SetAsync("Email:LogOnly", form.LogOnly ? "true" : "false", isSecret: false, userId, ct);
        if (!string.IsNullOrEmpty(form.Password))
        {
            await settings.SetAsync("Email:Password", form.Password, isSecret: true, userId, ct);
        }

        // "Send test" stays on this step, sending to the signed-in admin with the just-saved settings.
        if (string.Equals(action, "test", StringComparison.OrdinalIgnoreCase))
        {
            await SendTestEmailAsync(ct);
            return RedirectToAction(nameof(Email));
        }

        return RedirectToAction(nameof(Payments));
    }

    // ---- Step 5: Payment addresses ----

    [HttpGet]
    public IActionResult Payments()
    {
        return View(new SetupPaymentsModel
        {
            BitcoinAddresses = JoinPool(PaymentCoin.Bitcoin),
            LitecoinAddresses = JoinPool(PaymentCoin.Litecoin),
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Payments(SetupPaymentsModel form, CancellationToken ct)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);

        var btc = BtcAddress.ValidPool(SplitLines(form.BitcoinAddresses), PaymentCoin.Bitcoin);
        var ltc = BtcAddress.ValidPool(SplitLines(form.LitecoinAddresses), PaymentCoin.Litecoin);

        // Surface how many of the pasted lines were rejected so the operator can fix typos.
        var btcTotal = SplitLines(form.BitcoinAddresses).Count;
        var ltcTotal = SplitLines(form.LitecoinAddresses).Count;
        if (btcTotal > 0 && btc.Count < btcTotal)
        {
            ModelState.AddModelError(nameof(form.BitcoinAddresses), $"{btcTotal - btc.Count} Bitcoin line(s) were not valid bc1... addresses and were ignored.");
        }
        if (ltcTotal > 0 && ltc.Count < ltcTotal)
        {
            ModelState.AddModelError(nameof(form.LitecoinAddresses), $"{ltcTotal - ltc.Count} Litecoin line(s) were not valid ltc1... addresses and were ignored.");
        }

        if (btc.Count == 0 && ltc.Count == 0)
        {
            ModelState.AddModelError(string.Empty, "Enter at least one valid receive address for Bitcoin or Litecoin to continue.");
            return View(form);
        }

        await settings.SetAsync("Payments:Bitcoin:Addresses", string.Join('\n', btc), isSecret: false, userId, ct);
        await settings.SetAsync("Payments:Bitcoin:Enabled", btc.Count > 0 ? "true" : "false", isSecret: false, userId, ct);
        await settings.SetAsync("Payments:Litecoin:Addresses", string.Join('\n', ltc), isSecret: false, userId, ct);
        await settings.SetAsync("Payments:Litecoin:Enabled", ltc.Count > 0 ? "true" : "false", isSecret: false, userId, ct);

        return RedirectToAction(nameof(Integrations));
    }

    // ---- Step 6: Integrations (optional, each card independently saveable) ----

    [HttpGet]
    public IActionResult Integrations()
    {
        var gh = gitHubOptions.CurrentValue;
        return View(new SetupIntegrationsModel
        {
            GitHubOrg = gh.Org == "REPLACE_WITH_ORG" ? string.Empty : gh.Org,
            GitHubHasToken = !string.IsNullOrWhiteSpace(secrets.Resolve("GitHub:Token", gh.TokenEnvVar)),
            DiscordEnabled = settings.GetBool("Discord:Enabled"),
            DiscordClientId = settings.Get("Discord:ClientId") ?? string.Empty,
            DiscordGuildId = settings.Get("Discord:GuildId") ?? string.Empty,
            DiscordRedirectUri = settings.Get("Discord:RedirectUri") ?? string.Empty,
            SlackEnabled = settings.GetBool("Slack:Enabled"),
            HyperstackEnabled = settings.GetBool("Hyperstack:Enabled"),
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Integrations(SetupIntegrationsModel form, string? card, CancellationToken ct)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);

        switch ((card ?? string.Empty).ToLowerInvariant())
        {
            case "github":
                if (!string.IsNullOrWhiteSpace(form.GitHubOrg))
                {
                    await settings.SetAsync("GitHub:Org", form.GitHubOrg.Trim(), isSecret: false, userId, ct);
                    await settings.SetAsync("GitHub:Enabled", "true", isSecret: false, userId, ct);
                }
                if (!string.IsNullOrEmpty(form.GitHubToken))
                {
                    await settings.SetAsync("GitHub:Token", form.GitHubToken, isSecret: true, userId, ct);
                }
                TempData["Message"] = "GitHub saved.";
                break;

            case "github-validate":
                await ValidateGitHubAsync(form.GitHubToken, ct);
                break;

            case "discord":
                await settings.SetAsync("Discord:Enabled", form.DiscordEnabled ? "true" : "false", isSecret: false, userId, ct);
                await settings.SetAsync("Discord:ClientId", form.DiscordClientId?.Trim(), isSecret: false, userId, ct);
                await settings.SetAsync("Discord:GuildId", form.DiscordGuildId?.Trim(), isSecret: false, userId, ct);
                await settings.SetAsync("Discord:RedirectUri", form.DiscordRedirectUri?.Trim(), isSecret: false, userId, ct);
                if (!string.IsNullOrEmpty(form.DiscordBotToken))
                {
                    await settings.SetAsync("Discord:BotToken", form.DiscordBotToken, isSecret: true, userId, ct);
                }
                if (!string.IsNullOrEmpty(form.DiscordClientSecret))
                {
                    await settings.SetAsync("Discord:ClientSecret", form.DiscordClientSecret, isSecret: true, userId, ct);
                }
                TempData["Message"] = "Discord saved.";
                break;

            case "slack":
                await settings.SetAsync("Slack:Enabled", form.SlackEnabled ? "true" : "false", isSecret: false, userId, ct);
                if (!string.IsNullOrEmpty(form.SlackToken))
                {
                    await settings.SetAsync("Slack:Token", form.SlackToken, isSecret: true, userId, ct);
                }
                TempData["Message"] = form.SlackTest ? "Slack saved  -  check the channel for the test message." : "Slack saved.";
                break;

            case "hyperstack":
                await settings.SetAsync("Hyperstack:Enabled", form.HyperstackEnabled ? "true" : "false", isSecret: false, userId, ct);
                if (!string.IsNullOrEmpty(form.HyperstackApiKey))
                {
                    await settings.SetAsync("Hyperstack:ApiKey", form.HyperstackApiKey, isSecret: true, userId, ct);
                }
                TempData["Message"] = "Hyperstack saved.";
                break;

            case "skip":
            default:
                return RedirectToAction(nameof(Features));
        }

        return RedirectToAction(nameof(Integrations));
    }

    // ---- Step 7: Features ----

    [HttpGet]
    public IActionResult Features()
    {
        return View(new SetupFeaturesModel
        {
            GitHub = settings.GetBool("GitHub:Enabled"),
            Compile = settings.GetBool("Compile:Enabled"),
            CoinUpdate = settings.GetBool("CoinUpdate:Enabled"),
            AutoScaling = settings.GetBool("AutoScaling:Enabled"),
            Reaper = settings.GetBool("Reaper:Enabled"),
            Backfill = settings.GetBool("Backfill:Enabled"),
            Planner = settings.GetBool("Planner:Enabled"),
            Maintenance = settings.GetBool("Maintenance:Enabled"),
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Features(SetupFeaturesModel form, CancellationToken ct)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        await settings.SetAsync("GitHub:Enabled", form.GitHub ? "true" : "false", isSecret: false, userId, ct);
        await settings.SetAsync("Compile:Enabled", form.Compile ? "true" : "false", isSecret: false, userId, ct);
        await settings.SetAsync("CoinUpdate:Enabled", form.CoinUpdate ? "true" : "false", isSecret: false, userId, ct);
        await settings.SetAsync("AutoScaling:Enabled", form.AutoScaling ? "true" : "false", isSecret: false, userId, ct);
        await settings.SetAsync("Reaper:Enabled", form.Reaper ? "true" : "false", isSecret: false, userId, ct);
        await settings.SetAsync("Backfill:Enabled", form.Backfill ? "true" : "false", isSecret: false, userId, ct);
        await settings.SetAsync("Planner:Enabled", form.Planner ? "true" : "false", isSecret: false, userId, ct);
        await settings.SetAsync("Maintenance:Enabled", form.Maintenance ? "true" : "false", isSecret: false, userId, ct);
        return RedirectToAction(nameof(Finish));
    }

    // ---- Step 8: Finish ----

    [HttpGet]
    public async Task<IActionResult> Finish(CancellationToken ct)
    {
        var report = await readiness.EvaluateAsync(ct);
        return View(report);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [ActionName("Finish")]
    public async Task<IActionResult> FinishPost(CancellationToken ct)
    {
        var report = await readiness.EvaluateAsync(ct);
        if (!report.RequiredMet)
        {
            // Block: the hard-required set is not met. Show the remaining gaps and let them go back.
            TempData["Error"] = "Setup is not complete yet  -  the required items below are still outstanding.";
            return View(nameof(Finish), report);
        }

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        await setupState.MarkCompleteAsync(userId, ct);
        logger.LogInformation("First-run setup marked complete.");
        return Redirect("/Admin");
    }

    // ---- Helpers ----

    private List<string> JoinPoolLines(PaymentCoin coin)
        => SplitLines(settings.Get($"Payments:{coin}:Addresses"));

    private string JoinPool(PaymentCoin coin)
        => string.Join('\n', JoinPoolLines(coin));

    private static List<string> SplitLines(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }
        return text.Replace("\r\n", "\n").Replace('\r', '\n')
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
    }

    /// <summary>Append an email to the newline-stored <c>Admin:Emails</c> list (de-duplicated, case-insensitive).</summary>
    private async Task AppendAdminEmailAsync(string emailAddress, CancellationToken ct)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var existing = SplitLines(settings.Get("Admin:Emails"));
        if (!existing.Any(e => string.Equals(e, emailAddress, StringComparison.OrdinalIgnoreCase)))
        {
            existing.Add(emailAddress.Trim());
            await settings.SetAsync("Admin:Emails", string.Join('\n', existing), isSecret: false, userId, ct);
        }
    }

    private async Task SendTestEmailAsync(CancellationToken ct)
    {
        var to = User.FindFirstValue(ClaimTypes.Email) ?? User.Identity?.Name;
        if (string.IsNullOrWhiteSpace(to))
        {
            TempData["Error"] = "Could not determine your email address to send a test to.";
            return;
        }
        try
        {
            var rendered = EmailTemplate.Render(
                new EmailContent
                {
                    Title = "Foundry setup test email",
                    Heading = "Test email",
                    Paragraphs =
                    [
                        "This is a test email from the first-run setup wizard.",
                        "If you can read this, your SMTP configuration is working correctly.",
                    ],
                    FooterNote = "Sent from the setup wizard.",
                },
                businessOptions.CurrentValue);

            await email.SendAsync(to, "Foundry setup test email", rendered.Html, rendered.Text, ct);
            TempData["Message"] = emailOptions.CurrentValue.LogOnly
                ? $"Email is in LogOnly mode  -  the test to {to} was logged, not sent."
                : $"Test email sent to {to}.";
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Setup test email failed.");
            TempData["Error"] = $"Test email failed: {ex.Message}";
        }
    }

    private async Task ValidateGitHubAsync(string? postedToken, CancellationToken ct)
    {
        var gh = gitHubOptions.CurrentValue;
        // Prefer a freshly-pasted token; otherwise validate whatever is currently resolved.
        var token = !string.IsNullOrEmpty(postedToken) ? postedToken : secrets.Resolve("GitHub:Token", gh.TokenEnvVar);
        var status = await gitHubTokenValidator.ValidateAsync(token, gh.Private, ct);
        var scopes = status.GrantedScopes.Length > 0 ? string.Join(", ", status.GrantedScopes) : "(none reported)";
        if (status.Classification == GitHubTokenClassification.Ok)
        {
            TempData["Message"] = $"GitHub PAT check: OK  -  least-privilege (granted: {scopes}).";
        }
        else
        {
            TempData["Error"] = $"GitHub PAT check: {status.Classification}. {status.Guidance}";
        }
    }
}
