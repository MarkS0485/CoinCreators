using Forge.Algorithms;

namespace Forge.Core;

/// <summary>Resolves a PoW algorithm by its recipe id.</summary>
public interface IAlgorithmCatalogue
{
    /// <summary>True if the id is known.</summary>
    bool Contains(string algorithmId);

    /// <summary>Resolves an algorithm, throwing if unknown.</summary>
    IHashAlgorithm Resolve(string algorithmId);

    /// <summary>All registered algorithm descriptors.</summary>
    IReadOnlyList<AlgoDescriptor> Descriptors { get; }
}

/// <summary>
/// The built-in catalogue. SHA-256d is managed-mined; every other algorithm is a compile-mined
/// stub (the generated daemon mines its own genesis via GenesisH0). Algorithms are registered here
/// so recipes validate and the pipeline resolves them even before a base's generator is wired.
/// </summary>
public sealed class AlgorithmCatalogue : IAlgorithmCatalogue
{
    private readonly Dictionary<string, IHashAlgorithm> _algorithms;

    public AlgorithmCatalogue()
    {
        _algorithms = new Dictionary<string, IHashAlgorithm>(StringComparer.OrdinalIgnoreCase)
        {
            ["sha256d"] = new Sha256dAlgorithm(),
            // Exotic algorithms  -  mined by the generated daemon (compile-and-mine / GenesisH0),
            // not in managed code. Registered so recipes validate and the pipeline resolves them.
            ["x11"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "x11", "X11 (Dash)", AlgoClass.ClassicGpu, HardwareTarget.Gpu,
                "crypto/x11", "Chained 11-hash PoW; genesis mined by the daemon.")),
            ["c11"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "c11", "C11 (Chaincoin)", AlgoClass.ClassicGpu, HardwareTarget.Gpu,
                "crypto/c11", "Chained 11-hash PoW (same primitives as X11, different order); genesis mined by the daemon.")),
            ["x15"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "x15", "X15 (Kobocoin)", AlgoClass.ClassicGpu, HardwareTarget.Gpu,
                "crypto/x15", "Chained 15-hash PoW (Kobocoin's Hash9 helper); genesis mined by the daemon.")),
            ["x12"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "x12", "X12 (GalaxyCash)", AlgoClass.ClassicGpu, HardwareTarget.Gpu,
                "crypto/x12", "Chained 12-hash PoW; GalaxyCash genesis (nVersion=9) hashes X12; mined by the daemon.")),
            ["ghostrider"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "ghostrider", "GhostRider (Raptoreum)", AlgoClass.AsicResistant, HardwareTarget.Cpu,
                "crypto/ghostrider", "GhostRider CPU-only PoW (X16Rv2+CN hybrid); genesis grind-and-adopted by the daemon.")),
            ["quark"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "quark", "Quark (PIVX)", AlgoClass.ClassicGpu, HardwareTarget.Gpu,
                "hash/quark", "Quark PoW; genesis mined by the daemon.")),
            ["x16r"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "x16r", "X16R (Ravencoin)", AlgoClass.AsicResistant, HardwareTarget.Gpu,
                "crypto/x16r", "X16R PoW; genesis mined by the daemon.")),

            // Candidate-base algorithms (compile-mined stubs, same as above). Registered so recipes
            // for the candidate bases validate and the pipeline resolves them; the per-coin generator
            // that actually emits the C++ PoW wiring is pending on the build box
            // (see docs/design/base-roadmap.md).
            ["scrypt"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "scrypt", "Scrypt (Litecoin/Dogecoin)", AlgoClass.ClassicGpu, HardwareTarget.Gpu,
                "crypto/scrypt", "Scrypt PoW; genesis mined by the daemon.")),
            ["groestl"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "groestl", "Groestl (Groestlcoin)", AlgoClass.AsicResistant, HardwareTarget.Gpu,
                "crypto/groestl", "Grostl PoW, ASIC-free; genesis mined by the daemon.")),
            ["neoscrypt"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "neoscrypt", "NeoScrypt (Feathercoin)", AlgoClass.AsicResistant, HardwareTarget.Gpu,
                "crypto/neoscrypt", "NeoScrypt PoW; genesis mined by the daemon.")),
            ["lyra2rev2"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "lyra2rev2", "Lyra2REv2 (Monacoin/Verge)", AlgoClass.AsicResistant, HardwareTarget.Gpu,
                "crypto/lyra2rev2", "Lyra2REv2 PoW; genesis mined by the daemon.")),
            ["verthash"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "verthash", "Verthash (Vertcoin)", AlgoClass.AsicResistant, HardwareTarget.Gpu,
                "crypto/verthash", "Verthash PoW (needs the verthash data file); genesis mined by the daemon.")),
            ["equihash"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "equihash", "Equihash (Bitcoin Gold/Komodo)", AlgoClass.AsicResistant, HardwareTarget.Gpu,
                "crypto/equihash", "Equihash PoW (memory-hard); genesis mined by the daemon.")),
            ["skein"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "skein", "Skein (DigiByte multi-algo)", AlgoClass.ClassicGpu, HardwareTarget.Gpu,
                "crypto/skein", "Skein PoW; genesis mined by the daemon.")),
            ["qubit"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "qubit", "Qubit (DigiByte multi-algo)", AlgoClass.ClassicGpu, HardwareTarget.Gpu,
                "crypto/qubit", "Qubit PoW; genesis mined by the daemon.")),
            ["odocrypt"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "odocrypt", "Odocrypt (DigiByte)", AlgoClass.AsicResistant, HardwareTarget.Gpu,
                "crypto/odocrypt", "Odocrypt PoW (FPGA-resistant, mutates periodically); genesis mined by the daemon.")),
            ["myr-groestl"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "myr-groestl", "Myriad-Groestl (Myriadcoin/Verge)", AlgoClass.AsicResistant, HardwareTarget.Gpu,
                "crypto/myr-groestl", "Myriad-Groestl PoW; genesis mined by the daemon.")),
            ["argon2d"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "argon2d", "Argon2d (Myriadcoin multi-algo)", AlgoClass.CpuFriendly, HardwareTarget.Cpu,
                "crypto/argon2d", "Argon2d PoW (memory-hard, CPU-friendly); genesis mined by the daemon.")),
            ["yescrypt"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "yescrypt", "Yescrypt (Myriadcoin multi-algo)", AlgoClass.CpuOnly, HardwareTarget.Cpu,
                "crypto/yescrypt", "Yescrypt PoW (CPU-only); genesis mined by the daemon.")),
            ["yespower"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "yespower", "Yespower (CPU-only)", AlgoClass.CpuOnly, HardwareTarget.Cpu,
                "crypto/yespower", "Yespower PoW (CPU-only); genesis mined by the daemon.")),
            ["blake2s"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "blake2s", "Blake2s (Verge multi-algo)", AlgoClass.ClassicGpu, HardwareTarget.Gpu,
                "crypto/blake2s", "Blake2s PoW; genesis mined by the daemon.")),
            ["x17"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "x17", "X17 (Verge multi-algo)", AlgoClass.AsicResistant, HardwareTarget.Gpu,
                "crypto/x17", "X17 chained-hash PoW; genesis mined by the daemon.")),

            // ProgPoW family (Ethash-derived, programmatic per-block; GPU, FPGA/ASIC-resistant).
            // Ravencoin-lineage bases launch on X16R and activate the ProgPoW algo at a height, so
            // genesis is mined X16R-style with the ProgPoW algo forced off in the preamble.
            ["kawpow"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "kawpow", "KawPoW (Ravencoin/Neoxa)", AlgoClass.AsicResistant, HardwareTarget.Gpu,
                "crypto/kawpow", "KawPoW (ProgPoW/Ethash variant); genesis mined by the daemon.")),
            ["meowpow"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "meowpow", "MeowPoW (Meowcoin)", AlgoClass.AsicResistant, HardwareTarget.Gpu,
                "crypto/meowpow", "MeowPoW (ProgPoW variant); genesis mined by the daemon.")),
            ["evrprogpow"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "evrprogpow", "EvrProgPoW (Evrmore)", AlgoClass.AsicResistant, HardwareTarget.Gpu,
                "crypto/evrprogpow", "EvrProgPoW (ProgPoW variant); genesis mined by the daemon.")),
            ["firopow"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "firopow", "FiroPoW (Firo/StakeCube)", AlgoClass.AsicResistant, HardwareTarget.Gpu,
                "crypto/firopow", "FiroPoW (ProgPoW variant); genesis mined X11/SHA256d before the FiroPoW epoch.")),

            // Masternode-expansion algorithms (compile-mined stubs). The chained-hash ones (keccak,
            // timetravel10) hash the genesis directly; the daemon self-mines via GenesisH0.
            ["keccak"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "keccak", "Keccak / SHA-3 (SmartCash)", AlgoClass.ClassicGpu, HardwareTarget.Gpu,
                "crypto/keccak", "Keccak (SHA-3) PoW; genesis mined by the daemon.")),
            ["timetravel10"] = new CompileMinedAlgorithm(new AlgoDescriptor(
                "timetravel10", "Timetravel10 (Bitcore)", AlgoClass.AsicResistant, HardwareTarget.Gpu,
                "crypto/timetravel10", "Timetravel10 chained-hash PoW (permuted by block time); genesis mined by the daemon.")),
        };
    }

    public bool Contains(string algorithmId)
    {
        ArgumentNullException.ThrowIfNull(algorithmId);
        return _algorithms.ContainsKey(algorithmId);
    }

    public IHashAlgorithm Resolve(string algorithmId)
    {
        ArgumentNullException.ThrowIfNull(algorithmId);
        if (!_algorithms.TryGetValue(algorithmId, out IHashAlgorithm? algo))
        {
            throw new KeyNotFoundException($"unknown algorithm '{algorithmId}'");
        }

        return algo;
    }

    public IReadOnlyList<AlgoDescriptor> Descriptors =>
        [.. _algorithms.Values.Select(a => a.Descriptor)];
}
