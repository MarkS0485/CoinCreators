using System.Text;
using System.Text.RegularExpressions;

namespace Foundry.Core.Services.Build;

/// <summary>
/// Cleans an operator-internal build log into something safe to show the OWNING customer. The raw
/// log (assemble -> validate -> base tree -> generate -> zip, plus post-build provisioning) leaks
/// operator-internal detail  -  absolute paths, server/host names, GitHub provisioning, raw git/gh
/// commands and the per-job work directory. This projects a curated, redacted version.
///
/// What it strips / redacts, line by line:
///  - Whole lines mentioning internal tooling  -  any line containing <c>gh </c>, <c>git </c>,
///    <c>POST-BUILD</c>, <c>github.com</c>, "repo", "provision", "clone", "remote", "ssh",
///    "token", "credential", "secret", "agent", "dispatch", "server", "host"  -  are DROPPED.
///  - Windows absolute paths (<c>C:\...</c>) and Unix absolute paths (<c>/usr/...</c>) are replaced
///    with <c>[path]</c>.
///  - The per-job work-dir token (<c>req-{id}-{guid}</c>) is replaced with <c>[work-dir]</c>.
///  - Anything left that still looks like a hostname/URL is replaced with <c>[host]</c> / <c>[url]</c>.
/// The result keeps the customer-meaningful lines: assembly, validation, genesis mining hashes,
/// zip/artifact creation, and any plain FAILED:/error summary text (with paths/hosts redacted).
/// </summary>
public static class BuildLogSanitizer
{
    // Lines containing any of these (case-insensitive) are operator-internal  -  drop them entirely.
    private static readonly string[] DropIfContains =
    {
        "gh ", "git ", "github.com", "post-build", "repo", "provision", "clone", "fetch ",
        "remote", "ssh", "token", "credential", "secret", "agent", "dispatch",
        "server", "hostname", "host:", "work tree", "worktree", "workdir", "work dir",
    };

    // Windows absolute path: drive letter + :\ + rest (greedy to next whitespace/quote).
    private static readonly Regex WinPath = new(@"[A-Za-z]:\\[^\s""'<>|]*", RegexOptions.Compiled);
    // Unix absolute path under common roots (avoids eating ordinary "/" separators in prose).
    private static readonly Regex UnixPath = new(@"(?<![\w])/(?:usr|home|var|tmp|opt|etc|root|mnt|srv|data|build|work)/[^\s""'<>|]*", RegexOptions.Compiled);
    // Per-job work dir token: req-<id>-<32 hex>.
    private static readonly Regex WorkDirToken = new(@"req-\d+-[0-9a-fA-F]{32}", RegexOptions.Compiled);
    // URLs and bare host:port references that survive line-dropping.
    private static readonly Regex Url = new(@"\b[a-z]+://[^\s""'<>|]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    // Bare hostnames that survive line-dropping. Anchored to a known TLD/host-suffix set so it does NOT
    // swallow customer-meaningful dotted filenames like "mycoin.zip" / "wallet.tar.gz" / "coin.json".
    private static readonly Regex HostPort = new(
        @"\b(?:[a-zA-Z0-9-]+\.)+(?:com|net|org|io|co|uk|dev|app|cloud|local|internal|lan|host)(?::\d+)?\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Sanitise a full build log for owner display. Null/empty in -> null out.</summary>
    public static string? Sanitize(string? rawLog)
    {
        if (string.IsNullOrWhiteSpace(rawLog))
        {
            return null;
        }

        var sb = new StringBuilder(rawLog.Length);
        foreach (var rawLine in rawLog.Replace("\r\n", "\n").Split('\n'))
        {
            var line = rawLine;
            var lower = line.ToLowerInvariant();

            // Drop whole operator-internal lines.
            var drop = false;
            foreach (var needle in DropIfContains)
            {
                if (lower.Contains(needle))
                {
                    drop = true;
                    break;
                }
            }
            if (drop)
            {
                continue;
            }

            // Redact residual identifiers in the lines we keep.
            line = WorkDirToken.Replace(line, "[work-dir]");
            line = WinPath.Replace(line, "[path]");
            line = UnixPath.Replace(line, "[path]");
            line = Url.Replace(line, "[url]");
            line = HostPort.Replace(line, "[host]");

            sb.AppendLine(line);
        }

        var cleaned = sb.ToString().Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }
}
