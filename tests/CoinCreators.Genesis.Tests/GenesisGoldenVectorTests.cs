using CoinCreators.Algorithms;
using Xunit;

namespace CoinCreators.Genesis.Tests;

/// <summary>
/// The decisive correctness gate: if the foundry's genesis serialization and miner reproduce
/// the <i>real, published</i> genesis hashes of Bitcoin's three networks, the byte-exact
/// serialization, merkle, double-SHA-256 and target maths are all proven. Any drift breaks
/// these immediately.
/// </summary>
public sealed class GenesisGoldenVectorTests
{
    private const string PszTimestamp =
        "The Times 03/Jan/2009 Chancellor on brink of second bailout for banks";

    // The (unspendable) genesis coinbase public key shared by Bitcoin mainnet/testnet/regtest.
    private const string GenesisPubKeyHex =
        "04678afdb0fe5548271967f1a67130b7105cd6a828e03909a67962e0ea1f61deb6" +
        "49f6bc3f4cef38c4f35504e51ec112de5c384df7ba0b8d578a4c702b6bf11d5f";

    private const long FiftyBtc = 50L * 100_000_000L;

    private const string ExpectedMerkleRoot =
        "4a5e1e4baab89f3a32518a88c31bc87f618f76673e2cc77ab2127b7afdeda33b";

    private static GenesisParameters Params(uint time, uint bits) => new(
        TimestampMessage: PszTimestamp,
        OutputPubKey: Convert.FromHexString(GenesisPubKeyHex),
        RewardSatoshis: FiftyBtc,
        Time: time,
        Bits: bits,
        Version: 1);

    [Fact]
    public void reproduces_bitcoin_mainnet_genesis()
    {
        GenesisConstants g = GenesisBuilder.Compute(Params(1231006505u, 0x1d00ffffu), 2083236893u);

        Assert.Equal("000000000019d6689c085ae165831e934ff763ae46a2a6c172b3f1b60a8ce26f", g.BlockHashHex);
        Assert.Equal(ExpectedMerkleRoot, g.MerkleRootHex);
    }

    [Fact]
    public void reproduces_bitcoin_testnet_genesis()
    {
        GenesisConstants g = GenesisBuilder.Compute(Params(1296688602u, 0x1d00ffffu), 414098458u);

        Assert.Equal("000000000933ea01ad0ee984209779baaec3ced90fa3f408719526f8d77f4943", g.BlockHashHex);
        Assert.Equal(ExpectedMerkleRoot, g.MerkleRootHex);
    }

    [Fact]
    public void reproduces_bitcoin_regtest_genesis()
    {
        GenesisConstants g = GenesisBuilder.Compute(Params(1296688602u, 0x207fffffu), 2u);

        Assert.Equal("0f9188f13cb7b2c71f2a335e3a4fc328bf5beb436012afca590b1a11466e2206", g.BlockHashHex);
        Assert.Equal(ExpectedMerkleRoot, g.MerkleRootHex);
    }

    [Fact]
    public void miner_finds_a_valid_and_deterministic_regtest_genesis()
    {
        // At regtest's trivial target many nonces qualify, so the miner returns the first
        // (smallest) valid one rather than the chain's recorded nNonce=2. This proves the
        // search is correct (meets target), self-consistent, and deterministic; reproducing a
        // chain's *exact* recorded nonce only holds at real difficulty — see the mainnet slow test.
        GenesisParameters p = Params(1296688602u, 0x207fffffu);
        var algo = new Sha256dAlgorithm();

        GenesisConstants g = GenesisMiner.Mine(p, algo);

        Assert.True(GenesisMiner.MeetsTarget(p, algo, g.Nonce), "found nonce must meet the target");
        Assert.Equal(g.BlockHashHex, GenesisBuilder.Compute(p, g.Nonce).BlockHashHex);
        Assert.Equal(g.Nonce, GenesisMiner.Mine(p, algo).Nonce);
    }

    [Fact]
    public void compact_target_expands_mainnet_bits_correctly()
    {
        // 0x1d00ffff -> 0x00ffff * 2^(8*(0x1d-3)) == 0xffff << 208.
        System.Numerics.BigInteger expected = new System.Numerics.BigInteger(0xFFFF) << 208;
        Assert.Equal(expected, GenesisMiner.CompactToTarget(0x1d00ffffu));
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void miner_rediscovers_the_mainnet_nonce_from_scratch()
    {
        // ~2.08 billion double-SHA-256 hashes; excluded from the fast local loop via the
        // Slow trait, run in CI. Proves the miner against Bitcoin's mainnet difficulty.
        GenesisConstants g = GenesisMiner.Mine(Params(1231006505u, 0x1d00ffffu), new Sha256dAlgorithm());

        Assert.Equal(2083236893u, g.Nonce);
        Assert.Equal("000000000019d6689c085ae165831e934ff763ae46a2a6c172b3f1b60a8ce26f", g.BlockHashHex);
    }
}
