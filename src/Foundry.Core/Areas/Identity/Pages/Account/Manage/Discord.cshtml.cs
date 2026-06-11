// Manage-section page for linking a Discord account. The actual OAuth round-trip + unlink live in
// DiscordOAuthController (stable /discord/* routes that match the registered redirect URI); this page only
// renders status and links to those actions.
#nullable disable

using Foundry.Core.Data;
using Foundry.Core.Models.Discord;
using Foundry.Core.Services.Discord;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Core.Areas.Identity.Pages.Account.Manage;

public class DiscordModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly IDiscordOAuthService _oauth;
    private readonly UserManager<IdentityUser> _userManager;

    public DiscordModel(AppDbContext db, IDiscordOAuthService oauth, UserManager<IdentityUser> userManager)
    {
        _db = db;
        _oauth = oauth;
        _userManager = userManager;
    }

    [TempData]
    public string StatusMessage { get; set; }

    public bool OAuthEnabled { get; set; }
    public bool IsConnected { get; set; }
    public string DiscordUsername { get; set; }
    public string DiscordUserId { get; set; }
    public bool GuildMember { get; set; }
    public int ChannelCount { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var userId = _userManager.GetUserId(User);
        if (userId is null)
            return NotFound();

        OAuthEnabled = _oauth.Enabled;

        DiscordUserLink link = await _db.DiscordUserLinks.FirstOrDefaultAsync(l => l.UserId == userId);
        if (link is not null)
        {
            IsConnected = true;
            DiscordUsername = link.DiscordUsername;
            DiscordUserId = link.DiscordUserId;
            GuildMember = link.GuildMember;
        }

        ChannelCount = await _db.CoinRequests.CountAsync(c => c.OwnerUserId == userId && c.DiscordChannelId != null);
        return Page();
    }
}
