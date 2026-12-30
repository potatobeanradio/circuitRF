// A die on its laminate from the side: the 3D view's solids cut along the wires and across them, at one scale, with the stackup named, and what stands under
// the die.
using System.Globalization;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Drawings;
using CircuitRF.Engine.Em3d;
using SkiaSharp;
using static CircuitRF.Render.DrawingSheet;
using static CircuitRF.Render.ReportFurniture;

namespace CircuitRF.Render;

public static class DieSectionDrawing
{
    private static readonly SKColor Via = new(0xa6, 0x5a, 0x24);
    private const float Names = 150, Right = 74, Head = 16, Foot = 40;

    /// <summary>Draws the two cuts of <paramref name="solids"/>, whose x and y are the layout's.</summary>
    public static void Draw(SKCanvas c, DieSection d, Em3dProblem solids, float w, float h)
    {
        var cuts = new[] { d.AlongX, !d.AlongX }.Select(x => At(d, solids, x)).ToArray();
        double low = d.Levels.Min(l => l.Bottom), crest = d.Wires.SelectMany(q => q.Points).Max(p => p.Z) + 0.03, over = d.Thick + 0.03;
        var (a0, a1) = d.AlongX ? (d.Die.X0, d.Die.X1) : (d.Die.Y0, d.Die.Y1);
        var (b0, b1) = d.AlongX ? (d.Die.Y0, d.Die.Y1) : (d.Die.X0, d.Die.X1);
        var ends = d.Wires.SelectMany(q => new[] { q.Points[0], q.Points[^1] }).Select(p => d.AlongX ? p.X : p.Y).ToList();
        (double From, double To) along = (Math.Min(a0, ends.Min()) - 0.25, Math.Max(a1, ends.Max()) + 0.25), across = (b0 - 0.4, b1 + 0.4);
        const float page = 12;      // the note at the foot
        double k = new[] { (w - Names - Right) / (along.To - along.From), (h - page - 2 * (Head + Foot)) / (crest - 2 * low + over), (w - Names - Right) / (across.To - across.From) }.Min();
        float first = Head + (float)((crest - low) * k) + Foot;
        using (var s = new DrawingSheet(c, (float)k, (float)(Names - along.From * k), Head + (float)(crest * k))) Cut(s, d, cuts[0], d.AlongX, along, low, wires: true);
        using (var s = new DrawingSheet(c, (float)k, (float)(Names - across.From * k), first + Head + (float)(over * k))) Cut(s, d, cuts[1], !d.AlongX, across, low, wires: false);

        float x = Names + (float)((across.To - across.From) * k) + Right;
        if (w - x > 200)
        {
            c.Save();
            c.Translate(x, first + Head);
            AssemblyDrawing.Fit(c, Table(d), w - x, h - first - Head - page);
            c.Restore();
        }
        Note(c, $"Cut from the 3D view at {(d.AlongX ? "y" : "x")} = {d.Unit.Of(d.At(d.AlongX))} and {(d.AlongX ? "x" : "y")} = {d.Unit.With(d.At(!d.AlongX))} from the lower left corner. Chip parts are left out.", h);
    }

    private static Em3dScene At(DieSection d, Em3dProblem solids, bool alongX) =>
        Em3dSectionScene.Build(solids, new Em3dView(alongX ? Em3dViewKind.SectionY : Em3dViewKind.SectionX, 1e-3 * (d.At(alongX) + (alongX ? d.Origin.Y : d.Origin.X))));

    /// <summary>Whether the 3D view has the die where the layout does.</summary>
    public static bool Fits(DieSection d, Em3dProblem solids)
    {
        var cut = At(d, solids, d.AlongX);
        var (o, from, to) = d.AlongX ? (d.Origin.X, d.Die.X0, d.Die.X1) : (d.Origin.Y, d.Die.Y0, d.Die.Y1);
        var u = cut.Regions.Where(r => Of(r, d.Ref)).SelectMany(r => r.Rings).SelectMany(r => r).Select(q => q.U * 1e3 - o).ToList();
        return u.Count > 0 && Math.Abs(u.Min() - from) < 0.02 && Math.Abs(u.Max() - to) < 0.02;
    }

