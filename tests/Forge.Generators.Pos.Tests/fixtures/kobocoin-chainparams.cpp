// Minimal Kobocoin-shaped chainparams.cpp fixture for KobocoinPosGenerator tests.
// Faithful to the real anchors (verified against the upstream clone):
//   - QUOTE include form for the chainparams header  -  GenesisH0 won't auto-add the loop headers,
//     so the generator must inject <cstdio> + <arith_uint256.h> itself.
//   - 4-arg CreateGenesisBlock(nTime, nNonce, nBits, nVersion): no reward, no genesis pubkey.
//   - THREE networks; all ship the SAME genesis call (incl regtest at the hard 0x1e0fffff target).
//   - canonical uint256S("0x...") asserts for both hash and merkle (no normalisation needed).
//   - capitalised binaries, no bech32, no masternode params.
// Trimmed to the lines under test; not a compilable tree (the build box compiles the real source).
#include "chainparams.h"

#include "chainparamsseeds.h"

static CBlock CreateGenesisBlock(const char* pszTimestamp, uint32_t nTime, uint32_t nNonce, uint32_t nBits, int32_t nVersion)
{
    // (body elided in fixture)
}

static CBlock CreateGenesisBlock(uint32_t nTime, uint32_t nNonce, uint32_t nBits, int32_t nVersion)
{
    const char* pszTimestamp = "World Leaders Head Paris March Honoring Terror Victims ABC NEWS 12012015";
    return CreateGenesisBlock(pszTimestamp, nTime, nNonce, nBits, nVersion);
}

class CMainParams : public CChainParams {
public:
    CMainParams() {
        genesis = CreateGenesisBlock(1421090888, 219702, 0x1e0fffff, 1);
        consensus.hashGenesisBlock = genesis.GetHash();
        assert(consensus.hashGenesisBlock == uint256S("0x00000c98be708f9ff86319738d4ce8778f1db7ce140d2d665cca9281eef433bd"));
        assert(genesis.hashMerkleRoot == uint256S("0x3519d54cd3dddf456888921b8e97c43ef6f6204b95683a45f28437d4c44153d3"));

        pchMessageStart[0] = 0xa1;
        pchMessageStart[1] = 0xa0;
        pchMessageStart[2] = 0xa2;
        pchMessageStart[3] = 0xa3;
        nDefaultPort = 9011;

        base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,35);
        base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,28);
        base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,153);

        vFixedSeeds = std::vector<SeedSpec6>(pnSeed6_main, pnSeed6_main + ARRAYLEN(pnSeed6_main));
    }
};

class CTestNetParams : public CChainParams {
public:
    CTestNetParams() {
        genesis = CreateGenesisBlock(1421090888, 219702, 0x1e0fffff, 1);
        consensus.hashGenesisBlock = genesis.GetHash();
        assert(consensus.hashGenesisBlock == uint256S("0x00000c98be708f9ff86319738d4ce8778f1db7ce140d2d665cca9281eef433bd"));
        assert(genesis.hashMerkleRoot == uint256S("0x3519d54cd3dddf456888921b8e97c43ef6f6204b95683a45f28437d4c44153d3"));

        pchMessageStart[0] = 0x71;
        pchMessageStart[1] = 0x32;
        pchMessageStart[2] = 0x2a;
        pchMessageStart[3] = 0x0f;
        nDefaultPort = 19011;

        base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,111);
        base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,196);
        base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,239);

        vFixedSeeds = std::vector<SeedSpec6>(pnSeed6_test, pnSeed6_test + ARRAYLEN(pnSeed6_test));
    }
};

class CRegTestParams : public CChainParams {
public:
    CRegTestParams() {
        genesis = CreateGenesisBlock(1421090888, 219702, 0x1e0fffff, 1);
        consensus.hashGenesisBlock = genesis.GetHash();
        assert(consensus.hashGenesisBlock == uint256S("0x00000c98be708f9ff86319738d4ce8778f1db7ce140d2d665cca9281eef433bd"));
        assert(genesis.hashMerkleRoot == uint256S("0x3519d54cd3dddf456888921b8e97c43ef6f6204b95683a45f28437d4c44153d3"));

        pchMessageStart[0] = 0xfa;
        pchMessageStart[1] = 0xbf;
        pchMessageStart[2] = 0xb5;
        pchMessageStart[3] = 0xda;
        nDefaultPort = 18444;

        base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1,111);
        base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1,196);
        base58Prefixes[SECRET_KEY] =     std::vector<unsigned char>(1,239);
    }
};
