// ================================================================
//  DataDisplayViewModel.Grid.cs  —  the canvas grid plots snap to
//
//  The symbol editor's snap button, for the Data Display canvas: one
//  toolbar button cycling a coarse grid, a fine grid and no grid. While a
//  grid is on, moving a plot puts its corner on it and resizing one puts
//  its far edge on it — so plots line up and come out the same size. The
//  grid itself is not drawn: it is where plots land, not something to look
//  at. A view setting, not part of the document.
// ================================================================

using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CircuitRF.Ui.DataDisplay.ViewModels;

/// <summary>The canvas grid: the two spacings the toolbar button offers, and off.</summary>
public enum CanvasGrid { Coarse, Fine, Off }

public partial class DataDisplayViewModel
{
    /// <summary>The coarse grid's spacing, in the canvas's logical units.</summary>
    public const double CoarseGridStep = 40;

    /// <summary>The fine grid's spacing, in the canvas's logical units.</summary>
    public const double FineGridStep = 10;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(GridStep))]
    private CanvasGrid _canvasGrid = CanvasGrid.Off;

    /// <summary>The grid's spacing in logical units; 0 when it is off.</summary>
    public double GridStep => CanvasGrid switch
    {
        CanvasGrid.Coarse => CoarseGridStep,
        CanvasGrid.Fine   => FineGridStep,
        _                 => 0,
    };

    /// <summary>Puts <paramref name="v"/> on the grid, or returns it as it is when the grid is off.</summary>
    internal double SnapToGrid(double v) => GridStep > 0 ? Math.Round(v / GridStep) * GridStep : v;

    /// <summary>The pointer's travel since the move began, before any snapping.</summary>
    private double _moveRawDx, _moveRawDy;

    /// <summary>How far the selection has been moved since the move began.</summary>
    private double _moveAppliedDx, _moveAppliedDy;

    /// <summary>
    /// Where the move puts the selection, as an offset from where it started. With <paramref name="ortho"/> (Shift) the
    /// travel keeps to the axis it has gone further along and the other stays at 0 — exactly 0, not snapped, so an item
    /// off the grid does not jump sideways. When the grid is on the dragged plot's top-left goes where the travel would
    /// put it, snapped, and every other selected item moves by the same amount.
    /// </summary>
    private (double dx, double dy) MoveTarget(PlotContainerViewModel? anchor, bool ortho)
    {
        double dx = _moveRawDx, dy = _moveRawDy;
        bool lockX = false, lockY = false;
        if (ortho)
        {
            if (Math.Abs(dy) >= Math.Abs(dx)) { dx = 0; lockX = true; }
            else                              { dy = 0; lockY = true; }
        }
        if (GridStep <= 0 || anchor is null || _moveStartPlots is null) return (dx, dy);
        int i = _moveStartPlots.FindIndex(s => ReferenceEquals(s.Vm, anchor));
        if (i < 0) return (dx, dy);
        var start = _moveStartPlots[i];
        return (lockX ? 0 : SnapToGrid(start.Left + dx) - start.Left,
                lockY ? 0 : SnapToGrid(start.Top  + dy) - start.Top);
    }
}
