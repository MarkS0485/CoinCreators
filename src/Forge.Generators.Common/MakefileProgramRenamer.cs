using System.Text.RegularExpressions;
using Forge.Templates;

namespace Forge.Generators.Common;

/// <summary>
/// Renames an autotools daemon/cli/tx program triple in a Bitcoin-family <c>src/Makefile.am</c>,
/// consistently and fail-loud. Automake derives a program's build inputs from variables whose name
/// is the program name with every non-alphanumeric character turned into <c>_</c>, suffixed with
/// <c>_SOURCES</c>/<c>_CPPFLAGS</c>/<c>_LDADD</c>/... So renaming the <c>bin_PROGRAMS</c> entry alone
/// is not enough  -  the daemon still builds under the old name because the per-program variables
/// (e.g. <c>dashd_SOURCES</c>, <c>dash_cli_LDADD</c>) still carry the old prefix. This helper renames
/// BOTH: the <c>bin_PROGRAMS</c> entries AND <i>every</i> line-leading <c>&lt;oldprefix&gt;_*</c>
/// variable for the three programs.
/// </summary>
/// <remarks>
/// <para>
/// Variables are matched by PREFIX, not by an enumerated suffix list: any line beginning with
/// <c>&lt;oldprefix&gt;_</c> followed by an automake variable name and an <c>=</c>/<c>+=</c> (with the
/// usual alignment whitespace) is renamed. This is robust to suffixes the base happens to add
/// (<c>_LIBTOOLFLAGS</c>, <c>_LDADD_2</c>, ...) without enumerating them fragilely.
/// </para>
/// <para>
/// Right-hand-side source filenames (<c>*.cpp</c>/<c>*.rc</c>, e.g. <c>dashd-res.rc</c>) are left
/// untouched: only the variable name left of the <c>=</c> changes, so no files move on disk.
/// </para>
/// <para>
/// Unrelated programs of the same family (<c>&lt;coin&gt;-wallet</c>/<c>-node</c>/<c>-util</c>/
/// <c>-gui</c>) are NOT touched: their variable prefixes (<c>dash_wallet</c>, <c>dash_node</c>, ...)
/// differ from the daemon/cli/tx prefixes, and the prefix regex is anchored on the exact program
/// prefix so it cannot leak into them.
/// </para>
/// </remarks>
public static class MakefileProgramRenamer
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Renames the daemon/cli/tx triple in <paramref name="makefile"/> from <paramref name="oldBase"/>
    /// (e.g. <c>"dash"</c>, <c>"pivx"</c>, <c>"raven"</c>) to <paramref name="newBinaryName"/>
    /// (the coin's branded binary name, e.g. <c>"moondash"</c>). Returns the rewritten text.
    /// </summary>
    /// <param name="makefile">The full <c>src/Makefile.am</c> source.</param>
    /// <param name="oldBase">The base coin's binary stem as it appears before <c>d</c>/<c>-cli</c>/
    /// <c>-tx</c> (e.g. <c>dash</c> for <c>dashd</c>/<c>dash-cli</c>/<c>dash-tx</c>).</param>
    /// <param name="newBinaryName">The branded binary stem (e.g. <c>moondash</c>).</param>
    /// <exception cref="PatchAnchorException">If any expected <c>bin_PROGRAMS</c> entry or per-program
    /// variable prefix is missing  -  the pinned base tree has drifted.</exception>
    public static string Rename(string makefile, string oldBase, string newBinaryName)
    {
        ArgumentNullException.ThrowIfNull(makefile);
        ArgumentException.ThrowIfNullOrEmpty(oldBase);
        ArgumentException.ThrowIfNullOrEmpty(newBinaryName);

        // bin_PROGRAMS program names (hyphenated form). The daemon MUST exist (fail-loud catch for a
        // wrong/drifted base); the cli/tx members are OPTIONAL  -  some bases comment one out (e.g.
        // Neoxa ships `bin_PROGRAMS += neoxa-cli #neoxa-tx`), so a missing entry is skipped, not fatal.
        string m = RenameProgramEntry(makefile, oldBase + "d", newBinaryName + "d", optional: false);
        m = RenameProgramEntry(m, oldBase + "-cli", newBinaryName + "-cli", optional: true);
        m = RenameProgramEntry(m, oldBase + "-tx", newBinaryName + "-tx", optional: true);

        // Per-program automake variables (prefix form: '-' -> '_'). Rename by prefix, any suffix.
        // Same required/optional split  -  but note a program's variables can survive even when its
        // bin_PROGRAMS entry is commented out (Neoxa keeps neoxa_tx_* vars), so these still rename.
        string newVar = ToVarPrefix(newBinaryName);
        m = RenameProgramVariables(m, oldBase + "d", newVar + "d", optional: false);
        m = RenameProgramVariables(m, oldBase + "_cli", newVar + "_cli", optional: true);
        m = RenameProgramVariables(m, oldBase + "_tx", newVar + "_tx", optional: true);

        return m;
    }

    /// <summary>
    /// Renames one <c>bin_PROGRAMS</c> entry, tolerating either the standalone (<c>= prog</c>) or the
    /// conditional-append (<c>+= prog</c>) automake form and any number of programs on the same line
    /// (e.g. PIVX's <c>bin_PROGRAMS += pivx-cli pivx-tx</c>). The program token is matched whole
    /// (bounded by whitespace, <c>=</c>, or line end) so <c>dash-cli</c> is not a false match when
    /// renaming <c>dash</c>, and so a program never matches inside a longer name. Exactly one entry is
    /// renamed; zero or more than one fails loud.
    /// </summary>
    private static string RenameProgramEntry(string m, string oldProgram, string newProgram, bool optional)
    {
        // Whole-token match of <oldProgram> that sits on a bin_PROGRAMS line. The token is bounded by
        // a preceding whitespace/'=' and a trailing whitespace/end-of-line; the leading group keeps
        // the `bin_PROGRAMS [+]= ` prefix (and any earlier programs on the line) intact. A commented
        // entry (`#neoxa-tx`) is NOT matched (the '#' is not whitespace/'='), so it reads as absent.
        string pattern =
            @"(?m)^(?<lead>[ \t]*bin_PROGRAMS[ \t]*\+?=[^\r\n]*?[\s=])"
            + Regex.Escape(oldProgram)
            + @"(?<trail>[ \t]|$)";
        var rx = new Regex(pattern, RegexOptions.None, RegexTimeout);
        MatchCollection matches = rx.Matches(m);
        if (matches.Count == 0 && optional)
        {
            return m; // program not built by this base (e.g. commented out)  -  nothing to rename.
        }

        if (matches.Count != 1)
        {
            throw new PatchAnchorException(
                $"expected exactly one bin_PROGRAMS entry for [{oldProgram}] in Makefile.am, found {matches.Count}");
        }

        return rx.Replace(m, match => match.Groups["lead"].Value + newProgram + match.Groups["trail"].Value);
    }

    /// <summary>
    /// Renames every line-leading per-program automake variable whose name starts with
    /// <c>&lt;oldPrefix&gt;_</c> (an uppercase automake suffix such as <c>_SOURCES</c>/<c>_LDADD</c>/
    /// <c>_LIBTOOLFLAGS</c>) and that is an assignment/append. At least one such variable must exist
    /// or the patch fails loud. Only the variable name is rewritten; the value (RHS) is preserved.
    /// </summary>
    private static string RenameProgramVariables(string m, string oldPrefix, string newPrefix, bool optional)
    {
        // ^<oldPrefix>(_UPPER...) <ws>* [+]=    -  capture the suffix so it carries over unchanged.
        // The trailing (?=...) keeps the '='/'+=' in place; only the prefix is replaced.
        string pattern = @"(?m)^" + Regex.Escape(oldPrefix) + @"(?<suffix>(?:_[A-Za-z0-9]+)+)(?=\s*\+?=)";
        var rx = new Regex(pattern, RegexOptions.None, RegexTimeout);
        if (!rx.IsMatch(m))
        {
            if (optional)
            {
                return m; // no variables for this (optional) program  -  nothing to rename.
            }

            throw new PatchAnchorException(
                $"expected at least one line-leading [{oldPrefix}_*] automake variable in Makefile.am");
        }

        return rx.Replace(m, match => newPrefix + match.Groups["suffix"].Value);
    }

    /// <summary>The automake variable-name form of a program name: non-alphanumerics become <c>_</c>.</summary>
    private static string ToVarPrefix(string name)
    {
        return string.Create(name.Length, name, static (span, src) =>
        {
            for (int i = 0; i < src.Length; i++)
            {
                char ch = src[i];
                span[i] = char.IsLetterOrDigit(ch) ? ch : '_';
            }
        });
    }
}
