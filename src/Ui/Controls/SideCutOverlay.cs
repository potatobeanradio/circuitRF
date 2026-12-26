using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;
using CircuitRF.Design.Layout.SideView;
using CircuitRF.Ui.Layout;

namespace CircuitRF.Ui.Controls;

/// <summary>
/// The side view's cut on the layout: a dashed line, an arrow at each end the way the view looks, and a grip to drag it by. It is there only
/// while the side view is open, and takes the pointer only on its grips, so what lies under the line is still picked.
/// </summary>
public sealed class SideCutOverlay : Control, ICustomHitTest
{
    private static readonly SolidColorBrush Ink = new(Color.Parse("#D0337A"));
    private static readonly Pen Dashes = new(Ink, 1.6, new DashStyle([7, 4], 0)), Line = new(Ink, 1.6);
    private const double Edge = 14, Reach = 9;

    private enum Grip { None, Middle, Start, End, New }

    private Grip _held;
    private Point _pressed;
    private long[]? _line;

    public LayoutCanvas? Plan { get; set; }

    private LayoutEditorViewModel? Vm => Plan?.ViewModel;

    // Its ends on the screen: right across for a cut along x or y.
    private (Point A, Point B, bool Drawn)? Ends()
    {
        if (Plan is not { } plan || Vm is not { ShowSideView: true, SideShowsTrace: false, SideCutNow: { } cut } vm) return null;
        double dbu = vm.Model.DbuPerMicron * 1e6;
        var a = plan.WorldToScreen(cut.From.X * dbu, cut.From.Y * dbu);
        var b = plan.WorldToScreen(cut.To.X * dbu, cut.To.Y * dbu);
        if (vm.Model.SideCut?.Line is not null) return (new(a.X, a.Y), new(b.X, b.Y), true);
        return cut.IsHorizontal ? (new(Edge, a.Y), new(Bounds.Width - Edge, a.Y), false) : (new(a.X, Bounds.Height - Edge), new(a.X, Edge), false);
    }

    // A trace's cut, as wide as its picture opens and at the trace's own angle. It is only shown: the review put it there.
    private (Point A, Point B)? TraceEnds()
    {
        if (Plan is not { } plan || Vm is not { ShowSideView: true, SideShowsTrace: true, TraceCut: { Place: { } at, Section: { } section } }) return null;
        var (cx, cy) = plan.WorldToScreen(at.X, at.Y);
        var window = section.Drawing.Window!.Value;
        double dbu = Vm.Model.DbuPerMicron * 1e6 * plan.CurrentZoom;
        double left = Math.Max(-window.XMin * dbu, 24), right = Math.Max(window.XMax * dbu, 24);
        return (new(cx - left * at.Ux, cy + left * at.Uy), new(cx + right * at.Ux, cy - right * at.Uy));
    }

    private static Point Middle(Point a, Point b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    private Grip At(Point p)
    {
        if (Ends() is not { } e) return Grip.None;
        bool Near(Point q) => Math.Abs(p.X - q.X) <= Reach && Math.Abs(p.Y - q.Y) <= Reach;
        if (e.Drawn && Near(e.A)) return Grip.Start;
        if (e.Drawn && Near(e.B)) return Grip.End;
        return Near(Middle(e.A, e.B)) || !e.Drawn && (Near(e.A) || Near(e.B)) ? Grip.Middle : Grip.None;
    }

    public bool HitTest(Point point) => Vm is { ShowSideView: true, SideShowsTrace: false } vm
        && (vm.SideCutArmed || _held != Grip.None || Plan?.ZoomBoxArmed != true && At(point) != Grip.None);

    public override void Render(DrawingContext g)
    {
        if (TraceEnds() is { } cut) { Draw(g, cut.A, cut.B, []); return; }
        if (Vm?.SideCutArmed == true && _held != Grip.New || Ends() is not { } e) return;
        Draw(g, e.A, e.B, e.Drawn ? [e.A, Middle(e.A, e.B), e.B] : [Middle(e.A, e.B)]);
    }

    private static void Draw(DrawingContext g, Point a, Point b, IEnumerable<Point> grips)
    {
        double l = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
        if (l < 1) return;
        // To the left of the line on the layout is where the view looks; the screen's y runs down.
        var along = new Vector((b.X - a.X) / l, (b.Y - a.Y) / l);
        var look = new Vector(along.Y, -along.X);
        g.DrawLine(Dashes, a, b);
        foreach (var p in new[] { a, b })
        {
            g.DrawLine(Line, p, p + look * 12);
            g.DrawGeometry(Ink, null, new PolylineGeometry([p + look * 11 - along * 4, p + look * 11 + along * 4, p + look * 18], true));
        }
        foreach (var p in grips) g.DrawRectangle(Brushes.White, Line, new Rect(p.X - 4, p.Y - 4, 8, 8));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Vm is not { } vm || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _pressed = e.GetPosition(this);
        _held = vm.SideCutArmed ? Grip.New : At(_pressed);
        if (_held == Grip.None) return;
        _line = vm.Model.SideCut?.Line;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Vm is not { } vm) return;
        var p = e.GetPosition(this);
        if (_held == Grip.None)
        {
            Cursor = new Cursor(vm.SideCutArmed ? StandardCursorType.Cross : vm.IsSideCutAlongX ? StandardCursorType.SizeNorthSouth
                              : vm.IsSideCutAlongY ? StandardCursorType.SizeWestEast : StandardCursorType.SizeAll);
            return;
        }
        Move(vm, p, done: false);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_held == Grip.None || Vm is not { } vm) return;
        var p = e.GetPosition(this);
        // A press that went nowhere draws no line.
        if (_held != Grip.New || Math.Abs(p.X - _pressed.X) + Math.Abs(p.Y - _pressed.Y) > 6) Move(vm, p, done: true);
        _held = Grip.None;
        vm.SideCutArmed = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _held = Grip.None;
    }

    // The layout still zooms under a grip.
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Plan is { } plan && !e.Handled) plan.RaiseEvent(e);
    }

    private void Move(LayoutEditorViewModel vm, Point p, bool done)
    {
        var (x, y) = World(p);
        var (x0, y0) = World(_pressed);
        vm.MoveSideCut(_held switch
        {
            Grip.New => new() { Line = [x0, y0, x, y] },
            Grip.Start when _line is { } l => new() { Line = [x, y, l[2], l[3]] },
            Grip.End when _line is { } l => new() { Line = [l[0], l[1], x, y] },
            Grip.Middle when _line is { } l => new() { Line = [l[0] + x - x0, l[1] + y - y0, l[2] + x - x0, l[3] + y - y0] },
            _ => vm.SideCutNow is { IsVertical: true } ? new() { X = x } : new LayoutSideCut { Y = y },
        }, done);

        (long X, long Y) World(Point at)
        {
            var (wx, wy) = Plan!.ScreenToWorld(at.X, at.Y);
            double snap = Math.Max(1, vm.SnapDbu);
            return ((long)(Math.Round(wx / snap) * snap), (long)(Math.Round(wy / snap) * snap));
        }
    }
}
