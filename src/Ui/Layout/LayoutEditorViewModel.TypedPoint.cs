// Typing a point instead of clicking it: a drawing tool's next point, exact, in a box at the cursor.
//
// One rule for every tool, the CAD one: a plain number is ABSOLUTE; after "@" it is RELATIVE to the previous point;
// "<" makes the second number an ANGLE. The box has a field per number and its labels say which of these is in force, so the
// notation never has to be known: "10,6", "@10,6" and "@5<45" work because "," and "<" move to the second field and "@"
// changes the labels, not because the box holds a line to parse.
//
// A field left empty follows the mouse, its value shown dim. A typed one is exact: no grid, no geometry snap, no angle mode.

using System.Globalization;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CircuitRF.Design.Layout;

namespace CircuitRF.Ui.Layout;

public partial class LayoutEditorViewModel
{
    private string _typedFirst = "", _typedSecond = "";
    private bool _typedRelative, _typedPolar;
    private bool _typedInSecond;                        // a "," or "<" moved on to the second field
    private (long X, long Y) _typedCursor;              // where the mouse is, snapped as a click there would be
    private (long X, long Y)? _lastPlacedPoint;         // the last point any tool placed: "@" for a shape's first point
    private (long X, long Y)? _typedMark;               // where the point will go, when nothing else on the canvas shows it

    [ObservableProperty] private bool _typedPointOpen;
    [ObservableProperty] private string _typedFirstLabel = "";
    [ObservableProperty] private string _typedSecondLabel = "";
    [ObservableProperty] private string _typedFirstHint = "";
    [ObservableProperty] private string _typedSecondHint = "";
    [ObservableProperty] private bool _typedHasSecond = true;
    [ObservableProperty] private string _typedNote = "";
    [ObservableProperty] private bool _typedNoteIsError;

    /// <summary>What the two fields hold. The view writes them through <see cref="EditTypedPoint"/> and re-reads them on
    /// <see cref="TypedPointChanged"/>: an edit can move text from one field to the other.</summary>
    public string TypedFirst => _typedFirst;
    public string TypedSecond => _typedSecond;

    /// <summary>The fields' text changed here; the argument is the field the caret belongs in (0 or 1), or null to leave it.</summary>
    public event Action<int?>? TypedPointChanged;

    /// <summary>Whether the next click would place a point that can be typed. A port is not one: it goes on the end of a
    /// conductor, wherever that is.</summary>
    public bool CanTypePoint =>
        !_isTypingLabel && _pastePlacementShapes is null && _rulerLabelMove is null && _portReturnPickFor is null
        && _emRegionPick is null && !_cropArmed && _artworkPointPick is null && !ImpedanceScopeArmed
        && (IsTwoPointDragTool(ActiveTool) || IsMultiPointTool(ActiveTool)
            || ActiveTool is Tool.Label or Tool.Ruler
            || (ActiveTool == Tool.Via && ViaToolAvailability.CanExecute)
            || (ActiveTool == Tool.Instance && IsInstancePlacementActive));

    /// <summary>A character that starts a typed point.</summary>
    public static bool StartsTypedPoint(string text) => text is [(>= '0' and <= '9') or '.' or '-' or '+' or '@', ..];

    /// <summary>The circle's second step is its radius, one number, as in the 3D view.</summary>
    private bool TypingRadius => ActiveTool == Tool.Circle && _isDrawingTwoPoint;

    /// <summary>The point "@" counts from: the shape's own last point, or for its first point the last one placed.</summary>
    private (long X, long Y)? PreviousPoint =>
        _isDrawingTwoPoint ? (_drawP1X, _drawP1Y)
        : _drawPoints.Count > 0 ? _drawPoints[^1]
        : ActiveTool == Tool.Ruler && _rulerFirstPoint is { } r ? r
        : _lastPlacedPoint;

