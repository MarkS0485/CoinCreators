using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Forge.Core;
using Forge.Generators.Common;
using Forge.Genesis;
using Forge.Templates;

namespace Forge.Generators.Pos;

/// <summary>
/// Generates a Kobocoin clone. Kobocoin is a PoW/PoS-hybrid whose block <c>GetHash()</c> is
/// <b>X15</b> (its <c>Hash9()</c> helper actually chains 15 SPH rounds), so the genesis cannot be
/// mined in managed code. This generator copies the base tree, rewrites the chain identity in
/// <c>src/chainparams.cpp</c> (timestamp, magic bytes, P2P port, base58 prefixes) per network, and
/// uses <see cref="GenesisH0"/> to turn every genesis-hash assert into a self-mining loop so the
/// daemon mines its own X15 genesis on first start. The result carries an empty genesis dictionary;
/// the real constants are emitted by the daemon on the build box.
/// </summary>
/// <remarks>
/// <para>Kobocoin diverges from the Dash/Bitcoin generators in several ways the patches account for:
/// <list type="bullet">
/// <item>Its <c>CreateGenesisBlock</c> convenience overload is the OLD 4-arg form
/// <c>(nTime, nNonce, nBits, nVersion)</c>  -  there is NO genesis reward arg and NO genesis output
/// pubkey to patch (the coinbase script is fixed in the helper). So only <c>pszTimestamp</c> is
/// rewritten, and the per-network genesis call keeps the 4-arg shape.</item>
/// <item>It uses the QUOTE include form <c>#include "chainparams.h"</c>, so <see cref="GenesisH0"/>'s
/// own include-insertion (anchored on the angle-bracket form) does NOT fire  -  this generator injects
/// <c>&lt;cstdio&gt;</c> + <c>&lt;arith_uint256.h&gt;</c> itself.</item>
/// <item>All three networks ship the SAME hard mainnet genesis target <c>0x1e0fffff</c> (there is no
/// trivial regtest target in the base). Set the recipe's regtest <c>nBits</c> to <c>0x207fffff</c> so
/// the regtest X15 grind is instant; the mainnet grind is real but the daemon does it once.</item>
/// <item>Binaries are CAPITALISED (<c>Kobocoind</c>/<c>Kobocoin-cli</c>/<c>Kobocoin-tx</c>); the
/// autotools renamer is given the exact <c>"Kobocoin"</c> stem.</item>
/// <item>No SegWit <c>bech32_hrp</c> and no masternode params  -  neither is patched.</item>
/// </list>
/// Genesis asserts are already canonical <c>uint256S("0x...")</c> for both hash and merkle, so no
/// normalisation is needed before <see cref="GenesisH0"/> runs.</para>
/// </remarks>
public sealed class KobocoinPosGenerator : ICoinGenerator
{
    private const string ChainParamsRel = "src/chainparams.cpp";
    private const string MakefileAmRel = "src/Makefile.am";

    // The 4-arg CreateGenesisBlock convenience overload's pszTimestamp (one global edit).
    private const string OrigPszTimestamp =
        "\"World Leaders Head Paris March Honoring Terror Victims ABC NEWS 12012015\"";

    public CoinFamily Family => CoinFamily.Pos;

    public BaseChain Base => BaseChain.Kobocoin;

