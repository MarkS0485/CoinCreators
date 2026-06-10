// Minimal real subset of Ravencoin v4.6.1 src/validation.cpp, carrying the exact line that
// RavencoinTokenGenerator patches for the initial block subsidy. Not compilable on its own.
// Sourced verbatim from RavenProject/Ravencoin at tag v4.6.1.
#include "validation.h"

CAmount GetBlockSubsidy(int nHeight, const Consensus::Params& consensusParams)
{
    int halvings = nHeight / consensusParams.nSubsidyHalvingInterval;
    // Force block reward to zero when right shift is undefined.
    if (halvings >= 64)
        return 0;

    CAmount nSubsidy = 5000 * COIN;
    // Subsidy is cut in half every 2,100,000 blocks which will occur approximately every 4 years.
    nSubsidy >>= halvings;
    return nSubsidy;
}
