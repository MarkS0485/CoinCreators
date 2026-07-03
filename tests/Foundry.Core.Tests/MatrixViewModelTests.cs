using System.Linq;

using Microsoft.AspNetCore.Mvc;

using Foundry.Core.Controllers;
using Foundry.Core.Models;
using Foundry.Core.Models.Matrix;
using Foundry.Core.Models.Recipe;

using K = Foundry.Core.Models.Recipe.PolicyCatalog.Keys;

namespace Foundry.Core.Tests;

/// <summary>
/// The public matrix page is a read-only projection of PolicyCatalog + BaseCatalog. These tests pin
/// that projection: every available base appears, grouped in the right family order, and each of the
/// four cell states is derived faithfully from the catalog.
/// </summary>
public class MatrixViewModelTests
{
    private static PolicyMatrixViewModel BuildModel()
    {
        var result = new MatrixController().Index();
        var view = Assert.IsType<ViewResult>(result);
        return Assert.IsType<PolicyMatrixViewModel>(view.Model);
    }

    private static MatrixCell Cell(PolicyMatrixViewModel vm, string baseName, string key)
    {
        var row = vm.Families.SelectMany(f => f.Rows)
            .Single(r => string.Equals(r.BaseName, baseName, System.StringComparison.OrdinalIgnoreCase));
        return row.Cells[key];
    }

    [Fact]
    public void EveryAvailableBaseIsRendered_NoneHardCoded()
    {
        var vm = BuildModel();
        var rendered = vm.Families.SelectMany(f => f.Rows).Select(r => r.BaseName).OrderBy(n => n).ToList();
        var expected = BaseCatalog.All.Where(b => b.IsAvailable).Select(b => b.Name).OrderBy(n => n).ToList();

        Assert.Equal(expected, rendered);
    }

    [Fact]
    public void FamiliesAreInPowMasternodePosTokenOrder()
    {
        var vm = BuildModel();
        Assert.Equal(
            new[] { CoinFamily.Pow, CoinFamily.Masternode, CoinFamily.Pos, CoinFamily.Token },
            vm.Families.Select(f => f.Family).ToArray());
    }

    [Fact]
    public void EditableNumericKnob_CarriesSafeRange()
    {
        var cell = Cell(BuildModel(), "Bitcoin", K.BlockTargetSpacingSeconds);
        Assert.Equal(MatrixCellState.Editable, cell.State);
        Assert.Equal("15-1,200 s", cell.Detail);
    }

    [Fact]
    public void NonCapableKnob_IsLocked()
    {
        // Bitcoin has no maxReorgDepth capability.
        Assert.Equal(MatrixCellState.Locked, Cell(BuildModel(), "Bitcoin", K.MaxReorgDepth).State);
        // Dash max supply is fixed by the masternode model.
        Assert.Equal(MatrixCellState.Locked, Cell(BuildModel(), "Dash", K.MaxMoneySatoshis).State);
    }

    [Fact]
    public void ForbiddenFeature_CarriesReason()
    {
        // Lottery is forbidden on masternode + PoS bases, with a reason for the tooltip.
        var dash = Cell(BuildModel(), "Dash", K.LotteryFeature);
        Assert.Equal(MatrixCellState.Forbidden, dash.State);
        Assert.False(string.IsNullOrWhiteSpace(dash.Reason));

        var pivx = Cell(BuildModel(), "Pivx", K.LotteryFeature);
        Assert.Equal(MatrixCellState.Forbidden, pivx.State);
    }

    [Fact]
    public void AllowedFeature_IsEditable()
    {
        Assert.Equal(MatrixCellState.Editable, Cell(BuildModel(), "Bitcoin", K.LotteryFeature).State);
        Assert.Equal(MatrixCellState.Editable, Cell(BuildModel(), "Ravencoin", K.LotteryFeature).State);
    }

    [Fact]
    public void RewardSplit_LiveOnDash_ComingSoonOnSyscoin()
    {
        // Dash reward split is engine-supported now (Editable); Syscoin is still planned (ComingSoon).
        Assert.Equal(MatrixCellState.Editable, Cell(BuildModel(), "Dash", K.MasternodeRewardPercent).State);
        Assert.Equal(MatrixCellState.ComingSoon, Cell(BuildModel(), "Syscoin", K.MasternodeRewardPercent).State);
    }
}