    public void OpenTypedPoint(string text)
    {
        if (TypedPointOpen) { TypedPointChanged?.Invoke(0); return; }   // Tab on the canvas: back into the box
        if (!CanTypePoint) return;
        _typedFirst = _typedSecond = "";
        _typedRelative = _typedPolar = _typedInSecond = false;
        _typedCursor = _isDrawingTwoPoint ? (_drawP2X, _drawP2Y)
            : _drawPoints.Count > 0 ? (_drawCurX, _drawCurY)
            : ActiveTool == Tool.Ruler && _rulerFirstPoint is not null ? _rulerCursor
            : LayoutSnapping.SnapPoint(_cursorRawWorldX ?? 0, _cursorRawWorldY ?? 0, Model.SnapDbu, suspend: false);
        // The button may still be down on the first corner: letting go must not finish the shape at the mouse.
        if (_isDrawingTwoPoint) _twoPointAwaitingSecondClick = true;
        TypedPointOpen = true;
        EditTypedPoint(text, "");
        TypedPointChanged?.Invoke(0);
    }

    public void CloseTypedPoint()
    {
        if (!TypedPointOpen) return;
        TypedPointOpen = false;
        _typedFirst = _typedSecond = "";
        _typedMark = null;
    }

    /// <summary>The box closed by Esc: the shape goes on from the mouse.</summary>
    public void CancelTypedPoint()
    {
        if (!TypedPointOpen) return;
        CloseTypedPoint();
        PreviewPoint(_typedCursor);
        RebuildOverlay();
    }

    /// <summary>A key that reached the canvas while the box is open (its focus had not moved yet, or a pan took it back).</summary>
    private void AppendTypedPoint(string text)
    {
        EditTypedPoint(_typedInSecond ? _typedFirst : _typedFirst + text, _typedInSecond ? _typedSecond + text : _typedSecond);
        TypedPointChanged?.Invoke(_typedInSecond ? 1 : 0);
    }

    /// <summary>
    /// The fields as the user has them. "@" in either turns relative on, or off again; a "," or "&lt;" in the first splits
    /// it, so a pasted "@10,6" fills both fields.
    /// </summary>
    public void EditTypedPoint(string first, string second)
    {
        if (!TypedPointOpen) return;
        string f0 = first, s0 = second;
        int? caret = null;
        if (!TypingRadius)
        {
            if ((first + second).Count(c => c == '@') % 2 == 1) _typedRelative = !_typedRelative;
            first = first.Replace("@", "");
            second = second.Replace("@", "");
            if (first.IndexOfAny([',', ';', '<']) is >= 0 and var at)
            {
                _typedPolar = first[at] == '<';
                string rest = first[(at + 1)..].Trim();
                if (rest.Length > 0) second = rest;
                first = first[..at];
                caret = 1;
                _typedInSecond = true;
            }
            else if (second.StartsWith('<')) { _typedPolar = true; second = second[1..]; }
        }
        bool moved = first != f0 || second != s0;
        _typedFirst = first;
        _typedSecond = second;
        RefreshTypedPoint();
        if (moved || caret is not null) TypedPointChanged?.Invoke(caret);
    }

    /// <summary>The mouse moved with the box open: the empty fields follow it, the typed ones stay.</summary>
    private void MoveTypedCursor(double wx, double wy, KeyModifiers mods, long snapTolDbu)
    {
        _typedCursor = ActiveTool switch
        {
            Tool.Ruler => SnapRulerPoint(wx, wy, mods, snapTolDbu, _rulerFirstPoint),
            Tool.Via or Tool.Instance => LayoutSnapping.SnapPoint(wx, wy, Model.SnapDbu, suspend: false),
            _ => SnapDrawPoint(wx, wy, mods, snapTolDbu, from: _drawPoints.Count > 0 ? _drawPoints[^1] : null),
        };
        RefreshTypedPoint();
    }

    private string TypedLength(long dbu) => LayoutUnits.Format(dbu, DisplayUnit, Model.DbuPerMicron);

