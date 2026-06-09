using CoinCreatorsWebsite.Areas.Admin.Models;
using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Models;
using CoinCreatorsWebsite.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoinCreatorsWebsite.Areas.Admin.Controllers;

/// <summary>
/// SCAFFOLD. Shows build-relevant orders and a light peek at the intake/output folders.
/// Deeper build telemetry (per-build logs, durations, engine heartbeat) is TODO.
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
public class BuildsController(
    AppDbContext db,
    IOptionsMonitor<BuildFolderOptions> buildFolders) : Controller
{
    private static readonly CoinRequestStatus[] BuildStates =
    [
        CoinRequestStatus.Queued,
        CoinRequestStatus.Building,
        CoinRequestStatus.Ready,
        CoinRequestStatus.Failed,
    ];

    public async Task<IActionResult> Index()
    {
        var orders = await db.CoinRequests
            .AsNoTracking()
            .Where(r => BuildStates.Contains(r.Status))
            .OrderByDescending(r => r.CreatedUtc)
            .Select(r => new
            {
                r.Id, r.Name, r.Ticker, r.Tier, r.Status, r.CreatedUtc,
                Artifact = r.Artifacts
                    .OrderByDescending(a => a.CreatedUtc)
                    .Select(a => new { a.FileName, a.SizeBytes })
                    .FirstOrDefault(),
            })
            .ToListAsync();

        var rows = orders
            .Select(o => new BuildRow(
                o.Id, o.Name, o.Ticker, o.Tier, o.Status, o.CreatedUtc,
                o.Artifact?.FileName, o.Artifact?.SizeBytes))
            .ToList();

        var intakePath = buildFolders.Get("BuildIntake").Path;
        var outputPath = buildFolders.Get("BuildOutput").Path;

        var vm = new BuildsViewModel
        {
            Builds = rows,
            IntakePath = intakePath,
            IntakeExists = Directory.Exists(intakePath),
            IntakeFiles = ListFiles(intakePath),
            OutputPath = outputPath,
            OutputExists = Directory.Exists(outputPath),
            OutputFiles = ListFiles(outputPath),
        };

        return View(vm);
    }

    private static IReadOnlyList<FolderFile> ListFiles(string path)
    {
        if (!Directory.Exists(path))
        {
            return [];
        }

        try
        {
            return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                .Select(p => new FileInfo(p))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(100)
                .Select(f => new FolderFile(
                    Path.GetRelativePath(path, f.FullName).Replace('\\', '/'),
                    f.Length,
                    f.LastWriteTimeUtc))
                .ToList();
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }
}
