cd "$HOME/raven-base" || exit 1
echo "===== pow.cpp CheckProofOfWork ====="
sed -n '/bool CheckProofOfWork/,/^}/p' src/pow.cpp | head -60
echo ""
echo "===== validation.cpp: ReadBlockFromDisk (Errors in block header) ====="
grep -n "Errors in block header" src/validation.cpp
sed -n '/Errors in block header/,+2p' src/validation.cpp | head -8
echo "----- the CheckProofOfWork call just before it -----"
awk '/bool ReadBlockFromDisk\(CBlock& block, const CDiskBlockPos/{f=1} f{print NR": "$0} /Errors in block header/{if(f)exit}' src/validation.cpp | head -40
echo ""
echo "===== regtest powLimit + genesis nBits (chainparams CRegTestParams) ====="
awk '/class CRegTestParams/{f=1} f{print} /bech32_hrp|FindDevNet|^};/{if(f && /^};/)exit}' src/chainparams.cpp | grep -nE 'powLimit|CreateGenesisBlock|consensus.fPowAllowMinDifficulty|hashGenesisBlock ==' | head
