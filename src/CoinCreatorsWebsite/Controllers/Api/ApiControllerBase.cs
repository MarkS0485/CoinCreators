using System.Globalization;
using System.Security.Claims;
using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models.WhiteLabel;
using CoinCreatorsWebsite.Services.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CoinCreatorsWebsite.Controllers.Api;

/// <summary>
/// Shared base for the HMAC-authenticated <c>/api/v1</c> surface. All endpoints require the
/// <c>ApiHmac</c> scheme; responses are JSON and errors are RFC7807 <see cref="ProblemDetails"/>.
/// Exposes the authenticated reseller (resolved from the <c>reseller_id</c> claim).
/// </summary>
[ApiController]
[Authorize(AuthenticationSchemes = ApiHmacAuthenticationHandler.SchemeName)]
[Produces("application/json")]
public abstract class ApiControllerBase(AppDbContext db) : ControllerBase
{
    /// <summary>The shared database context for the authenticated API surface.</summary>
    protected AppDbContext Db { get; } = db;

    /// <summary>The authenticated reseller's internal id (from the <c>reseller_id</c> claim).</summary>
    protected int ResellerId
        => int.Parse(User.FindFirstValue("reseller_id") ?? "0", CultureInfo.InvariantCulture);

    /// <summary>The authenticated reseller's owning Identity user id.</summary>
    protected string OwnerUserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    /// <summary>Loads the authenticated reseller row (tracked), or null if it vanished.</summary>
    protected Task<Reseller?> LoadResellerAsync(CancellationToken ct = default)
        => Db.Resellers.FirstOrDefaultAsync(r => r.Id == ResellerId, ct);

    /// <summary>An RFC7807 problem result with a stable <c>code</c> extension.</summary>
    protected ObjectResult Problem(int status, string code, string detail)
    {
        var pd = new ProblemDetails
        {
            Status = status,
            Title = ReasonFor(status),
            Detail = detail,
            Type = $"https://httpstatuses.com/{status}",
        };
        pd.Extensions["code"] = code;
        return new ObjectResult(pd) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }

    private static string ReasonFor(int status) => status switch
    {
        400 => "Bad Request",
        402 => "Payment Required",
        403 => "Forbidden",
        404 => "Not Found",
        409 => "Conflict",
        429 => "Too Many Requests",
        _ => "Error",
    };
}
