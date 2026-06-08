using CoinCreators.Core;
using CoinCreators.Templates;

namespace CoinCreators.Generators.Pow;

/// <summary>
/// Deep-rebrand pass: rewrites the small set of clearly-safe, USER-FACING "Bitcoin" / "BTC"
/// strings that survive <see cref="PatchBranding"/> — the currency unit shown on every amount,
/// the BIP21 <c>bitcoin:</c> payment-URI scheme, the human-readable client/application name, and
/// the project homepage URL.
///
/// <para>
/// HARD rule: this NEVER touches anything the C++ build depends on — no <c>#include</c> paths,
/// <c>namespace</c>s, <c>BITCOIN_*</c> / include-guard macros, class/function/variable identifiers,
/// file or directory names, chainparams network internals (magic/seeds/ports — those are handled
/// elsewhere), the <c>.conf</c>/datadir names (already done by PatchBranding), tests, or
/// <c>depends/</c>. Only the string-literal VALUES that the user reads are rewritten.
/// </para>
///
/// <para>
/// Every edit is anchored and match-exactly-once (<see cref="PatchSetEngine.ReplaceGlobalOnce"/>),
/// so a drifted/renamed anchor fails loud rather than silently mis-patching. Each file is optional:
/// some GUI/build files are absent depending on build configuration, so a missing file is simply
/// skipped — only files that ARE present must contain their anchors.
/// </para>
/// </summary>
public sealed partial class BitcoinPowGenerator
{
    private const string FeerateRel = "src/policy/feerate.h";
    private const string RootCMakeRel = "CMakeLists.txt";
    private const string GuiUtilRel = "src/qt/guiutil.cpp";
    private const string PaymentServerRel = "src/qt/paymentserver.cpp";

    /// <summary>
    /// Applies the user-facing string rebrand to whichever of the targeted files exist in the
    /// copied base tree. Records each touched file in <paramref name="files"/>.
    /// </summary>
    private static void DeepRebrand(CoinSpec spec, string outRoot, List<GeneratedFile> files)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string ticker = spec.Identity.Ticker;   // e.g. "MOON" — the unit shown on every amount.
        string scheme = b.BinaryName;            // e.g. "mooncoin" — the BIP21 URI scheme.
        string brand = b.BrandName;              // e.g. "MoonCoin" — the display name.

        // 1. Currency unit: const std::string CURRENCY_UNIT = "BTC"; -> "<TICKER>".
        //    Safe: only the literal value changes; the CURRENCY_UNIT identifier is untouched.
        PatchFile(outRoot, FeerateRel, files, "currency unit branded", c =>
            PatchSetEngine.ReplaceGlobalOnce(c,
                "const std::string CURRENCY_UNIT = \"BTC\";",
                $"const std::string CURRENCY_UNIT = \"{ticker}\";"));

        // 2. Client / application display name + project URL (root CMakeLists.txt).
        //    CLIENT_NAME is the single source of the human-readable app name used by the daemon,
        //    GUI title, About dialog and user-agent comment. Safe: only the quoted value changes.
        PatchFile(outRoot, RootCMakeRel, files, "client display name + homepage URL branded", c =>
        {
            c = PatchSetEngine.ReplaceGlobalOnce(c,
                "set(CLIENT_NAME \"Bitcoin Core\")",
                $"set(CLIENT_NAME \"{brand} Core\")");
            // Optional project homepage URL shown in About/help text -> placeholder.
            c = PatchSetEngine.ReplaceGlobalOnce(c,
                "HOMEPAGE_URL \"https://bitcoincore.org/\"",
                $"HOMEPAGE_URL \"https://{scheme}.org/\"");
            return c;
        });

        // 3. BIP21 payment-URI scheme in the Qt GUI (guiutil.cpp): the scheme check and the
        //    formatter. Only the scheme string changes (bitcoin -> <binaryName>); the surrounding
        //    parseBitcoinURI/formatBitcoinURI function names are NOT renamed.
        PatchFile(outRoot, GuiUtilRel, files, "BIP21 URI scheme branded", c =>
        {
            c = PatchSetEngine.ReplaceGlobalOnce(c,
                "QString(\"bitcoin\")",
                $"QString(\"{scheme}\")");
            c = PatchSetEngine.ReplaceGlobalOnce(c,
                "QString(\"bitcoin:%1\")",
                $"QString(\"{scheme}:%1\")");
            return c;
        });

        // 4. BIP21 URI prefix value used by the payment server (paymentserver.cpp). Only the string
        //    literal value of BITCOIN_IPC_PREFIX changes; the variable name is left alone.
        PatchFile(outRoot, PaymentServerRel, files, "BIP21 IPC URI prefix branded", c =>
            PatchSetEngine.ReplaceGlobalOnce(c,
                "BITCOIN_IPC_PREFIX(\"bitcoin:\")",
                $"BITCOIN_IPC_PREFIX(\"{scheme}:\")"));
    }

    /// <summary>
    /// Reads a base-tree file (skipping if absent), applies <paramref name="transform"/>, writes it
    /// back only if it changed, and records it. A missing file is tolerated (some GUI/build files
    /// differ by configuration); a present file whose anchors are absent throws via the transform.
    /// </summary>
    private static void PatchFile(
        string outRoot, string relPath, List<GeneratedFile> files, string note, Func<string, string> transform)
    {
        string path = Path.Combine(outRoot, relPath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string original = File.ReadAllText(path);
        string patched = transform(original);
        if (!string.Equals(original, patched, StringComparison.Ordinal))
        {
            File.WriteAllText(path, patched);
            files.Add(new GeneratedFile(relPath, note));
        }
    }
}
