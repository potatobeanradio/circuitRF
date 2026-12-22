using System.Collections.Generic;
using System.Linq;
using Dock.Model.Controls;
using Dock.Model.Core;

namespace CircuitRF.Ui.ViewModels.Dock;

/// <summary>
/// Closing the document being worked in focuses the document that had focus before it — not the tab beside it, which is
/// where Dock's own removal leaves the strip. Edit Technology… from a layout opens the <c>.ctech</c>; closing the
/// <c>.ctech</c> returns to that layout, wherever its tab sits. The order is this session's only and is never written to
/// the <c>.cws</c>.
/// </summary>
public partial class CircuitRfDockFactory
{
    /// <summary>Documents, most recently focused first. A tool is never one, though Dock.Model.Mvvm's Tool declares
    /// IDocument.</summary>
    private readonly List<IDockable> _documentHistory = [];

    /// <summary>Set between a document's Closing and Closed: Dock's removal activates a neighbour, which is not a
    /// document the user went to.</summary>
    private int _closingDepth;

    private readonly Stack<(IDockable Closing, bool WasCurrent, object? Root)> _closing = new();

    internal IReadOnlyList<IDockable> DocumentHistory => _documentHistory;

    public override void OnFocusedDockableChanged(IDockable? dockable)
    {
        if (_closingDepth == 0 && IsTrackedDocument(dockable))
        {
            _documentHistory.Remove(dockable!);
            _documentHistory.Insert(0, dockable!);
        }
        base.OnFocusedDockableChanged(dockable);
    }

    public override bool OnDockableClosing(IDockable? dockable)
    {
        bool proceed = base.OnDockableClosing(dockable);
        if (proceed && IsTrackedDocument(dockable))
        {
            _documentHistory.RemoveAll(d => !ReferenceEquals(d, dockable) && !IsStillOpen(d));
            bool current = _documentHistory.Count > 0 && ReferenceEquals(_documentHistory[0], dockable);
            _closing.Push((dockable!, current, TopOf(dockable!)));
            _closingDepth++;
        }
        return proceed;
    }

    public override void OnDockableClosed(IDockable? dockable)
    {
        if (dockable is null || _closing.Count == 0 || !ReferenceEquals(_closing.Peek().Closing, dockable))
        {
            base.OnDockableClosed(dockable);
            return;
        }

        var (_, wasCurrent, root) = _closing.Pop();
        _closingDepth--;
        _documentHistory.Remove(dockable);
        base.OnDockableClosed(dockable);

        // Only the document being worked in hands focus back; closing a background tab leaves focus where it is. The
        // previous document must still be open and in the same window: closing a tab never raises another window.
        if (!wasCurrent || _closingDepth > 0) return;
        var previous = _documentHistory.FirstOrDefault(d => IsStillOpen(d) && ReferenceEquals(TopOf(d), root));
        if (previous?.Owner is not IDock pane) return;
        SetActiveDockable(previous);
        SetFocusedDockable(pane, previous);
    }

    private static bool IsTrackedDocument(IDockable? dockable) => dockable is IDocument and not ITool and not IDock;

    /// <summary>The top of the owner chain: the root dock of the window a dockable sits in.</summary>
    private static object? TopOf(IDockable dockable)
    {
        IDockable d = dockable;
        while (d.Owner is { } owner) d = owner;
        return d;
    }
}
