using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Forge.Core;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Pow;

/// <summary>
/// Generates a Komodo (KMD) clone. Komodo is <b>Zcash-derived</b> (not vanilla Bitcoin Core): Equihash
/// proof-of-work, dPoW/auto-checkpoint, assetchains, GPL-3.0. Its chain parameters and genesis live in a
/// Zcash layout (<c>src/chainparams.cpp</c>, <c>CMutableTransaction</c> genesis builders, real
/// <c>nSolution</c> Equihash blocks from height 0). The autotools build is heavy and bespoke
/// (<c>zcutil/build.sh</c> + a <c>depends/</c> tree that builds libsodium, BerkeleyDB, boost, OpenSSL and
/// Rust/librustzcash from source).
/// </summary>
/// <remarks>
/// <para>
/// <b>Genesis strategy: rebrand-only (keep Komodo's original genesis block intact).</b> This is the
/// minimal, correct approach for the hardest base and is a verified property of Komodo's chainparams, not
/// a shortcut. Every network's genesis in <c>src/chainparams.cpp</c> is a <i>pre-computed Equihash block</i>
/// whose hash is pinned by <c>assert(consensus.hashGenesisBlock == uint256S("0x..."))</c>:
/// </para>
/// <list type="bullet">
/// <item><description>
/// <b>main</b>  -  the <c>CreateGenesisBlock</c> call is commented out; the genesis is built field-by-field
/// with a hardcoded 200,9 <c>nSolution</c> (a 1344-byte solver output), <c>nNonce = ...000b</c>,
/// <c>nTime = 1231006505</c>, and is asserted to equal <c>027e3758...</c>.
/// </description></item>
/// <item><description>
/// <b>testnet</b>  -  <c>genesis = CreateGenesisBlock(1296688602, nonce, nSolution(200,9), ...)</c> with its
/// own pinned hash.
/// </description></item>
/// <item><description>
/// <b>regtest</b>  -  uses the <i>tiny</i> Equihash parameters <c>N=48, K=5</c> with a small pre-computed
/// <c>nSolution</c> (<c>01936b7d...</c>), <c>nNonce = ...0009</c>, asserted to equal <c>029f11d8...</c>.
/// </description></item>
/// </list>
/// <para>
/// The genesis hash is a function of the coinbase (<c>pszTimestamp</c>, output pubkey, reward),
/// <c>nTime</c>, <c>nBits</c>, <c>nNonce</c> and <c>nSolution</c>. Changing ANY of those invalidates the
/// pre-computed <c>nSolution</c> (there is no managed Equihash solver to re-grind 200,9), so the genesis
/// would no longer satisfy <c>CheckEquihashSolution</c> at startup. Therefore this generator deliberately
/// <b>does not touch any genesis input</b>: it leaves the coinbase, nTime, nBits, nNonce and nSolution
/// exactly as Komodo ships them, so all three <c>hashGenesisBlock</c> asserts stay valid and the daemon
/// accepts its genesis. Only the <i>network identity</i> is rebranded  -  magic bytes, P2P port, base58
/// address prefixes  -  plus the binary names (autotools) and the conf/datadir branding. The recipe's
/// per-network <c>nTime</c>/<c>nBits</c>/<c>genesisRewardSatoshis</c>/<c>pszTimestamp</c>/genesis pubkey are
/// intentionally NOT applied to the genesis for this base (doing so would require the Equihash solver);
/// they remain documented in COIN.md.
/// </para>
/// <para>
/// Komodo has no transparent SegWit <c>bech32_hrp</c> (it predates SegWit; its only bech32 strings are the
/// Sapling shielded-address HRPs, which are left alone), so the recipe's <c>bech32Hrp</c> is not applied.
/// Binaries are <c>komodod</c>/<c>komodo-cli</c>/<c>komodo-tx</c> in <c>src/Makefile.am</c>; they are
/// rebranded to the coin (e.g. <c>moonmodod</c>/<c>moonmodo-cli</c>/<c>moonmodo-tx</c>).
/// </para>
/// </remarks>
public sealed class KomodoPowGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileRel = "src/Makefile.am";
    private const string UtilRel = "src/util.cpp";

    public CoinFamily Family => CoinFamily.Pow;

    public BaseChain Base => BaseChain.Komodo;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Komodo
            && string.Equals(spec.Algorithm, "equihash", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        var files = new List<GeneratedFile>();

        try
        {
            CopyTree(context.BaseTreePath, context.OutputPath);

            PatchChainParams(spec, context.OutputPath);
            files.Add(new GeneratedFile(ChainParamsRel, "network identity rebranded (magic/port/base58 prefixes); Komodo's original Equihash genesis kept intact so every hashGenesisBlock assert stays valid"));

            PatchBinaryNames(spec, context.OutputPath, files);
            PatchBranding(spec, context.OutputPath, files);

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "genesis approach (rebrand-only: Komodo's pre-computed Equihash genesis is preserved)"));

            WriteCoinMd(spec, context.OutputPath);
            files.Add(new GeneratedFile("COIN.md", "human-readable summary"));

            // Genesis is Komodo's own pre-mined Equihash block (kept intact): no constants to return.
            return new GenerationResult(
                true, files, [], new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
        }
        catch (PatchAnchorException ex)
        {
            return new GenerationResult(
                false, files, [Diagnostic.Error("patch", ex.Message)],
                new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
        }
        catch (InvalidOperationException ex)
        {
            return new GenerationResult(
                false, files, [Diagnostic.Error("genesis", ex.Message)],
                new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
        }
    }

    private static void PatchChainParams(CoinSpec spec, string outRoot)
    {
        string path = Path.Combine(outRoot, ChainParamsRel.Replace('/', Path.DirectorySeparatorChar));
        string c = File.ReadAllText(path);

        // Per-network identity ONLY. The genesis (coinbase, nTime, nBits, nNonce, nSolution) is left
        // untouched so each pinned hashGenesisBlock assert remains valid (no Equihash solver here).
        // Komodo's stock magic bytes per network (pchMessageStart[0..3], set individually):
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"],
            origMagic: [0xf9, 0xee, 0xe4, 0x8d], origPort: 7770);
        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"],
            origMagic: [0x5A, 0x1F, 0x7E, 0x62], origPort: 17770);
        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"],
            origMagic: [0xaa, 0x8e, 0xf3, 0xf5], origPort: 17779);

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(string c, string region, NetworkSpec net, byte[] origMagic, int origPort)
    {
        // Magic bytes  -  patched index-by-index, tolerated-if-absent so a network that does not set an
        // index here is simply skipped. Komodo's literals are mixed case (0xf9 / 0x5A), so the original
        // literal is matched case-insensitively while the replacement is emitted lowercase.
        byte[] magic = net.ParseMagicBytes();
        for (int i = 0; i < 4; i++)
        {
            c = ReplaceMagicIndex(c, region, i, origMagic[i], magic[i]);
        }

        // P2P port (default port). Exactly once in the region.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"nDefaultPort = {origPort.ToString(CultureInfo.InvariantCulture)};",
            $"nDefaultPort = {net.P2pPort.ToString(CultureInfo.InvariantCulture)};");

        // base58 address prefixes. Komodo uses two syntaxes across networks:
        //   main/testnet:  base58Prefixes[PUBKEY_ADDRESS] = {60};
        //   regtest:       base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,60);
        // A single regex per prefix tolerates both forms and preserves the original syntax.
        c = ReplaceBase58Prefix(c, region, "PUBKEY_ADDRESS", net.PubkeyAddressPrefix);
        c = ReplaceBase58Prefix(c, region, "SCRIPT_ADDRESS", net.ScriptAddressPrefix);
        c = ReplaceBase58Prefix(c, region, "SECRET_KEY", net.SecretKeyPrefix);

        return c;
    }

    /// <summary>
    /// Rewrites <c>pchMessageStart[i] = 0x..;</c> in a region. The original byte literal is matched
    /// case-insensitively (Komodo mixes <c>0xf9</c> and <c>0x5A</c>); a no-op if absent in the region.
    /// </summary>
    private static string ReplaceMagicIndex(string c, string region, int index, byte origByte, byte newByte)
    {
        var rx = new Regex(
            $@"pchMessageStart\[{index}\]\s*=\s*0x{origByte:x2}\s*;",
            RegexOptions.IgnoreCase,
            TimeSpan.FromSeconds(5));

        (int start, int end) = LocateRegion(c, region);
        string body = c[start..end];
        if (!rx.IsMatch(body))
        {
            return c; // not set in this region  -  tolerated.
        }

        body = rx.Replace(body, $"pchMessageStart[{index}] = 0x{newByte:x2};", 1);
        return string.Concat(c.AsSpan(0, start), body, c.AsSpan(end));
    }

    /// <summary>
    /// Rewrites a single <c>base58Prefixes[NAME] = ...;</c> assignment in a region, accepting either the
    /// brace form (<c>{60}</c>) or the vector form (<c>std::vector&lt;unsigned char&gt;(1,60)</c>) and
    /// preserving whichever the base uses. Must match exactly once in the region.
    /// </summary>
    private static string ReplaceBase58Prefix(string c, string region, string name, int value)
    {
        string v = value.ToString(CultureInfo.InvariantCulture);

        (int start, int end) = LocateRegion(c, region);
        string body = c[start..end];

        var braceRx = new Regex(
            $@"base58Prefixes\[{name}\]\s*=\s*\{{\s*\d+\s*\}}\s*;",
            RegexOptions.None,
            TimeSpan.FromSeconds(5));
        var vectorRx = new Regex(
            $@"base58Prefixes\[{name}\]\s*=\s*std::vector<unsigned char>\(\s*1\s*,\s*\d+\s*\)\s*;",
            RegexOptions.None,
            TimeSpan.FromSeconds(5));

        int braceCount = braceRx.Count(body);
        int vectorCount = vectorRx.Count(body);

        if (braceCount + vectorCount != 1)
        {
            throw new PatchAnchorException(
                $"expected exactly one base58Prefixes[{name}] assignment in region [{region}], found {braceCount + vectorCount}");
        }

        body = braceCount == 1
            ? braceRx.Replace(body, $"base58Prefixes[{name}] = {{{v}}};", 1)
            : vectorRx.Replace(body, $"base58Prefixes[{name}] = std::vector<unsigned char>(1,{v});", 1);

        return string.Concat(c.AsSpan(0, start), body, c.AsSpan(end));
    }

    /// <summary>
    /// Renames the autotools program triple in <c>src/Makefile.am</c>. Komodo's binaries are
    /// <c>komodod</c>/<c>komodo-cli</c>/<c>komodo-tx</c> (per-program automake variable prefixes
    /// <c>komodod</c>, <c>komodo_cli</c>, <c>komodo_tx</c>). All three are rebranded to the coin's binary
    /// name; RHS source filenames (<c>bitcoind.cpp</c>, <c>komodo-tx.cpp</c>, <c>*-res.rc</c>) are left
    /// untouched so no files move.
    /// </summary>
    private static void PatchBinaryNames(CoinSpec spec, string outRoot, List<GeneratedFile> files)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string newVar = ToVarPrefix(b.BinaryName);
        string path = Path.Combine(outRoot, MakefileRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string m = File.ReadAllText(path);

        // bin_PROGRAMS entries (hyphenated/plain form).
        m = RenameProgramEntry(m, "komodod", b.BinaryName + "d");
        m = RenameProgramEntry(m, "komodo-cli", b.BinaryName + "-cli");
        m = RenameProgramEntry(m, "komodo-tx", b.BinaryName + "-tx");

        // Per-program automake variables (prefix form, any uppercase suffix).
        m = RenameProgramVariables(m, "komodod", newVar + "d");
        m = RenameProgramVariables(m, "komodo_cli", newVar + "_cli");
        m = RenameProgramVariables(m, "komodo_tx", newVar + "_tx");

        File.WriteAllText(path, m);
        files.Add(new GeneratedFile(MakefileRel, "daemon/cli/tx program names + per-program automake variables branded (autotools)"));

        // The test target reuses the daemon's flags via $(komodod_CPPFLAGS)/$(komodod_LDADD) in
        // src/Makefile.ktest.include. Renaming komodod_* above would leave those as undefined (empty)
        // variables  -  which silently drops BITCOIN_INCLUDES and breaks the test compile
        // (cryptoconditions.h not found). Repoint the references at the renamed daemon variables so the
        // generated tree stays self-consistent and `make` (with tests) succeeds.
        PatchTestMakefileRefs(newVar, outRoot, files);
    }

    /// <summary>
    /// Repoints the test makefile's <c>$(komodod_CPPFLAGS)</c>/<c>$(komodod_LDADD)</c> references at the
    /// renamed daemon variables (e.g. <c>$(moonmodod_CPPFLAGS)</c>). Tolerated-if-absent: a base built
    /// with <c>--disable-tests</c> may omit the file.
    /// </summary>
    private static void PatchTestMakefileRefs(string newVar, string outRoot, List<GeneratedFile> files)
    {
        const string testIncludeRel = "src/Makefile.ktest.include";
        string path = Path.Combine(outRoot, testIncludeRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string t = File.ReadAllText(path);
        bool any = false;
        any |= TryReplaceAll(ref t, "$(komodod_CPPFLAGS)", $"$({newVar}d_CPPFLAGS)");
        any |= TryReplaceAll(ref t, "$(komodod_LDADD)", $"$({newVar}d_LDADD)");
        any |= TryReplaceAll(ref t, "$(komodod_CXXFLAGS)", $"$({newVar}d_CXXFLAGS)");
        any |= TryReplaceAll(ref t, "$(komodod_LDFLAGS)", $"$({newVar}d_LDFLAGS)");

        if (any)
        {
            File.WriteAllText(path, t);
            files.Add(new GeneratedFile(testIncludeRel, "test target's $(komodod_*) flag references repointed at the renamed daemon variables"));
        }
    }

    /// <summary>
    /// Rebrands the conf filename and the Unix/Windows/macOS data-dir names in <c>src/util.cpp</c>. Each
    /// edit is tolerated-if-absent so the generator never fails the build over cosmetic branding. Komodo's
    /// stock values are <c>komodo.conf</c>, the <c>"Komodo"</c> AppData/Application-Support folder, and the
    /// <c>~/.komodo</c> unix dir.
    /// </summary>
    private static void PatchBranding(CoinSpec spec, string outRoot, List<GeneratedFile> files)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string path = Path.Combine(outRoot, UtilRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string u = File.ReadAllText(path);
        bool any = false;

        // conf filename: strcpy(confname,"komodo.conf");
        any |= TryReplaceGlobalOnce(ref u,
            "strcpy(confname,\"komodo.conf\");",
            $"strcpy(confname,\"{b.ConfFileName}\");");

        // Windows/macOS AppData folder: pathRet /= "Komodo"; (two occurrences  -  win + mac).
        any |= TryReplaceAll(ref u, "pathRet /= \"Komodo\";", $"pathRet /= \"{b.DataDirOther}\";");

        // Unix datadir: return pathRet / ".komodo"; and ".komodo" / chainName.symbol().
        any |= TryReplaceGlobalOnce(ref u,
            "return pathRet / \".komodo\";",
            $"return pathRet / \".{b.BinaryName}\";");
        any |= TryReplaceGlobalOnce(ref u,
            "return pathRet / \".komodo\" / chainName.symbol();",
            $"return pathRet / \".{b.BinaryName}\" / chainName.symbol();");

        if (any)
        {
            File.WriteAllText(path, u);
            files.Add(new GeneratedFile(UtilRel, "conf filename + data dir names branded"));
        }
    }

    // ---- helpers ----

    private static bool TryReplaceGlobalOnce(ref string content, string target, string replacement)
    {
        if (CountOccurrences(content, target) != 1)
        {
            return false;
        }

        content = content.Replace(target, replacement, StringComparison.Ordinal);
        return true;
    }

    private static bool TryReplaceAll(ref string content, string target, string replacement)
    {
        if (CountOccurrences(content, target) == 0)
        {
            return false;
        }

        content = content.Replace(target, replacement, StringComparison.Ordinal);
        return true;
    }

    private static (int Start, int End) LocateRegion(string content, string regionAnchor)
    {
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

    private static string RenameProgramEntry(string m, string oldProgram, string newProgram)
    {
        string pattern =
            @"(?m)^(?<lead>[ \t]*bin_PROGRAMS[ \t]*\+?=[^\r\n]*?[\s=])"
            + Regex.Escape(oldProgram)
            + @"(?<trail>[ \t]|$)";
        var rx = new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(5));
        MatchCollection matches = rx.Matches(m);
        if (matches.Count != 1)
        {
            throw new PatchAnchorException(
                $"expected exactly one bin_PROGRAMS entry for [{oldProgram}] in Makefile.am, found {matches.Count}");
        }

        return rx.Replace(m, match => match.Groups["lead"].Value + newProgram + match.Groups["trail"].Value);
    }

    private static string RenameProgramVariables(string m, string oldPrefix, string newPrefix)
    {
        string pattern = @"(?m)^" + Regex.Escape(oldPrefix) + @"(?<suffix>(?:_[A-Za-z0-9]+)+)(?=\s*\+?=)";
        var rx = new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(5));
        if (!rx.IsMatch(m))
        {
            throw new PatchAnchorException(
                $"expected at least one line-leading [{oldPrefix}_*] automake variable in Makefile.am");
        }

        return rx.Replace(m, match => newPrefix + match.Groups["suffix"].Value);
    }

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

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "equihash",
            ["approach"] = "rebrand-only",
            ["note"] = "Komodo's genesis is a PRE-COMPUTED Equihash block per network (main/testnet use "
                + "Equihash 200,9; regtest uses the tiny 48,5 params). The genesis hash is pinned by "
                + "assert(consensus.hashGenesisBlock == uint256S(\"0x...\")). Changing any genesis input "
                + "(coinbase/nTime/nBits/nNonce/nSolution) would invalidate the pre-computed nSolution, and "
                + "there is no managed Equihash solver to re-grind it. The generator therefore KEEPS "
                + "Komodo's original genesis intact (all three asserts stay valid) and rebrands only the "
                + "network identity (magic/port/base58 prefixes), binary names, and conf/datadir.",
        };

        var networks = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            networks[network] = new JsonObject
            {
                ["recipeNTime"] = net.NTime,
                ["recipeNBits"] = net.NBits,
                ["genesis"] = "preserved (Komodo original Equihash block; recipe nTime/nBits NOT applied to genesis)",
                ["equihash"] = network == "regtest" ? "48,5 (regtest)" : "200,9",
            };
        }

        root["networks"] = networks;
        string json = root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(outRoot, "genesis-mining.json"), json + Environment.NewLine);
    }

    private static void WriteCoinMd(CoinSpec spec, string outRoot)
    {
        var sb = new StringBuilder();
        sb.Append("# ").Append(spec.Identity.Name).Append(" (").Append(spec.Identity.Ticker).AppendLine(")");
        sb.AppendLine();
        sb.Append("Generated by Forge from Komodo ").Append(spec.BaseVersion)
            .Append("  -  Equihash proof-of-work (Zcash-derived), algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("**Genesis (rebrand-only).** Komodo ships a pre-computed Equihash genesis block for each");
        sb.AppendLine("network (main/testnet: Equihash 200,9; regtest: the tiny 48,5 params), with its hash pinned");
        sb.AppendLine("by `assert(consensus.hashGenesisBlock == uint256S(\"0x...\"))`. The genesis hash depends on the");
        sb.AppendLine("coinbase, nTime, nBits, nNonce and the Equihash `nSolution`; changing any of them would");
        sb.AppendLine("invalidate the pre-computed solution and there is no Equihash solver in the generator. So this");
        sb.AppendLine("coin **keeps Komodo's original genesis block intact** (all asserts remain valid) and rebrands");
        sb.AppendLine("only the network identity: magic bytes, P2P port, and base58 address prefixes  -  plus the");
        sb.AppendLine("daemon/cli/tx binary names and the conf/datadir branding.");
        sb.AppendLine();
        sb.AppendLine("> The recipe's per-network `nTime`/`nBits`/`genesisRewardSatoshis`, `pszTimestamp` and genesis");
        sb.AppendLine("> pubkey are intentionally **not** applied to the genesis for this base (that would require the");
        sb.AppendLine("> Equihash solver). They are recorded below for reference only.");
        sb.AppendLine();
        sb.Append("Recipe genesis coinbase (reference): `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            sb.Append("## ").AppendLine(network);
            sb.Append("- magic: ").Append(net.MagicBytes)
                .Append(", p2p port: ").Append(net.P2pPort.ToString(CultureInfo.InvariantCulture))
                .Append(", rpc port: ").Append(net.RpcPort.ToString(CultureInfo.InvariantCulture)).AppendLine();
            sb.Append("- base58 prefixes: pubkey ").Append(net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture))
                .Append(", script ").Append(net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture))
                .Append(", secret ").Append(net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)).AppendLine();
            sb.Append("- recipe nTime (reference): ").Append(net.NTime.ToString(CultureInfo.InvariantCulture))
                .Append(", recipe nBits (reference): ").AppendLine(net.NBits);
            sb.AppendLine();
        }

        File.WriteAllText(Path.Combine(outRoot, "COIN.md"), sb.ToString());
    }

    private static void CopyTree(string source, string destination)
    {
        var src = new DirectoryInfo(source);
        if (!src.Exists)
        {
            throw new DirectoryNotFoundException($"base tree not found: {source}");
        }

        Directory.CreateDirectory(destination);
        foreach (FileInfo file in src.GetFiles())
        {
            file.CopyTo(Path.Combine(destination, file.Name), overwrite: true);
        }

        foreach (DirectoryInfo dir in src.GetDirectories())
        {
            if (string.Equals(dir.Name, ".git", StringComparison.Ordinal))
            {
                continue;
            }

            CopyTree(dir.FullName, Path.Combine(destination, dir.Name));
        }
    }
}
