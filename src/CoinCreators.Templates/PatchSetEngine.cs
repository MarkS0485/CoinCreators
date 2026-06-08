using System.Text.RegularExpressions;

namespace CoinCreators.Templates;

/// <summary>
/// Thrown when a patch anchor is not found exactly once where expected — the signal that the
/// pinned base tree has drifted from what the generator was written against. Fail loud, never
/// silently skip: a half-applied chainparams patch yields a daemon that won't start.
/// </summary>
public sealed class PatchAnchorException : Exception
{
    public PatchAnchorException(string message) : base(message)
    {
    }

    public PatchAnchorException()
    {
    }

    public PatchAnchorException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>
/// Applies anchored, region-scoped text replacements to a source file. A "region" is the span
/// from a start anchor (e.g. <c>"class CMainParams"</c>) up to the next <c>class </c> declaration
/// or end of file — so an edit to <c>CMainParams</c> cannot leak into <c>CTestNetParams</c>.
/// Every replacement must match exactly once within its scope or it throws.
/// </summary>
public static class PatchSetEngine
{
    /// <summary>Replaces a literal that must occur exactly once in the whole file.</summary>
    public static string ReplaceGlobalOnce(string content, string target, string replacement)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(replacement);

        int count = CountOccurrences(content, target);
        if (count != 1)
        {
            throw new PatchAnchorException(
                $"expected exactly one occurrence of anchor [{Trim(target)}] in file, found {count}");
        }

        return content.Replace(target, replacement, StringComparison.Ordinal);
    }

    /// <summary>Replaces a literal that must occur exactly once inside the named region.</summary>
    public static string ReplaceInRegion(string content, string regionAnchor, string target, string replacement)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(replacement);

        (int start, int end) = LocateRegion(content, regionAnchor);
        string region = content[start..end];

        int count = CountOccurrences(region, target);
        if (count != 1)
        {
            throw new PatchAnchorException(
                $"expected exactly one occurrence of anchor [{Trim(target)}] in region [{regionAnchor}], found {count}");
        }

        string patched = region.Replace(target, replacement, StringComparison.Ordinal);
        return string.Concat(content.AsSpan(0, start), patched, content.AsSpan(end));
    }

    /// <summary>Replaces a regex match that must occur exactly once inside the named region.</summary>
    public static string ReplaceInRegionRegex(string content, string regionAnchor, string pattern, string replacement)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(replacement);

        (int start, int end) = LocateRegion(content, regionAnchor);
        string region = content[start..end];

        var regex = new Regex(pattern, RegexOptions.Singleline, TimeSpan.FromSeconds(5));
        MatchCollection matches = regex.Matches(region);
        if (matches.Count != 1)
        {
            throw new PatchAnchorException(
                $"expected exactly one regex match for [{pattern}] in region [{regionAnchor}], found {matches.Count}");
        }

        string patched = regex.Replace(region, replacement, 1);
        return string.Concat(content.AsSpan(0, start), patched, content.AsSpan(end));
    }

    /// <summary>Locates a region as [anchorStart, nextClassOrEof).</summary>
    private static (int Start, int End) LocateRegion(string content, string regionAnchor)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrEmpty(regionAnchor);

        int start = content.IndexOf(regionAnchor, StringComparison.Ordinal);
        if (start < 0)
        {
            throw new PatchAnchorException($"region anchor [{regionAnchor}] not found");
        }

        int searchFrom = start + regionAnchor.Length;
        int next = content.IndexOf("\nclass ", searchFrom, StringComparison.Ordinal);
        int end = next < 0 ? content.Length : next;
        return (start, end);
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        if (needle.Length == 0)
        {
            return 0;
        }

        int count = 0;
        int i = 0;
        while ((i = haystack.IndexOf(needle, i, StringComparison.Ordinal)) >= 0)
        {
            count++;
            i += needle.Length;
        }

        return count;
    }

    private static string Trim(string s) => s.Length <= 60 ? s : s[..57] + "...";
}
