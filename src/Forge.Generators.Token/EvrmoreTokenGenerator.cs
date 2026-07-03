using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Token;

/// <summary>
/// Generates an Evrmore asset/token clone. Evrmore is a Ravencoin fork (classic autotools layout,
/// <c>src/chainparams.cpp</c>, <c>uint256S("...")</c> asserts <i>without</i> the <c>0x</c> prefix) whose
/// PoW is EvrProgPoW. Crucially its <b>testnet and regtest genesis use <c>GetSerializeHash()</c></b>
/// (a fast double-SHA256 of the header), not EvrProgPoW  -  EvrProgPoW activates later by height  -  so a
/// fresh chain can self-mine its genesis cheaply. This generator patches the chain identity and
/// rewrites every network's genesis to a serialize-hash nonce-grind so the daemon accepts a freshly
/// self-mined genesis on the build box.
/// </summary>
/// <remarks>
/// Mainnet upstream pins an EvrProgPoW snapshot genesis (relaunched from Ravencoin height 2510000);
/// for a from-scratch coin we mine a fresh serialize-hash genesis on every network instead, which is
/// consistent with how Evrmore validates a height-0 block before EvrProgPoW activates. Reward
/// (<c>consensus.baseReward</c>) and binary renaming (autotools Makefile.am) are left for a follow-up;
/// the regtest genesis proof builds the stock <c>evrmored</c>.
/// </remarks>
public sealed class EvrmoreTokenGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";

    private const string OrigPszTimestamp =
        "\"Bloomberg.com October 27 2022:  Hong Kong Plans to Legalize Retail Crypto Trading to Become Hub\"";

    // Serialize-hash nonce-grind that replaces each network's `consensus.hashGenesisBlock = ...;`.
    // Forces fEvrprogpowAsMiningAlgo=false first: the header serializer only includes nNonce (the
    // field we grind) in the *legacy* form  -  under EvrProgPoW it serializes nHeight/nNonce64/mix_hash
    // instead, so ++nNonce would never change GetSerializeHash() and the grind would spin forever
    // (this is exactly what wedged CMainParams, which upstream leaves on EvrProgPoW). Pinning the flag
    // false also makes the daemon's runtime genesis check (block.GetHash() == hashGenesisBlock) use the
    // same SHA256d serialize hash we mine and store here, so every network self-mines a consistent
    // height-0 block before EvrProgPoW would otherwise activate.
    private const string MiningLoop =
        "{ fEvrprogpowAsMiningAlgo = false; arith_uint256 bnTarget; bool fNeg, fOver; bnTarget.SetCompact(genesis.nBits, &fNeg, &fOver); "
        + "while (UintToArith256(genesis.GetSerializeHash()) > bnTarget) { ++genesis.nNonce; } "
        + "fprintf(stderr, \"GENESISMINE nonce=%u time=%u hash=%s merkle=%s\\n\", "
        + "genesis.nNonce, genesis.nTime, genesis.GetSerializeHash().ToString().c_str(), "
        + "genesis.hashMerkleRoot.ToString().c_str()); uint256 forgeGenesisHash = genesis.GetSerializeHash(); "
        + "consensus.hashGenesisBlock = forgeGenesisHash;";

    public CoinFamily Family => CoinFamily.Token;

    public BaseChain Base => BaseChain.Evrmore;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Evrmore
            && string.Equals(spec.Algorithm, "evrprogpow", StringComparison.OrdinalIgnoreCase);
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity + daemon-mined serialize-hash genesis"));

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (serialize-hash, daemon-mined)"));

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

        // 1. Shared genesis-helper literals (global). Evrmore uses ParseHex("<hex>") for the pubkey.
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));
        c = Regex.Replace(c, "ParseHex\\(\"[0-9a-fA-F]{130}\"\\)",
            $"ParseHex(\"{spec.Identity.GenesisPubKeyHex}\")");

        // 2. Per-network chain identity (region-scoped; Evrmore has no bech32 HRP).
        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"]);
        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"]);
        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"]);

        // 3. Genesis: rewrite each `consensus.hashGenesisBlock = genesis.Get*Hash();` into a
        //    serialize-hash grind, and drop the now-stale genesis-hash and merkle asserts
        //    (uint256S form, no 0x prefix). All networks self-mine a fresh serialize-hash genesis.
        // One combined pass over both genesis-hash forms (main = EvrProgPoW, test/regtest =
        // serialize-hash) so the loop's own trailing assignment is never re-matched.
        c = Regex.Replace(c,
            "consensus\\.hashGenesisBlock = genesis\\.Get(?:EVRPROGPOWHash_OnlyMix|SerializeHash)\\(\\);",
            MiningLoop.Replace("$", "$$"));
        c = Regex.Replace(c,
            "assert\\(consensus\\.hashGenesisBlock == uint256S\\(\"[0-9a-fA-F]+\"\\)\\);",
            "/* genesis-hash assert removed for fresh-chain genesis */ }");
        c = Regex.Replace(c,
            "assert\\(genesis\\.hashMerkleRoot == uint256S\\(\"[0-9a-fA-F]+\"\\)\\);",
            "/* merkle assert removed for fresh-chain genesis */");

        // 4. <cstdio> for the loop's fprintf (Evrmore uses the quote-include form).
        if (!c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            c = PatchSetEngine.ReplaceGlobalOnce(c,
                "#include \"chainparams.h\"",
                "#include \"chainparams.h\"\n#include <cstdio>");
        }

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(string c, string region, NetworkSpec net)
    {
        byte[] magic = net.ParseMagicBytes();
        for (int i = 0; i < 4; i++)
        {
            c = PatchSetEngine.ReplaceInRegionRegex(c, region,
                $"pchMessageStart\\[{i}\\] = 0x[0-9a-fA-F]{{2}};",
                $"pchMessageStart[{i}] = 0x{magic[i]:x2};");
        }

        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            "nDefaultPort = \\d+;",
            $"nDefaultPort = {net.P2pPort.ToString(CultureInfo.InvariantCulture)};");

        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            "base58Prefixes\\[PUBKEY_ADDRESS\\] = std::vector<unsigned char>\\(1,\\d+\\);",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            "base58Prefixes\\[SCRIPT_ADDRESS\\] = std::vector<unsigned char>\\(1,\\d+\\);",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegionRegex(c, region,
            "base58Prefixes\\[SECRET_KEY\\] =     std::vector<unsigned char>\\(1,\\d+\\);",
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        return c;
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            root[network] = new JsonObject
            {
                ["nTime"] = net.NTime,
                ["nBits"] = net.NBits,
                ["algorithm"] = "serialize-hash (genesis; EvrProgPoW activates by height)",
                ["minedBy"] = "daemon",
            };
        }

        string json = root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(outRoot, "genesis-mining.json"), json + Environment.NewLine);
    }

    private static void WriteCoinMd(CoinSpec spec, string outRoot)
    {
        var sb = new StringBuilder();
        sb.Append("# ").Append(spec.Identity.Name).Append(" (").Append(spec.Identity.Ticker).AppendLine(")");
        sb.AppendLine();
        sb.Append("Generated by Forge from Evrmore (Ravencoin-lineage autotools), algorithm `")
            .Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is mined by the daemon on first start via the header serialize-hash; EvrProgPoW activates later by height.");
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            sb.Append("## ").AppendLine(network);
            sb.Append("- magic: ").Append(net.MagicBytes)
                .Append(", p2p port: ").Append(net.P2pPort.ToString(CultureInfo.InvariantCulture))
                .Append(", rpc port: ").Append(net.RpcPort.ToString(CultureInfo.InvariantCulture)).AppendLine();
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
            if (string.Equals(dir.Name, ".git", StringComparison.Ordinal)
                || string.Equals(dir.Name, "build", StringComparison.Ordinal))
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
