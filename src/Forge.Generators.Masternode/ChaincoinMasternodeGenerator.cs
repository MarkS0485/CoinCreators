using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Masternode;

/// <summary>
/// Generates a Chaincoin Masternode clone. Chaincoin is an older Dash-lineage chain whose block
/// <c>GetHash()</c> is <b>C11</b> (an 11-hash chain in a different order to Dash's X11), so the
/// genesis cannot be mined in managed C#. As with <see cref="DashMasternodeGenerator"/>, this
/// generator copies the base tree, rewrites the chain identity in <c>src/chainparams.cpp</c>
/// (timestamp, genesis output pubkey, magic bytes, P2P port, base58 prefixes, bech32 HRP, genesis
/// reward, masternode-payment start height) per network, and uses <see cref="GenesisH0"/> to turn
/// every genesis-hash assert into a self-mining loop so the daemon mines its own C11 genesis on
/// first start. The result carries an empty genesis dictionary; the real constants are emitted by
/// the daemon on the build box (read the <c>GENESISMINE</c> line from stderr).
/// </summary>
/// <remarks>
/// <para>Chaincoin defines THREE network classes (<c>CMainParams</c>/<c>CTestNetParams</c>/
/// <c>CRegTestParams</c>)  -  no devnet. Unlike Dash it DOES carry a SegWit <c>bech32_hrp</c>
/// (<c>chc</c>/<c>tchc</c>/<c>chcrt</c>), which is patched when the recipe supplies one.</para>
/// <para>Chaincoin's genesis hash function is C11 unconditionally (no time-based algo switch and no
/// alternative serialization), so the injected loop needs no preamble  -  grinding <c>nNonce</c>
/// changes <c>GetHash()</c> directly. The only base-specific quirk is the regtest merkle assert,
/// which omits the <c>0x</c> prefix that <see cref="GenesisH0"/>'s merkle regex expects; it is
/// normalised first so that assert is dropped (the merkle root changes once the coinbase identity
/// changes, so all merkle asserts must go).</para>
/// </remarks>
public sealed class ChaincoinMasternodeGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";

    // Shared genesis-helper literals (single CreateGenesisBlock convenience overload; one global edit each).
    private const string OrigPszTimestamp =
        "\"18-01-14 - Anti-fracking campaigners chain themselves to petrol pumps\"";

    private const string OrigGenesisOutputHex =
        "04becedf6ebadd4596964d890f677f8d2e74fdcc313c6416434384a66d6d8758d1c92de272dc6713e4a81d98841dfdfdc95e204ba915447d2fe9313435c78af3e8";

    // A low masternode-payment start height so a fresh chain pays masternodes quickly. Chaincoin
    // ships 1572480 (main) / 48384 (testnet) / 240 (regtest); regtest already low, so left untouched.
    private const int MasternodePaymentsStartBlock = 240;

    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.Chaincoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Chaincoin
            && string.Equals(spec.Algorithm, "c11", StringComparison.OrdinalIgnoreCase);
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + masternode params patched; C11 genesis self-mining injected"));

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

        long reward = spec.GenesisRewardSatoshis;

        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"], reward,
            origMagic: [0xa3, 0xd2, 0x7a, 0x03], origPort: 11994,
            origGenesisCall: "genesis = CreateGenesisBlock(1390078220, 2099366979, 0x1e0fffff, 1, 16 * COIN);",
            origPubkeyPrefix: "std::vector<unsigned char>(1,28)",
            origScriptPrefix: "std::vector<unsigned char>(1,4)",
            origSecretPrefix: "std::vector<unsigned char>(1,28 + 128)",
            origBech32: "chc", origMasternodeStart: "1572480", origFixedSeeds: "pnSeed6_main");

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward,
            origMagic: [0xfb, 0xc2, 0x11, 0x02], origPort: 21994,
            origGenesisCall: "genesis = CreateGenesisBlock(1388868139, 423087994, 0x1e0fffff, 1, 16 * COIN);",
            origPubkeyPrefix: "std::vector<unsigned char>(1,80)",
            origScriptPrefix: "std::vector<unsigned char>(1,44)",
            origSecretPrefix: "std::vector<unsigned char>(1,88+128)",
            origBech32: "tchc", origMasternodeStart: "48384", origFixedSeeds: "pnSeed6_test");

        // Regtest already ships nMasternodePaymentsStartBlock = 240, so its anchor is null. Its fixed
        // seeds are still pnSeed6_test in Chaincoin's regtest constructor  -  but regtest typically has
        // no meaningful seeds, so we leave them untouched (no fixed-seeds anchor).
        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward,
            origMagic: [0xfc, 0x1f, 0xc3, 0x56], origPort: 18444,
            origGenesisCall: "genesis = CreateGenesisBlock(1296688602, 0, 0x207fffff, 1, 16 * COIN);",
            origPubkeyPrefix: "std::vector<unsigned char>(1,111)",
            origScriptPrefix: "std::vector<unsigned char>(1,196)",
            origSecretPrefix: "std::vector<unsigned char>(1,239)",
            origBech32: "chcrt", origMasternodeStart: null, origFixedSeeds: null);

        // Normalise the regtest merkle assert (Chaincoin omits the 0x prefix there, unlike main/testnet)
        // so GenesisH0's merkle regex strips it. The merkle root changes once the coinbase identity is
        // patched, so every merkle assert must be removed or the daemon aborts at its own genesis.
        c = PatchSetEngine.ReplaceInRegion(c, "class CRegTestParams",
            "assert(genesis.hashMerkleRoot == uint256S(\"fa6ef9872494fa9662cf0fecf8c0135a6932e76d7a8764e1155207f3205c7c88\"));",
            "assert(genesis.hashMerkleRoot == uint256S(\"0xfa6ef9872494fa9662cf0fecf8c0135a6932e76d7a8764e1155207f3205c7c88\"));");

        // Let the daemon mine its own C11 genesis for every network. GetHash() is C11 unconditionally,
        // so no loop preamble is needed. Chaincoin uses `#include <chainparams.h>` (angle brackets) so
        // GenesisH0 auto-adds <cstdio> for the loop's fprintf.
        (c, _) = GenesisH0.InjectMiningLoops(c);

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward,
        byte[] origMagic, int origPort, string origGenesisCall,
        string origPubkeyPrefix, string origScriptPrefix, string origSecretPrefix,
        string origBech32, string? origMasternodeStart, string? origFixedSeeds)
    {
        // Genesis call: keep the daemon-mined nNonce slot as 0 (the self-mining loop increments it),
        // apply the recipe nTime/nBits/reward. The merkle/hash asserts are rewritten by GenesisH0.
        c = PatchSetEngine.ReplaceInRegion(c, region, origGenesisCall,
            $"genesis = CreateGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.NBits}, 1, {reward.ToString(CultureInfo.InvariantCulture)});");

        // Magic bytes (substring match leaves any trailing "// PM-Tech" comment intact).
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

        // base58 prefixes. Chaincoin writes SECRET_KEY as an arithmetic expression (e.g. `28 + 128`),
        // so match the exact original RHS literal per network rather than a generic regex.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[PUBKEY_ADDRESS] = {origPubkeyPrefix};",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SCRIPT_ADDRESS] = {origScriptPrefix};",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SECRET_KEY] =     {origSecretPrefix};",
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // bech32 HRP (Chaincoin carries one per network; patched only when the recipe supplies one).
        if (!string.IsNullOrEmpty(net.Bech32Hrp))
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"bech32_hrp = \"{origBech32}\";",
                $"bech32_hrp = \"{net.Bech32Hrp}\";");
        }

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds AND its
        // DNS seeds, then add the configured ones. Chaincoin uses the SeedSpec6 two-arg array form.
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
    /// Renames the autotools program names (<c>chaincoind</c>/<c>chaincoin-cli</c>/<c>chaincoin-tx</c>)
    /// to the coin branding via <see cref="MakefileProgramRenamer"/> (both the <c>bin_PROGRAMS</c>
    /// entries and the matching per-program automake variable prefixes). Chaincoin's
    /// <c>chaincoin-wallet</c> (if present) shares the prefix and is renamed alongside the triple,
    /// which is fine  -  it still builds from its existing source files.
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
        m = MakefileProgramRenamer.Rename(m, "chaincoin", b.BinaryName);
        File.WriteAllText(path, m);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "c11",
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
                ["algorithm"] = "c11",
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
        sb.Append("Generated by Forge from Chaincoin ").Append(spec.BaseVersion)
            .Append("  -  Masternode chain, genesis PoW algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box** (C11 `GetHash()` cannot be mined in C#).");
        sb.AppendLine("On first start each network prints a `GENESISMINE` line on stderr  -  pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.Append("Masternodes: `nMasternodePaymentsStartBlock` pulled to ")
            .Append(MasternodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture))
            .AppendLine(" on main/testnet (regtest already ships 240) so a fresh chain pays MNs quickly.");
        sb.AppendLine();
        sb.AppendLine("Chaincoin has THREE networks (main/testnet/regtest) and a SegWit bech32 HRP (chc/tchc/chcrt).");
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
            sb.Append("- bech32 hrp: ").AppendLine(string.IsNullOrEmpty(net.Bech32Hrp) ? "(base default)" : net.Bech32Hrp);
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
