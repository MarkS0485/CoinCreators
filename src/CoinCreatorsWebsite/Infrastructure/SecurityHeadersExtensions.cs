namespace CoinCreatorsWebsite.Infrastructure;

/// <summary>
/// High-value, theme-safe security hardening applied to every response.
///
/// IMPORTANT — CSP is deliberately RELAXED. The CoinGen theme and the
/// checkout / countdown / payment pages rely on many inline &lt;script&gt;/&lt;style&gt;
/// blocks and inline event handlers, so a strict (nonce/hash) policy that drops
/// 'unsafe-inline' would break the site. We KEEP the existing script/style
/// allowances and only ADD directives that do NOT depend on the inline-script
/// policy: frame-ancestors 'none', object-src 'none', base-uri 'self'.
/// Tighten to nonce/hash-based CSP only once inline JS/CSS is externalised.
/// </summary>
public static class SecurityHeadersExtensions
{
    /// <summary>
    /// Writes the static, response-wide security headers (X-Content-Type-Options,
    /// X-Frame-Options, Referrer-Policy, Permissions-Policy, COOP) and the relaxed
    /// CSP. Header writes are cheap and apply to every response, including static
    /// files, so this runs very early in the pipeline.
    /// </summary>
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app)
    {
        return app.Use(async (context, next) =>
        {
            var headers = context.Response.Headers;

            // MIME-sniffing protection.
            headers["X-Content-Type-Options"] = "nosniff";

            // Clickjacking protection. DENY (no framing at all) — the site is not
            // framed by itself or anyone. Reinforced by CSP frame-ancestors 'none'.
            headers["X-Frame-Options"] = "DENY";

            // Send origin (not full URL) cross-origin; full referrer same-origin.
            headers["Referrer-Policy"] = "strict-origin-when-cross-origin";

            // Disable powerful features the site does not use.
            headers["Permissions-Policy"] =
                "accelerometer=(), autoplay=(), camera=(), display-capture=(), " +
                "encrypted-media=(), fullscreen=(self), geolocation=(), gyroscope=(), " +
                "magnetometer=(), microphone=(), midi=(), payment=(), usb=()";

            // Process isolation: prevent cross-origin documents sharing a browsing
            // context group with ours.
            headers["Cross-Origin-Opener-Policy"] = "same-origin";

            // Relaxed CSP (see class remarks). The script-src / style-src allowances
            // are intentional and MUST stay 'unsafe-inline' for the theme to work.
            // frame-ancestors 'none', object-src 'none' and base-uri 'self' are
            // inline-policy-independent additions.
            headers["Content-Security-Policy"] =
                "default-src 'self'; " +
                "script-src 'self' 'unsafe-inline' 'unsafe-eval'; " +
                "style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; " +
                "img-src 'self' data: https:; " +
                "font-src 'self' data: https://fonts.gstatic.com; " +
                "connect-src 'self' https:; " +
                "object-src 'none'; " +
                "frame-ancestors 'none'; " +
                "base-uri 'self'; " +
                "form-action 'self'";

            await next();
        });
    }
}
