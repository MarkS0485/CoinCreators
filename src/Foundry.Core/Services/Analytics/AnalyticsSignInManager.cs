using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Foundry.Core.Models.Analytics;
using Foundry.Core.Models.Business;
using Foundry.Core.Services.Email;

namespace Foundry.Core.Services.Analytics;

/// <summary>
/// Drop-in replacement for the default <see cref="SignInManager{TUser}"/> that
/// records every authentication outcome into the analytics pipeline. Identity
/// (and the scaffolded Razor pages) always go through this class, so we
/// instrument the entire surface — interactive password sign-in, external
/// schemes, two-factor, lockouts and sign-out — in one place.
/// </summary>
public class AnalyticsSignInManager : SignInManager<IdentityUser>
{
    private readonly IAnalyticsService _an;
    private readonly IHttpContextAccessor _http;
    private readonly IEmailService _email;
    private readonly BusinessOptions _business;

    public AnalyticsSignInManager(
        UserManager<IdentityUser> userManager,
        IHttpContextAccessor contextAccessor,
        IUserClaimsPrincipalFactory<IdentityUser> claimsFactory,
        IOptions<IdentityOptions> optionsAccessor,
        ILogger<SignInManager<IdentityUser>> logger,
        IAuthenticationSchemeProvider schemes,
        IUserConfirmation<IdentityUser> confirmation,
        IAnalyticsService an,
        IEmailService email,
        IOptions<BusinessOptions> business)
        : base(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
    {
        _an       = an;
        _http     = contextAccessor;
        _email    = email;
        _business = business.Value;
    }

    public override async Task<SignInResult> PasswordSignInAsync(string userName, string password, bool isPersistent, bool lockoutOnFailure)
    {
        var result = await base.PasswordSignInAsync(userName, password, isPersistent, lockoutOnFailure);
        await RecordLoginAsync(userName, result);
        return result;
    }

    public override async Task<SignInResult> PasswordSignInAsync(IdentityUser user, string password, bool isPersistent, bool lockoutOnFailure)
    {
        var result = await base.PasswordSignInAsync(user, password, isPersistent, lockoutOnFailure);
        await RecordLoginAsync(user.UserName ?? user.Email ?? "", result, user.Id);
        return result;
    }

    public override async Task<SignInResult> TwoFactorAuthenticatorSignInAsync(string code, bool isPersistent, bool rememberClient)
    {
        var result = await base.TwoFactorAuthenticatorSignInAsync(code, isPersistent, rememberClient);
        await RecordEventAsync(result.Succeeded ? "TwoFactorSuccess" : "TwoFactorFailed", null, null);
        return result;
    }

    public override async Task<SignInResult> TwoFactorRecoveryCodeSignInAsync(string recoveryCode)
    {
        var result = await base.TwoFactorRecoveryCodeSignInAsync(recoveryCode);
        await RecordEventAsync(result.Succeeded ? "RecoveryCodeSuccess" : "RecoveryCodeFailed", null, null);
        return result;
    }

    public override async Task SignOutAsync()
    {
        var ctx = _http.HttpContext;
        var email = ctx?.User.Identity?.Name;
        var uid   = ctx?.User.FindFirstValue(ClaimTypes.NameIdentifier);
        await base.SignOutAsync();
        await RecordEventAsync("LoggedOut", email, uid);
    }

    private async Task RecordLoginAsync(string attemptedEmail, SignInResult result, string? userId = null)
    {
        string evt;
        string? reason = null;
        if (result.Succeeded)       evt = "LoginSuccess";
        else if (result.IsLockedOut) { evt = "LoginLockedOut"; reason = "lockout"; }
        else if (result.IsNotAllowed){ evt = "LoginNotAllowed"; reason = "not-confirmed-or-disallowed"; }
        else if (result.RequiresTwoFactor) { evt = "LoginRequiresTwoFactor"; }
        else                        { evt = "LoginFailed"; reason = "bad-credentials"; }

        if (userId is null && result.Succeeded)
        {
            var u = await UserManager.FindByNameAsync(attemptedEmail) ?? await UserManager.FindByEmailAsync(attemptedEmail);
            userId = u?.Id;
        }

        await RecordEventAsync(evt, attemptedEmail, userId, reason);

        // If the user just signed in, promote their analytics session and try to
        // backfill any prior anonymous sessions for the same browser (visitor
        // cookie). On a shared browser where a *different* user previously
        // signed in we instead rotate the visitor cookie so lineages don't mix.
        if (result.Succeeded && !string.IsNullOrEmpty(userId) && _http.HttpContext is { } ctx)
        {
            try
            {
                var session = await _an.EnsureSessionAsync(ctx);
                _an.MarkSessionUser(session.SessionId, userId, attemptedEmail);
                await BackfillOrRotateVisitorAsync(ctx, session.SessionId, userId, attemptedEmail);
            }
            catch { /* never break sign-in */ }
        }

        if (result.Succeeded)
        {
            FireLoginNotification(attemptedEmail, userId);
        }
    }

    // Fire-and-forget operator alert on successful login. Captures the request
    // context now (IP / UA) so the background task doesn't reach back into a
    // disposed HttpContext. SMTP latency or failure never blocks auth.
    private void FireLoginNotification(string attemptedEmail, string? userId)
    {
        var ctx = _http.HttpContext;
        var ip  = ctx?.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var ua  = ctx?.Request.Headers.UserAgent.ToString()  ?? "";
        var nowUtc = DateTime.UtcNow;
        // Recipient + naming come from the configured business identity — never hardcoded.
        var operatorTo = _business.Email;
        var businessName = _business.Name;

        _ = Task.Run(async () =>
        {
            try
            {
                var safeEmail = System.Net.WebUtility.HtmlEncode(attemptedEmail);
                var safeIp    = System.Net.WebUtility.HtmlEncode(ip);
                var safeUa    = System.Net.WebUtility.HtmlEncode(ua);
                var safeUid   = System.Net.WebUtility.HtmlEncode(userId ?? "");
                var safeName  = System.Net.WebUtility.HtmlEncode(businessName);

                var html =
                    "<p>A user just signed in to the " + safeName + " website.</p>" +
                    "<table style=\"font-size:13px;border-collapse:collapse;\">" +
                    "<tr><td style=\"padding:4px 12px 4px 0;color:#6b7280;\">Email</td><td style=\"padding:4px 0;\"><strong>" + safeEmail + "</strong></td></tr>" +
                    "<tr><td style=\"padding:4px 12px 4px 0;color:#6b7280;\">User&nbsp;ID</td><td style=\"padding:4px 0;font-family:monospace;font-size:11px;\">" + safeUid + "</td></tr>" +
                    "<tr><td style=\"padding:4px 12px 4px 0;color:#6b7280;\">IP</td><td style=\"padding:4px 0;font-family:monospace;\">" + safeIp + "</td></tr>" +
                    "<tr><td style=\"padding:4px 12px 4px 0;color:#6b7280;\">User&nbsp;agent</td><td style=\"padding:4px 0;font-family:monospace;font-size:11px;\">" + safeUa + "</td></tr>" +
                    "<tr><td style=\"padding:4px 12px 4px 0;color:#6b7280;\">When</td><td style=\"padding:4px 0;\">" + nowUtc.ToString("yyyy-MM-dd HH:mm:ss") + " UTC</td></tr>" +
                    "</table>";
                var plain =
                    "Sign-in to the " + businessName + " website.\n" +
                    "Email: " + attemptedEmail + "\n" +
                    "User ID: " + (userId ?? "") + "\n" +
                    "IP: " + ip + "\n" +
                    "User agent: " + ua + "\n" +
                    "When: " + nowUtc.ToString("yyyy-MM-dd HH:mm:ss") + " UTC";

                await _email.SendAsync(operatorTo, businessName + " - Sign-in: " + attemptedEmail, html, plain);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Sign-in notification email failed for {Email}", attemptedEmail);
            }
        });
    }

    private async Task BackfillOrRotateVisitorAsync(HttpContext ctx, Guid sessionId, string userId, string attemptedEmail)
    {
        if (!ctx.Request.Cookies.TryGetValue(AnalyticsService.VisitorCookieName, out var raw) ||
            !Guid.TryParse(raw, out var vid))
        {
            return;
        }

        var lastUid = await _an.GetLastUserIdForVisitorAsync(vid);
        if (lastUid is not null && !string.Equals(lastUid, userId, StringComparison.Ordinal))
        {
            // Different user signing in on the same browser — rotate the cookie
            // so future activity starts a fresh visitor lineage. Skip backfill;
            // any pre-login anon sessions stay anonymous rather than getting
            // incorrectly attributed to the new user.
            _an.RotateVisitorCookie(ctx);
            _an.EnqueueLogin(new AnalyticsLogin
            {
                SessionId      = sessionId,
                OccurredUtc    = DateTime.UtcNow,
                Event          = "VisitorRotated",
                AttemptedEmail = attemptedEmail,
                UserId         = userId,
                Reason         = "different-prior-user",
                IpAddress      = ctx.Connection.RemoteIpAddress?.ToString(),
                UserAgent      = ctx.Request.Headers.UserAgent.ToString(),
            });
            return;
        }

        var linked = await _an.BackfillVisitorAsync(vid, userId, attemptedEmail);
        if (linked > 0)
        {
            _an.EnqueueLogin(new AnalyticsLogin
            {
                SessionId      = sessionId,
                OccurredUtc    = DateTime.UtcNow,
                Event          = "VisitorBackfill",
                AttemptedEmail = attemptedEmail,
                UserId         = userId,
                Reason         = $"linked={linked}",
                IpAddress      = ctx.Connection.RemoteIpAddress?.ToString(),
                UserAgent      = ctx.Request.Headers.UserAgent.ToString(),
            });
        }
    }

    private async Task RecordEventAsync(string evt, string? attemptedEmail, string? userId, string? reason = null)
    {
        try
        {
            var ctx = _http.HttpContext;
            Guid? sid = null;
            if (ctx is not null)
            {
                try
                {
                    var s = await _an.EnsureSessionAsync(ctx);
                    sid = s.SessionId;
                }
                catch { }
            }

            _an.EnqueueLogin(new AnalyticsLogin
            {
                SessionId      = sid,
                OccurredUtc    = DateTime.UtcNow,
                Event          = evt,
                AttemptedEmail = attemptedEmail,
                UserId         = userId,
                Reason         = reason,
                IpAddress      = ctx?.Connection.RemoteIpAddress?.ToString(),
                UserAgent      = ctx?.Request.Headers.UserAgent.ToString(),
            });
        }
        catch { /* swallow — must never break auth */ }
    }
}
