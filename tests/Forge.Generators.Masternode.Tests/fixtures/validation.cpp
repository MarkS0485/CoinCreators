// Minimal real subset of Dash v23.1.3 src/validation.cpp for Forge generator tests.
// Contains the two reward-split expressions the DashMasternodeGenerator patches, using the verbatim
// anchors: the treasury/governance share in GetBlockSubsidyHelper and the masternode share in
// GetMasternodePayment's v20 branch.

#include <validation.h>

static std::pair<CAmount, CAmount> GetBlockSubsidyHelper(int nPrevBits, int nPrevHeight, const Consensus::Params& consensusParams, bool fV20Active)
{
    CAmount nSubsidy = nSubsidyBase * COIN;
    CAmount nSuperblockPart{};
    if (nPrevHeight > consensusParams.nBudgetPaymentsStartBlock) {
        // Once v20 is active, the treasury is 20% instead of 10%
        nSuperblockPart = nSubsidy / (fV20Active ? 5 : 10);
    }
    return {nSubsidy - nSuperblockPart, nSuperblockPart};
}

CAmount GetMasternodePayment(int nHeight, CAmount blockValue, bool fV20Active)
{
    CAmount ret = blockValue/5; // start at 20%
    if (fV20Active) {
        return blockValue * 3 / 4;
    }
    return ret;
}
