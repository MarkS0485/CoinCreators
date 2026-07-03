namespace Foundry.Core.Services.Build.Icons;

/// <summary>
/// Builds Windows <c>.ico</c> and macOS <c>.icns</c> icon containers by PACKING the customer's PNG
/// bytes verbatim (PNG-in-ICO is supported on Windows Vista+, PNG-in-ICNS on macOS 10.7+). No image
/// library and no re-encoding: the sizes in the container are exactly the PNGs the customer uploaded,
/// so there is no quality loss and no extra dependency.
/// </summary>
public static class IconContainerBuilder
{
    /// <summary>Build a multi-resolution Windows <c>.ico</c> from size->PNG bytes.</summary>
    public static byte[] BuildIco(IReadOnlyDictionary<int, byte[]> pngBySize)
    {
        ArgumentNullException.ThrowIfNull(pngBySize);
        var entries = pngBySize.OrderBy(kv => kv.Key).ToList();

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);

        // ICONDIR header.
        w.Write((ushort)0);             // reserved, must be 0
        w.Write((ushort)1);             // image type, 1 = icon
        w.Write((ushort)entries.Count); // number of images

        // ICONDIRENTRY (16 bytes each). Image data is appended after all entries.
        var offset = 6 + (entries.Count * 16);
        foreach (var (size, png) in entries)
        {
            w.Write((byte)(size >= 256 ? 0 : size)); // width  (0 means 256)
            w.Write((byte)(size >= 256 ? 0 : size)); // height (0 means 256)
            w.Write((byte)0);                         // colours in palette (0 = no palette)
            w.Write((byte)0);                         // reserved
            w.Write((ushort)1);                       // colour planes
            w.Write((ushort)32);                      // bits per pixel
            w.Write((uint)png.Length);                // size of the image data
            w.Write((uint)offset);                    // offset of the image data from file start
            offset += png.Length;
        }

        foreach (var (_, png) in entries)
        {
            w.Write(png);
        }

        w.Flush();
        return ms.ToArray();
    }

    /// <summary>Build a macOS <c>.icns</c> from size->PNG bytes, mapping each size to its OSType.</summary>
    public static byte[] BuildIcns(IReadOnlyDictionary<int, byte[]> pngBySize)
    {
        ArgumentNullException.ThrowIfNull(pngBySize);

        using var body = new MemoryStream();
        foreach (var (size, png) in pngBySize.OrderBy(kv => kv.Key))
        {
            var type = IcnsType(size);
            if (type is null)
            {
                continue;
            }
            WriteAscii(body, type);
            WriteUInt32BE(body, (uint)(8 + png.Length)); // element length includes its 8-byte header
            body.Write(png, 0, png.Length);
        }
        var bodyBytes = body.ToArray();

        using var ms = new MemoryStream();
        WriteAscii(ms, "icns");
        WriteUInt32BE(ms, (uint)(8 + bodyBytes.Length)); // total file length includes the 8-byte magic header
        ms.Write(bodyBytes, 0, bodyBytes.Length);
        return ms.ToArray();
    }

    /// <summary>The ICNS OSType that accepts a PNG payload for a given square pixel size.</summary>
    private static string? IcnsType(int size) => size switch
    {
        16 => "icp4",
        32 => "icp5",
        64 => "icp6",
        128 => "ic07",
        256 => "ic08",
        512 => "ic09",
        1024 => "ic10",
        _ => null,
    };

    private static void WriteAscii(Stream s, string four)
    {
        foreach (var c in four)
        {
            s.WriteByte((byte)c);
        }
    }

    private static void WriteUInt32BE(Stream s, uint v)
    {
        s.WriteByte((byte)(v >> 24));
        s.WriteByte((byte)(v >> 16));
        s.WriteByte((byte)(v >> 8));
        s.WriteByte((byte)v);
    }
}
