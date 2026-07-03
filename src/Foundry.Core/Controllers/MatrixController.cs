using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Foundry.Core.Infrastructure;
using Foundry.Core.Models;
using Foundry.Core.Models.Matrix;
using Foundry.Core.Models.Recipe;

using K = Foundry.Core.Models.Recipe.PolicyCatalog.Keys;

namespace Foundry.Core.Controllers;

/// <summary>
/// Public, customer-facing capability matrix: for every coin base, exactly what is editable, locked,
/// coming soon, or forbidden. Read-only projection of <see cref="PolicyCatalog"/> + <see cref="BaseCatalog"/>
/// into a <see cref="PolicyMatrixViewModel"/>; ALL policy logic stays in the catalog and the base list
/// is iterated (never hard-coded). Anonymous  -  this helps customers understand the "drill down to
/// editable things only" model (and the GBP10 unsafe-value path) before they sign up to build.
/// </summary>
[AllowAnonymous]
public class MatrixController : Controller
{
    // The columns the matrix shows, in display order, each under a section group header. These are the
    // editable knobs + the lottery feature + the reward-split  -  the keys a customer actually steers.
    // Labels are friendly (units folded into the safe-range text per cell). Order: Economics ->
    // Difficulty -> Checkpointing -> Rewards -> Masternode.
    private static readonly IReadOnlyList<MatrixColumn> ColumnDefs = new List<MatrixColumn>
    {
        // Economics
        new(K.BlockTargetSpacingSeconds, "Block time", "Economics"),
        new(K.SubsidyHalvingIntervalBlocks, "Halving interval", "Economics"),
        new(K.InitialBlockRewardSatoshis, "Initial block reward", "Economics"),
        new(K.MaxMoneySatoshis, "Max supply", "Economics"),
        // Difficulty
        new(K.PowTargetTimespanSeconds, "Retarget window", "Difficulty"),
        new(K.AllowMinDifficultyBlocks, "Min-difficulty blocks", "Difficulty"),
        new(K.NoRetargeting, "Disable retargeting", "Difficulty"),
        // Checkpointing
        new(K.MaxReorgDepth, "Max reorg depth", "Checkpointing"),
        new(K.CheckpointingStatic, "Static checkpoints", "Checkpointing"),
        // Rewards (the optional lottery feature + its two sub-knobs)
        new(K.LotteryFeature, "Block lottery", "Rewards", IsFeature: true),
        new(K.LotteryOneIn, "Lottery odds (1-in-N)", "Rewards"),
        new(K.LotteryBonusMultiplier, "Lottery bonus", "Rewards"),
        // Masternode reward split
        new(K.MinerRewardPercent, "Miner share", "Masternode"),
        new(K.GovernanceRewardPercent, "Governance share", "Masternode"),
        new(K.MasternodeRewardPercent, "Masternode share", "Masternode"),
    };

    // Display order of the families down the page.
    private static readonly IReadOnlyList<CoinFamily> FamilyOrder = new[]
    {
        CoinFamily.Pow, CoinFamily.Masternode, CoinFamily.Pos, CoinFamily.Token,
    };

    // GET /Matrix
    public IActionResult Index()
    {
        return View(Build());
    }

    /// <summary>
    /// Projects the catalogs into the view model: every base from <see cref="BaseCatalog"/> (iterated,
    /// grouped by family in <see cref="FamilyOrder"/>), each resolved against its <see cref="BasePolicy"/>
    /// from <see cref="PolicyCatalog.GetPolicy"/>. Pure projection  -  no policy decisions are made here.
    /// </summary>
    private static PolicyMatrixViewModel Build()
    {
        var families = new List<MatrixFamilyGroup>();

        foreach (var family in FamilyOrder)
        {
            // Iterate the catalog rather than hard-coding the base list. All available bases for the
            // family, in declaration order.
            var bases = BaseCatalog.All.Where(b => b.Family == family && b.IsAvailable).ToList();
            if (bases.Count == 0)
            {
                continue;
            }

            var rows = new List<MatrixRow>(bases.Count);
            foreach (var info in bases)
            {
                var policy = PolicyCatalog.GetPolicy(info.Name);
                var cells = new Dictionary<string, MatrixCell>(ColumnDefs.Count);
                foreach (var col in ColumnDefs)
                {
                    cells[col.Key] = col.IsFeature
                        ? ResolveFeature(policy, col.Key)
                        : ResolveKnob(policy, col.Key);
                }

                rows.Add(new MatrixRow(info.Name, info.Algorithm, info.UniqueHook, cells));
            }

            families.Add(new MatrixFamilyGroup(family, FamilyHeading(family), FamilyBlurb(family), rows));
        }

        return new PolicyMatrixViewModel
        {
            Columns = ColumnDefs,
            ColumnGroups = ColumnDefs.Select(c => c.Group).Distinct().ToList(),
            Families = families,
        };
    }

