// A typed POINT in the 3D view's field, beside the typed dimensions (C3dEditorViewModel.Typed.cs).
//
// A PLAIN NUMBER KEEPS ITS MEANING HERE: a width, a depth, a radius, an offset, which an expression can be bound to. "@" is
// what says "a point": "@10,6" and "@5<45" count from the previous one, as in the layout editor.
//
// THE FIRST POINT has no dimension to type, so its field is always a point: a coordinate on the drawing plane, or after "@"
// an offset from the last point any tool placed. Tab or "@" opens it; a digit does not, since 1 to 7 are the standard views
// until a gesture is in progress.
//
// A typed first point is a CLICK at an exact snap with no ray (TypedInput), so every tool takes it as it takes a click.

using System.Globalization;
using CircuitRF.Core.Expressions;
using CircuitRF.Design.Layout;
using CircuitRF.Design.ThreeD;
using CircuitRF.Render.Scene3D.Edit;
using CircuitRF.Ui.ThreeD.Tools;

namespace CircuitRF.Ui.ThreeD;

public sealed partial class C3dEditorViewModel
{
    /// <summary>The last point any tool placed: what <c>@</c> counts from at a gesture's first point.</summary>
    private C3dPoint3? _lastPoint;

    /// <summary>Where the typed first point is, for the overlay; null when the field types no first point.</summary>
    private C3dPoint3? _fieldPoint;

    private static readonly int[] FirstDims = [0, 1];

    private static bool TypesFirst(C3dDrawTool tool) => tool.Step == 0 && tool.TypesFirstPoint;

    /// <summary>Whether <paramref name="text"/> is a point for the step <paramref name="tool"/> is at, not one dimension.</summary>
    private static bool IsPointText(C3dDrawTool tool, string text)
        => TypesFirst(tool) || (tool.OffsetDims.Count > 0 && C3dPointText.IsRelative(text));

    /// <summary>What a typed point says. <paramref name="Values"/> are the step's dimensions, every one the point gives filled in;
    /// <paramref name="First"/> is the point itself at a gesture's first step. <paramref name="Structural"/>: more typing will not
    /// cure the error, so it shows at once.</summary>
    private sealed record TypedPoint(long?[] Values, List<(int Step, int Dim, C3dExpr Expr, double Si)> Exprs,
                                     List<(string Name, int Dim, bool Bare)> Unknown, C3dPoint3? First = null, string? Error = null,
                                     bool Structural = false, string Note = "");

    private string PointLabel(C3dDrawTool tool, string text)
    {
        var t = C3dPointText.Split(text);
        if (t.Polar) return $"distance ({Suffix}) < angle (°)";
        bool first = TypesFirst(tool);
        var (u, v) = DrawingPlane.AxesOf(first ? _plane.Plane : tool.OffsetPlane.Plane);
        string d = t.Relative ? "Δ" : "";
        string names = !first && tool.OffsetDims.Count == 3 ? "ΔX, ΔY, ΔZ" : $"{d}{u}, {d}{v}";
        return $"{names} ({Suffix})" + (t.Relative ? "" : " — @: from the last point");
    }

