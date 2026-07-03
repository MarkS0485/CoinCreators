using System.Text;

namespace Foundry.Core.Services.Build.Icons;

/// <summary>
/// Writes a paid customer's uploaded wallet icons into a freshly-generated coin source tree so the
/// compiled wallet  -  and the delivered source  -  carry their brand. Modelled on Bitcoin Core's asset
/// layout (<c>src/qt/res/icons/&lt;stem&gt;.{png,ico,icns}</c> + <c>share/pixmaps/&lt;stem&gt;{16...256}.png</c>).
/// The generator does not rename icon files, so the brand stem stays the upstream one
/// (bitcoin/litecoin/dash/...). REPLACE-ONLY: it overwrites assets the base already ships and never
/// creates new files, so an unmapped base simply gets nothing changed. Best-effort and never throws  -
/// an icon problem must not fail an otherwise-good build; it just falls back to the default art.
/// </summary>
public sealed class IconInjector(CoinIconStore store, ILogger<IconInjector> logger)
{
    /// <summary>BaseChain name -> the icon-file stem used in that upstream tree.</summary>
    private static readonly Dictionary<string, string> BrandStem = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Bitcoin"] = "bitcoin",
        ["Litecoin"] = "litecoin",
        ["Dogecoin"] = "dogecoin",
        ["Dash"] = "dash",
        ["Pivx"] = "pivx",
        ["Ravencoin"] = "raven",
        ["Bitcoingold"] = "bitcoin",
        ["Digibyte"] = "digibyte",
        ["Namecoin"] = "bitcoin",
        ["Groestlcoin"] = "groestlcoin",
    };

    /// <summary>
    /// Inject the request's stored icons into <paramref name="sourceDir"/> for the given base. Caller
    /// gates this to paid orders that actually uploaded icons.
    /// </summary>
    public void Inject(int requestId, string? baseName, string sourceDir, StringBuilder log)
    {
        try
        {
            var files = store.GetFiles(requestId);
            if (files.Count == 0)
            {
                return;
            }

            var png = new SortedDictionary<int, byte[]>();
            foreach (var (size, path) in files)
            {
                png[size] = File.ReadAllBytes(path);
            }

            var stem = BrandStem.TryGetValue(baseName ?? string.Empty, out var s)
                ? s
                : (baseName ?? "coin").ToLowerInvariant();
            var largest = png[png.Keys.Max()];

            var written = 0;

            // 1) Linux desktop pixmaps  -  share/pixmaps/<stem>{16,32,64,128,256}.png (replace existing only;
            //    a slot the user didn't upload gets the nearest larger size so branding stays consistent).
            var pixmaps = Path.Combine(sourceDir, "share", "pixmaps");
            if (Directory.Exists(pixmaps))
            {
                foreach (var size in IconSpec.Sizes)
                {
                    written += Replace(Path.Combine(pixmaps, $"{stem}{size}.png"), BestFor(png, size)) ? 1 : 0;
                }
            }

            // 2) Qt in-app brand icon + 3) Windows .ico + 4) macOS .icns  -  src/qt/res/icons/<stem>.*
            var qtIcons = Path.Combine(sourceDir, "src", "qt", "res", "icons");
            if (Directory.Exists(qtIcons))
            {
                written += Replace(Path.Combine(qtIcons, $"{stem}.png"), largest) ? 1 : 0;

                var ico = IconContainerBuilder.BuildIco(png);
                var icns = IconContainerBuilder.BuildIcns(png);
                written += Replace(Path.Combine(qtIcons, $"{stem}.ico"), ico) ? 1 : 0;
                written += Replace(Path.Combine(qtIcons, $"{stem}.icns"), icns) ? 1 : 0;

                // Legacy aux copy some trees keep under share/pixmaps.
                if (Directory.Exists(pixmaps))
                {
                    written += Replace(Path.Combine(pixmaps, $"{stem}.ico"), ico) ? 1 : 0;
                }
            }

            if (written > 0)
            {
                log.AppendLine($"Custom icons: branded {written} wallet asset(s) (stem '{stem}', sizes {string.Join("/", png.Keys)}).");
            }
            else
            {
                log.AppendLine($"Custom icons: no matching icon assets found for base '{baseName}' (stem '{stem}'); left default art in place.");
            }
        }
        catch (Exception ex)
        {
            log.AppendLine($"Custom icons: injection failed ({ex.Message}); build continues with the default art.");
            logger.LogWarning(ex, "Icon injection failed for request {RequestId}", requestId);
        }
    }

    /// <summary>The uploaded PNG for an exact size, else the nearest LARGER one, else the largest available.</summary>
    private static byte[] BestFor(SortedDictionary<int, byte[]> png, int size)
    {
        if (png.TryGetValue(size, out var exact))
        {
            return exact;
        }
        foreach (var kv in png) // ascending
        {
            if (kv.Key > size)
            {
                return kv.Value;
            }
        }
        return png[png.Keys.Max()];
    }

    /// <summary>Overwrite a file only if it already exists (never pollute the tree with new files).</summary>
    private static bool Replace(string path, byte[] bytes)
    {
        if (!File.Exists(path))
        {
            return false;
        }
        File.WriteAllBytes(path, bytes);
        return true;
    }
}