    /// <summary>Map a knob's <see cref="KnobPolicy"/> to a cell: locked / coming-soon / editable (+safe range).</summary>
    private static MatrixCell ResolveKnob(BasePolicy policy, string key)
    {
        if (!policy.Knobs.TryGetValue(key, out var knob) || !knob.Capable)
        {
            return new MatrixCell(MatrixCellState.Locked);
        }

        if (knob.Planned)
        {
            return new MatrixCell(MatrixCellState.ComingSoon);
        }

        var (detail, detailExact) = FormatSafeRange(knob);
        return new MatrixCell(MatrixCellState.Editable, detail, DetailExact: detailExact);
    }

    /// <summary>Map a feature's <see cref="FeaturePolicy"/> to a cell: forbidden (with reason) or editable (advisory note).</summary>
    private static MatrixCell ResolveFeature(BasePolicy policy, string key)
    {
        // Unknown feature: treat as allowed (mirrors PolicyCatalog.IsFeatureAllowed).
        if (!policy.Features.TryGetValue(key, out var feature))
        {
            return new MatrixCell(MatrixCellState.Editable);
        }

        return feature.Allowed
            ? new MatrixCell(MatrixCellState.Editable, Reason: feature.Reason)
            : new MatrixCell(MatrixCellState.Forbidden, Reason: feature.Reason);
    }

    /// <summary>
    /// Friendly safe-range text for an editable numeric knob, e.g. "15&ndash;1200 s", "&ge; 6 blocks",
    /// "&le; 100". Returns (Detail, Exact): for satoshi units the huge bounds are abbreviated into words
    /// ("100 million-2.1 quadrillion sat") so they fit the cell, and <c>Exact</c> carries the full
    /// group-separated figure for a tooltip; for all other units <c>Exact</c> is null (Detail is already
    /// exact). Both are null when the knob has no defined range (booleans/lists).
    /// </summary>
    private static (string? Detail, string? Exact) FormatSafeRange(KnobPolicy knob)
    {
        if (!knob.HasSafeRange)
        {
            return (null, null);
        }

        var unit = ShortUnit(knob.Unit);
        var suffix = unit is null ? string.Empty : " " + unit;

        // Satoshi bounds run to ~2.1 quadrillion  -  abbreviate to words so the cell doesn't overflow,
        // keeping the exact group-separated figure for the tooltip.
        var abbreviate = knob.Unit == "satoshis";
        string Fmt(long v) => abbreviate ? NumberWords.Abbreviate(v) : Num(v);

        string detail, exact;
        if (knob.SafeMin.HasValue && knob.SafeMax.HasValue)
        {
            detail = $"{Fmt(knob.SafeMin.Value)}-{Fmt(knob.SafeMax.Value)}{suffix}";
            exact = $"{Num(knob.SafeMin.Value)}-{Num(knob.SafeMax.Value)}{suffix}";
        }
        else if (knob.SafeMin.HasValue)
        {
            detail = $">= {Fmt(knob.SafeMin.Value)}{suffix}";
            exact = $">= {Num(knob.SafeMin.Value)}{suffix}";
        }
        else
        {
            detail = $"<= {Fmt(knob.SafeMax!.Value)}{suffix}";
            exact = $"<= {Num(knob.SafeMax!.Value)}{suffix}";
        }

        return abbreviate ? (detail, exact) : (detail, null);
    }

    // Compact unit labels for the tight matrix cells.
    private static string? ShortUnit(string? unit) => unit switch
    {
        "seconds" => "s",
        "blocks" => "blocks",
        "satoshis" => "sat",
        "percent" => "%",
        _ => unit,
    };

    // Group-separated number so big satoshi bounds stay readable (e.g. 2,100,000,000,000,000).
    private static string Num(long value) => value.ToString("#,0", CultureInfo.InvariantCulture);

    private static string FamilyHeading(CoinFamily family) => family switch
    {
        CoinFamily.Pow => "Proof-of-Work",
        CoinFamily.Masternode => "Masternode",
        CoinFamily.Pos => "Proof-of-Stake",
        CoinFamily.Token => "Token / asset",
        _ => family.ToString(),
    };

    private static string FamilyBlurb(CoinFamily family) => family switch
    {
        CoinFamily.Pow =>
            "Classic mined chains. The widest set of editable economics  -  supply, reward and timing are all yours to tune.",
        CoinFamily.Masternode =>
            "Mining plus a collateral-backed masternode tier. Supply and reward are fixed by the masternode/governance model, but you steer timing  -  and, on Dash, the reward split.",
        CoinFamily.Pos =>
            "Holders stake to mint blocks. Block timing and minting are owned by the staking consensus, so the retarget window is locked.",
        CoinFamily.Token =>
            "A mined base coin that can issue your own named assets. The asset layer pins the money supply, so max supply is locked.",
        _ => string.Empty,
    };
}
