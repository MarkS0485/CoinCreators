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
    public const string Brand = "CoinGenerators";

    /// <summary>Support / contact email.</summary>
    public const string SupportEmail = "support@coincreators.co.uk";

    /// <summary>Public site URL (display/marketing).</summary>
    public const string SiteUrl = "https://coincreators.co.uk/foundary";

    /// <summary>Number of coin bases live (shown in marketing copy).</summary>
    public const int BaseCount = 22;

    /// <summary>Displayed release version, e.g. "0.9.99 Alpha 2" — sourced from the assembly (csproj is the only bump point).</summary>
    public static string Version { get; } =
        (Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
         ?? "0.9.99 Alpha 2")
        .Split('+')[0].Trim();

    /// <summary>Version with a leading "v", e.g. "v0.9.99 Alpha 2".</summary>
    public static string VersionLabel => "v" + Version;
}