    private static bool Of(Em3dSceneRegion r, string part) => r.Object.Split('/').Contains(part);
    /// <summary>The bond wire group a solid is in; null where it is no wire.</summary>
    private static string? Group(Em3dSceneRegion r) => r.Object.Split('/') is var q && Array.IndexOf(q, "wire") is >= 0 and var i && i + 1 < q.Length ? q[i + 1] : null;

    /// <summary>What stands under the die on each via level: how many, their size along and across the wires, and their pitch.</summary>
    public static SlideTable Table(DieSection d) => new(["Under the die", "Vias", $"Size, {d.Unit.Name}", $"Pitch, {d.Unit.Name}"],
        [.. d.Levels.Select(l => (l.Name, Vias: d.Under(l))).Where(l => l.Vias.Count > 0).Select(l => new[] { l.Name, $"{l.Vias.Count}",
            $"{d.Unit.Of(d.AlongX ? l.Vias[0].W : l.Vias[0].H)} × {d.Unit.Of(d.AlongX ? l.Vias[0].H : l.Vias[0].W)}", Pitch(d, l.Vias) is { } p ? d.Unit.Of(p) : "" })]);

    private static double? Pitch(DieSection d, IReadOnlyList<MmBox> vias)
    {
        double[] at = [.. vias.Select(v => Math.Round(d.AlongX ? v.Cx : v.Cy, 4)).Distinct().Order()];
        return at.Length < 2 ? null : at.Zip(at.Skip(1), (a, b) => b - a).Min();
    }

