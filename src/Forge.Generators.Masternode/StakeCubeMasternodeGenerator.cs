using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Masternode;

/// <summary>
/// Generates a StakeCube (SCC) Masternode clone. StakeCube is a modern Dash-lineage chain (Dash Core
/// 0.17 / DIP3 / LLMQ / BLS) whose block <c>GetHash()</c> is <b>X11</b> at genesis and switches to
/// <b>FiroPoW/ProgPoW</b> only after a height/time gate, so  -  exactly like
/// <see cref="DashMasternodeGenerator"/>  -  the genesis cannot be mined in managed C#. This generator
/// copies the base tree, rewrites the chain identity in <c>src/chainparams.cpp</c> (timestamp,
/// genesis output pubkey, magic bytes, P2P port, base58 prefixes, genesis reward, masternode-payment
/// start height) per network, and uses <see cref="GenesisH0"/> to turn every genesis-hash assert into
/// a self-mining loop so the daemon mines its own X11 genesis on first start. The result carries an
/// empty genesis dictionary; the real constants are emitted by the daemon on the build box (read the
/// <c>GENESISMINE</c> line from stderr).
/// </summary>
/// <remarks>
/// <para>StakeCube defines FOUR network classes in <c>src/chainparams.cpp</c> (<c>CMainParams</c>,
/// <c>CTestNetParams</c>, <c>CDevNetParams</c>, <c>CRegTestParams</c>), just like Dash. The recipe
/// supplies only the three canonical networks (main/testnet/regtest); the extra devnet reuses the
/// testnet identity. StakeCube has NO SegWit <c>bech32_hrp</c> (no <c>bech32_hrp</c> anywhere in
/// chainparams), so no HRP is patched. Masternode collateral is enforced via DIP3/ProTx (EvoDB), not
/// a single chainparams constant, so it is intentionally NOT patched.</para>
///
/// <para><b>FiroPoW / genesis handling (verified against <c>src/primitives/block.cpp</c> on
/// <c>develop</c>).</b> <c>CBlockHeader::GetHash()</c> returns <c>progpow_hash_light(...)</c> when
/// <c>IsProgPow()</c> is true, otherwise <c>HashX11(...)</c>. <c>IsProgPow()</c> is
/// <c>(nTime &gt; SCC_GEN_TIME &amp;&amp; nTime &gt;= Params().GetConsensus().nPPSwitchTime)</c>, where
/// <c>SCC_GEN_TIME == 1601898626</c> (the mainnet genesis nTime; defined in
/// <c>src/consensus/params.h</c>). The leading <c>nTime &gt; SCC_GEN_TIME</c> guard exists precisely so
/// that, while the <c>CChainParams</c> constructor is running (when <c>Params()</c> is not yet usable),
/// the genesis hashes via <b>X11</b>, never ProgPoW. Because every stock genesis nTime is
/// &lt;= <c>SCC_GEN_TIME</c> (main = 1601898626, testnet/devnet/regtest = 1598001152), the injected
/// X11 mining loop hashes the genesis exactly as the daemon will validate it. The ONLY constraint this
/// places on a recipe is that each network's genesis <c>nTime</c> must stay &lt;= 1601898626
/// (<see cref="MaxGenesisNTime"/>); a higher nTime past <c>nPPSwitchTime</c> would flip the genesis to
/// ProgPoW and the X11-mined hash would be rejected by the daemon. We assert that constraint up front
/// (fail-loud) and, defensively (mirroring how Ravencoin/Neoxa force their progpow activation high in
/// the mining-loop preamble), force <c>consensus.nPPSwitchTime = INT_MAX</c> in the loop preamble so
/// any local ProgPoW gate is pushed out of reach as well. No FiroPoW preamble math is needed because
/// the genesis is X11 by the <c>nTime &gt; SCC_GEN_TIME</c> short-circuit.</para>
///
/// <para>Base-specific quirk: StakeCube's genesis-hash and merkle asserts use
/// <c>uint256S("00000...")</c> <b>without the <c>0x</c> prefix</c></b> that
/// <see cref="GenesisH0"/>'s regexes expect (and the testnet/devnet/regtest hashes are identical
/// across three classes). Both assert families are normalised to add <c>0x</c> first so GenesisH0 can
/// strip/replace them. The merkle root changes once the coinbase identity changes, so all merkle
/// asserts must go.</para>
/// </remarks>
public sealed class StakeCubeMasternodeGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";

    // Shared genesis-helper literals (single CreateGenesisBlock convenience overload; one global edit each).
    private const string OrigPszTimestamp =
        "\"01/Oct/2020 StakeCubeCoin swaps to DASH codebase\"";

    private const string OrigGenesisOutputHex =
        "040184710fa689ad5023690c80f3a49c8f13f8d45b8c857fbcbc8bc4a8e4d3eb4b10f4d4604fa08dce601aaf0f470216fe1b51850b4acf21b179c45070ac7b03a9";

    // SCC_GEN_TIME (src/consensus/params.h) == the mainnet genesis nTime. While nTime <= this value,
    // CBlockHeader::IsProgPow() is false, so the genesis hashes via X11 (mineable by GenesisH0's loop).
    private const uint MaxGenesisNTime = 1601898626;

    // A low masternode-payment start height so a fresh chain pays masternodes quickly. StakeCube ships
    // 200 (main) / 4010 (testnet/devnet) / 240 (regtest); regtest already 240, so left untouched.
    private const int MasternodePaymentsStartBlock = 240;

    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.StakeCube;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.StakeCube;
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + masternode params patched; X11 genesis self-mining injected"));

            PatchBinaryNames(spec, context.OutputPath);
            files.Add(new GeneratedFile(MakefileAmRel, "daemon/cli/tx program names rebranded (autotools)"));

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (mined by the daemon on the box)"));

            WriteCoinMd(spec, context.OutputPath);
            files.Add(new GeneratedFile("COIN.md", "human-readable summary"));

            // Genesis is mined by the daemon on the box, so no managed constants are produced.
            var genesis = new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase);
            return new GenerationResult(true, files, [], genesis);
        }
        catch (PatchAnchorException ex)
        {
            return new GenerationResult(
                false, files, [Diagnostic.Error("patch", ex.Message)],
                new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
        }
        catch (InvalidOperationException ex)
        {
            // GenesisH0 throws this when no genesis asserts are found (wrong base / already patched);
            // the genesis-nTime guard below also throws it when a recipe would flip genesis to ProgPoW.
            return new GenerationResult(
                false, files, [Diagnostic.Error("genesis", ex.Message)],
                new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
        }
    }

    private static void PatchChainParams(CoinSpec spec, string outRoot)
    {
        // Fail-loud guard: any network whose genesis nTime exceeds SCC_GEN_TIME would, past nPPSwitchTime,
        // hash via FiroPoW/ProgPoW  -  the X11 self-mining loop's hash would then be rejected by the daemon.
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec n = spec.Networks[network];
            if (n.NTime > MaxGenesisNTime)
            {
                throw new InvalidOperationException(
                    $"StakeCube genesis nTime for [{network}] is {n.NTime}, which exceeds SCC_GEN_TIME "
                    + $"({MaxGenesisNTime}); the genesis would hash via FiroPoW/ProgPoW instead of X11 and the "
                    + "daemon-mined genesis would be rejected. Lower the recipe nTime to <= SCC_GEN_TIME.");
            }
        }

        string path = Path.Combine(outRoot, ChainParamsRel.Replace('/', Path.DirectorySeparatorChar));
        string c = File.ReadAllText(path);

        // Two global edits to the shared genesis helper (pszTimestamp + genesis output pubkey hex).
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigGenesisOutputHex, spec.Identity.GenesisPubKeyHex);

        long reward = spec.GenesisRewardSatoshis;

        // class CMainParams. pchMessageStart = 0x06 0x73 0x44 0x51; port 40000; MN start 200; seeds pnSeed6_main.
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward,
            origMagic: [0x06, 0x73, 0x44, 0x51], origPort: 40000,
            origGenesisCall: "genesis = CreateGenesisBlock(1601898626, 433472, 0x1e0ffff0, 1, 50 * COIN);",
            origPubkey: 125, origScript: 117, origSecret: 253,
            origMasternodeStart: "200", origFixedSeeds: "pnSeed6_main");

        // class CTestNetParams. pchMessageStart = 0xce 0xe3 0xca 0xff; port 39995; MN start 4010; seeds pnSeed6_test.
        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward,
            origMagic: [0xce, 0xe3, 0xca, 0xff], origPort: 39995,
            origGenesisCall: "genesis = CreateGenesisBlock(1598001152UL, 585972UL, 0x1e0ffff0, 1, 50 * COIN);",
            origPubkey: 140, origScript: 19, origSecret: 239,
            origMasternodeStart: "4010", origFixedSeeds: "pnSeed6_test");

        // class CDevNetParams (no recipe entry: reuse the testnet identity). pchMessageStart = 0xe2 0xca 0xff 0xce;
        // port 19799; MN start 4010. Devnet clears its fixed seeds (only vFixedSeeds.clear()), so no seeds anchor.
        c = PatchNetwork(c, "class CDevNetParams", spec.Networks["testnet"], reward,
            origMagic: [0xe2, 0xca, 0xff, 0xce], origPort: 19799,
            origGenesisCall: "genesis = CreateGenesisBlock(1598001152UL, 585972UL, 0x1e0ffff0, 1, 50 * COIN);",
            origPubkey: 140, origScript: 19, origSecret: 239,
            origMasternodeStart: "4010", origFixedSeeds: null);

        // class CRegTestParams. pchMessageStart = 0xfc 0xc1 0xb7 0xdc; port 19899; already ships MN start 240
        // (so no MN anchor) and clears its fixed seeds (so no seeds anchor).
        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward,
            origMagic: [0xfc, 0xc1, 0xb7, 0xdc], origPort: 19899,
            origGenesisCall: "genesis = CreateGenesisBlock(1598001152UL, 585972UL, 0x1e0ffff0, 1, 50 * COIN);",
            origPubkey: 140, origScript: 19, origSecret: 239,
            origMasternodeStart: null, origFixedSeeds: null);

        // Normalise the genesis-hash and merkle asserts to add the 0x prefix GenesisH0's regexes expect
        // (StakeCube writes them without 0x). The testnet/devnet/regtest hashes are identical across three
        // classes and the merkle root is identical across all four, so these are whole-file replacements
        // with the appropriate occurrence counts.
        c = NormaliseAsserts(c);

        // Let the daemon mine its own X11 genesis for every network. GetHash() is X11 while
        // nTime <= SCC_GEN_TIME (enforced above), so no FiroPoW math is needed; we still push the local
        // ProgPoW gate out of reach defensively. StakeCube uses `#include <chainparams.h>` (angle
        // brackets) so GenesisH0 auto-adds <cstdio> for the loop's fprintf; <arith_uint256.h> is present.
        (c, _) = GenesisH0.InjectMiningLoops(c, loopPreamble: "consensus.nPPSwitchTime = INT_MAX;");

        File.WriteAllText(path, c);
    }

    /// <summary>
    /// Adds the <c>0x</c> prefix to StakeCube's genesis-hash and merkle asserts so
    /// <see cref="GenesisH0"/>'s <c>uint256S("0x...")</c> regexes match. The genesis-hash hex differs
    /// between mainnet (1 occurrence) and the shared testnet/devnet/regtest value (3 occurrences); the
    /// merkle root is shared across all four classes (4 occurrences). Each literal is replaced by its
    /// exact occurrence count so a drift in the base tree fails loud.
    /// </summary>
    private static string NormaliseAsserts(string c)
    {
        // Mainnet genesis hash (unique).
        c = ReplaceExactCount(c,
            "assert(consensus.hashGenesisBlock == uint256S(\"000001112c342e635d0e48db15505392e74b2cab902dff9243ade44939da5b47\"));",
            "assert(consensus.hashGenesisBlock == uint256S(\"0x000001112c342e635d0e48db15505392e74b2cab902dff9243ade44939da5b47\"));",
            expected: 1);

        // Shared testnet/devnet/regtest genesis hash (three identical asserts).
        c = ReplaceExactCount(c,
            "assert(consensus.hashGenesisBlock == uint256S(\"00000c2a7cb366c1c75154a8570ab511491662e185311460123869b917fb59ed\"));",
            "assert(consensus.hashGenesisBlock == uint256S(\"0x00000c2a7cb366c1c75154a8570ab511491662e185311460123869b917fb59ed\"));",
            expected: 3);

        // Merkle root shared across all four classes (four identical asserts).
        c = ReplaceExactCount(c,
            "assert(genesis.hashMerkleRoot == uint256S(\"361a210a8b44c51526bd08d50cfe2d272d9b1e65837d6e4c456d327106334e48\"));",
            "assert(genesis.hashMerkleRoot == uint256S(\"0x361a210a8b44c51526bd08d50cfe2d272d9b1e65837d6e4c456d327106334e48\"));",
            expected: 4);

        return c;
    }

    private static string ReplaceExactCount(string content, string target, string replacement, int expected)
    {
        int count = 0;
        int i = 0;
        while ((i = content.IndexOf(target, i, StringComparison.Ordinal)) >= 0)
        {
            count++;
            i += target.Length;
        }

        if (count != expected)
        {
            throw new PatchAnchorException(
                $"expected exactly {expected} occurrence(s) of assert anchor [{(target.Length <= 60 ? target : target[..57] + "...")}], found {count}");
        }

        return content.Replace(target, replacement, StringComparison.Ordinal);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward,
        byte[] origMagic, int origPort, string origGenesisCall,
        int origPubkey, int origScript, int origSecret,
        string? origMasternodeStart, string? origFixedSeeds)
    {
        // Genesis call: keep the daemon-mined nNonce slot as 0 (the self-mining loop increments it),
        // apply the recipe nTime/nBits/reward. The merkle/hash asserts are rewritten by GenesisH0.
        c = PatchSetEngine.ReplaceInRegion(c, region, origGenesisCall,
            $"genesis = CreateGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.NBits}, 1, {reward.ToString(CultureInfo.InvariantCulture)});");

        // Magic bytes.
        byte[] magic = net.ParseMagicBytes();
        for (int i = 0; i < 4; i++)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"pchMessageStart[{i}] = 0x{origMagic[i]:x2};",
                $"pchMessageStart[{i}] = 0x{magic[i]:x2};");
        }

        // P2P port.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"nDefaultPort = {origPort.ToString(CultureInfo.InvariantCulture)};",
            $"nDefaultPort = {net.P2pPort.ToString(CultureInfo.InvariantCulture)};");

        // base58 prefixes. StakeCube writes `std::vector<unsigned char>(1,N)` (no space after the comma),
        // with SECRET_KEY alignment-padded before the '=' (`=     std::vector...`). The regex tolerates
        // the spacing and (like Dash) matches the existing numeric literal.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds AND its
        // DNS seeds, then add the configured ones. StakeCube uses the SeedSpec6 two-arg array form.
        // Only main/testnet pass a fixed-seeds anchor; devnet/regtest already clear seeds and are left untouched.
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<SeedSpec6>({origFixedSeeds}, {origFixedSeeds} + ARRAYLEN({origFixedSeeds}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: true));
        }

        // Masternode payments start low so a fresh chain pays masternodes quickly. Regtest already ships
        // 240 (anchor null, left untouched). Main's line is alignment-padded and testnet/devnet carry a
        // trailing comment, so the regex tolerates surrounding whitespace and the trailing comment.
        if (origMasternodeStart is not null)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                $@"consensus\.nMasternodePaymentsStartBlock\s*=\s*{origMasternodeStart};[^\n]*",
                $"consensus.nMasternodePaymentsStartBlock = {MasternodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture)};");
        }

        return c;
    }

    /// <summary>
    /// Renames the autotools program names (<c>sccd</c>/<c>scc-cli</c>/<c>scc-tx</c>) to the coin
    /// branding via <see cref="MakefileProgramRenamer"/> (both the <c>bin_PROGRAMS</c> entries and the
    /// matching per-program automake variable prefixes). The autotools program stem is <c>scc</c>
    /// (daemon <c>sccd</c>); the line-anchored variable rename cannot leak into the unrelated
    /// <c>libscc_cli_a_*</c> library variables. StakeCube's <c>scc-wallet</c> is left alone (not part of
    /// the daemon/cli/tx triple).
    /// </summary>
    private static void PatchBinaryNames(CoinSpec spec, string outRoot)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string path = Path.Combine(outRoot, MakefileAmRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string m = File.ReadAllText(path);
        m = MakefileProgramRenamer.Rename(m, "scc", b.BinaryName);
        File.WriteAllText(path, m);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "firopow",
            ["note"] = "Genesis is mined by the daemon on first start (GenesisH0 self-mining loop). "
                + "StakeCube's genesis hashes via X11 (IsProgPow() is false while nTime <= SCC_GEN_TIME "
                + "1601898626); FiroPoW/ProgPoW only activates after the gate. Read the GENESISMINE line "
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
                ["genesisAlgorithm"] = "x11",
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
        sb.Append("Generated by Forge from StakeCube ").Append(spec.BaseVersion)
            .Append("  -  Masternode chain, PoW algorithm `").Append(spec.Algorithm).AppendLine("` (firopow).");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box**. StakeCube's `GetHash()` is X11 at genesis");
        sb.AppendLine("(`IsProgPow()` is false while `nTime <= SCC_GEN_TIME` = 1601898626) and only switches to");
        sb.AppendLine("FiroPoW/ProgPoW after the activation gate, so the X11 self-mining loop matches the daemon.");
        sb.AppendLine("On first start each network prints a `GENESISMINE` line on stderr  -  pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.Append("Masternodes: `nMasternodePaymentsStartBlock` pulled to ")
            .Append(MasternodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture))
            .AppendLine(" on main/testnet/devnet (regtest already ships 240) so a fresh chain pays MNs quickly.");
        sb.AppendLine("Masternode collateral is left at the StakeCube default, enforced via DIP3/ProTx  -  not a chainparams constant.");
        sb.AppendLine();
        sb.AppendLine("StakeCube has FOUR networks (main/testnet/devnet/regtest); devnet reuses the testnet identity. No SegWit bech32 HRP.");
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
