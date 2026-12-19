using System;

namespace CircuitRF.Ui.Layout;

/// <summary>
/// Edit ▸ Select Locked Items, and the layout toolbar's padlock: whether a click, a drag box or Select All can pick up a
/// locked shape, placement or wire. Off, the locked artwork is out of the way while the rest is edited — the wires
/// around fixed pads, say. One value for the session, so every open layout and the menu agree; not saved, so a new
/// session never starts with things on the canvas that cannot be selected.
/// </summary>
public static class LockedSelection
{
    private static bool _selectable = true;

    public static bool Selectable
    {
        get => _selectable;
        set
        {
            if (_selectable == value) return;
            _selectable = value;
            Changed?.Invoke();
        }
    }

    /// <summary>Process-wide: subscribe on attach and drop on detach, or the handler holds its view.</summary>
    public static event Action? Changed;
}