    /// <summary>The field's text as a point: each part a length (or an expression), an empty one the cursor's.</summary>
    private TypedPoint ReadPoint(C3dDrawTool tool, string text)
    {
        bool first = TypesFirst(tool);
        int step = tool.Step;
        var t = C3dPointText.Split(text);
        var dims = first ? FirstDims : tool.OffsetDims;
        var plane = first ? _plane : tool.OffsetPlane;
        var values = new long?[first ? 2 : tool.Dimensions.Count];
        var exprs = new List<(int, int, C3dExpr, double)>();
        var unknown = new List<(string, int, bool)>();
        TypedPoint Fail(string why, bool structural = false) => new(values, exprs, unknown, Error: why, Structural: structural);

        if (t.Parts.Count > (t.Polar ? 2 : dims.Count))
            return Fail(t.Polar ? "A distance, then an angle" : dims.Count == 3 ? "At most three numbers" : "Two numbers", true);
        if (first && t.Relative && _lastPoint is null) return Fail("@ needs a previous point", true);

        // Where the parts count from, and the cursor's own values, for the parts left empty.
        var from = first && t.Relative ? plane.ToUv(_lastPoint!.Value) : default;
        var cursor = new long?[dims.Count];
        if (!first)
        {
            var now = tool.Current(CursorInput());
            for (int k = 0; k < dims.Count; k++) cursor[k] = dims[k] < now.Length ? now[dims[k]] : null;
        }
        else if (PlanePoint(CursorInput(), out _) is { } c)
        {
            var uv = plane.ToUv(c);
            cursor = [uv.U - from.U, uv.V - from.V];
        }

        bool once = false;
        var offset = new long?[dims.Count];
        if (t.Polar)
        {
            // An angle turns in the drawing plane, from its first axis toward its second.
            int pu = 0, pv = 1;
            if (dims.Count == 3) { var (au, av) = DrawingPlane.AxesOf(plane.Plane); (pu, pv) = ((int)au, (int)av); }
            double? length = cursor[pu] is { } cu && cursor[pv] is { } cv ? Math.Sqrt((double)cu * cu + (double)cv * cv) : null;
            double? angle = cursor[pu] is { } au2 && cursor[pv] is { } av2 ? Math.Atan2(av2, au2) * 180 / Math.PI : null;
            if (t.Parts[0].Length > 0)
            {
                var p = ParseTyped(tool, dims[0], t.Parts[0]);
                foreach (string n in p.Unknown) unknown.Add((n, dims[0], false));
                if (p.Error is { } why) return Fail(why);
                length = p.Dbu;
                if (p.Expr is { } e) { exprs.Add((-1, 0, e, p.Si ?? 0)); once = true; }     // step -1: it lands in no field
            }
            if (t.Parts[1].Length > 0)
            {
                if (ParseAngle(t.Parts[1], unknown, out bool typedExpr) is { } a) { angle = a; once |= typedExpr; }
                else if (unknown.Count == 0) return Fail($"'{t.Parts[1]}' is not an angle.");
            }
            if (unknown.Count > 0) return new(values, exprs, unknown);
            if (length is not { } r || angle is not { } deg) return Fail("Type both numbers");
            Array.Fill(offset, 0);
            offset[pu] = (long)Math.Round(r * Math.Cos(deg * Math.PI / 180), MidpointRounding.AwayFromZero);
            offset[pv] = (long)Math.Round(r * Math.Sin(deg * Math.PI / 180), MidpointRounding.AwayFromZero);
        }
        else
        {
            for (int k = 0; k < dims.Count; k++)
            {
                string part = k < t.Parts.Count ? t.Parts[k] : "";
                if (part.Length == 0) { offset[k] = k == 2 ? 0 : cursor[k]; continue; }       // "@10,6" of a Move stays level
                var p = ParseTyped(tool, dims[k], part);
                foreach (string n in p.Unknown)
                    if (!unknown.Any(u => u.Item1 == n)) unknown.Add((n, dims[k], SplitUnit(part, Document.DisplayUnit).Expr == n));
                if (p.Error is { } why) return Fail(why);
                offset[k] = p.Dbu;
                if (p.Expr is not { } e) continue;
                exprs.Add((step, dims[k], e, p.Si ?? 0));
                once |= first || tool.FieldFor(step, dims[k]) is null;
            }
            if (unknown.Count > 0) return new(values, exprs, unknown);
            if (offset.Any(o => o is null)) return Fail("Type both numbers");
        }

        for (int k = 0; k < dims.Count; k++) values[dims[k]] = offset[k];
        string Spell(long v) => C3dDimension.Spell(v, Document.DisplayUnit, Document.DbuPerMicron);
        string note = "";
        bool typed = t.Parts.Any(p => p.Length > 0);
        if (typed && dims.Count == 2 && (t.Relative || t.Polar))
        {
            var o = first ? from : tool.LastPoint is { } l ? plane.ToUv(l) : default;
            note = $"from {Spell(o.U)}, {Spell(o.V)} → {Spell(o.U + offset[0]!.Value)}, {Spell(o.V + offset[1]!.Value)}";
        }
        if (once) note += (note.Length > 0 ? " — " : "") + "evaluated once";
        return new(values, exprs, unknown, first ? plane.FromUv(new C3dPoint2(from.U + offset[0]!.Value, from.V + offset[1]!.Value)) : null, Note: note);
    }

