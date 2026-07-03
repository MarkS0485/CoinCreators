using System.Globalization;
using System.Text;

namespace Forge.Patches;

/// <summary>An edit operation on a single line.</summary>
public enum DiffOp
{
    /// <summary>The line is unchanged between old and new.</summary>
    Equal,

    /// <summary>The line exists only in the old text (removed).</summary>
    Delete,

    /// <summary>The line exists only in the new text (added).</summary>
    Insert,
}

/// <summary>
/// A dependency-free line-based diff producing a standard unified-diff (a single file's hunks),
/// compatible with <c>git apply -p1</c> / <c>patch -p1</c> and with this library's
/// <see cref="PatchApplier"/>. Lines are compared verbatim (a trailing <c>\r</c> is kept as part of
/// the line, so CRLF files round-trip); the <c>\ No newline at end of file</c> marker is emitted when
/// a file does not end in a newline.
/// </summary>
public static class UnifiedDiff
{
    /// <summary>Number of unchanged context lines emitted around each change.</summary>
    public const int Context = 3;

    /// <summary>The marker git/patch emit for a file whose final line has no trailing newline.</summary>
    private const string NoNewlineMarker = "\\ No newline at end of file";

    // Above this product of line counts, fall back to a whole-file replacement hunk rather than the
    // O(n*m) LCS table. The coin-touched source files (chainparams.cpp, args.cpp, Makefile.am, ...) are
    // far below this; the cap only guards against a pathological huge input.
    private const long LcsCellCap = 25_000_000L;

    /// <summary>
    /// Generates the unified-diff block for one file, or <c>null</c> when the texts are identical.
    /// <paramref name="oldPath"/>/<paramref name="newPath"/> are the repo-relative paths written into
    /// the <c>--- a/...</c> / <c>+++ b/...</c> headers (pass <c>null</c> for <paramref name="oldPath"/> to
    /// mark an added file: the header becomes <c>--- /dev/null</c>).
    /// </summary>
    public static string? Generate(string? oldPath, string newPath, string oldText, string newText)
    {
        ArgumentNullException.ThrowIfNull(newPath);
        ArgumentNullException.ThrowIfNull(oldText);
        ArgumentNullException.ThrowIfNull(newText);

        if (string.Equals(oldText, newText, StringComparison.Ordinal))
        {
            return null;
        }

        string[] oldLines = SplitLines(oldText, out bool oldEndsNl);
        string[] newLines = SplitLines(newText, out bool newEndsNl);

        IReadOnlyList<(DiffOp Op, string Line)> script = Diff(oldLines, newLines);
        var hunks = BuildHunks(script);
        if (hunks.Count == 0)
        {
            return null;
        }

        int oldTotal = oldLines.Length, newTotal = newLines.Length;
        var sb = new StringBuilder();
        string aHeader = oldPath is null ? "/dev/null" : "a/" + oldPath;
        sb.Append("diff --git a/").Append(oldPath ?? newPath).Append(" b/").Append(newPath).Append('\n');
        if (oldPath is null)
        {
            sb.Append("new file mode 100644\n");
        }

        sb.Append("--- ").Append(aHeader).Append('\n');
        sb.Append("+++ b/").Append(newPath).Append('\n');

        foreach (Hunk h in hunks)
        {
            sb.Append("@@ -").Append(Range(h.OldStart, h.OldCount))
              .Append(" +").Append(Range(h.NewStart, h.NewCount)).Append(" @@\n");

            // Running 1-based line numbers for the last-line / no-newline test.
            int oldNo = h.OldStart, newNo = h.NewStart;
            foreach ((DiffOp op, string line) in h.Lines)
            {
                char prefix = op switch { DiffOp.Equal => ' ', DiffOp.Delete => '-', _ => '+' };
                sb.Append(prefix).Append(line).Append('\n');

                // A context/delete line that is the final OLD line, or a context/insert line that is
                // the final NEW line, gets the no-newline marker when that side has no trailing newline.
                bool lastOld = op != DiffOp.Insert && oldNo == oldTotal && !oldEndsNl;
                bool lastNew = op != DiffOp.Delete && newNo == newTotal && !newEndsNl;
                if (lastOld || lastNew)
                {
                    sb.Append(NoNewlineMarker).Append('\n');
                }

                if (op != DiffOp.Insert) { oldNo++; }
                if (op != DiffOp.Delete) { newNo++; }
            }
        }

        return sb.ToString();
    }

