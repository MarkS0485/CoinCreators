# API  -  `Forge.Algorithms`

The PoW algorithm abstraction and its two implementations. Namespace `Forge.Algorithms`. Source:
`src/Forge.Algorithms/`.

Back to the [API index](../API-REFERENCE.md).

---

## `IHashAlgorithm` (`IHashAlgorithm.cs`)

A proof-of-work hash function.

```csharp
public interface IHashAlgorithm
{
    string Id { get; }                       // stable lowercase id, e.g. "sha256d"
    AlgoDescriptor Descriptor { get; }        // static metadata
    byte[] Hash(ReadOnlySpan<byte> header);   // 80-byte header -> 32-byte PoW digest, internal (LE) order
}
```

A block's **identifier** hash is always SHA-256d of the header; its **PoW** hash is whatever `Hash`
computes. For SHA-256d coins they coincide; for exotic coins only the PoW hash feeds the target
comparison (and for those, `Hash` is not implemented in managed code  -  see `CompileMinedAlgorithm`).

---

## `AlgoDescriptor` + enums (`AlgoDescriptor.cs`)

```csharp
public sealed record AlgoDescriptor(
    string Id, string DisplayName, AlgoClass Class, HardwareTarget Target,
    string CMineModule, string MinerNotes)
{
    public bool IsCpuSuitable { get; }   // CpuOnly | CpuFriendly | AsicResistant
}

public enum AlgoClass { ClassicGpu, CpuFriendly, CpuOnly, AsicResistant }
public enum HardwareTarget { Asic, Gpu, Cpu }
```

`CMineModule` names the C++ PoW module the generated coin wires in (e.g. `crypto/x11`)  -  the bridge
from this managed abstraction to the emitted source tree.

---

## `Sha256dAlgorithm` (`Sha256dAlgorithm.cs`)

Bitcoin's double SHA-256, managed and fast enough to mine genesis at low difficulty; byte-for-byte
identical to the daemon. The **only** managed-mineable algorithm.

```csharp
public sealed class Sha256dAlgorithm : IHashAlgorithm
{
    public const int HeaderSizeBytes = 80;
    public byte[] Hash(ReadOnlySpan<byte> header);            // requires exactly 80 bytes, else ArgumentException
    public static byte[] DoubleSha256(ReadOnlySpan<byte> data); // SHA-256(SHA-256(data))
}
```

`Descriptor`: id `sha256d`, class `ClassicGpu`, target `Asic`, module `crypto/sha256`.

---

## `CompileMinedAlgorithm` (`CompileMinedAlgorithm.cs`)

A first-class catalogue entry for an algorithm that is deliberately **not** computed in managed
code (X11/Quark/X16R/Scrypt/...). Recipes validate and the pipeline resolves it, but its genesis is
mined by the generated daemon.

```csharp
public sealed class CompileMinedAlgorithm : IHashAlgorithm
{
    public CompileMinedAlgorithm(AlgoDescriptor descriptor);
    public byte[] Hash(ReadOnlySpan<byte> header);  // ALWAYS throws NotSupportedException (by design)
}
```

The catalogue (`Forge.Core.AlgorithmCatalogue`) registers 18 such stubs alongside `sha256d`; see
[coin-types.md](../coin-types.md#algorithm-catalogue) for the full id list.
