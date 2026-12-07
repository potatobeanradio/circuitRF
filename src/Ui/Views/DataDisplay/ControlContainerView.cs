// ================================================================
//  ControlContainerView.cs  —  a display control on the canvas
//  (brief-ddl-5 R-ddl5-2, R-ddl5-4, R-ddl5-6, R-ddl5-9)
//
//  Drawn by ControlRenderer — the code Copy, Export and `render` draw it
//  with — plus the window's chrome (selection, gripper, lock glyph).
//
//  THE FACE OPERATES, THE FRAME ARRANGES. A press on the track or thumb
//  sets the value and a drag slides it; a press on the label strip or
//  the border selects, and a drag past the threshold moves the control
//  (with the rest of the selection). Alt-drag moves it from anywhere. The
//  bottom-right gripper resizes. A LOCKED control is never moved or
//  resized: its frame drag slides the value instead, its gripper is not
//  shown, and Alt does nothing more than a plain press.
//
//  A RANGE slider's end labels are its start and stop: a double-click on
//  one opens an in-place text box over it (the unit kept, the number
//  selected), with the application's three-key contract — Return and
//  losing focus commit, Escape reverts. A bound slider's ends are its
//  axis's samples and are not edited here.
// ================================================================

using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CircuitRF.Ui.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.DataDisplay;
using CircuitRF.Ui.DataDisplay.ViewModels;
using Material.Icons;
using Material.Icons.Avalonia;
using SkiaSharp;

namespace CircuitRF.Ui.Views.DataDisplay;

public sealed class ControlContainerView : Panel
{
    // A Panel's own Render is sealed, so the control is drawn by a child that fills it; the end editor floats in a
    // canvas laid over it.
    private readonly Surface _surface;
    private readonly Canvas  _editorHost = new();

    private sealed class Surface(ControlContainerView owner) : Control
    {
        public override void Render(DrawingContext context) => owner.RenderSurface(context);

        // A new size is a new drawing: everything — the lock badge's corner included — is placed from the size. An
        // inspector edit that changes the frame (an orientation swap, a preset) asks for its redraw BEFORE layout has
        // given the surface that size, so without this the last drawing stayed, laid out for the old frame.
        protected override void OnSizeChanged(SizeChangedEventArgs e)
        {
            base.OnSizeChanged(e);
            InvalidateVisual();
        }
    }

    private void Redraw() => _surface.InvalidateVisual();

    private const double DragThreshold = 4.0;

    private enum Mode { None, Pending, Value, Move, Resize, Press }

    private Mode _gesture;
    private bool    _pendingAlt, _pendingCtrl;
    private Point   _pressRoot, _lastRoot;
    private bool    _gripHot;
    /// <summary>The pointer is over the face, or a value drag is under way: the thumb shows its halo.</summary>
    private bool    _thumbHot;
    /// <summary>A press on a locked control's gripper corner: it neither resizes nor operates.</summary>
    private bool    _inert;
    /// <summary>The last press was on the face: the arrow keys are this control's until focus leaves, selected or not —
    /// someone who has just slid the thumb expects the arrows to nudge it.</summary>
    private bool    _faceFocused;

    private ControlContainerViewModel? Vm => DataContext as ControlContainerViewModel;

    /// <summary>The value drag under way is a locked frame drag, relative to where it began.</summary>
    private bool _relative;