    private static string Range(int start, int count) =>
        count == 1
            ? start.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"{start},{count}");

    /// <summary>
    /// Splits text into lines, keeping any <c>\r</c> as part of the line. The trailing empty element
    /// produced when text ends in <c>\n</c> is dropped and reported via <paramref name="endsWithNewline"/>.
    /// </summary>
    public static string[] SplitLines(string text, out bool endsWithNewline)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
        {
            endsWithNewline = false;
            return [];
        }

        string[] parts = text.Split('\n');
        endsWithNewline = text[^1] == '\n';
        if (endsWithNewline)
        {
            // Drop the trailing "" that Split produced after the final '\n'.
            Array.Resize(ref parts, parts.Length - 1);
        }

        return parts;
    }

    // ---- LCS edit script -------------------------------------------------------------------------

    private static List<(DiffOp Op, string Line)> Diff(string[] a, string[] b)
    {
        var script = new List<(DiffOp Op, string Line)>();

        if ((long)a.Length * b.Length > LcsCellCap)
        {
            // Fallback: delete everything, insert everything (a valid, if coarse, diff).
            foreach (string l in a) { script.Add((DiffOp.Delete, l)); }
            foreach (string l in b) { script.Add((DiffOp.Insert, l)); }
            return script;
        }

        int n = a.Length, m = b.Length;
        var dp = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = m - 1; j >= 0; j--)
            {
                dp[i, j] = string.Equals(a[i], b[j], StringComparison.Ordinal)
                    ? dp[i + 1, j + 1] + 1
                    : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            }
        }

        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (string.Equals(a[x], b[y], StringComparison.Ordinal))
            {
                script.Add((DiffOp.Equal, a[x])); x++; y++;
            }
            else if (dp[x + 1, y] >= dp[x, y + 1])
            {
                script.Add((DiffOp.Delete, a[x])); x++;
            }
            else
            {
                script.Add((DiffOp.Insert, b[y])); y++;
            }
        }

        while (x < n) { script.Add((DiffOp.Delete, a[x])); x++; }
        while (y < m) { script.Add((DiffOp.Insert, b[y])); y++; }
        return script;
    }

    // ---- hunk grouping ---------------------------------------------------------------------------

    private sealed record Hunk(int OldStart, int OldCount, int NewStart, int NewCount,
        IReadOnlyList<(DiffOp Op, string Line)> Lines);

    private static List<Hunk> BuildHunks(IReadOnlyList<(DiffOp Op, string Line)> script)
    {
        // Index of each script entry's 1-based old/new line numbers.
        var hunks = new List<Hunk>();
        int i = 0;
        int oldLine = 1, newLine = 1;

        // Precompute per-entry line numbers.
        var oldNo = new int[script.Count];
        var newNo = new int[script.Count];
        for (int k = 0; k < script.Count; k++)
        {
            oldNo[k] = oldLine; newNo[k] = newLine;
            switch (script[k].Op)
            {
                case DiffOp.Equal: oldLine++; newLine++; break;
                case DiffOp.Delete: oldLine++; break;
                default: newLine++; break;
            }
        }

        while (i < script.Count)
        {
            if (script[i].Op == DiffOp.Equal) { i++; continue; }

            // Found a change region; expand with context and merge nearby changes.
            int changeStart = i;
            int changeEnd = i; // inclusive index of last change so far
            int j = i;
            while (j < script.Count)
            {
                if (script[j].Op != DiffOp.Equal)
                {
                    changeEnd = j; j++;
                }
                else
                {
                    // Count consecutive equals; if a change resumes within 2*Context, merge.
                    int eq = 0; int t = j;
                    while (t < script.Count && script[t].Op == DiffOp.Equal) { eq++; t++; }
                    if (t < script.Count && eq <= 2 * Context) { j = t; }
                    else { break; }
                }
            }

            int start = Math.Max(0, changeStart - Context);
            int end = Math.Min(script.Count - 1, changeEnd + Context);

            var lines = new List<(DiffOp, string)>();
            for (int k = start; k <= end; k++) { lines.Add(script[k]); }

            int oldStart = oldNo[start], newStart = newNo[start];
            int oldCount = 0, newCount = 0;
            foreach ((DiffOp op, string _) in lines)
            {
                if (op != DiffOp.Insert) { oldCount++; }
                if (op != DiffOp.Delete) { newCount++; }
            }

            // git convention: a 0-count side starts at the line *before* the change.
            if (oldCount == 0) { oldStart -= 1; }
            if (newCount == 0) { newStart -= 1; }

            hunks.Add(new Hunk(oldStart, oldCount, newStart, newCount, lines));
            i = end + 1;
        }

        return hunks;
    }
}
