using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Masternode;

/// <summary>
/// Generates a GoByte Masternode clone. GoByte is a modern Dash-lineage chain (Dash Core ~0.16/0.17,
/// DIP3/LLMQ/BLS) whose block <c>GetHash()</c> is <b>NeoScrypt</b>, not SHA-256d, so the genesis
/// cannot be mined in managed C#. As with <see cref="DashMasternodeGenerator"/>, this generator copies
/// the base tree, rewrites the chain identity in <c>src/chainparams.cpp</c> (timestamp, genesis output
/// pubkey, magic bytes, P2P port, base58 prefixes, genesis reward, masternode-payment start height)
/// per network, and uses <see cref="GenesisH0"/> to turn every genesis-hash assert into a self-mining
/// loop so the daemon mines its own NeoScrypt genesis on first start. The result carries an empty
/// genesis dictionary; the real constants are emitted by the daemon on the build box (read the
/// <c>GENESISMINE</c> line from stderr).
/// </summary>
/// <remarks>
/// <para>GoByte defines FOUR network classes in <c>src/chainparams.cpp</c>: <c>CMainParams</c>,
/// <c>CTestNetParams</c>, <c>CDevNetParams</c>, <c>CRegTestParams</c>. The recipe supplies only the
/// three canonical networks (main/testnet/regtest); GoByte's extra devnet reuses the testnet identity
/// (its base58 prefixes match testnet too).</para>
/// <para>GoByte has NO SegWit <c>bech32_hrp</c> (Dash lineage), so no HRP is patched. Both the
/// genesis-hash assert and the merkle assert carry the <c>0x</c> prefix on every network, so
/// <see cref="GenesisH0"/>'s regexes match all four directly (no normalisation quirk, unlike
/// Chaincoin). GoByte uses <c>#include &lt;chainparams.h&gt;</c> (angle brackets) so GenesisH0
/// auto-adds <c>&lt;cstdio&gt;</c>; we still ensure it below in case the include form ever drifts.</para>
/// </remarks>
public sealed class GoByteMasternodeGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";
    private const string UndoRel = "src/undo.h";

    // --- gcc-10 / focal compile fix (src/undo.h) ---------------------------------------------------
    // At the pinned master HEAD, TxInUndoSerializer::Serialize feeds a SIGNED expression to a
    // DEFAULT-mode VARINT:
    //   ::Serialize(s, VARINT(txout->nHeight * 2 + (txout->fCoinBase ? 1 : 0), VarIntMode::DEFAULT));
    // Coin::nHeight is a `uint32_t nHeight : 31` bitfield, which integral-promotes to signed `int`
    // (all 31-bit values fit in int), so the whole expression is `int`. VarIntMode::DEFAULT then fails
    //   serialize.h: static_assert(... || std::is_unsigned<I>::value, "Unsigned type required with mode DEFAULT.")
    // breaking libgobyte_server_a-validation.o (undo.h is pulled in via validation.cpp). The canonical
    // upstream Bitcoin Core fix makes the ternary literals unsigned (`1u : 0u`), which promotes the
    // expression to `unsigned int` and satisfies DEFAULT mode  -  a one-token, behaviour-preserving change
    // (the value is identical; only its static type changes). undo.h is otherwise clean: every other
    // VARINT here is already unsigned or carries VarIntMode::NONNEGATIVE_SIGNED.
    private const string OrigUndoSignedTernary =
        "VARINT(txout->nHeight * 2 + (txout->fCoinBase ? 1 : 0), VarIntMode::DEFAULT)";

    private const string FixedUndoUnsignedTernary =
        "VARINT(txout->nHeight * 2 + (txout->fCoinBase ? 1u : 0u), VarIntMode::DEFAULT)";

    // Shared genesis-helper literals (single CreateGenesisBlock convenience overload; one global edit each).
    private const string OrigPszTimestamp =
        "\"The Star Malaysia 17th November 2017 GoByte Genesis Reborn\"";

    private const string OrigGenesisOutputHex =
        "043e5a5fbfbb2caa5f4b7c8fd24d890d6c244de254d579b5ba629f64c1b48275f59e0e1c834a60f6ffb4aaa022aaa4866434ca729a12465f80618fb2070045cb16";

    // A low masternode-payment start height so a fresh chain pays masternodes quickly. GoByte ships
    // 1152 (main) / 4010 (testnet) / 4010 (devnet) / 240 (regtest); regtest is already low, untouched.
    private const int MasternodePaymentsStartBlock = 240;

    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.GoByte;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.GoByte;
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

            PatchSerializeCompileFix(context.OutputPath);
            files.Add(new GeneratedFile(UndoRel, "gcc-10 compile fix: DEFAULT-mode VARINT on signed nHeight expression made unsigned (1u:0u)"));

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

        long reward = spec.GenesisRewardSatoshis;

        NetworkSpec main = spec.Networks["main"];
        NetworkSpec testnet = spec.Networks["testnet"];
        NetworkSpec regtest = spec.Networks["regtest"];

        c = PatchNetwork(c, "class CMainParams", main, reward,
            origMagic: [0x1a, 0xb2, 0xc3, 0xd4], origPort: 12455,
            origGenesisCall: "genesis = CreateGenesisBlock(1510848000, 1631855, 0x1e0ffff0, 1, 50 * COIN);",
            origMasternodeStart: "1152", origFixedSeeds: "pnSeed6_main");

        c = PatchNetwork(c, "class CTestNetParams", testnet, reward,
            origMagic: [0xd1, 0x2b, 0xb3, 0x7a], origPort: 13455,
            origGenesisCall: "genesis = CreateGenesisBlock(1774483200, 359663, 0x1e0ffff0, 1, 50 * COIN); // last reset: March 26, 2026",
            origMasternodeStart: "4010", origFixedSeeds: "pnSeed6_test");

        // GoByte's extra devnet has no recipe entry: reuse the testnet identity values (its base58
        // prefixes already match testnet). Devnet has no compiled fixed seeds, so no anchor is passed.
        c = PatchNetwork(c, "class CDevNetParams", testnet, reward,
            origMagic: [0xd1, 0x2b, 0xb3, 0x7a], origPort: 13475,
            origGenesisCall: "genesis = CreateGenesisBlock(1621860500, 1181433, 0x1e0ffff0, 1, 50 * COIN);",
            origMasternodeStart: "4010", origFixedSeeds: null);

        // Regtest already ships nMasternodePaymentsStartBlock = 240, so its anchor is null. It has no
        // compiled fixed seeds, so no fixed-seeds anchor is passed.
        c = PatchNetwork(c, "class CRegTestParams", regtest, reward,
            origMagic: [0xa1, 0xb3, 0xd5, 0x7b], origPort: 13565,
            origGenesisCall: "genesis = CreateGenesisBlock(1510727100, 901219, 0x1e0ffff0, 1, 50 * COIN);",
            origMasternodeStart: null, origFixedSeeds: null);

        // Let the daemon mine its own NeoScrypt genesis for every network (every `assert(consensus.
        // hashGenesisBlock == uint256S("0x..."))` becomes a self-mining loop; merkle asserts are
        // dropped). GoByte uses `#include <chainparams.h>` (angle brackets) so GenesisH0 auto-adds
        // <cstdio>; we still ensure it below in case the include form ever drifts.
        (string text, int _) = GenesisH0.InjectMiningLoops(c);
        c = text;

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
        byte[] origMagic, int origPort, string origGenesisCall,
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

        // base58 prefixes. GoByte writes `std::vector<unsigned char>(1,N)`  -  main uses no space after
        // the comma, test/devnet/regtest use `(1, N)`; devnet's SECRET_KEY is alignment-padded before
        // the '='. The regex tolerates both spacings (and the padding) on all four networks.
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[PUBKEY_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SCRIPT_ADDRESS\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            @"base58Prefixes\[SECRET_KEY\]\s*=\s*std::vector<unsigned char>\(1,\s*\d+\);",
            $"base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // GoByte has NO SegWit bech32_hrp (Dash lineage), so no HRP is patched.

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds AND its
        // DNS seeds, then add the configured ones. GoByte uses the SeedSpec6 two-arg array form. Only
        // main/testnet ship fixed seeds; devnet/regtest pass a null anchor and are left untouched.
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<SeedSpec6>({origFixedSeeds}, {origFixedSeeds} + ARRAYLEN({origFixedSeeds}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: true));
        }

        // Masternode payments start low so a fresh chain pays masternodes quickly. Regtest already
        // ships 240, so its anchor is null and left untouched.
        if (origMasternodeStart is not null)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                $@"consensus\.nMasternodePaymentsStartBlock\s*=\s*{origMasternodeStart};[^\n]*",
                $"consensus.nMasternodePaymentsStartBlock = {MasternodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture)};");
        }

        return c;
    }

    /// <summary>
    /// Fixes a focal/gcc-10 compile error in the copied tree: <c>src/undo.h</c> serializes a SIGNED
    /// expression (<c>txout-&gt;nHeight * 2 + (txout-&gt;fCoinBase ? 1 : 0)</c>) through a
    /// <c>VarIntMode::DEFAULT</c> VARINT, tripping the <c>serialize.h</c> "Unsigned type required with
    /// mode DEFAULT." static_assert and breaking <c>libgobyte_server_a-validation.o</c>. The canonical
    /// Bitcoin Core fix makes the ternary literals unsigned (<c>1u : 0u</c>) so the expression promotes
    /// to <c>unsigned int</c>; the serialized value is unchanged. Fail-loud via
    /// <see cref="PatchSetEngine.ReplaceGlobalOnce"/> if the base drifts.
    /// </summary>
    private static void PatchSerializeCompileFix(string outRoot)
    {
        string path = Path.Combine(outRoot, UndoRel.Replace('/', Path.DirectorySeparatorChar));
        string c = File.ReadAllText(path);
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigUndoSignedTernary, FixedUndoUnsignedTernary);
        File.WriteAllText(path, c);
    }

    /// <summary>
    /// Renames the autotools program names (<c>gobyted</c>/<c>gobyte-cli</c>/<c>gobyte-tx</c>) to the
    /// coin branding via <see cref="MakefileProgramRenamer"/> (both the <c>bin_PROGRAMS</c> entries and
    /// the matching per-program automake variable prefixes). The autotools program base name is
    /// <c>gobyte</c> (confirmed in <c>src/Makefile.am</c>: <c>bin_PROGRAMS += gobyted</c> and
    /// <c>gobyte-cli gobyte-tx</c>).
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
        m = MakefileProgramRenamer.Rename(m, "gobyte", b.BinaryName);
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
        sb.Append("Generated by Forge from GoByte ").Append(spec.BaseVersion)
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
        sb.AppendLine("Masternode collateral is left at the GoByte default, enforced via DIP3/ProTx  -  not a chainparams constant.");
        sb.AppendLine();
        sb.AppendLine("GoByte has FOUR networks (main/testnet/devnet/regtest); devnet reuses the testnet identity. GoByte has no SegWit bech32 HRP.");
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
