// ================================================================
//  PlotCanvasView.DragSurface.cs  —  one control holds the pointer during a drag
//
//  While a pointer is captured, Avalonia sends the platform the cursor of the element under the
//  pointer only when that element IS the captured one; otherwise it sends none and the system arrow
//  shows. A plot, a control or an annotation dragged on this canvas holds the pointer while its
//  children, other plots or the empty canvas lie under it, so no cursor set anywhere reached the
//  screen during a drag — the Alt duplicate's copy cursor included. The schematic never meets this:
//  its canvas is one control, both under the pointer and holding it.
//
//  So a drag under way is handed to this surface: transparent, over the whole canvas, hit-testable
//  only while it holds a drag. It is then both, and the canvas's cursor shows on it. The view that
//  began the drag keeps doing the work through the callbacks it hands over.
// ================================================================

using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace CircuitRF.Ui.Views.DataDisplay;

public partial class PlotCanvasView
{
    private Border? _dragSurface;
    private Action<PointerEventArgs>? _heldMoved;
    private Action<PointerReleasedEventArgs>? _heldReleased;
    private Action? _heldLost;

    /// <summary>Added last, so it is above the plots, the boxes, the controls and the annotation layer.</summary>
    private void InitializeDragSurface()
    {
        if (_contentGrid is not { } grid) return;
        _dragSurface = new Border { Background = Brushes.Transparent, IsHitTestVisible = false };
        grid.Children.Add(_dragSurface);
        _dragSurface.PointerMoved += (_, e) =>
        {
            if (_heldMoved is not { } moved) return;
            moved(e);
            e.Handled = true;
        };
        _dragSurface.PointerReleased += (_, e) =>
        {
            if (_heldReleased is not { } released) return;
            EndHold();                // first, so letting go of the capture below is not a lost drag
            e.Pointer.Capture(null);
            released(e);
            e.Handled = true;
        };
        _dragSurface.PointerCaptureLost += (_, e) =>
        {
            if (_heldLost is { } lost) { EndHold(); lost(); }
            else if (ReferenceEquals(e.Pointer, _linePointer)) { CancelAnnotationDraft(); Display?.EndCanvasGesture(); }
            else EndHold();
        };
    }

    /// <summary>
    /// Takes over the pointer of a drag under way. <paramref name="moved"/> gets every move, <paramref name="released"/>
    /// the release (the capture already let go), <paramref name="lost"/> a capture taken away instead. The caller will
    /// see its own capture lost as this happens, and must not end its drag on that.
    /// </summary>
    internal bool HoldPointer(IPointer pointer, Action<PointerEventArgs> moved, Action<PointerReleasedEventArgs> released,
        Action lost)
    {
        if (_dragSurface is null) return false;
        _heldMoved = moved;
        _heldReleased = released;
        _heldLost = lost;
        _dragSurface.IsHitTestVisible = true;
        pointer.Capture(_dragSurface);
        UpdateCanvasCursor(reassert: true);
        return true;
    }

    /// <summary>An annotation drag: the surface holds the pointer, and the content grid's own handlers do the work, as
    /// the surface's events bubble to it.</summary>
    private void HoldAnnotationPointer(IPointer pointer)
    {
        if (_dragSurface is null) { pointer.Capture(_contentGrid); return; }
        _dragSurface.IsHitTestVisible = true;
        pointer.Capture(_dragSurface);
    }

    private bool HoldsPointer(IPointer pointer)
        => pointer.Captured is { } c && (ReferenceEquals(c, _dragSurface) || ReferenceEquals(c, _contentGrid));

    private void EndHold()
    {
        _heldMoved = null;
        _heldReleased = null;
        _heldLost = null;
        if (_dragSurface is not null) _dragSurface.IsHitTestVisible = false;
    }

    internal static PlotCanvasView? Of(Avalonia.Visual visual)
        => Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<PlotCanvasView>(visual);
}
