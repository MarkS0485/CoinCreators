// Minimal real subset of PIVX v5.6.1 src/validation.cpp containing exactly the lines the
// PivxPosGenerator patches (GetBlockValue body). Copyright (c) 2015-2022 The PIVX Core
// developers  -  MIT.

#include "validation.h"

CAmount GetBlockValue(int nHeight)
{
    // Set V5.5 upgrade block for regtest as well as testnet and mainnet
    const int nLast = Params().GetConsensus().vUpgrades[Consensus::UPGRADE_V5_5].nActivationHeight;

    // Regtest block reward reduction schedule
    if (Params().IsRegTestNet()) {
        // Reduce regtest block value after V5.5 upgrade
        if (nHeight > nLast) return 10 * COIN;
        return 250 * COIN;
    }
    // Testnet high-inflation blocks [2, 200] with value 250k PIV
    const bool isTestnet = Params().IsTestnet();
    if (isTestnet && nHeight < 201 && nHeight > 1) {
        return 250000 * COIN;
    }
    // Mainnet/Testnet block reward reduction schedule
    const int nZerocoinV2 = Params().GetConsensus().vUpgrades[Consensus::UPGRADE_ZC_V2].nActivationHeight;
    if (nHeight > nLast) return 10 * COIN;
    if (nHeight > nZerocoinV2) return 5 * COIN;
    if (nHeight > 648000) return 4.5 * COIN;
    if (nHeight > 604800) return 9 * COIN;
    if (nHeight > 561600) return 13.5 * COIN;
    if (nHeight > 518400) return 18 * COIN;
    if (nHeight > 475200) return 22.5 * COIN;
    if (nHeight > 432000) return 27 * COIN;
    if (nHeight > 388800) return 31.5 * COIN;
    if (nHeight > 345600) return 36 * COIN;
    if (nHeight > 302400) return 40.5 * COIN;
    if (nHeight > 151200) return 45 * COIN;
    if (nHeight > 86400) return 225 * COIN;
    if (nHeight != 1) return 250 * COIN;
    // Premine for 6 masternodes at block 1
    return 60001 * COIN;
}