    public bool CanGenerate(CoinSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Base == BaseChain.Kobocoin
            && string.Equals(spec.Algorithm, "x15", StringComparison.OrdinalIgnoreCase);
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
            files.Add(new GeneratedFile(ChainParamsRel, "chain identity patched; X15 genesis self-mining injected"));

            PatchBinaryNames(spec, context.OutputPath);
            files.Add(new GeneratedFile(MakefileAmRel, "daemon/cli/tx program names rebranded (autotools)"));

            WriteGenesisMiningJson(spec, context.OutputPath);
            files.Add(new GeneratedFile("genesis-mining.json", "per-network genesis mining inputs (mined by the daemon on the box)"));

            WriteCoinMd(spec, context.OutputPath);
            files.Add(new GeneratedFile("COIN.md", "human-readable summary"));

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
            return new GenerationResult(
                false, files, [Diagnostic.Error("genesis", ex.Message)],
                new Dictionary<string, GenesisConstants>(StringComparer.OrdinalIgnoreCase));
        }
    }

    private static void PatchChainParams(CoinSpec spec, string outRoot)
    {
        string path = Path.Combine(outRoot, ChainParamsRel.Replace('/', Path.DirectorySeparatorChar));
        string c = File.ReadAllText(path);

        // pszTimestamp only  -  the 4-arg helper has no genesis output pubkey to patch.
        c = PatchSetEngine.ReplaceGlobalOnce(c, OrigPszTimestamp, CppString(spec.Identity.PszTimestamp));

        c = PatchNetwork(c, "class CMainParams", spec.Networks["main"],
            origMagic: [0xa1, 0xa0, 0xa2, 0xa3], origPort: 9011,
            origPubkeyPrefix: 35, origScriptPrefix: 28, origSecretPrefix: 153,
            origFixedSeeds: "pnSeed6_main");

        c = PatchNetwork(c, "class CTestNetParams", spec.Networks["testnet"],
            origMagic: [0x71, 0x32, 0x2a, 0x0f], origPort: 19011,
            origPubkeyPrefix: 111, origScriptPrefix: 196, origSecretPrefix: 239,
            origFixedSeeds: "pnSeed6_test");

        // Regtest shares testnet's base58 prefixes; it clears seeds itself (no fixed-seeds anchor).
        c = PatchNetwork(c, "class CRegTestParams", spec.Networks["regtest"],
            origMagic: [0xfa, 0xbf, 0xb5, 0xda], origPort: 18444,
            origPubkeyPrefix: 111, origScriptPrefix: 196, origSecretPrefix: 239,
            origFixedSeeds: null);

        // Quote-include base: GenesisH0 won't auto-add the loop's headers, so inject them here.
        c = EnsureMiningIncludes(c);

        // Let the daemon mine its own X15 genesis for every network. GetHash() is X15 unconditionally,
        // so no loop preamble. Asserts are already canonical uint256S("0x..") (hash + merkle).
        (c, _) = GenesisH0.InjectMiningLoops(c);

        File.WriteAllText(path, c);
    }

    private static string PatchNetwork(
        string c, string region, NetworkSpec net,
        byte[] origMagic, int origPort,
        int origPubkeyPrefix, int origScriptPrefix, int origSecretPrefix,
        string? origFixedSeeds)
    {
        // Genesis call: 4-arg form (no reward). Zero the nonce slot (the self-mining loop increments
        // it) and apply the recipe nTime/nBits. All three networks share the same source literal, but
        // ReplaceInRegion scopes the edit so each gets its own values.
        c = PatchSetEngine.ReplaceInRegion(c, region,
            "genesis = CreateGenesisBlock(1421090888, 219702, 0x1e0fffff, 1);",
            $"genesis = CreateGenesisBlock({net.NTime.ToString(CultureInfo.InvariantCulture)}, 0, {net.NBits}, 1);");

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

        // base58 prefixes (Kobocoin writes the alignment-padded `=     ` for SECRET_KEY).
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{origPubkeyPrefix.ToString(CultureInfo.InvariantCulture)});",
            $"base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,{net.PubkeyAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{origScriptPrefix.ToString(CultureInfo.InvariantCulture)});",
            $"base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,{net.ScriptAddressPrefix.ToString(CultureInfo.InvariantCulture)});");
        c = PatchSetEngine.ReplaceInRegion(c, region,
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{origSecretPrefix.ToString(CultureInfo.InvariantCulture)});",
            $"base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,{net.SecretKeyPrefix.ToString(CultureInfo.InvariantCulture)});");

        // Seed nodes: when this network configures them, drop the base's compiled fixed seeds AND its
        // DNS seeds, then add the configured ones. Kobocoin uses the SeedSpec6 two-arg array form.
        if (origFixedSeeds is not null && net.Seeds.Count > 0)
        {
            c = PatchSetEngine.ReplaceInRegion(c, region,
                $"vFixedSeeds = std::vector<SeedSpec6>({origFixedSeeds}, {origFixedSeeds} + ARRAYLEN({origFixedSeeds}));",
                SeedNodes.ReplacementForFixedSeeds(net.Seeds, twoArg: true));
        }

        return c;
    }

    /// <summary>
    /// Injects the headers the self-mining loop needs (<c>&lt;cstdio&gt;</c> for <c>fprintf</c>,
    /// <c>&lt;arith_uint256.h&gt;</c> for <c>arith_uint256</c>/<c>UintToArith256</c>) after Kobocoin's
    /// quote-form <c>#include "chainparams.h"</c>. <see cref="GenesisH0"/> only auto-adds these for the
    /// angle-bracket include form, so a quote-form base needs this explicit injection.
    /// </summary>
    private static string EnsureMiningIncludes(string c)
    {
        var needed = new List<string>(2);
        if (!c.Contains("#include <cstdio>", StringComparison.Ordinal))
        {
            needed.Add("#include <cstdio>");
        }

        if (!c.Contains("#include <arith_uint256.h>", StringComparison.Ordinal))
        {
            needed.Add("#include <arith_uint256.h>");
        }

        if (needed.Count == 0)
        {
            return c;
        }

        return PatchSetEngine.ReplaceGlobalOnce(c,
            "#include \"chainparams.h\"",
            "#include \"chainparams.h\"\n" + string.Join("\n", needed));
    }

    /// <summary>
    /// Renames the autotools program triple (<c>Kobocoind</c>/<c>Kobocoin-cli</c>/<c>Kobocoin-tx</c>)
    /// to the coin branding. The capitalised <c>"Kobocoin"</c> stem is passed verbatim;
    /// <see cref="MakefileProgramRenamer"/> handles the <c>bin_PROGRAMS</c> entries (including the two
    /// programs sharing one <c>+=</c> line) and the per-program automake variable prefixes.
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
        m = MakefileProgramRenamer.Rename(m, "Kobocoin", b.BinaryName);
        File.WriteAllText(path, m);
    }

    private static void WriteGenesisMiningJson(CoinSpec spec, string outRoot)
    {
        var root = new JsonObject
        {
            ["algorithm"] = "x15",
            ["note"] = "Genesis is mined by the daemon on first start (GenesisH0 self-mining loop). "
                + "Read the GENESISMINE line from stderr and pin the printed hash. Mainnet/testnet use "
                + "the hard 0x1e0fffff target (a real X15 grind); set regtest nBits to 0x207fffff for an "
                + "instant regtest genesis.",
        };

        var networks = new JsonObject();
        foreach (string network in CoinSpec.NetworkOrder)
        {
            NetworkSpec net = spec.Networks[network];
            networks[network] = new JsonObject
            {
                ["nTime"] = net.NTime,
                ["nBits"] = net.NBits,
                ["algorithm"] = "x15",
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
        sb.Append("Generated by Forge from Kobocoin ").Append(spec.BaseVersion)
            .Append("  -  PoW/PoS hybrid, genesis PoW algorithm `").Append(spec.Algorithm).AppendLine("`.");
        sb.AppendLine();
        sb.AppendLine("Genesis is **mined by the daemon on the box** (X15 `GetHash()` cannot be mined in C#).");
        sb.AppendLine("On first start each network prints a `GENESISMINE` line on stderr  -  pin those hashes.");
        sb.AppendLine();
        sb.Append("Genesis coinbase: `").Append(spec.Identity.PszTimestamp).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("Kobocoin's 4-arg CreateGenesisBlock has no reward/pubkey arg, so `genesisRewardSatoshis`");
        sb.AppendLine("is informational only (the coinbase reward is fixed in the base helper). No bech32 HRP.");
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
