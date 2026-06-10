using Foundry.Core.Areas.Admin.Models;
using Foundry.Core.Models.Build;
using Foundry.Core.Services.Build;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Foundry.Core.Areas.Admin.Controllers;

/// <summary>
/// Admin management of build boxes (RemoteServers): the in-app library (Internal, capacity fixed 1,
/// non-deletable, label-only edit) and remote Forge agents (capacity sized by hardware). List + Create /
/// Edit / Delete / Enable-Disable. The website is the orchestrator; the BuildScheduler assigns work
/// across these boxes.
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
public class RemoteServersController(
    RemoteServerService servers,
    ILogger<RemoteServersController> logger) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var all = await servers.ListAsync(ct);
        var rows = all
            .Select(s => new RemoteServerRow(
                Id: s.Id,
                Name: s.Name,
                Kind: s.Kind,
                AgentId: s.AgentId,
                Endpoint: s.Endpoint,
                Cores: s.Cores,
                RamGb: s.RamGb,
                Capacity: s.Capacity,
                InFlight: s.InFlight,
                FreeSlots: s.FreeSlots,
                Enabled: s.Enabled,
                Status: s.Status,
                LastHeartbeatUtc: s.LastHeartbeatUtc,
                AllowedVerbsCsv: s.AllowedVerbsCsv,
                AllowedBasesCsv: s.AllowedBasesCsv))
            .ToList();

        return View(new RemoteServersIndexViewModel(rows));
    }

    [HttpGet]
    public IActionResult Create()
        => View("Edit", new RemoteServerEditViewModel { IsNew = true, Enabled = true, AllowedBasesCsv = "*" });

    [HttpGet]
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var s = await servers.GetAsync(id, ct);
        if (s is null)
        {
            return NotFound();
        }
        return View(new RemoteServerEditViewModel
        {
            Id = s.Id,
            IsNew = false,
            IsInternal = s.Kind == RemoteServerKind.Internal,
            Name = s.Name,
            Endpoint = s.Endpoint,
            Cores = s.Cores,
            RamGb = s.RamGb,
            AllowedVerbsCsv = s.AllowedVerbsCsv,
            AllowedBasesCsv = s.AllowedBasesCsv,
            Enabled = s.Enabled,
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(RemoteServerEditViewModel form, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(form.Name))
        {
            ModelState.AddModelError(nameof(form.Name), "A server name is required.");
            return View("Edit", form);
        }

        if (form.IsNew)
        {
            try
            {
                await servers.CreateRemoteAsync(
                    form.Name, agentId: null, form.Endpoint, form.Cores, form.RamGb,
                    form.AllowedVerbsCsv, form.AllowedBasesCsv, form.Enabled, ct);
                TempData["Message"] = $"Build box '{form.Name}' created.";
            }
            catch (Exception ex)
            {
                // Most likely the unique-name constraint; surface a friendly message and redisplay.
                logger.LogWarning(ex, "Create build box failed");
                ModelState.AddModelError(string.Empty, "Could not create the server (is the name unique?).");
                return View("Edit", form);
            }
        }
        else
        {
            var ok = await servers.UpdateAsync(
                form.Id, form.Name, form.Endpoint, form.Cores, form.RamGb,
                form.AllowedVerbsCsv, form.AllowedBasesCsv, form.Enabled, ct);
            if (!ok)
            {
                return NotFound();
            }
            TempData["Message"] = $"Build box '{form.Name}' updated.";
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetEnabled(int id, bool enabled, CancellationToken ct)
    {
        var ok = await servers.SetEnabledAsync(id, enabled, ct);
        if (!ok)
        {
            return NotFound();
        }
        TempData["Message"] = enabled ? "Server enabled." : "Server disabled (no new work will be assigned).";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var ok = await servers.DeleteAsync(id, ct);
        TempData[ok ? "Message" : "Error"] = ok
            ? "Build box deleted."
            : "The in-app library cannot be deleted.";
        return RedirectToAction(nameof(Index));
    }
}
