using System.Collections.Generic;

using Foundry.Core.Models.Recipe;

namespace Foundry.Core.Models.Matrix;

/// <summary>
/// The state of a single matrix cell  -  what a customer may do with one knob/feature on one base.
/// Mirrors the four states the matrix page legend explains. Derived purely from
/// <see cref="PolicyCatalog"/>; the page never re-derives policy.
/// </summary>
public enum MatrixCellState
{
    /// <summary>Capable and not planned: the customer can edit this value (numeric knobs also carry a safe range).</summary>
    Editable,

    /// <summary>Not capable for this base: the engine does not apply it, so it cannot be changed.</summary>
    Locked,

    /// <summary>Capable but <see cref="KnobPolicy.Planned"/>: captured/priced but not yet patched by the engine.</summary>
    ComingSoon,

    /// <summary>A feature with <see cref="FeaturePolicy.Allowed"/> = false: the chain's consensus cannot support it.</summary>
    Forbidden,
}

/// <summary>
/// One column in the matrix: a friendly label + unit for a single policy key (a knob or a feature),
/// grouped under a section header (Economics / Difficulty / Checkpointing / Rewards / Masternode).
/// The raw <see cref="Key"/> is the stable <see cref="PolicyCatalog.Keys"/> value; everything else is
/// presentation. <see cref="IsFeature"/> distinguishes the lottery feature column from numeric/boolean
/// knob columns (features render forbidden/allowed; knobs render locked/editable/coming-soon).
/// </summary>
/// <param name="Key">Stable policy key (e.g. <c>economics.maxMoneySatoshis</c> or <c>rewards.lottery</c>).</param>
/// <param name="Label">Readable column label (e.g. "Max supply").</param>
/// <param name="Group">Section header the column sits under.</param>
/// <param name="IsFeature">True for the lottery feature column (feature policy, not a numeric/boolean knob).</param>
public sealed record MatrixColumn(string Key, string Label, string Group, bool IsFeature = false);

/// <summary>
/// One resolved cell: the state plus the human-readable detail rendered in/under the tick  -  a safe
/// range for editable numeric knobs ("15&ndash;1200 s"), a forbidden/advisory reason for features, or
/// null when there is nothing extra to show.
/// </summary>
/// <param name="State">The cell's <see cref="MatrixCellState"/>.</param>
/// <param name="Detail">Safe-range text (editable numeric knobs) or null. Large satoshi bounds are abbreviated (e.g. "2.1 quadrillion sat") so they fit the cell.</param>
/// <param name="Reason">A feature's reason/advisory (forbidden or allowed-with-note), shown as a tooltip; null when none.</param>
/// <param name="DetailExact">The full-precision safe-range text when <paramref name="Detail"/> is abbreviated (shown as a tooltip); null when <paramref name="Detail"/> is already exact.</param>
public sealed record MatrixCell(MatrixCellState State, string? Detail = null, string? Reason = null, string? DetailExact = null);

/// <summary>One base row: its display metadata plus the per-column resolved cells (keyed by column key).</summary>
/// <param name="BaseName">Base chain name (e.g. "Bitcoin").</param>
/// <param name="Algorithm">Primary hash algorithm, for context (e.g. "sha256d").</param>
/// <param name="Hook">The base's one-line marketing hook.</param>
/// <param name="Cells">Resolved cell per column key.</param>
public sealed record MatrixRow(
    string BaseName,
    string Algorithm,
    string Hook,
    IReadOnlyDictionary<string, MatrixCell> Cells);

/// <summary>A family group of rows with a friendly heading and blurb (PoW / Masternode / PoS / Token).</summary>
/// <param name="Family">The family.</param>
/// <param name="Heading">Readable family heading.</param>
/// <param name="Blurb">One-line description of the family's editing model.</param>
/// <param name="Rows">The bases in this family, in catalog declaration order.</param>
public sealed record MatrixFamilyGroup(
    CoinFamily Family,
    string Heading,
    string Blurb,
    IReadOnlyList<MatrixRow> Rows);

/// <summary>
/// The whole public matrix: the ordered column definitions (with their group headers) and the
/// family groups of base rows. Built read-only from <see cref="PolicyCatalog"/> + <see cref="BaseCatalog"/>
/// by <c>MatrixController</c>; the view is pure presentation.
/// </summary>
public sealed class PolicyMatrixViewModel
{
    /// <summary>The columns, in display order (Economics -> Difficulty -> Checkpointing -> Rewards -> Masternode).</summary>
    public IReadOnlyList<MatrixColumn> Columns { get; init; } = new List<MatrixColumn>();

    /// <summary>Base rows grouped by family, in the order PoW, Masternode, PoS, Token.</summary>
    public IReadOnlyList<MatrixFamilyGroup> Families { get; init; } = new List<MatrixFamilyGroup>();

    /// <summary>Distinct group headers in display order, for rendering the grouped column header row.</summary>
    public IReadOnlyList<string> ColumnGroups { get; init; } = new List<string>();
}
