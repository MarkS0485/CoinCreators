using System.Text.RegularExpressions;

namespace Foundry.Core.Services.Notifications;

/// <summary>
/// Sanitises an internal error string into something safe to show a USER on their Discord channel.
/// Discord is user-facing; raw exception text (file paths, exception type names, stack frames, internal
/// ids, JSON parser positions) must never leak there. The full raw detail still goes to Slack
/// (<c>#forge-errors</c>) for ops  -  this only governs the user-facing copy.
/// </summary>
/// <remarks>
/// Strategy: if the text looks like a deliberately user-facing validation/business message (e.g. a
/// recipe-validator rejection, a "not yet available" notice), keep a trimmed version; otherwise replace
/// it with a generic reassurance. Conservative by design  -  when in doubt, generalise.
/// </remarks>
public static partial class UserMessage
{
    /// <summary>The fallback shown when an error looks internal/technical.</summary>
    public const string Generic = "an internal error occurred  -  we're on it and will retry where possible.";

    // Hallmarks of internal/technical text that must NOT reach a user.
    [GeneratedRegex(@"(System\.[A-Za-z.]+(Exception|Error))|(\b[A-Za-z]:\\|/(home|usr|var|tmp|mnt)/)|(\bat\s+[\w.]+\()|(line\s+\d+\s+position\s+\d+)|(RecipeJson|StackTrace|NullReference|0x[0-9a-fA-F]{6,})|(\\src\\|/src/)",
        RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex InternalMarkers();

    /// <summary>
    /// Returns a user-safe rendering of <paramref name="raw"/>. Empty/whitespace -> generic. Text bearing
    /// any internal marker -> generic. Otherwise the message is kept (trimmed to a sane length) since it
    /// reads as an intentional user-facing notice.
    /// </summary>
    public static string Sanitize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Generic;
        }

        string text = raw.Trim();

        // Only ever surface the first line  -  multi-line messages are almost always stack/diagnostic dumps.
        int nl = text.IndexOfAny(['\r', '\n']);
        if (nl >= 0)
        {
            text = text[..nl].Trim();
        }

        if (text.Length == 0 || InternalMarkers().IsMatch(text))
        {
            return Generic;
        }

        // Keep an intentional user-facing message, but cap its length.
        const int max = 300;
        return text.Length <= max ? text : text[..max].TrimEnd() + "...";
    }
}
