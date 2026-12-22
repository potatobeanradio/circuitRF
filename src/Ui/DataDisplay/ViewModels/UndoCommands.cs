// ================================================================
//  UndoCommands.cs  —  CircuitRF-specific IUndoableCommand implementations.
//
//  Each command is a self-contained snapshot of a single user action.
//  Commands call internal helper methods on DataDisplayViewModel rather
//  than manipulating private state directly, keeping the logic central
//  and testable.
//
//  ADDING A NEW COMMAND
//  1. Implement IUndoableCommand (Execute performs; Undo reverses).
//  2. Add any required internal helper methods to DataDisplayViewModel.
//  3. Push/Do the command at the call site (view-model or code-behind).
// ================================================================

using System.Collections.Generic;
using System.Linq;
using CircuitRF.Ui.DataDisplay;

namespace CircuitRF.Ui.DataDisplay.ViewModels;

internal sealed class AddAnnotationCommand(DataDisplayViewModel display, int index,
                                           CanvasAnnotation annotation) : IUndoableCommand
{
    public void Execute() => display.InsertAnnotation(index, annotation);
    public void Undo() => display.RemoveAnnotation(index);
}

internal sealed class RemoveAnnotationCommand(DataDisplayViewModel display, int index,
                                              CanvasAnnotation annotation) : IUndoableCommand
{
    public void Execute() => display.RemoveAnnotation(index);
    public void Undo()
    {
        display.InsertAnnotation(index, annotation);
        display.SelectAnnotation(index);
    }
}

internal sealed class EditAnnotationCommand(DataDisplayViewModel display, int index,
    CanvasAnnotation before, CanvasAnnotation after) : IUndoableCommand
{
    public void Execute() => display.ReplaceAnnotation(index, after);
    public void Undo() => display.ReplaceAnnotation(index, before);
}

// ---- Plot add / remove -----------------------------------------------

/// <summary>Undo: remove the added container.  Redo: add it back.</summary>
internal sealed class AddPlotCommand : IUndoableCommand
{
    private readonly PlotContainerViewModel _container;
    private readonly DataDisplayViewModel   _display;

    public AddPlotCommand(PlotContainerViewModel container, DataDisplayViewModel display)
    {
        _container = container;
        _display   = display;
    }

    public void Execute() => _display.InternalAddContainer(_container, selectIt: true);
    public void Undo()    => _display.InternalRemoveContainer(_container);
}

/// <summary>
/// Undo: re-add every container that was removed.
/// Redo: remove them again.
/// Handles single and multi-selection removes (Delete key, Delete Plot menu).
/// </summary>
internal sealed class RemovePlotsCommand : IUndoableCommand
{
    private readonly IReadOnlyList<PlotContainerViewModel> _containers;
    private readonly DataDisplayViewModel                  _display;

    public RemovePlotsCommand(
        IReadOnlyList<PlotContainerViewModel> containers,
        DataDisplayViewModel                  display)
    {
        _containers = containers;
        _display    = display;
    }

    public void Execute()
    {
        foreach (var c in _containers)
            _display.InternalRemoveContainer(c);
    }

    public void Undo()
    {
        foreach (var c in _containers)
            _display.InternalAddContainer(c, selectIt: false);

        // Re-select all restored containers so the user can see what came back.
        foreach (var c in _containers)
            c.IsSelected = true;
        _display.RefreshSelection();
    }
}

// ---- Marker add / remove ---------------------------------------------

