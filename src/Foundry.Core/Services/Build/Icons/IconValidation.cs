namespace Foundry.Core.Services.Build.Icons;

/// <summary>
/// Validates that an uploaded blob is a genuine PNG of an exact square size. This is the security gate
/// on the icon-upload path: it rejects non-PNG content, oversized files, non-square images and
/// dimension spoofing, and it reads the size straight from the PNG header rather than trusting any
/// client-supplied value. Pure byte inspection  -  no image decoding, so no decompression-bomb surface.
/// </summary>
public static class IconValidation
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Returns <c>null</c> when the data is a valid PNG of exactly
    /// <paramref name="expectedSize"/>x<paramref name="expectedSize"/>; otherwise a human-readable error.</summary>
    public static string? ValidatePng(byte[]? data, int expectedSize)
    {
        if (data is null || data.Length < 24)
        {
            return "the file is empty or not a valid PNG.";
        }
        if (data.Length > IconSpec.MaxBytesPerFile)
        {
            return $"the file is too large (max {IconSpec.MaxBytesPerFile / 1024} KB).";
        }
        for (var i = 0; i < PngSignature.Length; i++)
        {
            if (data[i] != PngSignature[i])
            {
                return "the file is not a PNG image.";
            }
        }
        // The IHDR chunk is first: length(4) + 'IHDR'(4) at bytes 8..15, then width(4) + height(4) big-endian.
        if (data[12] != (byte)'I' || data[13] != (byte)'H' || data[14] != (byte)'D' || data[15] != (byte)'R')
        {
            return "the PNG is missing its header chunk.";
        }
        var width = (data[16] << 24) | (data[17] << 16) | (data[18] << 8) | data[19];
        var height = (data[20] << 24) | (data[21] << 16) | (data[22] << 8) | data[23];
        if (width != height)
        {
            return $"the image must be square (it is {width}x{height}).";
        }
        if (width != expectedSize)
        {
            return $"the image must be exactly {expectedSize}x{expectedSize} (it is {width}x{height}).";
        }
        return null;
    }
}
