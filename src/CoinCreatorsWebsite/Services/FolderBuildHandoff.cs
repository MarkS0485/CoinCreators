using System.Text.Json;
using System.Text.Json.Nodes;
using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models;
using CoinCreatorsWebsite.Models.Recipe;
using CoinCreatorsWebsite.Services.Recipe;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

// IOptionsMonitor is used to read the named BuildIntake/BuildOutput option sections.

namespace CoinCreatorsWebsite.Services;

/// <summary>Bound from the <c>BuildIntake</c> / <c>BuildOutput</c> config sections.</summary>
public sealed class BuildFolderOptions
{
    public string Path { get; set; } = string.Empty;
}

/// <summary>
/// Folder-convention implementation of <see cref="IBuildHandoff"/>. Writes a
/// recipe-shaped JSON file into <c>BuildIntake:Path</c> and reads artifacts back from
/// <c>BuildOutput:Path</c> under <c>{CoinRequestId}/</c>. A build failure is signalled
/// by a <c>FAILED</c> marker file in the request's output sub-folder.
/// </summary>
public sealed class FolderBuildHandoff : IBuildHandoff
{
    public const string FailureMarkerName = "FAILED";

    private static readonly JsonSerializerOptions RecipeFormJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string _intakePath;
    private readonly string _outputPath;
    private readonly RecipeAssembler _assembler;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<FolderBuildHandoff> _logger;

    public FolderBuildHandoff(
        IOptionsMonitor<BuildFolderOptions> options,
        RecipeAssembler assembler,
        IServiceScopeFactory scopeFactory,
        ILogger<FolderBuildHandoff> logger)
    {
        _intakePath = options.Get("BuildIntake").Path;
        _outputPath = options.Get("BuildOutput").Path;
        _assembler = assembler;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public async Task QueueAsync(CoinRequest request, CancellationToken ct = default)
    {
        Directory.CreateDirectory(_intakePath);

        // The full recipe was captured on submit as RecipeJson (a CoinRecipeForm). Re-hydrate it and
        // emit the canonical coincreators-recipe/v1 the build engine consumes via the assembler.
        var form = string.IsNullOrWhiteSpace(request.RecipeJson)
            ? new CoinRecipeForm()
            : JsonSerializer.Deserialize<CoinRecipeForm>(request.RecipeJson, RecipeFormJson) ?? new CoinRecipeForm();

        var recipeJson = _assembler.BuildJson(form);

        // Layer the order block (incl. the machine-readable flags) onto the recipe so downstream
        // systems read the commercial context directly from the handoff artifact.
        recipeJson = await AddOrderBlockAsync(request.Id, recipeJson, ct);

        var file = Path.Combine(_intakePath, $"request-{request.Id}.json");
        await File.WriteAllTextAsync(file, recipeJson, ct);
        _logger.LogInformation("Wrote build recipe for request {RequestId} to {File}", request.Id, file);
    }

    /// <summary>
    /// Adds an <c>order</c> object to the recipe JSON for the most recent order tied to this
    /// request: order number, product, totals, sats, rate, paid state, txid, and the canonical
    /// <c>flags</c> string. Best-effort — a missing order or a parse hiccup leaves the recipe as-is.
    /// </summary>
    private async Task<string> AddOrderBlockAsync(int coinRequestId, string recipeJson, CancellationToken ct)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var order = await db.Orders
                .AsNoTracking()
                .Where(o => o.CoinRequestId == coinRequestId)
                .OrderByDescending(o => o.CreatedUtc)
                .FirstOrDefaultAsync(ct);

            if (order is null)
            {
                return recipeJson;
            }

            var node = JsonNode.Parse(recipeJson);
            if (node is not JsonObject obj)
            {
                return recipeJson;
            }

            obj["order"] = new JsonObject
            {
                ["orderNumber"] = order.OrderNumber,
                ["invoiceNumber"] = order.InvoiceNumber,
                ["receiptNumber"] = order.ReceiptNumber,
                ["product"] = order.ProductCode.ToString(),
                ["modifications"] = order.ModificationCount,
                ["maintenance"] = order.MaintenancePlan.ToString(),
                ["currency"] = order.Currency,
                ["subtotalGbp"] = order.SubtotalGbp,
                ["totalGbp"] = order.TotalGbp,
                ["expectedSatoshis"] = order.ExpectedSatoshis,
                ["btcGbpRateUsed"] = order.BtcGbpRateUsed,
                ["status"] = order.Status.ToString(),
                ["paid"] = order.Status == OrderStatus.Paid,
                ["txid"] = order.TxId,
                // The compact key=value;… string OTHER SYSTEMS read ("flags at the end of the data").
                ["flags"] = string.IsNullOrEmpty(order.Flags) ? order.BuildFlags() : order.Flags,
            };

            return obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not attach order block to recipe for request {RequestId}", coinRequestId);
            return recipeJson;
        }
    }

    public IReadOnlyList<DiscoveredArtifact> DiscoverArtifacts(int coinRequestId)
    {
        var dir = Path.Combine(_outputPath, coinRequestId.ToString());
        if (!Directory.Exists(dir))
        {
            return Array.Empty<DiscoveredArtifact>();
        }

        var results = new List<DiscoveredArtifact>();
        foreach (var path in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(path);
            if (string.Equals(name, FailureMarkerName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var info = new FileInfo(path);
            var rel = Path.GetRelativePath(_outputPath, path).Replace('\\', '/');
            results.Add(new DiscoveredArtifact(name, rel, info.Length));
        }

        return results;
    }

    public bool HasFailureMarker(int coinRequestId)
    {
        var marker = Path.Combine(_outputPath, coinRequestId.ToString(), FailureMarkerName);
        return File.Exists(marker);
    }

    public string ResolveOutputPath(string relativePath)
        => Path.GetFullPath(Path.Combine(_outputPath, relativePath));
}