internal sealed class MoveMarkerFrequencyCommand(MarkerInfoBoxViewModel box,
    double beforeFrequency, System.Numerics.Vector2 beforePosition,
    double afterFrequency, System.Numerics.Vector2 afterPosition,
    MarkerFunction beforeFunction = MarkerFunction.Normal, MarkerFunction afterFunction = MarkerFunction.Normal,
    string? beforeFreqFrom = null) : IUndoableCommand
{
    // A marker moved by hand follows no other (Marker.StopFollowing), so only the way back has a leader to restore.
    public void Execute() => Apply(afterFrequency, afterPosition, afterFunction, null);
    public void Undo() => Apply(beforeFrequency, beforePosition, beforeFunction, beforeFreqFrom);

    private void Apply(double frequency, System.Numerics.Vector2 position, MarkerFunction function, string? freqFrom)
    {
        box.Marker.FreqFrom = freqFrom;
        box.Marker.Freq = frequency;
        box.Marker.PositionStatic = position;
        box.Marker.Function = function;
        box.OnMarkerMoved();
    }
}

/// <summary>Undo: remove the added marker.  Redo: add it back.</summary>
internal sealed class AddMarkerCommand : IUndoableCommand
{
    private readonly Marker                  _marker;
    private readonly Trace                   _trace;
    private readonly PlotContainerViewModel  _container;
    private readonly DataDisplayViewModel    _display;

    public AddMarkerCommand(
        Marker                 marker,
        Trace                  trace,
        PlotContainerViewModel container,
        DataDisplayViewModel   display)
    {
        _marker    = marker;
        _trace     = trace;
        _container = container;
        _display   = display;
    }

    public void Execute() => _display.InternalAddMarker(_marker, _trace, _container);
    public void Undo()    => _display.InternalRemoveMarker(_marker, _trace, _container);
}

/// <summary>Undo: restore the removed marker.  Redo: remove it again.</summary>
internal sealed class RemoveMarkerCommand : IUndoableCommand
{
    private readonly Marker                  _marker;
    private readonly Trace                   _trace;
    private readonly PlotContainerViewModel  _container;
    private readonly DataDisplayViewModel    _display;

    public RemoveMarkerCommand(
        Marker                 marker,
        Trace                  trace,
        PlotContainerViewModel container,
        DataDisplayViewModel   display)
    {
        _marker    = marker;
        _trace     = trace;
        _container = container;
        _display   = display;
    }

    public void Execute() => _display.InternalRemoveMarker(_marker, _trace, _container);
    public void Undo()    => _display.InternalAddMarker(_marker, _trace, _container);
}

// ---- Legend placement -------------------------------------------------

internal sealed class SetMarkerTableCommand(DataDisplayViewModel display, PlotContainerViewModel container, bool visible)
    : IUndoableCommand
{
    private readonly bool _before = container.PlotVM.Plot.ShowMarkerTable;
    public void Execute() => display.SetMarkerTableVisible(container, visible);
    public void Undo() => display.SetMarkerTableVisible(container, _before);
}

/// <summary>A plot's legend moved between placements — lifted out of the plot as a floating box, or turned off by Delete
/// — together with the floating position it had or takes. The placement goes through the inspector, so the plot, its
/// strips and its legend box are rebuilt exactly as a click on the legend buttons rebuilds them.</summary>
internal sealed class SetLegendCommand : IUndoableCommand
{
    private readonly PlotContainerViewModel _c;
    private readonly LegendPlacement _old, _new;
    private readonly PlotPoint _oldPos, _newPos;

    public SetLegendCommand(PlotContainerViewModel c, LegendPlacement oldPlacement, PlotPoint oldPos,
                            LegendPlacement newPlacement, PlotPoint newPos)
    {
        _c = c; _old = oldPlacement; _oldPos = oldPos; _new = newPlacement; _newPos = newPos;
    }

    public void Execute() => Apply(_new, _newPos);
    public void Undo()    => Apply(_old, _oldPos);

    private void Apply(LegendPlacement placement, PlotPoint pos)
    {
        _c.IsLegendSelected = false;
        _c.PlotVM.Plot.LegendPos = pos;
        _c.Inspector.Legend = placement;
        _c.RebuildLegendBox();
    }
}

// ---- Move plots / InfoBoxes ------------------------------------------

