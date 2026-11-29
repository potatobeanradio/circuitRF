using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace CircuitRF.Ui.Controls;

/// <summary>
/// A panel whose commit rebuilds its rows (a snapshot editor's undo entry re-reads the whole document; a reload rebuilds a
/// list) replaces the text box being typed in by a new one. The keys went on into the old, detached box, so what was typed
/// vanished and its Enter wrote nothing. A field left for the next row's field had the same end: its lost-focus commit
/// rebuilt the rows inside the click, before the click had placed its caret; and Tab to the next field lost focus outright.
///
/// <para>Attached once per host view. When the focused box leaves the visual tree while it has focus, the control in the
/// same place in the rebuilt panel takes focus, with what was typed in the old box and not yet committed, and the caret where
/// it was (at the end when the rebuild came before the click could place it). "The same place" is the same path of child
/// indices down the visual tree from the host, to a control of the same type and tag: a rebuild from the same templates
/// gives the same path, and a button elsewhere turning enabled (Undo, after the commit) does not move it.</para>
///
/// <para>A click into a box is tracked at its press, before focus moves: the field being left commits as focus moves, and its
/// rebuild detaches the clicked box before that box hears GotFocus. Tab is the same case by keyboard: where it goes is worked
/// out before focus moves, and given again in the rebuilt panel when the rebuild took it away.</para>
///
/// <para>Typing counts as committed once Enter is pressed in the box, so a box whose own Enter rebuilt the panel gets the
/// document's spelling back, not the text it was typed as.</para>
/// </summary>
public static class KeepTypingAcrossRebuild
{
    /// <param name="tabOnly">Only the Tab half: a host that restores its own replaced boxes (the 3D Properties panel).</param>
    public static void Attach(Control host, bool tabOnly = false)
    {
        host.SetValue(IsHostProperty, true);
        _ = new Tracker(host, tabOnly);
    }

    // A host inside another (a PCell's parameter list inside the layout Inspector) keeps its own boxes; the outer one leaves them.
    private static readonly AttachedProperty<bool> IsHostProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsHost", typeof(KeepTypingAcrossRebuild));

    private static bool IsMine(Control host, Visual v)
        => v.GetVisualAncestors().OfType<Control>().FirstOrDefault(c => c.GetValue(IsHostProperty)) == host;

    /// <summary>Where a control sits under the host: its index among its parent's visual children, at each level.</summary>
    private sealed record Place(int[] Path, Type Type, object? Tag);

    private sealed class Tracker
    {
        private readonly Control _host;
        private TextBox? _box;
        private Place? _place;
        private string? _focusText;
        private int _caret, _selectionStart, _selectionEnd;
        private bool _caretMoved;

