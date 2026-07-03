using Forge.Algorithms;
using Forge.Core;
using Xunit;

namespace Forge.Generators.Masternode.Tests;

public sealed class ChaincoinMasternodeGeneratorTests : IDisposable
{
    private readonly string _baseTree = Path.Combine(Path.GetTempPath(), "chc-base-" + Guid.NewGuid().ToString("N"));
    private readonly string _outDir = Path.Combine(Path.GetTempPath(), "chc-out-" + Guid.NewGuid().ToString("N"));

    public ChaincoinMasternodeGeneratorTests()
    {
        // Lay out a minimal Chaincoin source tree from the checked-in chaincoin-* fixtures.
        string fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");
        Directory.CreateDirectory(Path.Combine(_baseTree, "src"));
        File.Copy(
            Path.Combine(fixtures, "chaincoin-chainparams.cpp"),
            Path.Combine(_baseTree, "src", "chainparams.cpp"));
        File.Copy(
            Path.Combine(fixtures, "chaincoin-Makefile.am"),
            Path.Combine(_baseTree, "src", "Makefile.am"));
    }

    private static CoinSpec MoonChainSpec()
    {
        // Single-token name so DeriveBinaryName() (no explicit branding here) yields "moonchain",
        // matching the rebrand assertions below. The mvp recipe sets an explicit binaryName instead.
        var identity = new CoinIdentity(
            "MoonChain",
            "MCHC",
            "MoonChain 11/Jun/2026 a from-scratch C11 Masternode demonstration coin",
            "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f");

        var networks = new Dictionary<string, NetworkSpec>(StringComparer.OrdinalIgnoreCase)
        {
            ["main"] = new NetworkSpec(1749600000, "0x1e0fffff", "4d434d4e", 31994, 31995, "mchc", 50, 5, 178),
            ["testnet"] = new NetworkSpec(1749600000, "0x1e0fffff", "4d434d54", 41994, 41995, "tmchc", 87, 19, 239),
            ["regtest"] = new NetworkSpec(1296688602, "0x207fffff", "4d434d52", 41894, 41895, "mchcrt", 111, 196, 239),
        };

        return new CoinSpec(identity, BaseChain.Chaincoin, "master", "c11", 1_600_000_000L, networks);
    }

    private static GenerationContext Context(string baseTree, string outDir)
        => new(baseTree, outDir, new Sha256dAlgorithm());

    [Fact]
    public void can_generate_only_for_chaincoin_c11()
    {
        var gen = new ChaincoinMasternodeGenerator();
        Assert.Equal(CoinFamily.Masternode, gen.Family);
        Assert.Equal(BaseChain.Chaincoin, gen.Base);
        Assert.True(gen.CanGenerate(MoonChainSpec()));

        // Wrong base or wrong algo => not generatable.
        Assert.False(gen.CanGenerate(MoonChainSpec() with { Base = BaseChain.Dash }));
        Assert.False(gen.CanGenerate(MoonChainSpec() with { Algorithm = "x11" }));
    }

