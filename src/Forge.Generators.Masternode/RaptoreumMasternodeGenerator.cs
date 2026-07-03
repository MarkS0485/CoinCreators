using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Masternode;

/// <summary>
/// Generates a Raptoreum (GhostRider) Masternode/Smartnode clone. Raptoreum's PoW is <b>GhostRider</b>
/// (CPU-only), exposed as <c>CBlockHeader::GetPOWHash()</c>; the block id is <c>GetHash()</c> (SHA-256d).
/// Unlike the Dash/Ravencoin bases it does NOT gate genesis with an
/// <c>assert(consensus.hashGenesisBlock == uint256S(...))</c>  -  instead each network calls
/// <c>VerifyGenesisPOW(genesis)</c> which grinds the nonce against the GhostRider target and then
/// <i>asserts the found nonce equals the hard-coded one</i>. Changing the coinbase (timestamp / output
/// pubkey / reward) shifts the first valid nonce, so that assert would abort the daemon.
/// </summary>
/// <remarks>
/// <para>So this generator does NOT use <see cref="GenesisH0"/>. Instead it rewrites
/// <c>VerifyGenesisPOW</c> to ADOPT the found nonce (mutating the genesis via <c>const_cast</c>) and
/// print a <c>GENESISMINE</c> line, rather than asserting  -  the daemon self-mines + adopts its
/// GhostRider genesis on first start, then the existing
/// <c>consensus.hashGenesisBlock = genesis.GetHash();</c> picks it up. The per-network genesis call's
/// nonce is zeroed so the grind starts from 0.</para>
/// <para>Four networks (<c>CMainParams</c>/<c>CTestNetParams</c>/<c>CDevNetParams</c>/
/// <c>CRegTestParams</c>)  -  there is no recipe "devnet", so devnet reuses the regtest identity. Genesis
/// targets are easy (mainnet <c>0x20001fff</c>, regtest <c>0x207fffff</c>) so the GhostRider grind is
/// quick. No bech32 HRP; Smartnode collateral is left at the Raptoreum default (DIP3/ProTx, not a
/// single chainparams constant). <c>VerifyGenesisPOW</c> already uses <c>std::cerr</c>, so the
/// GENESISMINE marker needs no extra include.</para>
/// </remarks>
public sealed class RaptoreumMasternodeGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";

    private const string OrigPszTimestamp =
        "\"The Times 22/Jan/2018 Raptoreum is name of the game for new generation of firms\"";
    private const string OrigGenesisOutputHex =
        "040184710fa689ad5023690c80f3a49c8f13f8d45b8c857fbcbc8bc4a8e4d3eb4b10f4d4604fa08dce601aaf0f470216fe1b51850b4acf21b179c45070ac7b03a9";

    // The VerifyGenesisPOW branch that asserts the found nonce matches the hard-coded one. Replaced with
    // a grind-and-adopt so the daemon mines + accepts its own GhostRider genesis after a coinbase change.
    private const string OrigVerifyAssertBranch =
        "            if (genesis.nNonce != block.nNonce) {\n"
        + "                std::cerr << \"VerifyGenesisPOW:  provided nNonce (\" << genesis.nNonce << \") invalid\" << std::endl;\n"
        + "                std::cerr << \"   nonce: \" << block.nNonce << \", pow hash: 0x\" << hash.ToString()\n"
        + "                          << \", block hash: 0x\" << block.GetHash().ToString() << std::endl;\n"
        + "                assert(genesis.nNonce == block.nNonce);\n"
        + "            } else {\n"
        + "                return;\n"
        + "            }";

    private const string NewVerifyAdoptBranch =
        "            // Forge: ADOPT the first valid nonce (grind-and-set) instead of asserting it matches a\n"
        + "            // hard-coded value  -  the coinbase identity changed, so the original nonce no longer holds.\n"
        + "            const_cast<CBlock&>(genesis).nNonce = block.nNonce;\n"
        + "            std::cerr << \"GENESISMINE nonce=\" << block.nNonce << \" powhash=\" << hash.ToString()\n"
        + "                      << \" hash=\" << block.GetHash().ToString() << std::endl;\n"
        + "            return;";

    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.Raptoreum;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Raptoreum
            && string.Equals(spec.Algorithm, "ghostrider", StringComparison.OrdinalIgnoreCase);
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity (4 networks) + VerifyGenesisPOW grind-and-adopt (GhostRider self-mine)"));

            PatchBinaryNames(spec, context.OutputPath, files);

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (ghostrider, mined by the daemon)"));

            WriteCoinMd(spec, context.OutputPath);
            files.Add(new GeneratedFile("COIN.md", "human-readable summary"));

            return new GenerationResult(
                true, files, [], new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
        }
        catch (PatchAnchorException ex)
        {
            return new GenerationResult(
                false, files, [Diagnostic.Error("patch", ex.Message)],
                new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
        }
    }

    private static void PatchChainParams(CoinSpec spec, string outRoot)
    {
        string path = Path.Combine(outRoot, ChainParamsRel.Replace('/', Path.DirectorySeparatorChar));
        string c = File.ReadAllText(path);

        // Shared genesis-helper literals (one global edit each).
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigGenesisOutputHex, spec.Identity.GenesisPubKeyHex);

        // The custom genesis mechanism: make VerifyGenesisPOW grind-and-adopt instead of assert.
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigVerifyAssertBranch, NewVerifyAdoptBranch);

        long reward = spec.GenesisRewardSatoshis;
        string r = reward.ToString(CultureInfo.InvariantCulture);

        // No recipe devnet  -  reuse the regtest identity for Raptoreum's extra devnet so it still builds.
        NetworkSpec dev = spec.Networks["regtest"];

        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], r,
            origMagic: [0x72, 0x74, 0x6d, 0x2e], origPort: 10226,
            origGenesisCall: "genesis = CreateGenesisBlock(1614369600, 1130, 0x20001fff, 4, 5000 * COIN);",
            origPubkey: 60, origScript: 16, origSecret: 128, origFixedSeeds: "pnSeed6_main");

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], r,
            origMagic: [0x74, 0x72, 0x74, 0x6d], origPort: 10230,
            origGenesisCall: "genesis = CreateGenesisBlock(1711078237, 971, 0x20001fff, 4, 5000 * COIN);",
            origPubkey: 123, origScript: 19, origSecret: 239, origFixedSeeds: "pnSeed6_test");

        c = PatchNetwork(c, "class CDevNetParams", dev, r,
            origMagic: [0xe2, 0xca, 0xff, 0xce], origPort: 19799,
            origGenesisCall: "genesis = CreateGenesisBlock(1688535726, 2841, 0x20001fff, 4, 5000 * COIN);",
            origPubkey: 140, origScript: 19, origSecret: 239, origFixedSeeds: null);

        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], r,
            origMagic: [0xfc, 0xc1, 0xb7, 0xdc], origPort: 19899,
            origGenesisCall: "genesis = CreateGenesisBlock(1614369600, 2, 0x207fffff, 4, 5000 * COIN);",
            origPubkey: 140, origScript: 19, origSecret: 239, origFixedSeeds: null);

        // VerifyGenesisPOW adopts the mined nonce + sets hashGenesisBlock, but the base STILL guards the
        // old genesis in several places that would now abort the daemon: the (multi-line) hashGenesisBlock
        // + merkle asserts, the height-0 checkpoints, and nMinimumChainWork/defaultAssumeValid. Neutralise
        // them so the freshly self-mined genesis is accepted.
        c = NeutraliseGenesisGuards(c);

        File.WriteAllText(path, c);
    }

    /// <summary>
    /// Drops/zeroes every reference to the BASE's genesis that would reject a freshly self-mined one:
    /// the multi-line <c>assert(consensus.hashGenesisBlock == uint256S("0x..."))</c> and
    /// <c>assert(genesis.hashMerkleRoot == uint256S("0x..."))</c> (all networks), the
    /// <c>nMinimumChainWork</c>/<c>defaultAssumeValid</c> seeds (note the upstream <c>"ox"</c> typo), and
    /// the <c>checkpointData</c> maps (which pin height-0/early-height hashes of a chain that no longer
    /// exists). Uses raw regex (multi-occurrence, newline-tolerant)  -  fail-quiet: if a guard isn't
    /// present the replace is a no-op.
    /// </summary>
    private static string NeutraliseGenesisGuards(string c)
    {
        var rxOpts = RegexOptions.None;
        var timeout = TimeSpan.FromSeconds(5);

        // Multi-line hashGenesisBlock + merkle asserts (the `==` and uint256S may be on separate lines).
        c = Regex.Replace(c,
            @"assert\(consensus\.hashGenesisBlock\s*==\s*uint256S\(""[0-9a-fA-Fox]+""\)\);",
            "/* hashGenesisBlock self-mined by VerifyGenesisPOW */;", rxOpts, timeout);
        c = Regex.Replace(c,
            @"assert\(genesis\.hashMerkleRoot\s*==\s*uint256S\(""[0-9a-fA-Fox]+""\)\);",
            "/* merkle self-derived from the new coinbase */;", rxOpts, timeout);

        // Chain-work / assume-valid seeds (multi-line; tolerate the upstream `ox`/missing-0x literals).
        c = Regex.Replace(c,
            @"consensus\.nMinimumChainWork\s*=\s*uint256S\(\s*""[0-9a-fA-Fox]+""\);",
            "consensus.nMinimumChainWork = uint256S(\"0x00\");", rxOpts, timeout);
        c = Regex.Replace(c,
            @"consensus\.defaultAssumeValid\s*=\s*uint256S\(\s*""[0-9a-fA-Fox]+""\);",
            "consensus.defaultAssumeValid = uint256S(\"0x00\");", rxOpts, timeout);

        // checkpointData maps -> empty. Matches `checkpointData = [(CCheckpointData)] { ...nested... } };`
        // via the two-closing-brace sentinel (same shape DashMasternodeGenerator relies on).
        c = Regex.Replace(c,
            @"checkpointData\s*=\s*(?:\(CCheckpointData\)\s*)?\{[\s\S]*?\}\s*\}\s*;",
            "checkpointData = (CCheckpointData) { {} };", rxOpts, timeout);

        return c;
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, string reward,
        byte[] origMagic, int origPort, string origGenesisCall,
        int origPubkey, int origScript, int origSecret, string? origFixedSeeds)
    {
        // Genesis call: zero the nonce (VerifyGenesisPOW grinds from there + adopts), apply recipe
        // nTime/nBits/reward, keep version 4. The daemon mines the GhostRider genesis at startup.
        c = PatchSetEngine.ReplaceInRegion(c, region, origGenesisCall,
            $"genesis = CreateGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.NBits}, 4, {reward});");

        byte[] magic = net.ParseMagicBytes();
        for (int i = 0; i < 4; i++)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"pchMessageStart[{i}] = 0x{origMagic[i]:x2};",
                $"pchMessageStart[{i}] = 0x{magic[i]:x2};");
        }

        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"nDefaultPort = {origPort.ToString(CultureInfo.InvariantCulture)};",
            $"nDefaultPort = {net.P2pPort.ToString(CultureInfo.InvariantCulture)};");

        // base58 prefixes  -  Raptoreum writes `std::vector<unsigned char>(1, N)` (space after the comma).
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1, {origPubkey.ToString(CultureInfo.InvariantCulture)});",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1, {net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1, {origScript.ToString(CultureInfo.InvariantCulture)});",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1, {net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1, {origSecret.ToString(CultureInfo.InvariantCulture)});",
            $"base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1, {net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // Seed nodes (SeedSpec6 two-arg array form); only main/testnet pass a symbol.
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<SeedSpec6>({origFixedSeeds}, {origFixedSeeds} + ARRAYLEN({origFixedSeeds}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: true));
        }

        return c;
    }

    private static void PatchBinaryNames(CoinSpec spec, string outRoot, List<GeneratedFile> files)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string path = Path.Combine(outRoot, MakefileAmRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string m = File.ReadAllText(path);
        m = MakefileProgramRenamer.Rename(m, "raptoreum", b.BinaryName);
        File.WriteAllText(path, m);
        files.Add(new GeneratedFile(MakefileAmRel, "daemon/cli/tx program names + automake variables branded (autotools)"));
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "ghostrider",
            ["note"] = "Genesis is mined by the daemon at startup: VerifyGenesisPOW grinds the GhostRider "
                + "nonce from 0 and adopts the first valid one (Forge rewrite). Read the GENESISMINE line "
                + "from stderr and pin the printed hash.",
        };

        var networks = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            networks[network] = new JsonObject
            {
                ["nTime"] = net.NTime,
                ["nBits"] = net.NBits,
                ["algorithm"] = "ghostrider",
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
        sb.Append("Generated by Forge from Raptoreum ").Append(spec.BaseVersion)
            .AppendLine("  -  Smartnode (DIP3) chain, genesis PoW algorithm `ghostrider` (CPU-only).");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box**: VerifyGenesisPOW grinds the GhostRider nonce");
        sb.AppendLine("from 0 and adopts the first valid one (Forge rewrite  -  the upstream asserts a hard-coded nonce).");
        sb.AppendLine("On first start each network prints a `GENESISMINE` line on stderr  -  pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("Four networks (main/testnet/devnet/regtest); devnet reuses the regtest identity. No bech32.");
        sb.AppendLine("Smartnode collateral left at the Raptoreum default (enforced via DIP3/ProTx).");
        sb.AppendLine();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            sb.Append("## ").AppendLine(network);
            sb.Append("- nTime: ").Append(net.NTime.ToString(CultureInfo.InvariantCulture)).AppendLine();
            sb.Append("- nBits: ").AppendLine(net.NBits);
            sb.Append("- magic: ").Append(net.MagicBytes)
                .Append(", p2p port: ").Append(net.P2pPort.ToString(CultureInfo.InvariantCulture))
                .Append(", rpc port: ").Append(net.RpcPort.ToString(CultureInfo.InvariantCulture)).AppendLine();
            sb.Append("- base58 prefixes: pubkey ").Append(net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture))
                .Append(", script ").Append(net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture))
                .Append(", secret ").Append(net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)).AppendLine();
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

    private static string CppString(string value)
    {
        var sb = new StringBuilder("\"");
        foreach (char ch in value)
        {
            if (ch is '\\' or '"')
            {
                sb.Append('\\');
            }

            sb.Append(ch);
        }

        return sb.Append('"').ToString();
    }
}