        public Tracker(Control host, bool tabOnly)
        {
            _host = host;
            host.AddHandler(InputElement.KeyDownEvent, OnTab, RoutingStrategies.Tunnel, handledEventsToo: true);
            if (tabOnly) return;
            host.AddHandler(InputElement.GotFocusEvent, (_, e) => { if (e.Source is TextBox tb && tb != _box && IsMine(_host, tb)) Track(tb); },
                            RoutingStrategies.Bubble, handledEventsToo: true);
            host.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
            {
                if ((e.Source as Visual)?.FindAncestorOfType<TextBox>(includeSelf: true) is { } tb && tb != _box && IsMine(_host, tb)) Track(tb);
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
            // before the box's own Enter handler commits: from here on what it holds is the document's
            host.AddHandler(InputElement.KeyDownEvent, (_, e) => { if (e.Key is Key.Enter or Key.Return && e.Source == _box) _focusText = _box!.Text; },
                            RoutingStrategies.Tunnel, handledEventsToo: true);
        }

        private IFocusManager? FocusManager() => TopLevel.GetTopLevel(_host)?.FocusManager;

        private Place? PlaceOf(Control c)
        {
            var path = new List<int>();
            Visual cur = c;
            while (cur != _host)
            {
                if (cur.GetVisualParent() is not { } parent) return null;
                path.Add(parent.GetVisualChildren().ToList().IndexOf(cur));
                cur = parent;
            }
            path.Reverse();
            return new Place([.. path], c.GetType(), c.Tag);
        }

        private T? At<T>(Place place) where T : Control
        {
            Visual cur = _host;
            foreach (int i in place.Path)
            {
                var children = cur.GetVisualChildren().ToList();
                if (i < 0 || i >= children.Count) return null;
                cur = children[i];
            }
            return cur is T c && c.GetType() == place.Type && Equals(c.Tag, place.Tag) && c.IsEffectivelyVisible && c.IsEffectivelyEnabled ? c : null;
        }

        /// <summary>Focus was lost to the rebuild: nothing live has it (a detached control, or nothing, or the host itself).</summary>
        private bool FocusLost()
            => FocusManager()?.GetFocusedElement() is not Visual now || !now.IsAttachedToVisualTree() || now == _host;

        private void Track(TextBox box)
        {
            Untrack();
            _box = box;
            _place = PlaceOf(box);
            _focusText = box.Text;
            (_caret, _selectionStart, _selectionEnd, _caretMoved) = (box.CaretIndex, box.SelectionStart, box.SelectionEnd, false);
            box.PropertyChanged += OnBoxProperty;
            box.DetachedFromVisualTree += OnDetached;
        }

        private void Untrack()
        {
            if (_box is null) return;
            _box.PropertyChanged -= OnBoxProperty;
            _box.DetachedFromVisualTree -= OnDetached;
            _box = null;
        }

        private void OnBoxProperty(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            // a detached box's caret reads 0: only what it did while in the panel is kept
            if (_box is not { } box || !box.IsAttachedToVisualTree()) return;
            if (e.Property == TextBox.CaretIndexProperty || e.Property == TextBox.SelectionStartProperty || e.Property == TextBox.SelectionEndProperty)
            {
                (_caret, _selectionStart, _selectionEnd) = (box.CaretIndex, box.SelectionStart, box.SelectionEnd);
                _caretMoved = true;
            }
        }

        private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
        {
            if (_box is not { } old || _place is not { } place) return;
            // only a box that still had focus: one left for a tree row or the canvas, then rebuilt, is none of this
            if (FocusManager()?.GetFocusedElement() is Visual elsewhere && elsewhere != old && elsewhere.IsAttachedToVisualTree()) { Untrack(); return; }
            string? typed = old.Text != _focusText ? old.Text : null;
            var (caret, start, end, moved) = (_caret, _selectionStart, _selectionEnd, _caretMoved);
            Untrack();
            Dispatcher.UIThread.Post(() =>
            {
                if (!FocusLost() || At<TextBox>(place) is not { IsReadOnly: false } box) return;
                box.Focus();
                if (typed is not null) box.Text = typed;
                int length = box.Text?.Length ?? 0;
                if (!moved && typed is null) { box.CaretIndex = length; return; }
                box.CaretIndex = Math.Min(caret, length);
                if (start != end) { box.SelectionStart = Math.Min(start, length); box.SelectionEnd = Math.Min(end, length); }
            }, DispatcherPriority.Loaded);
        }

        /// <summary>The host's own controls Tab can land on, in visual order.</summary>
        private List<Control> Stops() => [.. _host.GetVisualDescendants().OfType<Control>()
            .Where(c => c.Focusable && c.IsEffectivelyVisible && c.IsEffectivelyEnabled && KeyboardNavigation.GetIsTabStop(c) && IsMine(_host, c))];

        private void OnTab(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Tab || e.Handled || FocusManager()?.GetFocusedElement() is not Control from || !_host.IsVisualAncestorOf(from) || !IsMine(_host, from))
                return;
            // these panels set no TabIndex, so Tab goes to the next stop in visual order (Shift+Tab the one before)
            var stops = Stops();
            int at = stops.IndexOf(from), to = at + (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            if (at < 0 || to < 0 || to >= stops.Count || PlaceOf(stops[to]) is not { } place) return;
            if (from == _box) Untrack();      // the field Tab leaves commits on its way out: nothing of it to carry
            Dispatcher.UIThread.Post(() =>
            {
                if (FocusLost() && At<Control>(place) is { } target) target.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
        }
    }
}