/// <summary>
/// Snapshot of a single plot container's position before and after a drag.
/// </summary>
internal readonly record struct PlotMoveSnapshot(
    PlotContainerViewModel Vm,
    double StartLeft, double StartTop,
    double EndLeft,   double EndTop);

/// <summary>
/// Snapshot of a single marker info-box position before and after a drag.
/// </summary>
/// <summary>A display control's position before and after a drag (brief-ddl-5 R-ddl5-5).</summary>
internal readonly record struct ControlMoveSnapshot(
    ControlContainerViewModel Vm,
    double StartLeft, double StartTop,
    double EndLeft,   double EndTop);

internal readonly record struct InfoBoxMoveSnapshot(
    CanvasBoxViewModel Vm,
    double StartLogLeft, double StartLogTop,
    double EndLogLeft,   double EndLogTop);

/// <summary>
/// Records the start and end positions of all plots and InfoBoxes moved
/// in a single drag gesture.
/// Execute() re-applies the end positions (Redo).
/// Undo()    restores the start positions.
/// </summary>
internal sealed class MovePlotsCommand : IUndoableCommand
{
    private readonly IReadOnlyList<PlotMoveSnapshot>    _plots;
    private readonly IReadOnlyList<InfoBoxMoveSnapshot> _infoBoxes;
    private readonly IReadOnlyList<ControlMoveSnapshot> _controls;

    public MovePlotsCommand(
        IReadOnlyList<PlotMoveSnapshot>    plots,
        IReadOnlyList<InfoBoxMoveSnapshot> infoBoxes,
        IReadOnlyList<ControlMoveSnapshot>? controls = null)
    {
        _plots     = plots;
        _infoBoxes = infoBoxes;
        _controls  = controls ?? [];
    }

    public void Execute()
    {
        foreach (var s in _controls) { s.Vm.Left = s.EndLeft; s.Vm.Top = s.EndTop; }
        foreach (var s in _plots)
        {
            s.Vm.Left = s.EndLeft;
            s.Vm.Top  = s.EndTop;
        }
        foreach (var s in _infoBoxes)
            s.Vm.SetLogicalPosition(s.EndLogLeft, s.EndLogTop);
    }

    public void Undo()
    {
        foreach (var s in _controls) { s.Vm.Left = s.StartLeft; s.Vm.Top = s.StartTop; }
        foreach (var s in _plots)
        {
            s.Vm.Left = s.StartLeft;
            s.Vm.Top  = s.StartTop;
        }
        foreach (var s in _infoBoxes)
            s.Vm.SetLogicalPosition(s.StartLogLeft, s.StartLogTop);
    }
}

// ---- Display controls (brief-ddl-5 R-ddl5-5) ---------------------------

/// <summary>Adds a display control at <paramref name="index"/> (the end, for a new one).</summary>
internal sealed class AddControlCommand(DataDisplayViewModel display, int index, ControlContainerViewModel vm)
    : IUndoableCommand
{
    public void Execute() => display.InsertControl(index, vm);
    public void Undo()    => display.RemoveControl(vm);
}

/// <summary>Removes display controls; undo puts each back at its index, the same object and id, so a link to it is
/// live again.</summary>
internal sealed class RemoveControlsCommand : IUndoableCommand
{
    private readonly DataDisplayViewModel _display;
    private readonly List<(int Index, ControlContainerViewModel Vm)> _removed;

    public RemoveControlsCommand(DataDisplayViewModel display, IEnumerable<ControlContainerViewModel> controls)
    {
        _display = display;
        _removed = controls.Select(c => (display.Controls.IndexOf(c), c)).OrderBy(x => x.Item1).ToList();
    }

    public void Execute()
    {
        foreach (var (_, vm) in _removed) _display.RemoveControl(vm);
    }

    public void Undo()
    {
        foreach (var (index, vm) in _removed) _display.InsertControl(index, vm);
    }
}

