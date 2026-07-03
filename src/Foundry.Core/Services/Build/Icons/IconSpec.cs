namespace Foundry.Core.Services.Build.Icons;

/// <summary>
/// The canonical wallet-icon sizes a paid customer may supply. 16 and 32 px are required (window /
/// taskbar / small desktop); 64/128/256 improve hi-DPI, installer and macOS-dock fidelity. Modelled on
/// Bitcoin Core's <c>share/pixmaps/bitcoin{16,32,64,128,256}.png</c> set plus the <c>.ico</c>/<c>.icns</c>
/// containers built from them.
/// </summary>
public static class IconSpec
{
    /// <summary>All accepted sizes, ascending.</summary>
    public static IReadOnlyList<int> Sizes { get; } = [16, 32, 64, 128, 256];

    /// <summary>Sizes that must be present if the customer opts into custom icons at all.</summary>
    public static IReadOnlyList<int> RequiredSizes { get; } = [16, 32];

    /// <summary>Hard upload cap per file  -  a PNG at these sizes is far smaller; this just bounds abuse.</summary>
    public const long MaxBytesPerFile = 512 * 1024;
}
