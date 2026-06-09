using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Services.Api;
using Microsoft.AspNetCore.Mvc;

namespace CoinCreatorsWebsite.Controllers.Api;

/// <summary>The editable reseller business details for <c>PATCH /api/v1/account</c>.</summary>
public sealed class AccountPatchDto
{
    public string? BusinessName { get; set; }
}

/// <summary><c>/api/v1/account</c> — view + maintain the reseller's account and rotate the API key.</summary>
[Route("api/v1/account")]
public sealed class AccountApiController(AppDbContext db, ResellerService resellers) : ApiControllerBase(db)
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var r = await LoadResellerAsync(ct);
        if (r is null)
        {
            return Problem(403, "reseller.not-found", "Reseller account not found.");
        }
        return Ok(new
        {
            r.Id,
            r.BusinessName,
            apiKeyId = r.ApiKeyId,
            r.DiscountPercent,
            r.TokenBalance,
            r.Active,
            r.CreatedUtc,
            r.LastSeenUtc,
        });
    }

    [HttpPatch]
    public async Task<IActionResult> Patch([FromBody] AccountPatchDto? dto, CancellationToken ct)
    {
        var r = await LoadResellerAsync(ct);
        if (r is null)
        {
            return Problem(403, "reseller.not-found", "Reseller account not found.");
        }
        if (dto is not null && !string.IsNullOrWhiteSpace(dto.BusinessName))
        {
            r.BusinessName = dto.BusinessName.Trim();
            await Db.SaveChangesAsync(ct);
        }
        return Ok(new { r.Id, r.BusinessName });
    }

    /// <summary>Rotate the API secret. The new secret is returned ONCE in this response.</summary>
    [HttpPost("rotate-key")]
    public async Task<IActionResult> RotateKey(CancellationToken ct)
    {
        var r = await LoadResellerAsync(ct);
        if (r is null)
        {
            return Problem(403, "reseller.not-found", "Reseller account not found.");
        }
        var creds = await resellers.RotateKeyAsync(r, ct);
        return Ok(new
        {
            apiKeyId = creds.ApiKeyId,
            apiSecret = creds.ApiSecret,
            note = "Store this secret now — it will not be shown again.",
        });
    }
}
