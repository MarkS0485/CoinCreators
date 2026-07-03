using Foundry.Core.Services.Setup;

namespace Foundry.Core.Services.Web;

/// <summary>
/// The first-run HARD GATE. Until <see cref="ISetupStateService.IsCompleteAsync"/> reports complete, every
/// request that is not the setup wizard, the health probe, or a static asset is redirected (302) to
/// <c>/setup</c>. Once complete the middleware is a transparent pass-through whose only cost is the cached
/// boolean read on <see cref="ISetupStateService"/> (the singleton caches the sealed state, invalidated on a
/// settings write), so the steady-state overhead is negligible.
///
/// Registered immediately AFTER <c>UseRouting()</c> and BEFORE <c>UseAuthentication()</c>: the wizard creates
/// the first admin, so the gate cannot depend on an authenticated identity. Terminal when it redirects.
/// </summary>
public sealed class FirstRunGateMiddleware(RequestDelegate next, ISetupStateService setupState)
{
    /// <summary>
    /// Path prefixes that always pass through while setup is incomplete: the wizard itself, the health probe,
    /// and the static-asset roots. Kept consistent with the analytics middleware's skip-list.
    /// </summary>
    private static readonly string[] AllowPrefixes =
    {
        "/setup",
        // The Identity auth pages must stay reachable: when an admin already exists but is not signed in, the
        // wizard's post-admin steps bounce to /Identity/Account/Login  -  that page (and its POST) must pass.
        "/identity",
        "/health",
        "/_framework/",
        "/_vs/",
        "/css/",
        "/js/",
        "/lib/",
        "/vendor/",
        "/assets/",
        "/images/",
        "/img/",
        "/fonts/",
        "/favicon",
    };

    /// <summary>Static-file extensions that always pass through (CSS/JS/fonts/images/maps).</summary>
    private static readonly string[] AllowExtensions =
    {
        ".css", ".js", ".map", ".png", ".jpg", ".jpeg", ".gif", ".webp",
        ".svg", ".ico", ".woff", ".woff2", ".ttf", ".otf", ".webmanifest", ".json",
    };

    public async Task Invoke(HttpContext context)
    {
        // Cached boolean read once setup has sealed complete  -  no DB hit on the hot path.
        if (await setupState.IsCompleteAsync(context.RequestAborted))
        {
            await next(context);
            return;
        }

        var path = context.Request.Path.Value ?? "/";
        if (IsAllowed(path))
        {
            await next(context);
            return;
        }

        // Not complete + not an allow-listed path => send them to the wizard.
        context.Response.Redirect("/setup");
    }

    private static bool IsAllowed(string path)
    {
        var p = path.ToLowerInvariant();
        foreach (var pre in AllowPrefixes)
        {
            if (p.StartsWith(pre, StringComparison.Ordinal))
            {
                return true;
            }
        }
        foreach (var ext in AllowExtensions)
        {
            if (p.EndsWith(ext, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }
}

/// <summary>Pipeline helper for <see cref="FirstRunGateMiddleware"/>.</summary>
public static class FirstRunGateMiddlewareExtensions
{
    public static IApplicationBuilder UseFirstRunGate(this IApplicationBuilder app) =>
        app.UseMiddleware<FirstRunGateMiddleware>();
}
