using System.Reflection;
using Foundry.Core.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace Foundry.Core.Tests;

/// <summary>
/// Production-safety guards added by the defensive-coding pass:
/// (1) the state-changing coin POST actions carry <see cref="ValidateAntiForgeryTokenAttribute"/>
/// (the e2e seam that stripped them must never ship);
/// (2) the payment-skipping test auto-complete seam is a HARD no-op in the Production environment
/// regardless of the Testing:AutoCompleteOnSubmit flag.
/// </summary>
public sealed class HardeningGuardsTests
{
    private static bool HasAntiForgery(MethodInfo m)
        => m.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>() is not null;

    private static bool HasHttpPost(MethodInfo m)
        => m.GetCustomAttribute<HttpPostAttribute>() is not null;

    /// <summary>The [HttpPost] overload of an action (an action name may have both a GET and POST overload).</summary>
    private static MethodInfo PostAction(string name)
        => typeof(CoinsController)
               .GetMethods(BindingFlags.Public | BindingFlags.Instance)
               .Where(m => m.Name == name && HasHttpPost(m))
               .ToList() is { Count: 1 } found
           ? found[0]
           : throw new InvalidOperationException($"Expected exactly one [HttpPost] CoinsController.{name}.");

    [Theory]
    [InlineData(nameof(CoinsController.Submit))]
    [InlineData(nameof(CoinsController.Retry))]
    [InlineData(nameof(CoinsController.RestartPost))]
    public void CoinPostActions_require_antiforgery_token(string actionName)
    {
        var m = PostAction(actionName);
        Assert.True(HasHttpPost(m), $"{actionName} should be [HttpPost].");
        Assert.True(HasAntiForgery(m),
            $"{actionName} MUST carry [ValidateAntiForgeryToken] (the e2e seam that removed it must not ship).");
    }

    [Fact]
    public void CoinsController_is_authorize_gated()
    {
        Assert.NotNull(typeof(CoinsController)
            .GetCustomAttribute<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>());
    }

    [Fact]
    public void AutoComplete_seam_is_hard_off_in_production_even_when_flag_is_true()
    {
        // The payment-skipping path must NEVER fire in Production, regardless of config.
        Assert.False(CoinsController.IsAutoCompleteForTestEnabled("Production", flagEnabled: true));
        Assert.False(CoinsController.IsAutoCompleteForTestEnabled("Production", flagEnabled: false));
    }

    [Fact]
    public void AutoComplete_seam_honours_the_flag_outside_production()
    {
        Assert.True(CoinsController.IsAutoCompleteForTestEnabled("Development", flagEnabled: true));
        Assert.False(CoinsController.IsAutoCompleteForTestEnabled("Development", flagEnabled: false));
        Assert.True(CoinsController.IsAutoCompleteForTestEnabled("Staging", flagEnabled: true));
        // A null/empty environment is treated as non-Production, so the flag still governs.
        Assert.True(CoinsController.IsAutoCompleteForTestEnabled(null, flagEnabled: true));
    }
}
