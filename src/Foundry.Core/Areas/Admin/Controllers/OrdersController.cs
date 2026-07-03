using System.Globalization;
using System.Text.Json;
using Foundry.Core.Areas.Admin.Models;
using Foundry.Core.Data;
using Foundry.Core.Models;
using Foundry.Core.Models.Business;
using Foundry.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foundry.Core.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = "Admin")]
public class OrdersController(
    AppDbContext db,
    UserManager<IdentityUser> userManager,
    IBuildHandoff handoff,
    IOptions<BusinessOptions> businessOptions,
    ILogger<OrdersController> logger) : Controller
{
    private const int PageSize = 10;

    private readonly BusinessOptions _business = businessOptions.Value;

    private static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };

    public async Task<IActionResult> Index(CoinRequestStatus? status, CoinTier? tier, string? search, int page = 1)
    {
        if (page < 1)
        {
            page = 1;
        }

        var query = db.CoinRequests.AsNoTracking().AsQueryable();

        if (status is { } s)
        {
            query = query.Where(r => r.Status == s);
        }

        if (tier is { } t)
        {
            query = query.Where(r => r.Tier == t);
        }

        // Resolve search against name/ticker directly, and against owner email via a user-id prefilter.
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var matchedUserIds = await userManager.Users
                .Where(u => u.Email != null && u.Email.Contains(term))
                .Select(u => u.Id)
                .ToListAsync();

            query = query.Where(r =>
                r.Name.Contains(term) ||
                r.Ticker.Contains(term) ||
                matchedUserIds.Contains(r.OwnerUserId));
        }

        var total = await query.CountAsync();

        var page1 = await query
            .OrderByDescending(r => r.CreatedUtc)
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .Select(r => new { r.Id, r.Name, r.Ticker, r.Tier, r.Status, r.CreatedUtc, r.OwnerUserId })
            .ToListAsync();

        var emails = await ResolveEmailsAsync(page1.Select(o => o.OwnerUserId));

        // Latest commercial order per coin request on this page, for the GBP/flags columns.
        var requestIds = page1.Select(o => o.Id).ToList();
        var orders = await db.Orders
            .AsNoTracking()
            .Where(o => o.CoinRequestId != null && requestIds.Contains(o.CoinRequestId!.Value))
            .OrderByDescending(o => o.CreatedUtc)
            .ToListAsync();
        var ordersByRequest = orders
            .GroupBy(o => o.CoinRequestId!.Value)
            .ToDictionary(g => g.Key, g => g.First());

        var rows = page1
            .Select(o =>
            {
                ordersByRequest.TryGetValue(o.Id, out var ord);
                return new OrderRow(
                    o.Id, o.Name, o.Ticker, o.Tier, o.Status, o.CreatedUtc,
                    emails.GetValueOrDefault(o.OwnerUserId, "(unknown)"),
                    ord?.OrderNumber, ord?.TotalGbp, ord?.ProductCode, ord?.Status, ord?.Id);
            })
            .ToList();

        var vm = new OrdersIndexViewModel
        {
            Orders = rows,
            Status = status,
            Tier = tier,
            Search = search,
            Page = page,
            PageSize = PageSize,
            TotalCount = total,
        };

        return View(vm);
    }

    public async Task<IActionResult> Details(int id)
    {
        var request = await db.CoinRequests
            .AsNoTracking()
            .Include(r => r.Artifacts)
            .FirstOrDefaultAsync(r => r.Id == id);

        if (request is null)
        {
            return NotFound();
        }

        var ownerEmail = (await userManager.FindByIdAsync(request.OwnerUserId))?.Email ?? "(unknown)";

        var latestIntent = await db.PaymentIntents
            .AsNoTracking()
            .Where(i => i.CoinRequestId == id)
            .OrderByDescending(i => i.CreatedUtc)
            .FirstOrDefaultAsync();

        var order = await db.Orders
            .AsNoTracking()
            .Where(o => o.CoinRequestId == id)
            .OrderByDescending(o => o.CreatedUtc)
            .FirstOrDefaultAsync();

        var vm = new OrderDetailsViewModel
        {
            Request = request,
            OwnerEmail = ownerEmail,
            PrettyRecipeJson = PrettyPrint(request.RecipeJson),
            LatestIntent = latestIntent,
            Artifacts = request.Artifacts.OrderByDescending(a => a.CreatedUtc).ToList(),
            Order = order,
            SpecSummary = BuildSpecSummary(request),
        };

        return View(vm);
    }

    /// <summary>
    /// A structured, readable summary of the coin's headline spec knobs  -  the scalar columns
    /// captured on the request at submit. Only populated fields are surfaced, above the raw recipe JSON.
    /// </summary>
    private static IReadOnlyList<SpecField> BuildSpecSummary(CoinRequest r)
    {
        var fields = new List<SpecField>
        {
            new("Name", r.Name),
            new("Ticker", r.Ticker),
            new("Tier", r.Tier.Humanize()),
        };

        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                fields.Add(new SpecField(label, value));
            }
        }

        Add("Algorithm", r.Algorithm);
        Add("Difficulty algorithm", r.DifficultyAlgo);
        if (r.GenesisRewardSatoshis is { } reward)
        {
            Add("Block reward", reward.ToString("N0", CultureInfo.InvariantCulture) + " sat");
        }
        if (r.BlockSpacingSeconds is { } spacing)
        {
            Add("Block spacing", spacing.ToString("N0", CultureInfo.InvariantCulture) + " s");
        }
        if (r.MaxSupply is { } supply)
        {
            Add("Maximum supply", supply.ToString("N0", CultureInfo.InvariantCulture));
        }
        Add("Genesis message", r.PszTimestamp);
        Add("Network ports", r.NetworkPortsJson);
        Add("Special / scheduled rewards", r.SpecialRewards);
        Add("Random-reward blocks", r.RandomBlocks ? "Enabled" : null);
        Add("Extra spec notes", r.ExtraSpecNotes);
        if (r.UnsafeValueCount > 0)
        {
            Add("Unsafe values", $"{r.UnsafeValueCount} (override accepted: {(r.UnsafeDisclaimerAccepted ? "yes" : "no")})");
        }

        return fields;
    }

    // ---- Admin invoice / receipt (any customer's order; printable) ----

    /// <summary>
    /// Admin-scoped invoice for any customer's <see cref="Order"/> (no owner check). Loads the order
    /// with its coin spec and settling payment intent, resolves the owner email, and renders the
    /// printable <c>Invoice.cshtml</c>. The route id is the Order id.
    /// </summary>
    public Task<IActionResult> Invoice(int id) => RenderDocumentAsync(id, isReceipt: false);

    /// <summary>Admin-scoped receipt for a paid order (reuses the invoice document, receipt-styled).</summary>
    public Task<IActionResult> Receipt(int id) => RenderDocumentAsync(id, isReceipt: true);

    private async Task<IActionResult> RenderDocumentAsync(int id, bool isReceipt)
    {
        var order = await db.Orders
            .AsNoTracking()
            .Include(o => o.CoinRequest)
            .FirstOrDefaultAsync(o => o.Id == id);

        if (order is null)
        {
            return NotFound();
        }

        var intent = await db.PaymentIntents
            .AsNoTracking()
            .Where(i => i.OrderId == order.Id)
            .OrderByDescending(i => i.ConfirmedUtc ?? i.CreatedUtc)
            .FirstOrDefaultAsync();

        var ownerEmail = (await userManager.FindByIdAsync(order.OwnerUserId))?.Email ?? "(unknown)";

        var vm = new OrderDocumentAdminViewModel
        {
            IsReceipt = isReceipt,
            Order = order,
            Request = order.CoinRequest,
            Intent = intent,
            OwnerEmail = ownerEmail,
            Business = _business,
        };

        // One view renders both documents; the flag flips the heading + paid emphasis.
        return View("Invoice", vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Requeue(int id) => SetStatusAsync(id, CoinRequestStatus.Queued, "requeued");

    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> MarkReady(int id) => SetStatusAsync(id, CoinRequestStatus.Ready, "marked Ready");

    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> MarkFailed(int id) => SetStatusAsync(id, CoinRequestStatus.Failed, "marked Failed");

    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Cancel(int id) => SetStatusAsync(id, CoinRequestStatus.Expired, "cancelled");

    private async Task<IActionResult> SetStatusAsync(int id, CoinRequestStatus status, string verb)
    {
        var request = await db.CoinRequests.FirstOrDefaultAsync(r => r.Id == id);
        if (request is null)
        {
            return NotFound();
        }

        var previous = request.Status;
        request.Status = status;
        await db.SaveChangesAsync();

        logger.LogInformation("Admin {Admin} {Verb} order {OrderId} ({Previous} -> {Status})",
            User.Identity?.Name, verb, id, previous, status);

        TempData["Message"] = $"Order #{id} ({request.Name}) {verb}.";
        return RedirectToAction(nameof(Details), new { id });
    }

    private static string PrettyPrint(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return "(no recipe captured)";
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(doc.RootElement, PrettyJson);
        }
        catch (JsonException)
        {
            // Fall back to the raw text rather than failing the page.
            return json;
        }
    }

    private async Task<Dictionary<string, string>> ResolveEmailsAsync(IEnumerable<string> userIds)
    {
        var ids = userIds.Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<string, string>();
        }

        return await userManager.Users
            .Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.Email })
            .ToDictionaryAsync(u => u.Id, u => u.Email ?? "(no email)");
    }

    // Admin-scoped artifact download: no owner check and no demo-expiry block  -
    // operators can retrieve any customer's build for support/accounting.
    public async Task<IActionResult> Download(int id)
    {
        var artifact = await db.BuildArtifacts
            .Include(a => a.CoinRequest)
            .FirstOrDefaultAsync(a => a.Id == id);

        if (artifact is null || artifact.CoinRequest is null)
        {
            return NotFound();
        }

        var fullPath = handoff.ResolveOutputPath(artifact.RelativePath);
        if (!System.IO.File.Exists(fullPath))
        {
            TempData["Error"] = "That artifact is no longer available on disk.";
            return RedirectToAction(nameof(Details), new { id = artifact.CoinRequestId });
        }

        logger.LogInformation("Admin downloaded artifact {ArtifactId} for order {OrderId}", artifact.Id, artifact.CoinRequestId);
        // PhysicalFile owns its own stream lifetime (no CA2000) and supports range requests; the path is
        // system-generated and resolved + existence-checked above (admin-only action).
        return PhysicalFile(fullPath, "application/octet-stream", artifact.FileName);
    }
}
