using System.Linq;
using System.Reflection;

namespace Foundry.Core.Models;

/// <summary>
/// Single source of truth for site-wide display constants (brand, support contact, release version,
/// live base count). Views reference these instead of hardcoding literals, so a version bump or rename
/// happens in exactly one place. <see cref="Version"/> is read from the assembly's InformationalVersion
/// (set in the .csproj), so the build metadata and the displayed string never drift.
/// </summary>
public static class SiteInfo
{
    /// <summary>Consumer-facing brand/display name.</summary>
    public const string Brand = "CoinCreators";

    /// <summary>Support / contact email.</summary>
    public const string SupportEmail = "support@coincreators.co.uk";

    /// <summary>Public site URL (display/marketing, canonical/sitemap base).</summary>
    public const string SiteUrl = "https://coincreators.co.uk/foundry";

    /// <summary>Number of build-proven coin bases live — computed from the catalog so copy never drifts.</summary>
    public static int BaseCount => Recipe.BaseCatalog.All.Count(b => b.IsAvailable);

    /// <summary>Marketing proof stat — the test suite built this many random coins in this many hours, zero failures.</summary>
    public const int TestSuiteCoinCount = 62;

    /// <summary>Hours the <see cref="TestSuiteCoinCount"/> coins took to build in the test suite.</summary>
    public const int TestSuiteHours = 4;

    /// <summary>Observed build success rate (percent) across <see cref="BuildSampleCount"/> real coin builds.</summary>
    public const int BuildSuccessPercent = 98;

    /// <summary>Sample size behind <see cref="BuildSuccessPercent"/>.</summary>
    public const int BuildSampleCount = 300;

    /// <summary>Total coin builds run across the platform's lifetime (the honest "we got here the slow way" number).</summary>
    public const int BuildsToDate = 1200;

    /// <summary>Displayed release version, e.g. "0.9.99 Alpha 2" — sourced from the assembly (csproj is the only bump point).</summary>
    public static string Version { get; } =
        (Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
         ?? "0.9.99 Alpha 2")
        .Split('+')[0].Trim();

    /// <summary>Version with a leading "v", e.g. "v0.9.99 Alpha 2".</summary>
    public static string VersionLabel => "v" + Version;
}
