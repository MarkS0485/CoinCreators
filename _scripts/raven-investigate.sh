cd "$HOME/raven-base" || exit 1
echo "===== CBlockHeader struct + serialize (src/primitives/block.h) ====="
sed -n '/class CBlockHeader/,/void SetNull/p' src/primitives/block.h | head -70
echo ""
echo "===== GetHash / GetHashFull / PoW hash (src/primitives/block.cpp) ====="
grep -nE 'GetHash|GetHashFull|GetX16|KAWPOW|HashX16|GetKAWPOW' src/primitives/block.cpp | head -20
echo "----- bodies -----"
sed -n '/uint256 CBlockHeader::GetHash/,/^}/p' src/primitives/block.cpp | head -40
echo ""
echo "===== CreateGenesisBlock (src/chainparams.cpp) ====="
sed -n '/CreateGenesisBlock(const char\* pszTimestamp/,/return genesis;/p' src/chainparams.cpp | head -40
echo ""
echo "===== where 'Errors in block header' is logged ====="
grep -rn "Errors in block header" src/ | head -3
echo "===== CheckBlockHeader / CheckProofOfWork usage ====="
grep -rn "CheckBlockHeader\|GetHash() == consensus.hashGenesisBlock\|ReadBlockFromDisk" src/validation.cpp | head -8
