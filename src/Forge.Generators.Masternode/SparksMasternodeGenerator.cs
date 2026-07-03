using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Masternode;

/// <summary>
/// Generates a Sparks (SPK) Masternode clone. Sparks is a modern Dash 0.21-lineage chain
/// (DIP3/Evo, LLMQ + BLS) whose block <c>GetHash()</c> is <b>NeoScrypt</b>, not SHA-256d, so the
/// genesis cannot be mined in managed C#. As with <see cref="DashMasternodeGenerator"/>, this
/// generator copies the base tree, rewrites the chain identity in <c>src/chainparams.cpp</c>
/// (timestamp, genesis output pubkey, per-network genesis call, magic bytes, default port, base58
/// prefixes, masternode-payment start height) per network, and uses <see cref="GenesisH0"/> to
/// replace every genesis-hash assert with a self-mining loop so the daemon mines its own NeoScrypt
/// genesis on first start. The result carries an empty genesis dictionary; the real constants are
/// emitted by the daemon on the build box (read the <c>GENESISMINE</c> line from stderr).
/// </summary>
/// <remarks>
/// <para>Sparks defines FOUR network classes in <c>src/chainparams.cpp</c>: <c>CMainParams</c>,
/// <c>CTestNetParams</c>, <c>CDevNetParams</c>, <c>CRegTestParams</c>. The recipe supplies only the
/// three canonical networks (main/testnet/regtest); Sparks's extra devnet reuses the testnet
/// identity for the recipe-driven values it shares, but it keeps its own (Dash-inherited) genesis
/// call, magic, port and base58 prefixes and so is patched as a distinct region.</para>
/// <para>Sparks has NO SegWit <c>bech32_hrp</c> (none of the four network classes assign one), so no
/// HRP is patched. Masternode collateral is enforced through DIP3/ProTx (EvoDB), not a single
/// chainparams constant, so it is intentionally NOT patched  -  the Sparks default is fine for a demo.</para>
/// <para>Quirks unique to Sparks vs Dash:
/// (1) Unlike Dash's single shared convenience <c>CreateGenesisBlock</c> call, Sparks gives main,
/// testnet and regtest their OWN real NeoScrypt genesis literals (only devnet retains the
/// Dash-inherited <c>1417713337, 1096447, 0x207fffff</c> values), so every network's call is an
/// exact per-region anchor.
/// (2) Sparks's devnet <c>assert(consensus.hashGenesisBlock == ...)</c> is COMMENTED OUT in the
/// base, so <see cref="GenesisH0"/> injects exactly THREE mining loops (main/testnet/regtest), not
/// four  -  devnet inherits whichever genesis those produce and needs no loop.
/// (3) Devnet and regtest clear seeds with <c>vFixedSeeds.clear();</c> (no fixed-seeds array anchor);
/// only main/testnet expose <c>chainparams_seed_main</c>/<c>chainparams_seed_test</c>.</para>
/// </remarks>
public sealed class SparksMasternodeGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";

    // Shared genesis-helper literals (single edit each: pszTimestamp const + the genesis output
    // pubkey hex passed into the convenience CreateGenesisBlock overload).
    private const string OrigPszTimestamp =
        "\"The Sparks Genesis 22.12.2017: Ok, lets go to the moon!\"";

    private const string OrigGenesisOutputHex =
        "048ec1d4d14133344c77703e4c5c722d6b1cb0b840f9531f6b73e93943cddbd2e01e07bd40057a66e0fe19790ffc6d7427cd9088cf6e44c41c4a82b2b92c3b3909";

    // A low masternode-payment start height so a fresh chain pays masternodes quickly. Sparks ships
    // 1152 (main) / 50 (testnet) / 4010 (devnet) / 240 (regtest); regtest already 240, left untouched.
    private const int MasternodePaymentsStartBlock = 240;

    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.Sparks;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Sparks;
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + masternode params patched; NeoScrypt genesis self-mining injected"));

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
            // GenesisH0 throws this when no genesis asserts are found (wrong base / already patched).
            return new GenerationResult(
                false, files, [Diagnostic.Error("genesis", ex.Message)],
                new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
        }
    }

    private static void PatchChainParams(CoinSpec spec, string outRoot)
    {
        string path = Path.Combine(outRoot, ChainParamsRel.Replace('/', Path.DirectorySeparatorChar));
        string c = File.ReadAllText(path);

        // Two global edits to the shared genesis helper (pszTimestamp + genesis output pubkey hex).
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigGenesisOutputHex, spec.Identity.GenesisPubKeyHex);

        NetworkSpec main = spec.Networks["main"];
        NetworkSpec testnet = spec.Networks["testnet"];
        NetworkSpec regtest = spec.Networks["regtest"];

        long reward = spec.GenesisRewardSatoshis;

        c = PatchNetwork(c, "class CMainParams", main, reward,
            origMagic: [0x1a, 0xb2, 0xc3, 0xd4], origPort: 8890,
            origGenesisCall: "genesis = CreateGenesisBlock(1513902562, 682979, 0x1e0ffff0, 1, 50 * COIN);",
            origMasternodeStart: "1152", origFixedSeeds: "chainparams_seed_main");

        c = PatchNetwork(c, "class CTestNetParams", testnet, reward,
            origMagic: [0xd1, 0x2b, 0xb3, 0x7a], origPort: 8891,
            origGenesisCall: "genesis = CreateGenesisBlock(1513902563, 109775, 0x1e0ffff0, 1, 50 * COIN);",
            origMasternodeStart: "50", origFixedSeeds: "chainparams_seed_test");

        // Sparks's extra devnet has no recipe entry: reuse the testnet identity for the recipe-driven
        // values it shares. Devnet keeps its own Dash-inherited genesis call, magic, port and base58
        // prefixes, and clears its seeds with vFixedSeeds.clear() (no fixed-seeds anchor). Its genesis
        // assert is commented out in the base, so GenesisH0 injects no loop for devnet.
        c = PatchNetwork(c, "class CDevNetParams", testnet, reward,
            origMagic: [0xe2, 0xca, 0xff, 0xce], origPort: 19799,
            origGenesisCall: "genesis = CreateGenesisBlock(1417713337, 1096447, 0x207fffff, 1, 50 * COIN);",
            origMasternodeStart: "4010", origFixedSeeds: null);

        // Regtest already ships nMasternodePaymentsStartBlock = 240, so that anchor is null. Regtest
        // clears its seeds with vFixedSeeds.clear() (no fixed-seeds anchor).
        c = PatchNetwork(c, "class CRegTestParams", regtest, reward,
            origMagic: [0xa1, 0xb3, 0xd5, 0x7b], origPort: 18891,
            origGenesisCall: "genesis = CreateGenesisBlock(1513902564, 3483397, 0x1e0ffff0, 1, 50 * COIN);",
            origMasternodeStart: null, origFixedSeeds: null);

        // Let the daemon mine its own NeoScrypt genesis for every network with a LIVE genesis assert
        // (main/testnet/regtest  -  three loops; devnet's assert is commented out in the base). Each
        // `assert(consensus.hashGenesisBlock == uint256S("0x..."))` becomes a self-mining loop and the
        // merkle asserts are dropped. NeoScrypt GetHash() is unconditional (no time-based algo switch),
        // so no loop preamble is needed. Sparks uses `#include <chainparams.h>` (angle brackets) so
        // GenesisH0 auto-adds <cstdio>/<arith_uint256.h>; we still ensure <cstdio> below in case the
        // include form ever drifts.
        (c, _) = GenesisH0.InjectMiningLoops(c);

        if (!c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            c = PatchSetEngine.ReplaceGlobalOnce(
                c,
                "#include <chainparams.h>",
                "#include <chainparams.h>\n#include <cstdio>");
        }

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward,
        byte[] origMagic, int origPort, string origGenesisCall, string? origMasternodeStart,
        string? origFixedSeeds)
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

        // base58 prefixes. Sparks writes `std::vector<unsigned char>(1,N)` (no space after the comma),
        // but the SECRET_KEY line is alignment-padded with MULTIPLE spaces before the RHS in EVERY
        // network class (e.g. `base58Prefixes[SECRET_KEY] =     std::vector<...>(1,198);`), so a literal
        // single-space anchor never matches. Use the whitespace-tolerant regex (\s*=\s*) for all three
        // prefixes in every region, exactly as GoByteMasternodeGenerator does. The per-region scope
        // keeps each match unique even though main/testnet/regtest share an RHS shape, and matching
        // `\d+` means devnet's divergent values (140/19/239) need no special-casing.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds AND its
        // DNS seeds, then add the configured ones. Only main/testnet expose a fixed-seeds array anchor;
        // devnet/regtest already clear seeds with vFixedSeeds.clear() and are left untouched. Sparks
        // uses the Dash 0.21 uint8_t two-iterator form (twoArg: false).
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<uint8_t>(std::begin({origFixedSeeds}), std::end({origFixedSeeds}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: false));
        }

        // Masternode payments start low so a fresh chain pays masternodes quickly. Regtest already
        // ships 240, so its anchor is null and left untouched.
        if (origMasternodeStart is not null)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                $@"consensus\.nMasternodePaymentsStartBlock\s*=\s*{origMasternodeStart};",
                $"consensus.nMasternodePaymentsStartBlock = {MasternodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture)};");
        }

        return c;
    }

    /// <summary>
    /// Renames the autotools program names (<c>sparksd</c>/<c>sparks-cli</c>/<c>sparks-tx</c>) to the
    /// coin branding via <see cref="MakefileProgramRenamer"/> (both the <c>bin_PROGRAMS</c> entries and
    /// the matching per-program automake variable prefixes, where '-' becomes '_'). Sparks's other
    /// programs (<c>sparks-node</c>/<c>sparks-wallet</c>) share the prefix and are renamed alongside the
    /// triple, which is fine  -  they still build from their existing source files.
    /// </summary>
    private static void PatchBinaryNames(CoinSpec spec, string outRoot)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string path = Path.Combine(outRoot, MakefileAmRel.Replace('/', Path.DirectorySeparatorChar));
        string m = File.ReadAllText(path);
        m = MakefileProgramRenamer.Rename(m, "sparks", b.BinaryName);
        File.WriteAllText(path, m);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "neoscrypt",
            ["note"] = "Genesis is mined by the daemon on first start (GenesisH0 self-mining loop). "
                + "Read the GENESISMINE line from stderr and pin the printed hash.",
        };

        var networks = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            networks[network] = new JsonObject
            {
                ["nTime"] = net.NTime,
                ["nBits"] = net.NBits,
                ["algorithm"] = "neoscrypt",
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
        sb.Append("Generated by Forge from Sparks ").Append(spec.BaseVersion)
            .Append("  -  Masternode chain, genesis PoW algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box** (NeoScrypt `GetHash()` cannot be mined in C#).");
        sb.AppendLine("On first start each network prints a `GENESISMINE` line on stderr  -  pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.Append("Masternodes: `nMasternodePaymentsStartBlock` pulled to ")
            .Append(MasternodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture))
            .AppendLine(" on main/testnet/devnet (regtest already ships 240) so a fresh chain pays MNs quickly.");
        sb.AppendLine("Masternode collateral is left at the Sparks default, enforced via DIP3/ProTx  -  not a chainparams constant.");
        sb.AppendLine();
        sb.AppendLine("Sparks has FOUR networks (main/testnet/devnet/regtest); devnet reuses the testnet identity for shared recipe values but keeps its own genesis/magic/port/base58. Sparks has no SegWit bech32 HRP.");
        sb.AppendLine("Devnet's genesis assert is commented out in the base, so only three genesis self-mining loops are injected (main/testnet/regtest).");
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
