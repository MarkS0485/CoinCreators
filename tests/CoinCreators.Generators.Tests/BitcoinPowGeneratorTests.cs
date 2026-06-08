using CoinCreators.Algorithms;
using CoinCreators.Core;
using CoinCreators.Generators.Pow;
using CoinCreators.Genesis;
using Xunit;

namespace CoinCreators.Generators.Tests;

public sealed class BitcoinPowGeneratorTests : IDisposable
{
    private readonly string _repoRoot = FindRepoRoot();
    private readonly string _outDir = Path.Combine(Path.GetTempPath(), "coincreators-test-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void generates_a_patched_bitcoin_tree_with_freshly_mined_genesis()
    {
        string baseTree = Path.Combine(_repoRoot, "templates", "bases", "_reference", "v29.1");
        CoinSpec spec = RecipeLoader.Load(Path.Combine(_repoRoot, "samples", "mvp-moon.json"));

        var pipeline = new GenerationPipeline([new BitcoinPowGenerator()], new AlgorithmCatalogue());
        GenerationResult result = pipeline.Run(spec, baseTree, _outDir);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        string chainparams = File.ReadAllText(Path.Combine(_outDir, "src", "kernel", "chainparams.cpp"));

        // Independently re-mine the mainnet genesis and assert the generator wrote the same hash.
        NetworkSpec main = spec.Networks["main"];
        GenesisConstants expected = GenesisMiner.Mine(
            new GenesisParameters(
                spec.Identity.PszTimestamp,
                Convert.FromHexString(spec.Identity.GenesisPubKeyHex),
                spec.GenesisRewardSatoshis,
                main.NTime,
                main.ParseNBits(),
                1),
            new Sha256dAlgorithm());

        Assert.Equal(expected.BlockHashHex, result.Genesis["main"].BlockHashHex);
        Assert.Contains($"uint256{{\"{expected.BlockHashHex}\"}}", chainparams, StringComparison.Ordinal);
        Assert.Contains($"uint256{{\"{expected.MerkleRootHex}\"}}", chainparams, StringComparison.Ordinal);

        // Identity changes applied to mainnet.
        Assert.Contains("MoonCoin 08/Jun/2026", chainparams, StringComparison.Ordinal);
        Assert.Contains("nDefaultPort = 9333;", chainparams, StringComparison.Ordinal);
        Assert.Contains("bech32_hrp = \"moon\";", chainparams, StringComparison.Ordinal);
        Assert.Contains("pchMessageStart[3] = 0x41;", chainparams, StringComparison.Ordinal);
        Assert.Contains("consensus.powLimit = uint256{\"00000ffff0000000000000000000000000000000000000000000000000000000\"};", chainparams, StringComparison.Ordinal);
        Assert.DoesNotContain("chainparams_seed_main", chainparams, StringComparison.Ordinal);

        // testnet4 uses its own coinbase message, so it stays vanilla Bitcoin.
        Assert.Contains("uint256{\"00000000da84f2bafbbc53dee25a72ae507ff4914b867c565be350b0da8bf043\"}", chainparams, StringComparison.Ordinal);

        // signet shares the genesis helper, so its asserts MUST be rewritten (else the daemon
        // aborts at startup). The original signet genesis hash must be gone.
        Assert.DoesNotContain("00000008819873e925422c1ff0f99f7cc9bbb232af63a077a480a3633bee1ef6", chainparams, StringComparison.Ordinal);

        // RPC ports patched.
        string basecpp = File.ReadAllText(Path.Combine(_outDir, "src", "chainparamsbase.cpp"));
        Assert.Contains("CBaseChainParams>(\"\", 9332)", basecpp, StringComparison.Ordinal);
        Assert.Contains("CBaseChainParams>(\"regtest\", 19443)", basecpp, StringComparison.Ordinal);

        // Machine-readable genesis.json agrees with the result.
        string genesisJson = File.ReadAllText(Path.Combine(_outDir, "genesis.json"));
        Assert.Contains(result.Genesis["regtest"].BlockHashHex, genesisJson, StringComparison.Ordinal);
    }

    [Fact]
    public void brands_executables_conf_and_datadirs_from_the_default_recipe()
    {
        string baseTree = Path.Combine(_repoRoot, "templates", "bases", "_reference", "v29.1");
        CoinSpec spec = RecipeLoader.Load(Path.Combine(_repoRoot, "samples", "mvp-moon.json"));

        var pipeline = new GenerationPipeline([new BitcoinPowGenerator()], new AlgorithmCatalogue());
        GenerationResult result = pipeline.Run(spec, baseTree, _outDir);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        // Default (MoonCoin) branding => mooncoin.
        string cmake = File.ReadAllText(Path.Combine(_outDir, "src", "CMakeLists.txt"));
        Assert.Contains("OUTPUT_NAME \"mooncoind\"", cmake, StringComparison.Ordinal);
        Assert.Contains("OUTPUT_NAME \"mooncoin-cli\"", cmake, StringComparison.Ordinal);
        // CMake target names are unchanged so `--target bitcoind` still works.
        Assert.Contains("add_executable(bitcoind", cmake, StringComparison.Ordinal);
        Assert.Contains("add_executable(bitcoin-cli", cmake, StringComparison.Ordinal);

        string args = File.ReadAllText(Path.Combine(_outDir, "src", "common", "args.cpp"));
        Assert.Contains("\"mooncoin.conf\"", args, StringComparison.Ordinal);
        Assert.Contains("\".mooncoin\"", args, StringComparison.Ordinal);
        Assert.Contains("\"Library/Application Support/MoonCoin\"", args, StringComparison.Ordinal);
        Assert.Contains("/ \"MoonCoin\";", args, StringComparison.Ordinal); // Windows AppData dirs
        Assert.DoesNotContain("\"bitcoin.conf\"", args, StringComparison.Ordinal);
        Assert.DoesNotContain("\".bitcoin\"", args, StringComparison.Ordinal);
        // The descriptive comment line referencing ~/.bitcoin must NOT be patched.
        Assert.Contains("// Unix-like: ~/.bitcoin", args, StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CoinCreators.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("could not locate repo root (CoinCreators.slnx)");
    }

    public void Dispose()
    {
        if (Directory.Exists(_outDir))
        {
            Directory.Delete(_outDir, recursive: true);
        }
    }
}