    private void RefreshTypedPoint()
    {
        string unit = UnitSuffix(DisplayUnit);
        var origin = _typedRelative ? PreviousPoint ?? (0, 0) : (0, 0);
        long dx = _typedCursor.X - origin.Item1, dy = _typedCursor.Y - origin.Item2;
        TypedHasSecond = !TypingRadius;
        if (TypingRadius)
        {
            TypedFirstLabel = $"Radius ({unit})";
            TypedFirstHint = TypedLength((long)Math.Round(Distance(_drawP1X, _drawP1Y, _typedCursor.X, _typedCursor.Y)));
            TypedSecondLabel = TypedSecondHint = "";
        }
        else if (_typedPolar)
        {
            TypedFirstLabel = $"Distance ({unit})";
            TypedSecondLabel = "Angle (°)";
            TypedFirstHint = TypedLength((long)Math.Round(Math.Sqrt((double)dx * dx + (double)dy * dy)));
            TypedSecondHint = (Math.Atan2(dy, dx) * 180 / Math.PI).ToString("0.##", CultureInfo.InvariantCulture);
        }
        else
        {
            string d = _typedRelative ? "Δ" : "";
            TypedFirstLabel = $"{d}X ({unit})";
            TypedSecondLabel = $"{d}Y ({unit})";
            TypedFirstHint = TypedLength(dx);
            TypedSecondHint = TypedLength(dy);
        }

        var (at, error) = ResolveTypedPoint();
        TypedNoteIsError = error is not null;
        TypedNote = error
            ?? (TypingRadius ? ""
                : _typedRelative && PreviousPoint is { } p ? $"from {TypedLength(p.X)}, {TypedLength(p.Y)}  →  {TypedLength(at.X)}, {TypedLength(at.Y)}"
                : _typedPolar ? $"from 0, 0  →  {TypedLength(at.X)}, {TypedLength(at.Y)}"
                : PreviousPoint is not null ? "@ relative   < angle"
                : "");
        if (error is null) PreviewPoint(at);
        RebuildOverlay();
    }

