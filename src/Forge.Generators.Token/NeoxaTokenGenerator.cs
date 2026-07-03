using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Token;

/// <summary>
/// Generates a Neoxa clone. Neoxa is a Ravencoin-lineage asset chain (KawPoW live PoW + Raven-style
/// asset layer) that also carries Dash DIP3 smartnodes. Its block <c>GetHash()</c> dispatches on time:
/// <c>nTime &lt; 1651444217</c> hashes with <b>X16R</b>, otherwise <b>KawPoW</b>. The genesis cannot be
/// mined in managed code, so  -  as with <see cref="RavencoinTokenGenerator"/>  -  this generator copies
/// the base tree, rewrites the chain identity in <c>src/chainparams.cpp</c> per network, and uses
/// <see cref="GenesisH0"/> to turn every genesis-hash assert into a self-mining loop so the daemon
/// mines its own genesis on first start. The result carries an empty genesis dictionary.
/// </summary>
/// <remarks>
/// <para>Key handling specific to Neoxa:
/// <list type="bullet">
/// <item><b>Four networks</b>  -  <c>CMainParams</c>/<c>CTestNetParams</c>/<c>CDevNetParams</c>/
/// <c>CRegTestParams</c>. Main and testnet build the genesis from a local <c>uint32_t nGenesisTime</c>
/// variable (patched to the recipe time); devnet/regtest use literal-time calls.</item>
/// <item><b>X16R genesis, not KawPoW.</b> The KawPoW cutoff <c>1651444217</c> is a hard-coded constant
/// in <c>primitives/block.cpp</c> (not a settable global), so there is no preamble to inject  -  instead
/// every network's genesis <c>nTime</c> must stay BELOW the cutoff so <c>GetHash()</c> resolves to X16R
/// at both mine-time and runtime (the simple nonce grind can't satisfy KawPoW's mix-hash). The recipe
/// is authored with sub-cutoff times; <see cref="MaxGenesisTime"/> is asserted per network and fails
/// loud otherwise.</item>
/// <item><b>Assert normalisation.</b> Main and testnet write their genesis hash + merkle asserts WITHOUT
/// the <c>0x</c> prefix that <see cref="GenesisH0"/> matches; devnet/regtest already carry it. Main and
/// testnet are normalised first so all four are rewritten/dropped.</item>
/// <item><b>Quote-form include</b> (<c>#include "chainparams.h"</c>)  -  <see cref="GenesisH0"/> only
/// auto-adds headers for the angle-bracket form, and Neoxa already includes <c>&lt;arith_uint256.h&gt;</c>,
/// so only <c>&lt;cstdio&gt;</c> is injected here.</item>
/// <item><b>Binaries</b>  -  <c>neoxa-tx</c> is commented out in <c>bin_PROGRAMS</c>; the (now
/// optional-tolerant) renamer renames <c>neoxad</c>/<c>neoxa-cli</c> and the surviving <c>neoxa_tx_*</c>
/// variables.</item>
/// <item>No bech32 HRP; asset activation already height 1; Dash smartnode collateral left at default.</item>
/// </list></para>
/// </remarks>
public sealed class NeoxaTokenGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileRel = "src/Makefile.am";

    // KawPoW activation cutoff (primitives/block.cpp: `if (nTime < 1651444217)`). Genesis nTime must be
    // strictly below this so GetHash() resolves to X16R (which the GenesisH0 nonce grind can satisfy).
    private const long MaxGenesisTime = 1651444217;

    private const string OrigPszTimestamp =
        "\"The Times 03/30/2021 Bitcoin is name of the game for new generation of firms\"";
    private const string OrigGenesisPubKey =
        "\"04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f\"";

    public CoinFamily Family => CoinFamily.Token;

    public BaseChain Base => BaseChain.Neoxa;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Neoxa
            && string.Equals(spec.Algorithm, "kawpow", StringComparison.OrdinalIgnoreCase);
    }

    public GenerationResult Generate(CoinSpec spec, GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(context);

        var files = new List<GeneratedFile>();

        try
        {
            // Fail loud if any genesis time would push the daemon into the KawPoW regime (unminable
            // by the nonce grind). Checked before any file work so the diagnostic is clean.
            foreach (string network in CoinSpec.NetworkOrder)
            {
                uint t = spec.Networks[network].NTime;
                if (t >= MaxGenesisTime)
                {
                    return new GenerationResult(
                        false, files,
                        [Diagnostic.Error("genesis",
                            $"network [{network}] nTime {t} is >= the KawPoW cutoff {MaxGenesisTime}; "
                            + "the genesis would hash with KawPoW (unminable by the X16R nonce grind). "
                            + "Use a genesis nTime below the cutoff.")],
                        new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
                }
            }

            CopyTree(context.BaseTreePath, context.OutputPath);

            PatchChainParams(spec, context.OutputPath);
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity (4 networks) + X16R genesis self-mining injected"));

            PatchBinaryNames(spec, context.OutputPath, files);

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (x16r genesis, mined by the daemon)"));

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

        // Shared genesis-helper literals (one global edit each).
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigGenesisPubKey, CppString(spec.Identity.GenesisPubKeyHex));

        long reward = spec.GenesisRewardSatoshis;
        string r = reward.ToString(CultureInfo.InvariantCulture);

        // Main/testnet build genesis from a `uint32_t nGenesisTime` local: patch that assignment to the
        // recipe time, then rewrite the call's nonce(->0)/bits/reward (keeping the nGenesisTime arg).
        c = PatchSetEngine.ReplaceInRegion(c, "class CMainParams",
            "uint32_t nGenesisTime = 1651442858;",
            $"uint32_t nGenesisTime = {spec.Networks["main"].NTime.ToString(CultureInfo.InvariantCulture)};");
        c = PatchSetEngine.ReplaceInRegion(c, "class CMainParams",
            "genesis = CreateGenesisBlock(nGenesisTime, 3244753, 0x1e00ffff, 4, 5000 * COIN);",
            $"genesis = CreateGenesisBlock(nGenesisTime, 0, {spec.Networks["main"].NBits}, 4, {r});");

        c = PatchSetEngine.ReplaceInRegion(c, "class CTestNetParams",
            "uint32_t nGenesisTime = 1685977420;",
            $"uint32_t nGenesisTime = {spec.Networks["testnet"].NTime.ToString(CultureInfo.InvariantCulture)};");
        c = PatchSetEngine.ReplaceInRegion(c, "class CTestNetParams",
            "genesis = CreateGenesisBlock(nGenesisTime, 2250, 0x20001fff, 4, 5000 * COIN);",
            $"genesis = CreateGenesisBlock(nGenesisTime, 0, {spec.Networks["testnet"].NBits}, 4, {r});");

        // Devnet/regtest use literal-time calls. Neoxa has no recipe network for "devnet"  -  reuse the
        // regtest identity values for devnet so it still builds with a coherent (if unused) identity.
        NetworkSpec dev = spec.Networks["regtest"];
        c = PatchSetEngine.ReplaceInRegion(c, "class CDevNetParams",
            "genesis = CreateGenesisBlock(1417713337, 1096447, 0x207fffff, 1, 50 * COIN);",
            $"genesis = CreateGenesisBlock({dev.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {dev.NBits}, 1, {r});");
        c = PatchSetEngine.ReplaceInRegion(c, "class CRegTestParams",
            "genesis = CreateGenesisBlock(1417713337, 2765, 0x20001fff, 4, 5000 * COIN);",
            $"genesis = CreateGenesisBlock({spec.Networks["regtest"].NTime.ToString(CultureInfo.InvariantCulture)}, 0, {spec.Networks["regtest"].NBits}, 4, {r});");

        // Per-network identity (magic / port / base58). No bech32 in Neoxa. Devnet reuses regtest values.
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"],
            origMagic: [0x47, 0x41, 0x4d, 0x45], origPort: 8788,
            origPubkey: 38, origScript: 122, origSecret: 112, origFixedSeeds: "pnSeed6_main");
        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"],
            origMagic: [0x60, 0x63, 0x56, 0x65], origPort: 4572,
            origPubkey: 42, origScript: 124, origSecret: 114, origFixedSeeds: "pnSeed6_test");
        c = PatchNetwork(c, "class CDevNetParams", dev,
            origMagic: [0xe2, 0xca, 0xff, 0xce], origPort: 19799,
            origPubkey: 140, origScript: 19, origSecret: 239, origFixedSeeds: null);
        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"],
            origMagic: [0xfc, 0xc1, 0xb7, 0xdc], origPort: 19899,
            origPubkey: 140, origScript: 19, origSecret: 239, origFixedSeeds: null);

        // Normalise main+testnet asserts to the canonical 0x form (devnet/regtest already have it).
        c = NormaliseGenesisAsserts(c);

        // Quote-include base: GenesisH0 won't auto-add headers; arith_uint256.h is already present, so
        // only cstdio needs injecting for the loop's fprintf.
        c = EnsureCstdioInclude(c);

        // Daemon self-mines its own X16R genesis for every network (nTime < cutoff guarantees X16R).
        (c, _) = GenesisH0.InjectMiningLoops(c);

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net,
        byte[] origMagic, int origPort,
        int origPubkey, int origScript, int origSecret, string? origFixedSeeds)
    {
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

        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{origPubkey.ToString(CultureInfo.InvariantCulture)});",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{origScript.ToString(CultureInfo.InvariantCulture)});",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{origSecret.ToString(CultureInfo.InvariantCulture)});",
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<SeedSpec6>({origFixedSeeds}, {origFixedSeeds} + ARRAYLEN({origFixedSeeds}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: true));
        }

        return c;
    }

    /// <summary>
    /// Adds the <c>0x</c> prefix to the main and testnet genesis hash + merkle asserts so
    /// <see cref="GenesisH0"/> rewrites/drops them (devnet and regtest already carry the prefix).
    /// Region-scoped and fail-loud.
    /// </summary>
    private static string NormaliseGenesisAsserts(string c)
    {
        c = PatchSetEngine.ReplaceInRegion(c, "class CMainParams",
            "assert(consensus.hashGenesisBlock == uint256S(\"0000000a50fdaaf22f1c98b8c61559e15ab2269249aa1fb20683180703cdbf07\"));",
            "assert(consensus.hashGenesisBlock == uint256S(\"0x0000000a50fdaaf22f1c98b8c61559e15ab2269249aa1fb20683180703cdbf07\"));");
        c = PatchSetEngine.ReplaceInRegion(c, "class CMainParams",
            "assert(genesis.hashMerkleRoot == uint256S(\"7c1d71731b98c560a80cee3b88993c8c863342b9661894304fd843bf7e75a41f\"));",
            "assert(genesis.hashMerkleRoot == uint256S(\"0x7c1d71731b98c560a80cee3b88993c8c863342b9661894304fd843bf7e75a41f\"));");

        c = PatchSetEngine.ReplaceInRegion(c, "class CTestNetParams",
            "assert(consensus.hashGenesisBlock == uint256S(\"000b93d1594035cc0ebe80bc5f69e3cebfbf80069480c8f64e7f974d1627d8a6\"));",
            "assert(consensus.hashGenesisBlock == uint256S(\"0x000b93d1594035cc0ebe80bc5f69e3cebfbf80069480c8f64e7f974d1627d8a6\"));");
        c = PatchSetEngine.ReplaceInRegion(c, "class CTestNetParams",
            "assert(genesis.hashMerkleRoot == uint256S(\"7c1d71731b98c560a80cee3b88993c8c863342b9661894304fd843bf7e75a41f\"));",
            "assert(genesis.hashMerkleRoot == uint256S(\"0x7c1d71731b98c560a80cee3b88993c8c863342b9661894304fd843bf7e75a41f\"));");

        return c;
    }

    /// <summary>Ensures <c>&lt;cstdio&gt;</c> for the loop's <c>fprintf</c> (Neoxa uses the quote-form
    /// include and already carries <c>&lt;arith_uint256.h&gt;</c>, so GenesisH0 adds neither).</summary>
    private static string EnsureCstdioInclude(string c)
    {
        if (c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            return c;
        }

        return PatchSetEngine.ReplaceGlobalOnce(c,
            "#include \"chainparams.h\"",
            "#include \"chainparams.h\"\n#include <cstdio>");
    }

    /// <summary>
    /// Rebrands the autotools program names. Neoxa builds <c>neoxad</c>/<c>neoxa-cli</c> (its
    /// <c>neoxa-tx</c> bin_PROGRAMS entry is commented out); the renamer is tolerant of the missing
    /// triple member and still renames the surviving <c>neoxa_tx_*</c> variables.
    /// </summary>
    private static void PatchBinaryNames(CoinSpec spec, string outRoot, List<GeneratedFile> files)
    {
        ResolvedBranding b = spec.ResolveBranding();
        string path = Path.Combine(outRoot, MakefileRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return;
        }

        string m = File.ReadAllText(path);
        m = MakefileProgramRenamer.Rename(m, "neoxa", b.BinaryName);
        File.WriteAllText(path, m);
        files.Add(new GeneratedFile(MakefileRel, "daemon/cli program names + automake variables branded (autotools)"));
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "x16r",
            ["liveAlgorithm"] = "kawpow",
            ["note"] = "Genesis is mined by the daemon at X16R (nTime kept below the 1651444217 KawPoW "
                + "cutoff); live PoW is KawPoW. Read the GENESISMINE line from stderr and pin the hash.",
        };

        var networks = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            networks[network] = new JsonObject
            {
                ["nTime"] = net.NTime,
                ["nBits"] = net.NBits,
                ["algorithm"] = "x16r",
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
        sb.Append("Generated by Forge from Neoxa ").Append(spec.BaseVersion)
            .AppendLine("  -  Ravencoin-lineage asset chain (KawPoW live PoW + Raven asset layer, Dash smartnodes).");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box at X16R**  -  its genesis nTime is kept below");
        sb.AppendLine("the hard-coded KawPoW cutoff (1651444217), so `GetHash()` resolves to X16R for the");
        sb.AppendLine("genesis at both mine-time and runtime; live blocks use KawPoW. Pin the `GENESISMINE` hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("Four networks (main/testnet/devnet/regtest); devnet reuses the regtest identity. No bech32 HRP.");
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
