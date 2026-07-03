using System.Text.Json.Nodes;
using Foundry.Core.Models.Recipe;

namespace Foundry.Core.Services.Recipe.Mappers;

/// <summary>
/// Owned by the Masternode reward-split feature. Emits the optional top-level <c>masternode</c> block
/// ONLY when the customer supplied an explicit, non-default reward split AND the selected base actually
/// supports it (capable + not planned  -  i.e. Dash today). A split left at the base default (20/20/60),
/// a partial/absent split, or a non-masternode / planned base (e.g. Syscoin) emits NO block, so the
/// engine keeps the base chain's native split.
///
/// <para>The emitted shape MUST EXACTLY MATCH THE ENGINE LOADER:</para>
/// <code>
/// "masternode": {
///   "rewardSplit": {
///     "minerPercent": M,
///     "governancePercent": G,
///     "masternodePercent": N
///   }
/// }
/// </code>
/// Top-level key <c>masternode</c>, nested <c>rewardSplit</c>, camelCase int fields
/// <c>minerPercent</c>/<c>governancePercent</c>/<c>masternodePercent</c>.
/// </summary>
public sealed class MasternodeMapper : IRecipeSectionMapper
{
    public void Apply(CoinRecipeForm form, JsonObject recipe)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(recipe);

        var m = form.Masternode.MinerRewardPercent;
        var g = form.Masternode.GovernanceRewardPercent;
        var n = form.Masternode.MasternodeRewardPercent;

        // Only an explicit, non-default, fully-specified split is an override worth emitting.
        if (!PolicyValidator.IsRewardSplitExplicit(m, g, n))
        {
            return;
        }

        // The base must actually support the split (capable + not planned). Non-masternode bases and
        // planned bases (Syscoin) never emit it  -  the engine never sees a dead knob.
        var baseName = form.CoinType.Base ?? string.Empty;
        var policy = PolicyCatalog.GetPolicy(baseName);
        if (!policy.Knobs.TryGetValue(PolicyCatalog.Keys.MinerRewardPercent, out var kp)
            || !kp.Capable || kp.Planned)
        {
            return;
        }

        recipe["masternode"] = new JsonObject
        {
            ["rewardSplit"] = new JsonObject
            {
                ["minerPercent"] = m!.Value,
                ["governancePercent"] = g!.Value,
                ["masternodePercent"] = n!.Value,
            },
        };
    }
}
