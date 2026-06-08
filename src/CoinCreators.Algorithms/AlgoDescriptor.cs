namespace CoinCreators.Algorithms;

/// <summary>Broad design class of a PoW algorithm — drives recipe validation (e.g. CPU-only).</summary>
public enum AlgoClass
{
    /// <summary>SHA-256d / Scrypt-style; long since ASIC-dominated.</summary>
    ClassicGpu,

    /// <summary>Designed to favour commodity hardware but not strictly CPU-bound.</summary>
    CpuFriendly,

    /// <summary>Designed to run efficiently only on CPUs (e.g. RandomX, Yespower).</summary>
    CpuOnly,

    /// <summary>Designed to resist ASICs, typically GPU/CPU (e.g. X16R).</summary>
    AsicResistant,
}

/// <summary>The hardware the algorithm realistically mines on best.</summary>
public enum HardwareTarget
{
    Asic,
    Gpu,
    Cpu,
}

/// <summary>
/// Static metadata for a PoW algorithm. <see cref="CMineModule"/> names the C++ PoW module
/// the generated coin must wire in, the bridge from this managed abstraction to the emitted
/// source tree.
/// </summary>
public sealed record AlgoDescriptor(
    string Id,
    string DisplayName,
    AlgoClass Class,
    HardwareTarget Target,
    string CMineModule,
    string MinerNotes)
{
    /// <summary>True when the algorithm is CPU-only or ASIC-resistant by design.</summary>
    public bool IsCpuSuitable => Class is AlgoClass.CpuOnly or AlgoClass.CpuFriendly or AlgoClass.AsicResistant;
}