    /// <summary>Degrees: a number, with or without <c>°</c>, or an expression. Null when it is neither, or uses an unknown name.</summary>
    private double? ParseAngle(string text, List<(string, int, bool)> unknown, out bool expression)
    {
        expression = false;
        string t = text.TrimEnd('°', ' ');
        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double deg)) return double.IsFinite(deg) ? deg : null;
        if (t.Length == 0 || !Parses(t)) return null;
        var res = Resolution;
        var missing = C3dExpressionText.Names(t).Where(n => !res.IsDefined(n)).ToList();
        foreach (string n in missing) unknown.Add((n, int.MaxValue, false));
        if (missing.Count > 0) return null;
        expression = true;
        try { return res.Evaluate(t, null).AsReal() is var v && double.IsFinite(v) ? v : null; }
        catch (Exception ex) when (ex is ExpressionException or InvalidCastException) { return null; }
    }

    /// <summary>The cursor's input with a typed point in place of the mouse: exact, and with no ray, so no plane is edge-on to it.</summary>
    private C3dDrawInput TypedInput(C3dPoint3 at)
        => CursorInput() with { Snap = at, SnapExact = true, SnapOnGeometry = true, RayOrigin = null, RayDirection = null };

    private void PreviewPointText(C3dDrawTool tool)
    {
        FieldLabel = PointLabel(tool, FieldText);
        var p = ReadPoint(tool, FieldText);
        _fieldPoint = p.First;
        if (p.Unknown.Count > 0) FieldPreview = "unknown: " + string.Join(", ", p.Unknown.Select(u => u.Name));
        else if (p.Structural) FieldError = p.Error;
        else if (p.Error is null)
        {
            FieldPreview = p.Note;
            if (p.First is null) _fieldValues = p.Values;
        }
        Viewer.RequestFrame();
    }

    /// <summary>The field's Enter on a point. False when it stopped: an error shown, or the Define strip opened.</summary>
    private bool PointEnter(C3dDrawTool tool)
    {
        var p = ReadPoint(tool, FieldText);
        if (p.Unknown.Count > 0) { OpenDefine(tool, p.Unknown); return false; }
        if (p.Error is { } why) { FieldError = why; return false; }
        var step = p.First is { } at ? tool.Click(TypedInput(at)) : tool.Typed(p.Values, CursorInput());
        if (!step.Advanced && step.Refusal is { } refusal) { FieldError = refusal; return false; }
        _typedExpressions.AddRange(p.Exprs);
        CloseField();
        Apply(step);
        return true;
    }

    /// <summary>A character typed on the view, as the keyboard layout spells it: <c>@</c> opens the field, and while the field is
    /// open and has yet to take the focus the notation's characters go on into it.</summary>
    public bool DrawText(string text)
    {
        if (_tool is not { } tool || text.Length != 1) return false;
        if (FieldOpen && _fieldIndex < _fieldTexts.Length)
        {
            if (!char.IsAsciiDigit(text[0]) && text[0] is not ('.' or '-' or '+' or ',' or ';' or '<' or '@')) return false;
            FieldText += text;
            FieldFocusRequested?.Invoke();
            return true;
        }
        if (text != "@" || !(TypesFirst(tool) || (tool.InProgress && tool.OffsetDims.Count > 0))) return false;
        OpenField(text);
        return true;
    }
}