    private static void Cut(DrawingSheet s, DieSection d, Em3dScene cut, bool alongX, (double From, double To) shown, double low, bool wires)
    {
        var u = d.Unit;
        float left = s.X(shown.From), right = s.X(shown.To), bottom = s.Y(low);
        (double From, double To) die = alongX ? (d.Die.X0, d.Die.X1) : (d.Die.Y0, d.Die.Y1);
        s.Say(wires ? "Along the wires" : "Across the wires", 0, s.Y(d.Thick) - 2, SKTextAlign.Left, bold: true, patch: false);

        // the solids' z is from the bottom of the stack, the drawing's from the top of its first metal
        double o = alongX ? d.Origin.X : d.Origin.Y, floor = cut.Regions.SelectMany(r => r.Rings).SelectMany(r => r).Min(q => q.V);
        (double X, double Y)[] Ring(IReadOnlyList<Uv> r) => [.. r.Select(q => (q.U * 1e3 - o, (q.V - floor) * 1e3 + low))];
        var groups = d.Wires.Select(q => q.Group).Distinct().ToList();
        SKColor Ink_(string g) => DrawingSheet.Wires[Math.Max(0, groups.IndexOf(g)) % DrawingSheet.Wires.Length];
        bool IsVia(Em3dSceneRegion r) => r.Object.Contains("/via/", StringComparison.Ordinal);
        s.C.Save();
        s.C.ClipRect(new SKRect(left, 0, right, bottom + 1));
        // a round via the cut only grazes is a line, not a via
        bool Grazed(Em3dSceneRegion r) => IsVia(r) && r.Rings.SelectMany(q => q).ToList() is { Count: > 0 } q && q.Max(p => p.U) - q.Min(p => p.U) < 10e-6;
        // the vias under the metals they join, so each metal shows across them
        foreach (var r in cut.Regions.Where(r => Group(r) is null && !Grazed(r)).OrderBy(r => Of(r, d.Ref) ? 3 : r.Role == Em3dRole.Dielectric ? 0 : IsVia(r) ? 1 : 2).ThenBy(r => r.Role == Em3dRole.Conductor))
            s.Area([[.. r.Rings.Select(Ring)]], r.Role == Em3dRole.Dielectric ? Of(r, d.Ref) ? DrawingSheet.Die : Laminate : Of(r, d.Ref) ? Pad : IsVia(r) ? Via : Flange, Of(r, d.Ref) || r.Role == Em3dRole.Dielectric ? null : Muted);
        var wired = new HashSet<string>();
        foreach (var r in cut.Regions) if (wires && Group(r) is { } g && groups.Contains(g)) { s.Area([[.. r.Rings.Select(Ring)]], Ink_(g), null); wired.Add(g); }
        s.C.Restore();
        s.Shape(Rect(die.From, 0, die.To, d.Thick), null, Ink, 0.6f);
        s.Say(d.Ref, s.X((die.From + die.To) / 2), s.Y(d.Thick / 2) + 2.6f, bold: true, patch: false);

        // the stackup's names beside it, clear of each other
        var named = d.Levels.Where(l => l.Kind != StackupKind.Via).ToList();
        float[] mid = [.. named.Select(l => (s.Y(l.Top) + s.Y(l.Bottom)) / 2)], text = Spread(mid, TextSize + 1.4f, s.Y(0) - 4, bottom + 6);
        using (var line = Stroke(Muted, 0.35f))
            for (int i = 0; i < named.Count; i++)
            {
                s.Say($"{named[i].Name}, {u.Of(named[i].Top - named[i].Bottom)}", left - 16, text[i] + 2.6f, SKTextAlign.Right, patch: false);
                s.C.DrawLine(left - 14, text[i], left - 2, mid[i], line);
            }

        var said = new List<(string Group, string Text, float X, float Y)>();
        foreach (string g in wires ? groups : [])
        {
            var all = d.Wires.Where(q => q.Group == g).ToList();
            var q = all[0];
            if (!wired.Contains(g))
            {
                // none of them lies in the cut: the first, as it is seen beyond it
                using var ink = Stroke(Ink_(g), Math.Max(1.2f, (float)q.DiameterMm * s.Scale));
                using var path = new SKPath();
                path.AddPoly([.. q.Points.Select(p => new SKPoint(s.X(alongX ? p.X : p.Y), s.Y(p.Z)))], false);
                s.C.DrawPath(path, ink);
            }
            var top = q.Points.MaxBy(p => p.Z);
            said.Add((g, $"{g}, {all.Count} wires, loop {u.Of(top.Z - d.Thick)}{(q.AsLowAsPossible ? " ALAP" : "")} over the die", s.X(alongX ? top.X : top.Y), s.Y(top.Z) - 6));
        }
        // side by side where two groups rise from one pad
        if (said.Count > 0)
        {
            said = [.. said.OrderBy(q => q.X)];
            float wide = said.Max(q => s.Wide(q.Text)) + 8;
            float[] at = Spread([.. said.Select(q => q.X)], wide, left + wide / 2, right - wide / 2);
            for (int i = 0; i < said.Count; i++) s.Say(said[i].Text, at[i], said[i].Y, color: Ink_(said[i].Group));
        }

        // the vias the cut goes through under the die: the pitch and the width of one, then the die's own
        var vias = cut.Regions.Where(IsVia).Select(r => (From: r.Rings.SelectMany(q => q).Min(q => q.U) * 1e3 - o, To: r.Rings.SelectMany(q => q).Max(q => q.U) * 1e3 - o))
            .Where(q => (q.From + q.To) / 2 > die.From && (q.From + q.To) / 2 < die.To).DistinctBy(q => Math.Round(q.From, 4)).OrderBy(q => q.From).ToList();
        float row = bottom + 11;
        if (vias.Count > 0)
        {
            s.Linear(false, s.X(vias[^1].From), s.X(vias[^1].To), row, (bottom, bottom), u.Of(vias[^1].To - vias[^1].From));
            if (vias.Count > 1) s.Linear(false, s.X((vias[0].From + vias[0].To) / 2), s.X((vias[1].From + vias[1].To) / 2), row, (bottom, bottom), u.Of((vias[1].From + vias[1].To - vias[0].From - vias[0].To) / 2));
        }
        s.Linear(false, s.X(die.From), s.X(die.To), row + 14, (s.Y(0), s.Y(0)), $"die {u.Of(die.To - die.From)}");
        s.Linear(true, s.Y(0), bottom, right + 12, (right, right), u.Of(-low));
        s.Linear(true, s.Y(d.Thick), s.Y(0), right + 34, (s.X(die.To), right), u.Of(d.Thick));
    }
}