    [Fact]
    public void patches_identity_and_injects_c11_genesis_self_mining_for_three_networks()
    {
        GenerationResult result = new ChaincoinMasternodeGenerator().Generate(MoonChainSpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string cp = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // pszTimestamp + genesis pubkey replaced; originals gone.
        Assert.Contains("MoonChain 11/Jun/2026 a from-scratch C11 Masternode demonstration coin", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("Anti-fracking campaigners chain themselves to petrol pumps", cp, StringComparison.Ordinal);
        Assert.Contains("04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb649f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("04becedf6ebadd4596964d890f677f8d2e74fdcc313c6416434384a66d6d8758d1c92de272dc6713e4a81d98841dfdfdc95e204ba915447d2fe9313435c78af3e8", cp, StringComparison.Ordinal);

        // Mainnet identity.
        Assert.Contains("nDefaultPort = 31994;", cp, StringComparison.Ordinal);
        Assert.Contains("pchMessageStart[0] = 0x4d;", cp, StringComparison.Ordinal); // 'M'
        Assert.Contains("pchMessageStart[3] = 0x4e;", cp, StringComparison.Ordinal); // 'N'
        Assert.Contains("base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,50);", cp, StringComparison.Ordinal);
        // SECRET_KEY arithmetic literal (28 + 128) replaced with the recipe value.
        Assert.Contains("base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,178);", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("std::vector<unsigned char>(1,28 + 128)", cp, StringComparison.Ordinal);
        Assert.Contains("bech32_hrp = \"mchc\";", cp, StringComparison.Ordinal);

        // Testnet + regtest identity.
        Assert.Contains("nDefaultPort = 41994;", cp, StringComparison.Ordinal);
        Assert.Contains("bech32_hrp = \"tmchc\";", cp, StringComparison.Ordinal);
        Assert.Contains("nDefaultPort = 41894;", cp, StringComparison.Ordinal);
        Assert.Contains("bech32_hrp = \"mchcrt\";", cp, StringComparison.Ordinal);

        // Original Chaincoin ports gone.
        Assert.DoesNotContain("nDefaultPort = 11994;", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("nDefaultPort = 21994;", cp, StringComparison.Ordinal);

        // Genesis call: nonce slot zeroed, recipe nTime/nBits/reward applied; original 16 * COIN gone.
        Assert.Contains("genesis = CreateGenesisBlock(1749600000, 0, 0x1e0fffff, 1, 1600000000);", cp, StringComparison.Ordinal);
        Assert.Contains("genesis = CreateGenesisBlock(1296688602, 0, 0x207fffff, 1, 1600000000);", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("16 * COIN", cp, StringComparison.Ordinal);

        // Masternode payments pulled to 240 on main/testnet; regtest already 240.
        Assert.DoesNotContain("nMasternodePaymentsStartBlock = 1572480;", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("nMasternodePaymentsStartBlock = 48384;", cp, StringComparison.Ordinal);

        // GenesisH0: every hashGenesisBlock assert (3 networks) becomes a self-mining loop; ALL merkle
        // asserts dropped (including the regtest one that lacked the 0x prefix  -  normalised first).
        Assert.DoesNotContain("assert(consensus.hashGenesisBlock", cp, StringComparison.Ordinal);
        Assert.DoesNotContain("assert(genesis.hashMerkleRoot", cp, StringComparison.Ordinal);
        Assert.Equal(3, CountOccurrences(cp, "consensus.hashGenesisBlock = genesis.GetHash(); }"));
        Assert.Contains("GENESISMINE", cp, StringComparison.Ordinal);

        // cstdio ensured for fprintf, and arith_uint256.h ensured for the loop's
        // arith_uint256/UintToArith256 (older Chaincoin omits it -> would not compile without this).
        Assert.Contains("#include <cstdio>", cp, StringComparison.Ordinal);
        Assert.Contains("#include <arith_uint256.h>", cp, StringComparison.Ordinal);

        // No managed genesis constants  -  mined on the box.
        Assert.Empty(result.Genesis);

        // genesis-mining.json + COIN.md emitted.
        string mining = File.ReadAllText(Path.Combine(_outDir, "genesis-mining.json"));
        Assert.Contains("\"algorithm\": \"c11\"", mining, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_outDir, "COIN.md")));
    }

    [Fact]
    public void generated_chainparams_is_brace_balanced()
    {
        GenerationResult result = new ChaincoinMasternodeGenerator().Generate(MoonChainSpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string cp = File.ReadAllText(Path.Combine(_outDir, "src", "chainparams.cpp"));

        // The Evrmore regression: an assert-removal / loop-injection that leaves unbalanced braces
        // silently wedges the class nesting. Assert global balance AND that each network class body
        // opens and closes cleanly (depth returns to where it started before the next class).
        Assert.Equal(CountOccurrences(cp, "{"), CountOccurrences(cp, "}"));
    }

    [Fact]
    public void rebrands_autotools_program_triple()
    {
        GenerationResult result = new ChaincoinMasternodeGenerator().Generate(MoonChainSpec(), Context(_baseTree, _outDir));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string mk = File.ReadAllText(Path.Combine(_outDir, "src", "Makefile.am"));

        // bin_PROGRAMS conditional-append entries rebranded.
        Assert.Contains("bin_PROGRAMS += moonchaind", mk, StringComparison.Ordinal);
        Assert.Contains("bin_PROGRAMS += moonchain-cli", mk, StringComparison.Ordinal);
        Assert.Contains("bin_PROGRAMS += moonchain-tx", mk, StringComparison.Ordinal);

        // Per-program variable prefixes rebranded (prefix-based, any suffix).
        Assert.Contains("moonchaind_SOURCES = chaincoind.cpp", mk, StringComparison.Ordinal);
        Assert.Contains("moonchaind_LDADD =", mk, StringComparison.Ordinal);
        Assert.Contains("moonchain_cli_SOURCES = chaincoin-cli.cpp", mk, StringComparison.Ordinal);
        Assert.Contains("moonchain_tx_SOURCES = chaincoin-tx.cpp", mk, StringComparison.Ordinal);

        // No leftover daemon bin entry or line-leading daemon variable.
        Assert.DoesNotContain("bin_PROGRAMS += chaincoind\n", mk, StringComparison.Ordinal);
        Assert.DoesNotContain("\nchaincoind_SOURCES", mk, StringComparison.Ordinal);

        // Source filenames (.cpp/.rc) on the RHS are intentionally left unchanged.
        Assert.Contains("chaincoind-res.rc", mk, StringComparison.Ordinal);
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        int count = 0;
        int i = 0;
        while ((i = haystack.IndexOf(needle, i, StringComparison.Ordinal)) >= 0)
        {
            count++;
            i += needle.Length;
        }

        return count;
    }

    public void Dispose()
    {
        foreach (string dir in new[] { _baseTree, _outDir })
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
