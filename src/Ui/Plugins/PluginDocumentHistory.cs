using System;
using System.Collections.Generic;
using CircuitRF.Design.Plugins;

namespace CircuitRF.Ui.Plugins;

/// <summary>
/// A plugin document's undo, redo and dirty mark (X1, DOH-3). It listens to the panel's controller and keeps whole
/// snapshots — every parameter's text and the plugin's state — so an undo puts back exactly what was shown, tables and
/// state included, with no per-kind code.
///
/// <list type="bullet">
/// <item>A change by the user is a step. Changes to one parameter within <see cref="Coalesce"/> of each other are one
/// step, so a slider drag or a typed word undoes at once.</item>
/// <item>What a reply changes — values it <c>set</c>, a new <c>state</c> — joins the step that asked for it. A reply to
/// a button starts a step of its own (<see cref="MarkBoundary"/>).</item>
/// <item>A reply that changes a document nobody has edited since it was opened or saved leaves it clean: a plugin filling
/// in its state on open is not an edit.</item>
/// </list>
/// UI-free, so the round trip is tested without a window; it runs on the UI thread, where the controller raises.
/// </summary>
public sealed class PluginDocumentHistory : IDisposable
{
    private readonly PluginPanelController _controller;
    private readonly List<PluginDocumentSnapshot> _undo = [];
    private readonly List<PluginDocumentSnapshot> _redo = [];
    private PluginDocumentSnapshot _current;
    private PluginDocumentSnapshot _saved;
    private string? _lastParam;
    private DateTime _lastAt;
    private bool _boundary;
    private bool _restoring;

    public PluginDocumentHistory(PluginPanelController controller, Func<DateTime>? clock = null)
    {
        _controller = controller;
        Clock = clock ?? (() => DateTime.UtcNow);
        _current = _saved = controller.Snapshot();
        controller.ValuesChanged += OnChanged;
    }

    /// <summary>How close together two changes of one parameter must be to make one step.</summary>
    public TimeSpan Coalesce { get; init; } = TimeSpan.FromSeconds(1);
    public Func<DateTime> Clock { get; }

    /// <summary>Raised after anything here changed: a step, an undo, a save.</summary>
    public event Action? Changed;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    /// <summary>The document differs from what was last opened or saved.</summary>
    public bool IsDirty => !_current.SameAs(_saved);
    /// <summary>The document as it now stands.</summary>
    public PluginDocumentSnapshot Current => _current;

    /// <summary>The next change starts a step of its own — a button's reply.</summary>
    public void MarkBoundary() => _boundary = true;

    private void OnChanged(string? name)
    {
        if (_restoring) return;
        var now = _controller.Snapshot();
        if (now.SameAs(_current)) return;
        if (name is null && !_boundary)
        {
            // A reply's own change belongs to the step that asked for it.
            bool clean = _current.SameAs(_saved);
            _current = now;
            if (clean && _undo.Count == 0) _saved = now;
        }
        else
        {
            bool join = name is not null && !_boundary && name == _lastParam && Clock() - _lastAt < Coalesce;
            if (!join)
            {
                _undo.Add(_current);
                _redo.Clear();
            }
            _current = now;
            _boundary = false;
        }
        if (name is not null) { _lastParam = name; _lastAt = Clock(); }
        Changed?.Invoke();
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        _redo.Add(_current);
        Put(Pop(_undo));
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Add(_current);
        Put(Pop(_redo));
    }

    /// <summary>The document was written: what is shown now is clean.</summary>
    public void MarkSaved()
    {
        _current = _saved = _controller.Snapshot();
        Changed?.Invoke();
    }

    /// <summary>A document was opened (or a new one made) in this panel: its content is shown, clean, with no history.</summary>
    public void Load(PluginDocumentSnapshot snapshot)
    {
        _undo.Clear();
        _redo.Clear();
        Put(snapshot);
        _current = _saved = _controller.Snapshot();
        Changed?.Invoke();
    }

    private void Put(PluginDocumentSnapshot snapshot)
    {
        _restoring = true;
        try { _controller.Restore(snapshot); }
        finally { _restoring = false; }
        _current = _controller.Snapshot();
        _lastParam = null;
        _boundary = false;
        Changed?.Invoke();
    }

    private static PluginDocumentSnapshot Pop(List<PluginDocumentSnapshot> list)
    {
        var s = list[^1];
        list.RemoveAt(list.Count - 1);
        return s;
    }

    public void Dispose() => _controller.ValuesChanged -= OnChanged;
}
