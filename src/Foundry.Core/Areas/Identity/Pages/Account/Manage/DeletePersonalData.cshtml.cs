// Themed override of the default Identity UI Manage/DeletePersonalData page.
// Logic mirrors the scaffolded Microsoft.AspNetCore.Identity.UI page so the password check,
// DeleteAsync call, sign-out, and redirect are exactly what Identity expects; only the
// .cshtml markup is restyled to the CoinGen theme.
#nullable disable

using System.ComponentModel.DataAnnotations;
using Foundry.Core.Data;
using Foundry.Core.Services.Discord;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Areas.Identity.Pages.Account.Manage;

public class DeletePersonalDataModel : PageModel
{
    private readonly UserManager<IdentityUser> _userManager;
    private readonly SignInManager<IdentityUser> _signInManager;
    private readonly AppDbContext _db;
    private readonly IDiscordClient _discord;
    private readonly ILogger<DeletePersonalDataModel> _logger;

    public DeletePersonalDataModel(
        UserManager<IdentityUser> userManager,
        SignInManager<IdentityUser> signInManager,
        AppDbContext db,
        IDiscordClient discord,
        ILogger<DeletePersonalDataModel> logger)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _db = db;
        _discord = discord;
        _logger = logger;
    }

    [BindProperty]
    public InputModel Input { get; set; }

    public class InputModel
    {
        [Required]
        [DataType(DataType.Password)]
        public string Password { get; set; }
    }

    public bool RequirePassword { get; set; }

    public async Task<IActionResult> OnGet()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null)
        {
            return NotFound($"Unable to load user with ID '{_userManager.GetUserId(User)}'.");
        }

        RequirePassword = await _userManager.HasPasswordAsync(user);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null)
        {
            return NotFound($"Unable to load user with ID '{_userManager.GetUserId(User)}'.");
        }

        RequirePassword = await _userManager.HasPasswordAsync(user);
        if (RequirePassword)
        {
            if (!await _userManager.CheckPasswordAsync(user, Input.Password))
            {
                ModelState.AddModelError(string.Empty, "Incorrect password.");
                return Page();
            }
        }

        var userId = await _userManager.GetUserIdAsync(user);

        // GDPR: remove the Discord link (and best-effort revoke the user's per-order ROLE assignments so they
        // lose channel access) before the account is deleted, so we stop processing their Discord id.
        var link = await _db.DiscordUserLinks.FirstOrDefaultAsync(l => l.UserId == userId);
        if (link is not null)
        {
            var roleIds = await _db.CoinRequests
                .Where(c => c.OwnerUserId == userId && c.DiscordRoleId != null)
                .Select(c => c.DiscordRoleId!)
                .ToListAsync();
            foreach (var roleId in roleIds)
                await _discord.RemoveMemberRoleAsync(link.DiscordUserId, roleId, default);

            _db.DiscordUserLinks.Remove(link);
            await _db.SaveChangesAsync();
        }

        var result = await _userManager.DeleteAsync(user);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"Unexpected error occurred deleting user.");
        }

        await _signInManager.SignOutAsync();

        _logger.LogInformation("User with ID '{UserId}' deleted themselves.", userId);

        return Redirect("~/");
    }
}
