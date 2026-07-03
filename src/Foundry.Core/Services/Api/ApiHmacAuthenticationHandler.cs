using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Foundry.Core.Data;
using Foundry.Core.Services.Api.Hmac;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Services.Api;

/// <summary>
/// ASP.NET authentication handler for the <c>ApiHmac</c> scheme. Reads the <c>X-CC-*</c> headers,
/// reconstructs the canonical request (method, path, query, body), validates the HMAC signature +
/// skew + nonce via <see cref="HmacRequestValidator"/>, and on success builds an authenticated
/// principal with: NameIdentifier = reseller's OwnerUserId, a <c>reseller_id</c> claim, and the
/// <c>Whitelabel</c> role  -  so the reused build/order seams attribute work to the reseller.
/// Failures are surfaced as RFC7807 ProblemDetails 401 by <see cref="ApiHmacChallengeMiddleware"/>.
/// </summary>
public sealed class ApiHmacAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory loggerFactory,
    UrlEncoder encoder,
    HmacRequestValidator validator,
    AppDbContext db)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, loggerFactory, encoder)
{
    /// <summary>The scheme name used by <c>[Authorize(AuthenticationSchemes = ApiHmac.SchemeName)]</c>.</summary>
    public const string SchemeName = "ApiHmac";

    /// <summary>Items key carrying the failure code/detail to the challenge middleware for ProblemDetails.</summary>
    public const string FailureItemKey = "ApiHmac.Failure";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var req = Request;

        // Require HTTPS for any signed API call (signatures over plaintext defeat the purpose). Allow
        // plain HTTP ONLY from a genuine loopback connection (local dev / same-host probe)  -  never based
        // on the client-controllable Host header, which an attacker on a cleartext path could set to
        // "localhost" to strip the TLS requirement. Behind the reverse proxy X-Forwarded-Proto makes
        // IsHttps true for real clients (see UseForwardedHeaders), so this only ever admits true locals.
        var isLoopback = System.Net.IPAddress.IsLoopback(
            Context.Connection.RemoteIpAddress ?? System.Net.IPAddress.None);
        if (!req.IsHttps && !isLoopback)
        {
            return Fail(HmacError.MissingHeaders, "API requests must be made over HTTPS.");
        }

        var keyId = req.Headers[HmacHeaders.Key].ToString();
        var tsRaw = req.Headers[HmacHeaders.Timestamp].ToString();
        var nonce = req.Headers[HmacHeaders.Nonce].ToString();
        var sig = req.Headers[HmacHeaders.Signature].ToString();

        if (string.IsNullOrWhiteSpace(keyId) || string.IsNullOrWhiteSpace(tsRaw)
            || string.IsNullOrWhiteSpace(nonce) || string.IsNullOrWhiteSpace(sig))
        {
            return Fail(HmacError.MissingHeaders);
        }

        if (!long.TryParse(tsRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var unixTs))
        {
            return Fail(HmacError.MissingHeaders, "X-CC-Timestamp must be unix seconds.");
        }

        // Buffer the body so the canonical hash matches and the downstream action can still read it.
        req.EnableBuffering();
        byte[] body;
        using (var ms = new MemoryStream())
        {
            await req.Body.CopyToAsync(ms);
            body = ms.ToArray();
            req.Body.Position = 0;
        }

        var parts = new HmacRequestParts(req.Method, req.Path.Value ?? "/", req.QueryString.Value, body);
        var signature = new HmacSignature(keyId, unixTs, nonce, sig);

        var result = await validator.ValidateAsync(parts, signature, Context.RequestAborted);
        if (!result.Succeeded || result.Key is null)
        {
            return Fail(result.Error);
        }

        // Stamp LastSeenUtc (best-effort; never fail auth on a telemetry write).
        try
        {
            var reseller = await db.Resellers.FirstOrDefaultAsync(r => r.Id == result.Key.ResellerId, Context.RequestAborted);
            if (reseller is not null)
            {
                reseller.LastSeenUtc = DateTime.UtcNow;
                await db.SaveChangesAsync(Context.RequestAborted);
            }
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Could not stamp LastSeenUtc for reseller {ResellerId}", result.Key.ResellerId);
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, result.Key.OwnerUserId),
            new("reseller_id", result.Key.ResellerId.ToString(CultureInfo.InvariantCulture)),
            new(ClaimTypes.Role, ResellerService.Role),
        };
        var identity = new ClaimsIdentity(claims, SchemeName);
        var principal = new ClaimsPrincipal(identity);
        return AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName));
    }

    private AuthenticateResult Fail(HmacError error, string? overrideDetail = null)
    {
        var (code, detail) = HmacErrors.Describe(error);
        Context.Items[FailureItemKey] = (code, overrideDetail ?? detail);
        return AuthenticateResult.Fail(overrideDetail ?? detail);
    }

    /// <summary>On a 401 challenge, emit RFC7807 ProblemDetails with the stable HMAC error code.</summary>
    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.ContentType = "application/problem+json";

        var (code, detail) = Context.Items.TryGetValue(FailureItemKey, out var f) && f is ValueTuple<string, string> tuple
            ? (tuple.Item1, tuple.Item2)
            : ("security.hmac.unauthorized", "API authentication required (sign the request with your X-CC-* headers).");

        var json = $$"""
        {"type":"https://httpstatuses.com/401","title":"Unauthorized","status":401,"code":"{{code}}","detail":"{{detail}}"}
        """;
        await Response.WriteAsync(json, Encoding.UTF8);
    }
}
