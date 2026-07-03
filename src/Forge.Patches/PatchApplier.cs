namespace Forge.Patches;

/// <summary>The outcome of applying one file's hunks.</summary>
public sealed record FileApply(string Path, bool Applied, int HunksApplied, int HunksRejected, string? Reason);

/// <summary>The outcome of applying a whole patch.</summary>
public sealed record ApplyResult(bool Success, IReadOnlyList<FileApply> Files)
{
    /// <summary>The files whose hunks did not all apply (the "blocked on upstream" set).</summary>
    public IReadOnlyList<FileApply> Rejected => [.. Files.Where(f => !f.Applied)];
}

/// <summary>
/// Applies a unified patch produced by <see cref="UnifiedDiff"/> / <see cref="TreePatchSet"/> onto a
/// target tree  -  typically a <i>fresh upstream checkout</i>, so a coin's identity changes are re-applied
/// to a newer base. Hunks are located by their context with an <b>offset search</b>, so the patch still
/// applies when upstream has inserted/removed unrelated lines above the change. A hunk whose context can
/// no longer be found is <b>rejected</b> (not forced) and reported  -  that is the signal to wait for
/// upstream. New-file hunks (<c>--- /dev/null</c>) are written verbatim.
/// </summary>
public static class PatchApplier
{
    private const string NoNewlineMarker = "\\ No newline at end of file";

    /// <summary>
    /// Applies <paramref name="patchText"/> onto <paramref name="targetRoot"/>. When
    /// <paramref name="writeFiles"/> is true, fully-applied files are written back to disk; rejected
    /// files are left untouched. <see cref="ApplyResult.Success"/> is true only if every hunk applied.
    /// </summary>
    public static ApplyResult Apply(string patchText, string targetRoot, bool writeFiles = true)
    {
        ArgumentNullException.ThrowIfNull(patchText);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetRoot);

        var results = new List<FileApply>();
        foreach (FilePatch fp in Parse(patchText))
        {
            results.Add(ApplyFile(fp, targetRoot, writeFiles));
        }

