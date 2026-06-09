// Themed override of the default Identity UI Lockout page.
// Logic mirrors the scaffolded Microsoft.AspNetCore.Identity.UI page; only the markup is restyled.
#nullable disable

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoinCreatorsWebsite.Areas.Identity.Pages.Account;

[AllowAnonymous]
public class LockoutModel : PageModel
{
    public void OnGet()
    {
    }
}
