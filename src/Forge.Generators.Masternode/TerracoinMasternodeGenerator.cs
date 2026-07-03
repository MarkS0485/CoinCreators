using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Masternode;

/// <summary>
/// Generates a Terracoin (TRC) Masternode clone. Terracoin is a Dash-0.12-lineage chain (legacy
/// masternode list, NO DIP3/BLS) whose block <c>GetHash()</c> is <b>SHA-256d</b> (with AuxPoW merged
/// mining inherited from the base  -  not a genesis concern). As with
/// <see cref="ChaincoinMasternodeGenerator"/>, this generator copies the base tree, rewrites the chain
/// identity in <c>src/chainparams.cpp</c> (timestamp, genesis output pubkey, magic bytes, P2P port,
/// base58 prefixes, genesis reward, masternode-payment start height) per network, and uses
/// <see cref="GenesisH0"/> to turn every genesis-hash assert into a self-mining loop so the daemon
/// mines its own genesis on first start. Because <c>GetHash()</c> is SHA-256d, the loop needs no
/// preamble (grinding <c>nNonce</c> changes <c>GetHash()</c> directly). The result carries an empty
/// genesis dictionary; the real constants are emitted by the daemon on the build box (read the
/// <c>GENESISMINE</c> line from stderr).
/// </summary>
/// <remarks>
/// <para>Terracoin defines THREE network classes (<c>CMainParams</c>/<c>CTestNetParams</c>/
/// <c>CRegTestParams</c>)  -  no devnet, so this models on the Chaincoin (3-network) generator rather
/// than Dash (4-network). Terracoin has NO SegWit <c>bech32_hrp</c> (it predates the SegWit address
/// machinery and ships only boost-list BIP32 ext prefixes), so no HRP is patched.</para>
/// <para>Quirks vs Chaincoin: (1) Terracoin's base58 prefixes are plain
/// <c>std::vector&lt;unsigned char&gt;(1,N)</c> literals  -  no arithmetic <c>(1,N+128)</c> forms. (2)
/// Every genesis/merkle assert already carries the <c>0x</c> prefix, so no 0x-less normalisation is
/// needed before <see cref="GenesisH0"/> runs. (3) The include is <c>#include "chainparams.h"</c>
/// (quote form, NOT angle-bracketed), which <see cref="GenesisH0"/>'s include-guard does not match  -
/// so we add the <c>&lt;cstdio&gt;</c> and <c>&lt;arith_uint256.h&gt;</c> guards ourselves against the
/// quote include, otherwise the injected loop's <c>fprintf</c>/<c>arith_uint256</c> would not
/// compile.</para>
/// </remarks>
public sealed class TerracoinMasternodeGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";

    // Shared genesis-helper literals (single CreateGenesisBlock convenience overload; one global edit each).
    private const string OrigPszTimestamp =
        "\"June 4th 1978 - March 6th 2009 ; Rest In Peace, Stephanie.\"";

    private const string OrigGenesisOutputHex =
        "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f";

    // A low masternode-payment start height so a fresh chain pays masternodes quickly. Terracoin ships
    // 100000 (main) / 4010 (testnet) / 240 (regtest); regtest already low, so it is left untouched.
    private const int MasternodePaymentsStartBlock = 240;

    public CoinFamily Family => CoinFamily.Masternode;

    public BaseChain Base => BaseChain.Terracoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Terracoin;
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + masternode params patched; sha256d genesis self-mining injected"));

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
            origMagic: [0x42, 0xba, 0xbe, 0x56], origPort: 13333,
            origGenesisCall: "genesis = CreateGenesisBlock(1351242683, 2820375594, 0x1d00ffff, 1, 50 * COIN);",
            origPubkeyPrefix: "std::vector<unsigned char>(1,0)",
            origScriptPrefix: "std::vector<unsigned char>(1,5)",
            origSecretPrefix: "std::vector<unsigned char>(1,128)",
            origMasternodeStart: "100000", origFixedSeeds: "pnSeed6_main");

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"], reward,
            origMagic: [0x0b, 0x11, 0x09, 0x07], origPort: 18321,
            origGenesisCall: "genesis = CreateGenesisBlock(1502818099, 3483568824, 0x1d00ffff, 1, 50 * COIN);",
            origPubkeyPrefix: "std::vector<unsigned char>(1,111)",
            origScriptPrefix: "std::vector<unsigned char>(1,196)",
            origSecretPrefix: "std::vector<unsigned char>(1,239)",
            origMasternodeStart: "4010", origFixedSeeds: "pnSeed6_test");

        // Regtest already ships nMasternodePaymentsStartBlock = 240, so its anchor is null. Its seeds are
        // explicitly cleared in the regtest constructor, so there is no fixed-seeds anchor to patch.
        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"], reward,
            origMagic: [0xfa, 0xbf, 0xb5, 0xda], origPort: 18444,
            origGenesisCall: "genesis = CreateGenesisBlock(1296688602, 2, 0x207fffff, 1, 50 * COIN);",
            origPubkeyPrefix: "std::vector<unsigned char>(1,111)",
            origScriptPrefix: "std::vector<unsigned char>(1,196)",
            origSecretPrefix: "std::vector<unsigned char>(1,239)",
            origMasternodeStart: null, origFixedSeeds: null);

        // Let the daemon mine its own SHA-256d genesis for every network. GetHash() is SHA-256d, so no
        // loop preamble is needed. Every genesis/merkle assert already carries 0x, so no normalisation
        // is required first; GenesisH0's regexes match them directly.
        (c, _) = GenesisH0.InjectMiningLoops(c);

        // Terracoin uses `#include "chainparams.h"` (QUOTE form), which GenesisH0's include-guard
        // (keyed to the angle-bracket `#include <chainparams.h>`) does not match  -  so the loop's
        // fprintf (<cstdio>) and arith_uint256/UintToArith256 (<arith_uint256.h>) headers were not
        // added. Add them ourselves against the quote include, otherwise the injected loop won't compile.
        if (!c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            c = PatchSetEngine.ReplaceGlobalOnce(c,
                "#include \"chainparams.h\"",
                "#include \"chainparams.h\"\n#include <cstdio>\n#include <arith_uint256.h>");
        }

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net, long reward,
        byte[] origMagic, int origPort, string origGenesisCall,
        string origPubkeyPrefix, string origScriptPrefix, string origSecretPrefix,
        string? origMasternodeStart, string? origFixedSeeds)
    {
        // Genesis call: keep the daemon-mined nNonce slot as 0 (the self-mining loop increments it),
        // apply the recipe nTime/nBits/reward. The merkle/hash asserts are rewritten by GenesisH0.
        c = PatchSetEngine.ReplaceInRegion(c, region, origGenesisCall,
            $"genesis = CreateGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.NBits}, 1, {reward.ToString(CultureInfo.InvariantCulture)});");

        // Magic bytes (substring match leaves any trailing comment intact).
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

        // base58 prefixes. Terracoin writes plain `std::vector<unsigned char>(1,N)` literals (no
        // arithmetic forms), so match the exact original RHS literal per network.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[PUBKEY_ADDRESS] = {origPubkeyPrefix};",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SCRIPT_ADDRESS] = {origScriptPrefix};",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SECRET_KEY] =     {origSecretPrefix};",
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds AND its
        // DNS seeds, then add the configured ones. Terracoin uses the SeedSpec6 two-arg array form.
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<SeedSpec6>({origFixedSeeds}, {origFixedSeeds} + ARRAYLEN({origFixedSeeds}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: true));
        }

        // Masternode payments start low so a fresh chain pays masternodes quickly. Regtest already
        // ships 240, so its anchor is null and left untouched. The main-net line carries a trailing
        // comment, so the regex consumes the rest of the line.
        if (origMasternodeStart is not null)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                $@"consensus\.nMasternodePaymentsStartBlock\s*=\s*{origMasternodeStart};[^\n]*",
                $"consensus.nMasternodePaymentsStartBlock = {MasternodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture)};");
        }

        return c;
    }

    /// <summary>
    /// Renames the autotools program names (<c>terracoind</c>/<c>terracoin-cli</c>/<c>terracoin-tx</c>)
    /// to the coin branding via <see cref="MakefileProgramRenamer"/> (both the <c>bin_PROGRAMS</c>
    /// entries and the matching per-program automake variable prefixes). Terracoin's
    /// <c>wallet-utility</c> program is unrelated to the daemon/cli/tx triple and is left untouched.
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
        m = MakefileProgramRenamer.Rename(m, "terracoin", b.BinaryName);
        File.WriteAllText(path, m);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "sha256d",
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
                ["algorithm"] = "sha256d",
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
        sb.Append("Generated by Forge from Terracoin ").Append(spec.BaseVersion)
            .Append("  -  Masternode chain, genesis PoW algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box** (SHA-256d `GetHash()`, self-mined via the GenesisH0 loop).");
        sb.AppendLine("On first start each network prints a `GENESISMINE` line on stderr  -  pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.Append("Masternodes: `nMasternodePaymentsStartBlock` pulled to ")
            .Append(MasternodePaymentsStartBlock.ToString(CultureInfo.InvariantCulture))
            .AppendLine(" on main/testnet (regtest already ships 240) so a fresh chain pays MNs quickly.");
        sb.AppendLine("Terracoin uses the legacy Dash-0.12 masternode list (no DIP3/BLS); masternode collateral is left at the base default.");
        sb.AppendLine();
        sb.AppendLine("Terracoin has THREE networks (main/testnet/regtest), no devnet, and no SegWit bech32 HRP.");
        sb.AppendLine("AuxPoW merged mining is inherited from the base and is not a genesis concern.");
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