    public ControlContainerView()
    {
        Focusable = true;
        ClipToBounds = false;
        _surface = new Surface(this);
        Children.Add(_surface);
        Children.Add(_editorHost);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is { } vm)
        {
            vm.RedrawRequested += Redraw;
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is nameof(ControlContainerViewModel.IsSelected) or nameof(ControlContainerViewModel.IsLocked))
                    Redraw();
            };
        }
    }

    // ---- drawing ---------------------------------------------------------------------------------

    private void RenderSurface(DrawingContext context)
    {
        if (Vm is not { } vm) return;
        // Captured here, on the UI thread: the draw runs on the compositor thread.
        ControlMotion? motion = vm.Model is ButtonControl b ? Motion(b) : null;
        context.Custom(new DrawOperation(
            new Rect(_surface.Bounds.Size), vm.Model.Clone(), motion, vm.Display.Theme,
            vm.IsSelected, vm.Model.Locked, _gripHot || _gesture == Mode.Resize, _thumbHot || _gesture == Mode.Value,
            PlotAccentColor.GetTransparentAccent(RenderTheme.SelectionAlpha)));
    }

    // ---- a button's animation --------------------------------------------------------------------
    //
    // What is drawn follows the model rather than being told: whenever a button's On differs from where its last
    // animation was heading — a press, an undo, a link — a new one starts from where the drawing is now. A switch's
    // thumb slides and its colour fills; a lamp's light fades up or down. A held press sinks the lamp and stretches the
    // switch's thumb. Every frame of it is the window's alone: an export draws the button at rest.

    private const double SlideSeconds = 0.32, FadeSeconds = 0.2, PressSeconds = 0.14;

    private double _shownOn = double.NaN, _onFrom, _onTo, _press, _pressFrom, _pressTo;
    private long _onStart, _pressStart;
    private bool _frameQueued;

    private static double Seconds(long from, long to) => (to - from) / (double)System.Diagnostics.Stopwatch.Frequency;

    /// <summary>Eases out: quick at first, settling gently — a thumb thrown across and coming to rest.</summary>
    private static double EaseOut(double f) => 1 - Math.Pow(1 - f, 3);

    private ControlMotion Motion(ButtonControl b)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double target = b.On ? 1 : 0;
        if (double.IsNaN(_shownOn)) _shownOn = _onFrom = _onTo = target;
        if (target != _onTo)
        {
            _onFrom = _shownOn;
            _onTo = target;
            _onStart = now;
        }
        double f = _onFrom == _onTo ? 1 : Math.Clamp(Seconds(_onStart, now) / (b.IsSwitch ? SlideSeconds : FadeSeconds), 0, 1);
        _shownOn = _onFrom + (_onTo - _onFrom) * EaseOut(f);
        double pf = _pressFrom == _pressTo ? 1 : Math.Clamp(Seconds(_pressStart, now) / PressSeconds, 0, 1);
        _press = _pressFrom + (_pressTo - _pressFrom) * EaseOut(pf);
        if (f < 1 || pf < 1) QueueFrame();
        return new ControlMotion(_shownOn, _press);
    }

    /// <summary>A press on a button's face begins (true) or ends (false): the press animates in or out.</summary>
    private void SetPressed(bool pressed)
    {
        double to = pressed ? 1 : 0;
        if (to == _pressTo) return;
        _pressFrom = _press;
        _pressTo = to;
        _pressStart = System.Diagnostics.Stopwatch.GetTimestamp();
        Redraw();
    }

    private void QueueFrame()
    {
        if (_frameQueued) return;
        _frameQueued = true;
        if (TopLevel.GetTopLevel(this) is { } top)
            top.RequestAnimationFrame(_ => { _frameQueued = false; Redraw(); });
        else
            Avalonia.Threading.Dispatcher.UIThread.Post(() => { _frameQueued = false; Redraw(); },
                                                        Avalonia.Threading.DispatcherPriority.Background);
    }

    private sealed class DrawOperation(Rect bounds, DisplayControl control, ControlMotion? motion, RenderTheme theme,
                                       bool selected, bool locked, bool grip, bool thumb, SKColor selection) : ICustomDrawOperation
    {
        public bool Equals(ICustomDrawOperation? other) => false;
        // The chrome reaches past the frame — the lock badge is centred ON the corner, the selection outline's stroke
        // straddles the edge — and the compositor clips a custom draw to the bounds it reports, so it reports them
        // with that overhang. Hit testing stays on the frame itself.
        public Rect Bounds => bounds.Inflate(ControlRenderer.ChromeOverhang);
        public bool HitTest(Point p) => bounds.Contains(p);

        public void Render(ImmediateDrawingContext context)
        {
            var lease = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (lease is null) return;
            using var l = lease.Lease();
            float w = (float)bounds.Width, h = (float)bounds.Height;
            ControlRenderer.Draw(l.SkCanvas, control, theme, new SKRect(0, 0, w, h), motion);
            ControlRenderer.DrawChrome(l.SkCanvas, control, w, h, selected, locked, grip, thumb, selection);
        }

        public void Dispose() { }
    }

    // ---- hit regions -----------------------------------------------------------------------------

    private bool OnGrip(Point p) => ControlRenderer.OnGrip((float)Bounds.Width, (float)Bounds.Height, Sk(p));

    private bool OnFace(ControlContainerViewModel vm, Point p)
        => ControlRenderer.HitFace(vm.Model, (float)Bounds.Width, (float)Bounds.Height, new SKPoint((float)p.X, (float)p.Y));

    private static SKPoint Sk(Point p) => new((float)p.X, (float)p.Y);

    private Point RootPoint(PointerEventArgs e) => TopLevel.GetTopLevel(this) is { } root ? e.GetPosition(root) : e.GetPosition(this);

    // ---- pointer ---------------------------------------------------------------------------------

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Vm is not { } vm || FromEditor(e)) return;
        var point = e.GetCurrentPoint(this);
        var p = point.Position;

        // A double-click on a range slider's end label edits that end in place.
        if (point.Properties.IsLeftButtonPressed && e.ClickCount >= 2 && EndAt(vm, p) is { } end)
        {
            _gesture = Mode.None;
            OpenEndEditor(vm, end.IsStart, end.Label);
            e.Handled = true;
            return;
        }

        if (point.Properties.IsRightButtonPressed)
        {
            ShowMenu(vm);
            e.Handled = true;
            return;
        }
        if (!point.Properties.IsLeftButtonPressed) return;

        Focus();
        _faceFocused = false;
        bool alt  = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        _pressRoot = _lastRoot = RootPoint(e);

        _inert = vm.IsLocked && OnGrip(p);
        if (!vm.IsLocked && OnGrip(p))
        {
            _gesture = Mode.Resize;
            vm.BeginResize();
        }
        else if (!alt && OnFace(vm, p) && vm.Model is ButtonControl)
        {
            // A button's face: a toggle flips, a momentary one lights until the press ends (R-ddl6-2). A switch toggles
            // when the press is let go, over its face, as a switch does; while it is held its thumb stretches.
            _gesture = Mode.Press;
            _faceFocused = true;
            SetPressed(true);
            if (vm.Model is not ButtonControl { IsSwitch: true, Mode: ButtonMode.Toggle }) vm.PressButton();
        }
        else if (!alt && OnFace(vm, p))
        {
            // The face operates at once: a click on the track jumps the thumb there; a knob is turned by the drag.
            _gesture = Mode.Value;
            _faceFocused = true;
            vm.BeginValueDrag(Sk(p));
        }
        else
        {
            // The frame (or Alt anywhere): a click selects, a drag moves — or, locked, slides the value.
            _gesture = Mode.Pending;
            _pendingAlt = alt;
            _pendingCtrl = ctrl;
        }
        e.Pointer.Capture(this);
        e.Handled = true;   // not an empty-canvas press: no rubber band, no pan
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Vm is not { } vm || FromEditor(e)) return;
        var p = e.GetPosition(this);

        if (_gesture == Mode.None)
        {
            bool hot = !vm.IsLocked && OnGrip(p);
            bool thumb = !hot && !e.KeyModifiers.HasFlag(KeyModifiers.Alt) && OnFace(vm, p);
            if (hot != _gripHot || thumb != _thumbHot) { _gripHot = hot; _thumbHot = thumb; Redraw(); }
            Cursor = hot ? new Cursor(StandardCursorType.BottomRightCorner)
                   : EndAt(vm, p) is not null ? new Cursor(StandardCursorType.Ibeam)
                   : !e.KeyModifiers.HasFlag(KeyModifiers.Alt) && OnFace(vm, p) ? new Cursor(StandardCursorType.Hand)
                   // The frame keeps the canvas's cursor — the ordinary arrow, or the copy cursor while Alt duplicates: a
                   // four-way move cursor over every control read as crosshairs.
                   : null;
            return;
        }
        if (e.Pointer.Captured != this) return;

        var root = RootPoint(e);
        switch (_gesture)
        {
            case Mode.Value:
                // A knob turns with the drag — up or right turns it up — finely with Ctrl (R-ddl6-1).
                if (vm.Model is KnobControl) vm.TurnKnob(Sk(p), Fine(e.KeyModifiers));
                else if (_relative) vm.DragValueRelative(Sk(p));
                else                vm.DragValueTo(Sk(p));
                break;

            case Mode.Resize:
            {
                double zoom = vm.Display.ZoomLevel > 0 ? vm.Display.ZoomLevel : 1.0;
                vm.ResizeTo(Math.Max(1, p.X) / zoom, Math.Max(1, p.Y) / zoom);
                break;
            }

            case Mode.Pending:
            {
                double dx = root.X - _pressRoot.X, dy = root.Y - _pressRoot.Y;
                if (Math.Sqrt(dx * dx + dy * dy) < DragThreshold) return;
                // Alt only moves, and a locked control does not move; its gripper corner does nothing at all.
                if (vm.IsLocked && (_pendingAlt || _inert)) return;
                // A locked button or readout has no drag to give its frame: a press there is only a click.
                if (vm.IsLocked && vm.Model is ButtonControl or ReadoutControl) return;
                if (vm.IsLocked)
                {
                    // A locked control's frame drag operates the face instead (R-ddl5-9) — by the drag, from where the
                    // thumb is, so a slip never throws the value to wherever the pointer happens to be.
                    _gesture = Mode.Value;
                    _relative = true;
                    var from = e.GetPosition(this);
                    vm.BeginRelativeValueDrag(new SKPoint((float)(from.X - (root.X - _pressRoot.X)), (float)(from.Y - (root.Y - _pressRoot.Y))));
                    vm.DragValueRelative(Sk(p));
                    return;
                }
                _gesture = Mode.Move;
                vm.Display.BeginMoveFromControl(vm);
                _lastRoot = _pressRoot;
                MoveStep(e);
                HandDragToCanvas(e.Pointer);
                break;
            }

            case Mode.Move:
                MoveStep(e);
                break;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (FromEditor(e)) return;
        if (Vm is not { } vm || e.Pointer.Captured != this) { _gesture = Mode.None; return; }
        // The gesture is taken BEFORE capture is let go: releasing capture raises CaptureLost, which would otherwise
        // end it as a cut-short gesture and leave a click with nothing to do.
        var gesture = _gesture;
        _gesture = Mode.None;
        _relative = false;
        e.Pointer.Capture(null);
        e.Handled = true;

        switch (gesture)
        {
            case Mode.Value:  vm.EndValueDrag(); break;
            case Mode.Press:
                SetPressed(false);
                if (vm.Model is ButtonControl { IsSwitch: true, Mode: ButtonMode.Toggle } && OnFace(vm, e.GetPosition(this)))
                    vm.PressButton();
                vm.ReleaseButton();
                break;
            case Mode.Resize: vm.EndResize(); break;
            case Mode.Move:   vm.Display.EndMoveOperation(); break;
            case Mode.Pending:
                // A click on the frame selects; Ctrl/Cmd toggles it in the selection.
                if (_pendingCtrl) vm.RequestToggleSelect();
                else              vm.RequestSelectOnly();
                break;
        }
        Redraw();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        _faceFocused = false;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if ((_gripHot && _gesture != Mode.Resize) || (_thumbHot && _gesture != Mode.Value)) { _gripHot = false; _thumbHot = false; Redraw(); }
    }

    /// <summary>True while a move is being handed to the canvas's drag surface: the capture lost then is the hand-over.</summary>
    private bool _handingOff;

    /// <summary>A move under way is held by the canvas's drag surface (PlotCanvasView.DragSurface.cs), so the canvas's
    /// cursor — the copy cursor while Alt duplicates — shows during it. This view goes on doing the work.</summary>
    private void HandDragToCanvas(IPointer pointer)
    {
        if (PlotCanvasView.Of(this) is not { } canvas) return;
        _handingOff = true;
        try
        {
            canvas.HoldPointer(pointer, MoveStep,
                released: _ => EndHeldMove(),
                lost: EndHeldMove);
        }
        finally { _handingOff = false; }
    }

    private void EndHeldMove()
    {
        if (_gesture != Mode.Move) return;
        _gesture = Mode.None;
        Vm?.Display.EndMoveOperation();
        Redraw();
    }

    /// <summary>Shift keeps to one axis; Alt leaves the selection where it is and drops a copy (as the schematic does).</summary>
    private void MoveStep(PointerEventArgs e)
    {
        if (_gesture != Mode.Move || Vm is not { } vm) return;
        var root = RootPoint(e);
        double zoom = vm.Display.ZoomLevel > 0 ? vm.Display.ZoomLevel : 1.0;
        vm.Display.MoveSelected((root.X - _lastRoot.X) / zoom, (root.Y - _lastRoot.Y) / zoom, null, e.KeyModifiers);
        _lastRoot = root;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_handingOff) return;
        // A gesture cut short still ends as one step, never half of one.
        if (Vm is { } vm)
            switch (_gesture)
            {
                case Mode.Value:  vm.EndValueDrag(); break;
                case Mode.Press:  SetPressed(false); vm.ReleaseButton(); break;
                case Mode.Resize: vm.EndResize(); break;
                case Mode.Move:   vm.Display.EndMoveOperation(); break;
            }
        _gesture = Mode.None;
    }

    /// <summary>Ctrl — or Cmd, as the application reads it on a Mac — turns a knob at a tenth of its rate.</summary>
    private static bool Fine(KeyModifiers m) => m.HasFlag(KeyModifiers.Control) || m.HasFlag(KeyModifiers.Meta);

    /// <summary>The wheel over a knob's dial steps it one stop a notch (R-ddl6-1); elsewhere it is the canvas's.</summary>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Vm is not { Model: KnobControl } vm || e.Delta.Y == 0 || !OnFace(vm, e.GetPosition(this))) return;
        vm.Step(e.Delta.Y > 0 ? +1 : -1);
        e.Handled = true;
    }

    // ---- keys ------------------------------------------------------------------------------------

    /// <summary>A selected control steps its value with the arrow keys, as a selected marker does.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _endEditor is not null || Vm is not { } vm || !(vm.IsSelected || _faceFocused)
            || e.KeyModifiers != KeyModifiers.None) return;
        int dir = e.Key switch { Key.Right or Key.Up => +1, Key.Left or Key.Down => -1, _ => 0 };
        if (dir == 0) return;
        vm.Step(dir);
        e.Handled = true;   // at an end too: the arrow is the control's, not the canvas's
    }

    // ---- editing a range's ends in place ---------------------------------------------------------

    private SchematicInlineEditBox? _endEditor;

    /// <summary>True for an event that started in the open end editor — it is the text box's, not the slider's.</summary>
    private bool FromEditor(RoutedEventArgs e)
        => _endEditor is { } box && e.Source is Visual v && (ReferenceEquals(v, box) || box.IsVisualAncestorOf(v));

    /// <summary>The end label under <paramref name="p"/> on a range slider (with a little slack), or null.</summary>
    private (bool IsStart, ControlRenderer.EndLabel Label)? EndAt(ControlContainerViewModel vm, Point p)
    {
        if (vm.Model is not SliderControl { Domain: SliderDomain.Range } s) return null;
        if (ControlRenderer.EndLabels(s, (float)Bounds.Width, (float)Bounds.Height) is not { } ends) return null;
        var at = Sk(p);
        if (Inflate(ends.Lo.Rect).Contains(at)) return (true, ends.Lo);
        if (Inflate(ends.Hi.Rect).Contains(at)) return (false, ends.Hi);
        return null;

        static SKRect Inflate(SKRect r) { r.Inflate(4, 3); return r; }
    }

    private void OpenEndEditor(ControlContainerViewModel vm, bool isStart, ControlRenderer.EndLabel label)
    {
        CloseEndEditor();
        var s = (SliderControl)vm.Model;
        // The end in the slider's own unit, as it is written in the inspector: "1000 MHz", not the label's "1 GHz".
        double end = isStart ? s.Start : s.Stop;
        string text = s.Unit.Length > 0
            ? $"{end.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)} {s.Unit}"
            : end.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);

        // The application's inline editor (the schematic's): the label's own face and size, its text set on the label's
        // Skia baseline — so the text in the box opens exactly where the label was drawn.
        var box = new SchematicInlineEditBox { Name = "SliderEndEditor" };
        box.Open(text, label.Rect.Left, label.Baseline, label.FontSize);
        // The stop of a horizontal slider is drawn flush to the track's right end, so its editor is right-aligned on that
        // edge: the text stays where it was and grows leftward, into the slider, as it is typed.
        if (!isStart && s.Orientation == ControlOrientation.Horizontal)
        {
            box.TextAlignment = TextAlignment.Right;
            box.Margin = new Thickness(label.Rect.Right + SchematicInlineEditBox.RightInset - box.Width, box.Margin.Top, 0, 0);
        }
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter) { CommitEndEditor(vm, isStart); e.Handled = true; }
            else if (e.Key == Key.Escape) { CloseEndEditor(); Focus(); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
        box.LostFocus += (_, _) => { if (ReferenceEquals(_endEditor, box)) CommitEndEditor(vm, isStart); };

        _endEditor = box;
        _editorHost.Children.Add(box);
        box.Focus();
        box.SelectValueOnly();
        CircuitRF.Ui.DataDisplay.Gesture.Note("control.editEnd", $"{s.Name} {(isStart ? "start" : "stop")}");
    }

    /// <summary>Takes the typed end as one undo step; anything that does not read as a number in the slider's unit, or
    /// would leave the range with no width, is dropped and the end stays as it was.</summary>
    private void CommitEndEditor(ControlContainerViewModel vm, bool isStart)
    {
        if (_endEditor is not { } box) return;
        string? typed = box.Text;
        CloseEndEditor();
        Focus();
        var s = (SliderControl)vm.Model;
        if (ControlLinkSource.ParseRangeEnd(s, typed, out _) is not { } v || !double.IsFinite(v)) return;
        double other = isStart ? s.Stop : s.Start;
        if (v == other || (s.Log && v <= 0)) return;
        vm.Edit(m =>
        {
            var sl = (SliderControl)m;
            // The value stays where it was in absolute terms; it snaps to the nearest of the new stops when read.
            if (isStart) sl.Start = v; else sl.Stop = v;
            sl.Value = sl.Stops[SliderControl.NearestStop(sl.Stops, sl.Value)];
        }, isStart ? "start" : "stop");
    }

    private void CloseEndEditor()
    {
        if (_endEditor is not { } box) return;
        _endEditor = null;
        _editorHost.Children.Remove(box);
    }

    // ---- the context menu ------------------------------------------------------------------------

    private void ShowMenu(ControlContainerViewModel vm)
    {
        bool locked = vm.Display.AllLocked(vm);
        var lockItem = new MenuItem
        {
            Header = "Lock Position",
            Icon = new MaterialIcon { Kind = locked ? MaterialIconKind.CheckboxOutline : MaterialIconKind.CheckboxBlankOutline },
        };
        lockItem.Click += (_, _) => vm.Display.ToggleLock(vm);

        // Properties…: the Properties panel, which edits the selection — brought forward, or floated when it was closed.
        var properties = new MenuItem { Header = "Properties…", Icon = new MaterialIcon { Kind = MaterialIconKind.Settings } };
        properties.Click += (_, _) =>
        {
            if (!vm.IsSelected || vm.Display.SelectedControl != vm) vm.RequestSelectOnly();
            DataDisplayViewModel.RequestPropertiesPanel();
        };

        var delete = new MenuItem { Header = "Delete", Icon = new MaterialIcon { Kind = MaterialIconKind.DeleteOutline } };
        delete.Click += (_, _) =>
        {
            if (!vm.IsSelected) vm.RequestSelectOnly();
            vm.Display.DeleteSelected();
        };

        // Built fresh each time, so its tick reads the selection as it is now; set as this control's own menu, where
        // anything looking for the open menu finds it.
        var menu = new ContextMenu { Items = { properties, new Separator(), lockItem, new Separator(), delete } };
        ContextMenu = menu;
        menu.Open(this);
    }
}
