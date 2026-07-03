using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Authorization;

namespace Foundry.Core.Areas.Admin.Services;

/// <summary>
/// Defence-in-depth: forces EVERY controller in the Admin area to require an authenticated user in the
/// <see cref="AdminOptions.RoleName"/> role  -  even if a future admin controller forgets its
/// <c>[Authorize(Roles = "Admin")]</c> attribute  -  so the area fails CLOSED rather than open.
///
/// A global <c>FallbackPolicy</c> would be wrong here: the site has a large ANONYMOUS public surface
/// (marketing, docs, status), so requiring auth everywhere would break it. This convention scopes the
/// guard to the Admin area only. The per-controller attributes stay; this is a belt-and-braces backstop.
/// </summary>
public sealed class AdminAreaAuthorizeConvention : IControllerModelConvention
{
    private static readonly AuthorizeFilter AdminFilter = new(
        new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireRole(AdminOptions.RoleName)
            .Build());

    public void Apply(ControllerModel controller)
    {
        var area = controller.Attributes.OfType<AreaAttribute>().FirstOrDefault()?.RouteValue;
        if (string.Equals(area, "Admin", StringComparison.OrdinalIgnoreCase))
        {
            controller.Filters.Add(AdminFilter);
        }
    }
}