/// <summary>Any change to one control — its value, size, look, domain or lock — as the two snapshots either side.</summary>
internal sealed class EditControlCommand(ControlContainerViewModel vm, DisplayControl before, DisplayControl after)
    : IUndoableCommand
{
    public void Execute() { vm.Model.CopyFrom(after);  vm.Changed(); }
    public void Undo()    { vm.Model.CopyFrom(before); vm.Changed(); }
}

// ---- Resize plot -------------------------------------------------------

/// <summary>
/// Records the width and height of a plot container before and after a
/// resize drag.  Only the drag start and drag end are stored — intermediate
/// sizes during the drag are NOT on the stack.
/// </summary>
internal sealed class ResizePlotCommand : IUndoableCommand
{
    private readonly PlotContainerViewModel _vm;
    private readonly double _oldW, _oldH;
    private readonly double _newW, _newH;

    public ResizePlotCommand(
        PlotContainerViewModel vm,
        double oldW, double oldH,
        double newW, double newH)
    {
        _vm   = vm;
        _oldW = oldW; _oldH = oldH;
        _newW = newW; _newH = newH;
    }

    public void Execute() { _vm.Width = _newW; _vm.Height = _newH; }
    public void Undo()    { _vm.Width = _oldW; _vm.Height = _oldH; }
}

// ---- Axes window (pan / zoom / autoscale) ----------------------------

/// <summary>
/// A change to one plot's axis WINDOWS — what a pan, a wheel zoom or an Autoscale moves.
/// </summary>
/// <remarks>
/// <b>Owner, 2026-08-21:</b> <i>"changing the axes panning does not dirty the .cdd document; also
/// an axis panning change needs to be undoable."</i>
///
/// <para>The windows are saved state (<c>AxesConfig.Window*</c>), so moving them is an edit like
/// any other — but the only signal <c>PlotControl</c> raised was <c>PlotChanged</c>, and that path
/// (<c>PlotContainerViewModel.OnPlotChanged</c>) rebuilds marker info boxes without ever reaching
/// <c>ContentChanged</c>. So a pan changed the file and the document still looked saved. Pushing an
/// undo entry fixes both halves at once: <c>UndoRedoManager.StateChanged</c> IS the dirty channel
/// (<c>DataDisplayViewModel</c> wires it to <c>RaiseContentChanged</c>).</para>
///
/// <para>Both windows move together and are restored together. A Rect plot's right-hand axis has
/// its own window, and undoing a pan that moved only one of them still has to put both back where
/// they were — recording just the primary would silently ratchet the secondary.</para>
/// </remarks>
internal sealed class AxesWindowCommand : IUndoableCommand
{
    private readonly PlotContainerViewModel _vm;
    private readonly PlotRect _oldWindow, _oldSecondary;

    // Not readonly: consecutive wheel-zoom steps EXTEND the entry already on the stack rather than
    // pushing one per notch — see ExtendTo.
    private PlotRect _newWindow, _newSecondary;

    public AxesWindowCommand(
        PlotContainerViewModel vm,
        PlotRect oldWindow, PlotRect oldSecondary,
        PlotRect newWindow, PlotRect newSecondary,
        bool coalescable = false)
    {
        _vm            = vm;
        _oldWindow     = oldWindow;
        _oldSecondary  = oldSecondary;
        _newWindow     = newWindow;
        _newSecondary  = newSecondary;
        Coalescable    = coalescable;
    }

    /// <summary>The container this entry belongs to — a caller may only coalesce into its own.</summary>
    public PlotContainerViewModel Container => _vm;

    /// <summary>
    /// True only for an entry a REPEATED gesture created, and therefore the only kind a later step
    /// of that gesture may extend.
    /// </summary>
    /// <remarks>
    /// Without this, "extend the entry on top if it belongs to this plot" swallows whatever came
    /// before: a zoom immediately after a pan found the pan's entry on top, extended it, and one
    /// undo then jumped back past BOTH — losing the pan as a separate step. A pan ends at
    /// pointer-release, so its entry is closed the moment it is pushed.
    /// </remarks>
    public bool Coalescable { get; }

