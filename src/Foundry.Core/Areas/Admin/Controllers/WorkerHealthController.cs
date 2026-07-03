using Foundry.Core.Services.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Foundry.Core.Areas.Admin.Controllers;

/// <summary>
/// Live operational board for the background workers: each long-running hosted service beats once per loop
/// iteration into the <see cref="IWorkerHeartbeatRegistry"/>, and this page renders that snapshot  -  name,
/// last tick (relative, with a green/amber/red staleness dot), last status line, tick count and last error.
/// Read-only; the view auto-refreshes so an operator can watch the workers tick without reloading.
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
public class WorkerHealthController(IWorkerHeartbeatRegistry heartbeats) : Controller
{
    public IActionResult Index()
    {
        var workers = heartbeats.Snapshot()
            .OrderBy(w => w.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return View(workers);
    }
}