    /// <summary>The point the box stands for, or why it is not one yet.</summary>
    private ((long X, long Y) At, string? Error) ResolveTypedPoint()
    {
        if (TypingRadius)
        {
            // A comma here is a second number, never a decimal: "10,6" is a point, and read as 10.6 it would draw.
            if (_typedFirst.IndexOfAny([',', ';', '<', '@']) >= 0) return (default, "One number: the radius");
            if (!IsTyped(_typedFirst)) return (_typedCursor, null);
            return TryTypedLength(_typedFirst, out long r) ? ((_drawP1X + r, _drawP1Y), r > 0 ? null : "Radius must be over 0")
                                                           : (default, "Not a length");
        }

        if (_typedRelative && PreviousPoint is null) return (default, "@ needs a previous point");
        var from = _typedRelative ? PreviousPoint!.Value : (X: 0L, Y: 0L);
        long dx = _typedCursor.X - from.X, dy = _typedCursor.Y - from.Y;
        bool hasFirst = IsTyped(_typedFirst), hasSecond = IsTyped(_typedSecond);

        if (_typedPolar)
        {
            double angle = Math.Atan2(dy, dx), length = Math.Sqrt((double)dx * dx + (double)dy * dy);
            if (hasFirst)
            {
                if (!TryTypedLength(_typedFirst, out long d)) return (default, "Not a length");
                length = d;
            }
            if (hasSecond)
            {
                string text = _typedSecond.Trim().TrimEnd('°');
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double degrees) || !double.IsFinite(degrees))
                    return (default, "Not an angle");
                angle = degrees * Math.PI / 180;
            }
            return ((from.X + (long)Math.Round(length * Math.Cos(angle)), from.Y + (long)Math.Round(length * Math.Sin(angle))), null);
        }

        if (hasFirst && !TryTypedLength(_typedFirst, out dx)) return (default, "Not a length");
        if (hasSecond && !TryTypedLength(_typedSecond, out dy)) return (default, "Not a length");
        return ((from.X + dx, from.Y + dy), null);
    }

    /// <summary>False for an empty field and for a number only begun: a lone "-" is not an error yet, and Enter on it is one
    /// (<see cref="CommitTypedPoint"/>).</summary>
    private static bool IsTyped(string text) => text.Trim() is not ("" or "-" or "+" or "." or "-." or "+.");

    /// <summary>A length as every layout field reads one, except that a comma is not a decimal point (it separates X from
    /// Y), and one too long to be a coordinate is refused.</summary>
    private bool TryTypedLength(string text, out long dbu)
    {
        dbu = 0;
        if (text.Contains(',')) return false;
        try { return LayoutUnits.TryParse(text, DisplayUnit, Model.DbuPerMicron, out dbu) && Math.Abs(dbu) < 1L << 50; }
        catch (OverflowException) { return false; }
    }

    /// <summary>Draws the tool as if the mouse were at <paramref name="at"/>.</summary>
    private void PreviewPoint((long X, long Y) at)
    {
        _typedMark = null;
        if (_isDrawingTwoPoint)
        {
            (_drawP2X, _drawP2Y) = at;
            (_drawP2RawX, _drawP2RawY) = at;
        }
        else if (_drawPoints.Count > 0) (_drawCurX, _drawCurY) = at;
        else if (ActiveTool == Tool.Ruler && _rulerFirstPoint is not null) _rulerCursor = at;
        else if (ActiveTool == Tool.Instance) UpdateInstancePlacementGhost(at.X, at.Y);
        else if (TypedPointOpen) _typedMark = at;
    }

    /// <summary>Enter: the point placed as a click there would place it, exactly. A point that cannot be placed leaves the
    /// box open and says why.</summary>
    public void CommitTypedPoint()
    {
        if (!TypedPointOpen) return;
        var (at, error) = ResolveTypedPoint();
        if (error is null && (Unfinished(_typedFirst) || Unfinished(_typedSecond))) error = "Unfinished number";
        error ??= RefusePoint(at);
        if (error is not null) { TypedNoteIsError = true; TypedNote = error; return; }

        PreviewPoint(at);
        CloseTypedPoint();
        PlacePoint(at);
    }

    private static bool Unfinished(string text) => text.Trim().Length > 0 && !IsTyped(text);

    private string? RefusePoint((long X, long Y) at)
    {
        if (_isDrawingTwoPoint)
            return BuildTwoPointShape(_drawP1X, _drawP1Y, at.X, at.Y, at.X - _drawP1X, at.Y - _drawP1Y) is null
                ? ActiveTool == Tool.Circle ? "Radius must be over 0" : "Same X or Y as the first corner" : null;
        bool repeats = _drawPoints.Count > 0 && _drawPoints[^1] == at
                       || ActiveTool == Tool.Ruler && _rulerFirstPoint == at;
        return repeats ? "Same as the last point" : null;
    }

    private void PlacePoint((long X, long Y) at)
    {
        switch (ActiveTool)
        {
            case Tool.Ruler: PlaceRulerPoint(at); break;
            case Tool.Via: PlaceVia(at.X, at.Y); break;
            case Tool.Instance: CommitInstancePlacement(); break;
            case Tool.Label: BeginLabel(at.X, at.Y, LastZoomPxPerDbu); break;
            // Typing the first vertex again closes the polygon, as it does in CAD.
            case Tool.Polygon when _drawPoints.Count >= 3 && _drawPoints[0] == at: FinishMultiPointDraw(); break;
            case Tool.Polygon or Tool.Path: AddDrawPoint(at); break;
            default:
                if (_isDrawingTwoPoint) FinishTwoPointDraw();
                else { BeginTwoPoint(at, at); _twoPointAwaitingSecondClick = true; }
                break;
        }
    }
}