    /// <summary>Moves this entry's "after" state forward, keeping its original "before". Folds a
    /// run of wheel-zoom steps into ONE undo entry, so a single undo returns to where the run
    /// started rather than unwinding it a notch at a time.</summary>
    public void ExtendTo(PlotRect newWindow, PlotRect newSecondary)
    {
        _newWindow    = newWindow;
        _newSecondary = newSecondary;
    }

    public void Execute() => Apply(_newWindow, _newSecondary);
    public void Undo()    => Apply(_oldWindow, _oldSecondary);

    private void Apply(PlotRect window, PlotRect secondary)
    {
        var axes = _vm.PlotVM.Plot.Axes;
        axes.Window          = window;
        axes.WindowSecondary = secondary;

        // The drag-start snapshots are what the NEXT pan translates from, so they have to follow
        // the window or the first pan after an undo would jump back to where the window used to be.
        axes.WindowState          = axes.Window;
        axes.WindowSecondaryState = axes.WindowSecondary;

        _vm.RequestPlotRedraw();
    }
}

// ---- Tab add / remove -----------------------------------------------

/// <summary>
/// Records a New Tab action.
/// Execute() (Redo): appends the tab to the end and makes it active.
/// Undo(): removes the tab, activating the nearest remaining tab.
/// </summary>
internal sealed class AddTabCommand : IUndoableCommand
{
    private readonly TabViewModel           _tab;
    private readonly DisplayWindowViewModel _window;

    public AddTabCommand(TabViewModel tab, DisplayWindowViewModel window)
    {
        _tab    = tab;
        _window = window;
    }

    public void Execute() => _window.InternalAddTab(_tab, _window.Tabs.Count, makeActive: true);
    public void Undo()    => _window.InternalRemoveTab(_tab);
}

/// <summary>
/// Records a tab close/remove action.
/// Execute() (Redo): removes the tab, activating the nearest remaining tab.
/// Undo(): re-inserts the tab at its original index and restores active state.
/// </summary>
internal sealed class RemoveTabCommand : IUndoableCommand
{
    private readonly TabViewModel           _tab;
    private readonly DisplayWindowViewModel _window;
    private readonly int                    _index;      // index at time of removal
    private readonly bool                   _wasActive;

    public RemoveTabCommand(
        TabViewModel           tab,
        DisplayWindowViewModel window,
        int                    index,
        bool                   wasActive)
    {
        _tab       = tab;
        _window    = window;
        _index     = index;
        _wasActive = wasActive;
    }

    public void Execute() => _window.InternalRemoveTab(_tab);
    public void Undo()    => _window.InternalAddTab(_tab, _index, makeActive: _wasActive);
}

// ---- Paste -----------------------------------------------------------

/// <summary>
/// Tracks the set of plot containers added by a Paste operation.
/// Undo removes them; Redo adds them back.
/// </summary>
internal sealed class PasteCommand : IUndoableCommand
{
    private readonly IReadOnlyList<PlotContainerViewModel> _pasted;
    private readonly DataDisplayViewModel                  _display;

    public PasteCommand(
        IReadOnlyList<PlotContainerViewModel> pasted,
        DataDisplayViewModel                  display)
    {
        _pasted  = pasted;
        _display = display;
    }

    public void Execute()
    {
        foreach (var c in _pasted)
            _display.InternalAddContainer(c, selectIt: false);

        // Re-select all pasted containers.
        foreach (var c in _pasted)
            c.IsSelected = true;
        _display.RefreshSelection();
    }

    public void Undo()
    {
        foreach (var c in _pasted)
            _display.InternalRemoveContainer(c);
    }
}

// ---- Stacking ----------------------------------------------------------

/// <summary>A plot or control brought to the front: its stacking index before and after.</summary>
internal sealed class RestackCommand(Action<int> set, int before, int after) : IUndoableCommand
{
    public void Execute() => set(after);
    public void Undo()    => set(before);
}
