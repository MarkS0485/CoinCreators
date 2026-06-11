// Minimal Raptoreum-shaped chainparams.cpp fixture for RaptoreumMasternodeGenerator tests.
// Faithful to the real anchors: 4-arg genesis helper with ParseHex pubkey; the VerifyGenesisPOW
// grind-then-assert function (the branch the generator rewrites to grind-and-adopt); FOUR networks
// each doing `VerifyGenesisPOW(genesis); consensus.hashGenesisBlock = genesis.GetHash();` (NO
// hashGenesisBlock assert); base58 prefixes in the `(1, N)` space-after-comma form.
// Trimmed to the lines under test; not a compilable tree (the build box compiles the real source).
#include <chainparams.h>

#include <arith_uint256.h>

#include <iostream>

#include <chainparamsseeds.h>

static CBlock CreateGenesisBlock(uint32_t nTime, uint32_t nNonce, uint32_t nBits, int32_t nVersion, const CAmount &genesisReward) {
    const char *pszTimestamp = "The Times 22/Jan/2018 Raptoreum is name of the game for new generation of firms";
    const CScript genesisOutputScript = CScript() << ParseHex(
            "040184710fa689ad5023690c80f3a49c8f13f8d45b8c857fbcbc8bc4a8e4d3eb4b10f4d4604fa08dce601aaf0f470216fe1b51850b4acf21b179c45070ac7b03a9")
                                                  << OP_CHECKSIG;
    return CreateGenesisBlock(pszTimestamp, genesisOutputScript, nTime, nNonce, nBits, nVersion, genesisReward);
}

static void VerifyGenesisPOW(const CBlock &genesis) {
    arith_uint256 bnTarget;
    bnTarget.SetCompact(genesis.nBits);

    CBlock block(genesis);
    do {
        uint256 hash = block.GetPOWHash();
        if (UintToArith256(hash) <= bnTarget) {
            if (genesis.nNonce != block.nNonce) {
                std::cerr << "VerifyGenesisPOW:  provided nNonce (" << genesis.nNonce << ") invalid" << std::endl;
                std::cerr << "   nonce: " << block.nNonce << ", pow hash: 0x" << hash.ToString()
                          << ", block hash: 0x" << block.GetHash().ToString() << std::endl;
                assert(genesis.nNonce == block.nNonce);
            } else {
                return;
            }
        }
        ++block.nNonce;
    } while (block.nNonce != 0);

    error("VerifyGenesisPOW: could not find valid Nonce for genesis block");
    assert(false);
}

class CMainParams : public CChainParams {
public:
    CMainParams() {
        consensus.nMinimumChainWork = uint256S(
                "000000000000000000000000000000000000000000000000000eead474ccbc59");
        consensus.defaultAssumeValid = uint256S(
                "ox6fb0b649723f51b67484019409fef94d077f17c8d88645e08c000b2e4fd3e28a");
        genesis = CreateGenesisBlock(1614369600, 1130, 0x20001fff, 4, 5000 * COIN);
        VerifyGenesisPOW(genesis);
        consensus.hashGenesisBlock = genesis.GetHash();
        assert(consensus.hashGenesisBlock ==
               uint256S("0xb79e5df07278b9567ada8fc655ffbfa9d3f586dc38da3dd93053686f41caeea0"));
        assert(genesis.hashMerkleRoot ==
               uint256S("0x87a48bc22468acdd72ee540aab7c086a5bbcddc12b51c6ac925717a74c269453"));
        checkpointData = {
                {{5145, uint256S("0x64c9cc82f05f4326e49fd4b21a48494b02b12a707de67a47c7e8e1102b0f1d9b")},
                 {35000, uint256S("0xb4fb191f3ef4141557aef8aafa700d312e5499cbde4a3079faa78cf58c0c414f")}}
        };

        pchMessageStart[0] = 0x72;//r
        pchMessageStart[1] = 0x74;//t
        pchMessageStart[2] = 0x6d;//m
        pchMessageStart[3] = 0x2e;//.
        nDefaultPort = 10226;

        base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1, 60);
        base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1, 16);
        base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1, 128);

        vFixedSeeds = std::vector<SeedSpec6>(pnSeed6_main, pnSeed6_main + ARRAYLEN(pnSeed6_main));
    }
};

class CTestNetParams : public CChainParams {
public:
    CTestNetParams() {
        genesis = CreateGenesisBlock(1711078237, 971, 0x20001fff, 4, 5000 * COIN);
        VerifyGenesisPOW(genesis);
        consensus.hashGenesisBlock = genesis.GetHash();

        pchMessageStart[0] = 0x74; //t
        pchMessageStart[1] = 0x72; //r
        pchMessageStart[2] = 0x74; //t
        pchMessageStart[3] = 0x6d; //m
        nDefaultPort = 10230;

        base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1, 123);
        base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1, 19);
        base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1, 239);

        vFixedSeeds = std::vector<SeedSpec6>(pnSeed6_test, pnSeed6_test + ARRAYLEN(pnSeed6_test));
    }
};

class CDevNetParams : public CChainParams {
public:
    CDevNetParams() {
        genesis = CreateGenesisBlock(1688535726, 2841, 0x20001fff, 4, 5000 * COIN);
        VerifyGenesisPOW(genesis);
        consensus.hashGenesisBlock = genesis.GetHash();

        pchMessageStart[0] = 0xe2;
        pchMessageStart[1] = 0xca;
        pchMessageStart[2] = 0xff;
        pchMessageStart[3] = 0xce;
        nDefaultPort = 19799;

        base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1, 140);
        base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1, 19);
        base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1, 239);
    }
};

class CRegTestParams : public CChainParams {
public:
    CRegTestParams() {
        genesis = CreateGenesisBlock(1614369600, 2, 0x207fffff, 4, 5000 * COIN);
        VerifyGenesisPOW(genesis);
        consensus.hashGenesisBlock = genesis.GetHash();

        pchMessageStart[0] = 0xfc;
        pchMessageStart[1] = 0xc1;
        pchMessageStart[2] = 0xb7;
        pchMessageStart[3] = 0xdc;
        nDefaultPort = 19899;

        base58Prefixes[PUBKEY_ADDRESS] = std::vector<unsigned char>(1, 140);
        base58Prefixes[SCRIPT_ADDRESS] = std::vector<unsigned char>(1, 19);
        base58Prefixes[SECRET_KEY] = std::vector<unsigned char>(1, 239);
    }
};