        return new ApplyResult(results.All(r => r.Applied), results);
    }

    /// <summary>Hard cap on how far the offset search may roam when locating a hunk (bounds adversarial O(n^2) apply work).</summary>
    private const int MaxLocateWindow = 50_000;

    private static FileApply ApplyFile(FilePatch fp, string targetRoot, bool writeFiles)
    {
        // SECURITY: the patch's target path is attacker-influenceable. Contain every write strictly
        // under the target root  -  a "+++ b/../../etc/cron.d/x" or absolute path must NOT escape.
        string root = Path.GetFullPath(targetRoot);
        string targetPath = Path.GetFullPath(Path.Combine(root, fp.NewPath.Replace('/', Path.DirectorySeparatorChar)));
        if (targetPath != root && !targetPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            return new FileApply(fp.NewPath, false, 0, fp.Hunks.Count, "path escapes the target root");
        }
        // GetFullPath normalises ".."/absolute but does NOT resolve symlinks, so a contained path could
        // still traverse a reparse point that points outside the root. Reject any write whose target (or
        // an existing directory between it and the root) is a symlink.
        if (writeFiles && TraversesReparsePoint(root, targetPath))
        {
            return new FileApply(fp.NewPath, false, 0, fp.Hunks.Count, "path traverses a symlink (reparse point)");
        }

        if (fp.IsNew)
        {
            string content = BuildNewFile(fp);
            if (writeFiles)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                File.WriteAllText(targetPath, content);
            }

            return new FileApply(fp.NewPath, Applied: true, HunksApplied: fp.Hunks.Count, HunksRejected: 0, Reason: null);
        }

        if (!File.Exists(targetPath))
        {
            return new FileApply(fp.NewPath, false, 0, fp.Hunks.Count, $"target file not found: {fp.NewPath}");
        }

        string[] lines = UnifiedDiff.SplitLines(File.ReadAllText(targetPath), out bool endsNl);
        var target = new List<string>(lines);

        int applied = 0, rejected = 0;
        string? firstReason = null;
        int delta = 0; // net line shift from already-applied hunks

        foreach (HunkP h in fp.Hunks)
        {
            // The lines we must find in the target = context + deletions, in order.
            var from = h.Lines.Where(l => l.Tag is ' ' or '-').Select(l => l.Line).ToList();
            var to = h.Lines.Where(l => l.Tag is ' ' or '+').Select(l => l.Line).ToList();

            int expected = Math.Clamp(h.OldStart - 1 + delta, 0, Math.Max(0, target.Count));
            int at = Locate(target, from, expected);
            if (at < 0)
            {
                rejected++;
                firstReason ??= $"hunk @@ -{h.OldStart} could not be located (upstream drift)";
                continue;
            }

            target.RemoveRange(at, from.Count);
            target.InsertRange(at, to);
            delta += to.Count - from.Count;
            applied++;
        }

        bool ok = rejected == 0;
        if (ok && writeFiles)
        {
            File.WriteAllText(targetPath, string.Join('\n', target) + (endsNl ? "\n" : ""));
        }

        return new FileApply(fp.NewPath, ok, applied, rejected, ok ? null : firstReason);
    }

    /// <summary>
    /// True if <paramref name="targetPath"/>, or any existing directory between it and
    /// <paramref name="root"/>, is a reparse point (symlink/junction). <c>GetFullPath</c> does not
    /// resolve these, so a textually-contained path could still escape the root through one. Fails safe
    /// (treats an un-inspectable path as an escape).
    /// </summary>
    private static bool TraversesReparsePoint(string root, string targetPath)
    {
        try
        {
            var current = targetPath;
            while (!string.IsNullOrEmpty(current)
                   && current.Length > root.Length
                   && current.StartsWith(root, StringComparison.Ordinal))
            {
                if ((File.Exists(current) || Directory.Exists(current))
                    && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    return true;
                }
                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || parent == current)
                {
                    break;
                }
                current = parent;
            }
            return false;
        }
        catch
        {
            return true; // can't verify -> treat as escape
        }
    }

    /// <summary>Finds <paramref name="from"/> as a contiguous block in <paramref name="target"/>, searching outward from <paramref name="expected"/>.</summary>
    private static int Locate(List<string> target, List<string> from, int expected)
    {
        if (from.Count == 0)
        {
            return Math.Clamp(expected, 0, target.Count); // pure insertion
        }

        int maxOffset = Math.Min(target.Count + 1, MaxLocateWindow);
        for (int off = 0; off <= maxOffset; off++)
        {
            foreach (int pos in off == 0 ? [expected] : new[] { expected + off, expected - off })
            {
                if (pos >= 0 && pos + from.Count <= target.Count && Matches(target, from, pos))
                {
                    return pos;
                }
            }
        }

        return -1;
    }

    private static bool Matches(List<string> target, List<string> from, int pos)
    {
        for (int i = 0; i < from.Count; i++)
        {
            if (!string.Equals(target[pos + i], from[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static string BuildNewFile(FilePatch fp)
    {
        var body = fp.Hunks.SelectMany(h => h.Lines).Where(l => l.Tag == '+').Select(l => l.Line).ToList();
        bool noNl = fp.Hunks.Count > 0 && fp.Hunks[^1].NewNoNewline;
        return string.Join('\n', body) + (noNl ? "" : "\n");
    }

    // ---- parsing ---------------------------------------------------------------------------------

    private sealed record HunkP(int OldStart, int OldCount, int NewStart, int NewCount,
        IReadOnlyList<(char Tag, string Line)> Lines, bool OldNoNewline, bool NewNoNewline);

    private sealed class FilePatch
    {
        public string? OldPath { get; init; }
        public required string NewPath { get; init; }
        public bool IsNew { get; init; }
        public List<HunkP> Hunks { get; } = [];
    }

    private static List<FilePatch> Parse(string patchText)
    {
        var files = new List<FilePatch>();
        string[] lines = patchText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        int i = 0;
        FilePatch? cur = null;

        while (i < lines.Length)
        {
            string line = lines[i];

            if (line.StartsWith("--- ", StringComparison.Ordinal))
            {
                string oldRef = line[4..];
                string newRef = i + 1 < lines.Length && lines[i + 1].StartsWith("+++ ", StringComparison.Ordinal)
                    ? lines[i + 1][4..] : "";
                bool isNew = oldRef == "/dev/null";
                cur = new FilePatch
                {
                    OldPath = isNew ? null : StripPrefix(oldRef),
                    NewPath = StripPrefix(newRef),
                    IsNew = isNew,
                };
                files.Add(cur);
                i += 2;
                continue;
            }

            if (line.StartsWith("@@", StringComparison.Ordinal) && cur is not null)
            {
                ParseHunkHeader(line, out int os, out int oc, out int ns, out int nc);
                var hl = new List<(char, string)>();
                bool oldNoNl = false, newNoNl = false;
                i++;
                while (i < lines.Length)
                {
                    string hline = lines[i];
                    if (hline.Length == 0)
                    {
                        // A blank line inside a hunk is a context line with empty content; but a truly
                        // empty trailing element from Split marks end-of-text. Treat end-of-array as end.
                        if (i == lines.Length - 1) { break; }
                        hl.Add((' ', "")); i++; continue;
                    }

                    char tag = hline[0];
                    if (tag is ' ' or '+' or '-')
                    {
                        hl.Add((tag, hline[1..])); i++;
                    }
                    else if (hline == NoNewlineMarker)
                    {
                        // Applies to the preceding emitted line's side.
                        if (hl.Count > 0)
                        {
                            char last = hl[^1].Item1;
                            if (last is ' ' or '-') { oldNoNl = true; }
                            if (last is ' ' or '+') { newNoNl = true; }
                        }

                        i++;
                    }
                    else
                    {
                        break; // next file/hunk header
                    }
                }

                cur.Hunks.Add(new HunkP(os, oc, ns, nc, hl, oldNoNl, newNoNl));
                continue;
            }

            i++;
        }

        return files;
    }

    private static string StripPrefix(string p)
    {
        // Strip a leading "a/" or "b/" (the -p1 strip) and any surrounding whitespace/tab metadata.
        string s = p.Trim();
        int tab = s.IndexOf('\t', StringComparison.Ordinal);
        if (tab >= 0) { s = s[..tab]; }
        if (s.StartsWith("a/", StringComparison.Ordinal) || s.StartsWith("b/", StringComparison.Ordinal))
        {
            s = s[2..];
        }

        return s;
    }

    private static void ParseHunkHeader(string header, out int oldStart, out int oldCount, out int newStart, out int newCount)
    {
        // Format: @@ -oldStart[,oldCount] +newStart[,newCount] @@ [section]
        oldStart = oldCount = newStart = newCount = 0;
        int minus = header.IndexOf('-', StringComparison.Ordinal);
        int plus = header.IndexOf('+', StringComparison.Ordinal);
        if (minus < 0 || plus < 0) { return; }

        ReadOnlySpan<char> oldPart = header.AsSpan(minus + 1, plus - minus - 1).Trim();
        int sp = header.IndexOf("@@", plus, StringComparison.Ordinal);
        ReadOnlySpan<char> newPart = (sp > plus ? header.AsSpan(plus + 1, sp - plus - 1) : header.AsSpan(plus + 1)).Trim();

        (oldStart, oldCount) = ParsePair(oldPart);
        (newStart, newCount) = ParsePair(newPart);
    }

    private static (int Start, int Count) ParsePair(ReadOnlySpan<char> s)
    {
        int comma = s.IndexOf(',');
        return comma < 0 ? (ParseInt(s), 1) : (ParseInt(s[..comma]), ParseInt(s[(comma + 1)..]));
    }

    // int.TryParse fails (not throws) on overflow/garbage, so a hostile hunk header yields a handled
    // FormatException instead of an uncaught OverflowException.
    private static int ParseInt(ReadOnlySpan<char> s)
    {
        if (!int.TryParse(s, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out int v) || v < 0)
        {
            throw new FormatException($"malformed patch hunk number '{s}'");
        }

        return v;
    }
}
