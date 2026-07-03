import re, sys

p = "src/chainparams.cpp"
s = open(p).read()

# New coin identity (shared pszTimestamp -> changes genesis for every network).
s = s.replace(
    '"Wired 09/Jan/2014 The Grand Experiment Goes Live: Overstock.com Is Now Accepting Bitcoins"',
    '"MoonDash compile-and-mine prototype 2026"', 1)

# GenesisH0 mining loop: replace each hashGenesisBlock assert with a loop that mines the new
# genesis with the coin's OWN PoW (X11 via genesis.GetHash()), prints the result, and re-sets
# the hash. Whatever network's constructor runs (e.g. -regtest) mines just its own genesis.
mine = ('{ arith_uint256 bnT; bool fN, fO; bnT.SetCompact(genesis.nBits, &fN, &fO); '
        'while (UintToArith256(genesis.GetHash()) > bnT) { ++genesis.nNonce; } '
        'fprintf(stderr, "GENESISMINE nbits=%08x nonce=%u time=%u hash=%s merkle=%s\\n", '
        'genesis.nBits, genesis.nNonce, genesis.nTime, genesis.GetHash().ToString().c_str(), '
        'genesis.hashMerkleRoot.ToString().c_str()); consensus.hashGenesisBlock = genesis.GetHash(); }')

g_pat = re.compile(r'assert\(consensus\.hashGenesisBlock == uint256S\("0x[0-9a-fA-F]+"\)\);')
m_pat = re.compile(r'assert\(genesis\.hashMerkleRoot == uint256S\("0x[0-9a-fA-F]+"\)\);')

n1 = len(g_pat.findall(s))
s = g_pat.sub(lambda m: mine, s)          # lambda => no backslash processing in replacement
n2 = len(m_pat.findall(s))
s = m_pat.sub(lambda m: '/* merkle assert removed for mining */', s)

if '#include <cstdio>' not in s:
    s = s.replace('#include <chainparams.h>', '#include <chainparams.h>\n#include <cstdio>', 1)

open(p, 'w').write(s)
print(f"patched: {n1} genesis-asserts -> mining loop, {n2} merkle-asserts removed")
