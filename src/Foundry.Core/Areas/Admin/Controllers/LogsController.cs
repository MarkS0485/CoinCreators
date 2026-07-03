using Foundry.Core.Areas.Admin.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Foundry.Core.Areas.Admin.Controllers;

/// <summary>
/// Read-only viewer for the Serilog daily rolling files (<c>foundry-YYYYMMDD.log</c>). Resolves the SAME log
/// directory Program.cs configures (<c>Serilog:LogDir</c>, default ContentRoot-relative <c>logs/</c>), lists
/// the available files newest-first, and tails the selected (or most recent) file with an optional level
/// filter (INF/WRN/ERR  -  a simple substring match on the Serilog line). <see cref="Tail"/> returns the last N
/// lines as JSON for the view's live poll. Every file is opened with <see cref="FileShare.ReadWrite"/> so a
/// read never locks Serilog's writer.
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
public class LogsController(IConfiguration configuration, IHostEnvironment environment) : Controller
{
    private const int DefaultTailLines = 500;

    /// <summary>Mirror of the Program.cs log-dir resolution (Serilog:LogDir, default ContentRoot/logs).</summary>
    private string LogDir
    {
        get
        {
            var dir = configuration["Serilog:LogDir"] ?? "logs";
            if (!Path.IsPathRooted(dir))
            {
                dir = Path.Combine(environment.ContentRootPath, dir);
            }
            return dir;
        }
    }

    public IActionResult Index(string? file, string? level)
    {
        var files = ListLogFiles();

        // Pick the requested file when it is a known log in the dir; otherwise the newest.
        var selected = files.FirstOrDefault(f => string.Equals(f, file, StringComparison.OrdinalIgnoreCase))
                       ?? files.FirstOrDefault();

        var lines = selected is null
            ? []
            : FilterByLevel(TailFile(Path.Combine(LogDir, selected), DefaultTailLines), level);

        var vm = new LogsViewModel(
            Files: files,
            SelectedFile: selected,
            Level: NormaliseLevel(level),
            Lines: lines,
            LogDir: LogDir);

        return View(vm);
    }

    /// <summary>
    /// Live-poll endpoint: the last <paramref name="lines"/> of <paramref name="file"/> (filtered by
    /// <paramref name="level"/>), as JSON. Read-only and share-safe. Returns an empty array (never 500) when
    /// the file is unknown or unreadable so the poller degrades quietly.
    /// </summary>
    [HttpGet]
    public IActionResult Tail(string? file, string? level, int lines = DefaultTailLines)
    {
        var files = ListLogFiles();
        var selected = files.FirstOrDefault(f => string.Equals(f, file, StringComparison.OrdinalIgnoreCase))
                       ?? files.FirstOrDefault();
        if (selected is null)
        {
            return Json(new { file = (string?)null, lines = Array.Empty<string>() });
        }

        var clamped = Math.Clamp(lines, 1, 5000);
        var tail = FilterByLevel(TailFile(Path.Combine(LogDir, selected), clamped), level);
        return Json(new { file = selected, lines = tail });
    }

    /// <summary>Available <c>foundry-*.log</c> files in the log dir, newest first. Empty when the dir is absent.</summary>
    private List<string> ListLogFiles()
    {
        try
        {
            if (!Directory.Exists(LogDir))
            {
                return [];
            }
            return new DirectoryInfo(LogDir)
                .EnumerateFiles("foundry-*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Select(f => f.Name)
                .ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>
    /// The last <paramref name="maxLines"/> lines of a file, opened share-read-write so it never locks the
    /// Serilog writer. Reads the whole file (daily logs stay modest) then keeps the tail. Returns an empty
    /// list on any IO error rather than throwing.
    /// </summary>
    private static List<string> TailFile(string path, int maxLines)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            var all = new List<string>();
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                all.Add(line);
            }
            return all.Count <= maxLines ? all : all.GetRange(all.Count - maxLines, maxLines);
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>
    /// Keep only lines matching the level filter (INF/WRN/ERR) by substring on the Serilog level token (e.g.
    /// <c>[ERR]</c> / <c>ERROR</c>). A null/"all" filter passes everything through unchanged.
    /// </summary>
    private static List<string> FilterByLevel(List<string> lines, string? level)
    {
        var norm = NormaliseLevel(level);
        if (norm is null)
        {
            return lines;
        }
        return lines.Where(l => l.Contains(norm, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>Map a requested level to the token searched for, or null for "all".</summary>
    private static string? NormaliseLevel(string? level) => (level ?? "").Trim().ToUpperInvariant() switch
    {
        "INF" or "INFO" or "INFORMATION" => "INF",
        "WRN" or "WARN" or "WARNING" => "WRN",
        "ERR" or "ERROR" or "FATAL" => "ERR",
        _ => null,
    };
}
