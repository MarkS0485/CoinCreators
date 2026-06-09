namespace CoinCreatorsWebsite.Models.Catalog;

/// <summary>
/// One of the buildable coin variants the foundry ships (the 4 original bases x ~15 knob combos,
/// plus a baseline row for each newly build-proven base — Litecoin/Monacoin/Groestlcoin/Namecoin/
/// DigiByte). Seeded from the committed <c>Data/Catalog/coin-variants.json</c> snapshot (parsed once
/// from the sibling CoinCreators recipes at implementation time) so the app has NO runtime dependency
/// on that repo. Matched/upserted on <see cref="VariantNo"/>.
/// </summary>
public class CoinVariant
{
    public int Id { get; set; }

    /// <summary>Unique 1-based variant number, matching the MANIFEST row.</summary>
    public int VariantNo { get; set; }

    /// <summary>Base chain forked: Bitcoin | Litecoin | Monacoin | Groestlcoin | Namecoin | DigiByte | Dash | Pivx | Ravencoin.</summary>
    public string Base { get; set; } = string.Empty;

    /// <summary>Coin family derived from <see cref="Base"/> (the PoW bases->Pow, Dash->Masternode, Pivx->Pos, Ravencoin->Token).</summary>
    public CoinFamily Family { get; set; }

    /// <summary>Hash algorithm, e.g. sha256d | x11 | quark | x16r.</summary>
    public string Algorithm { get; set; } = string.Empty;

    /// <summary>Pinned upstream base version, e.g. v29.1.</summary>
    public string BaseVersion { get; set; } = string.Empty;

    /// <summary>Coin display name, e.g. "MoonPoW 17 kitchen-sink".</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Ticker, e.g. MP17.</summary>
    public string Ticker { get; set; } = string.Empty;

    /// <summary>Daemon binary name, e.g. moonpow17.</summary>
    public string BinaryName { get; set; } = string.Empty;

    /// <summary>CSV of present knob blocks, e.g. "economics,difficulty" (empty for a baseline).</summary>
    public string KnobBlocks { get; set; } = string.Empty;

    /// <summary>Source recipe filename, e.g. moonpow17-kitchen-sink.json.</summary>
    public string RecipeFile { get; set; } = string.Empty;

    /// <summary>Optional human description (the variant label, e.g. "kitchen-sink").</summary>
    public string? Description { get; set; }

    /// <summary>True if the variant is currently offered.</summary>
    public bool Active { get; set; } = true;

    /// <summary>Display ordering (defaults to <see cref="VariantNo"/>).</summary>
    public int SortOrder { get; set; }
}
