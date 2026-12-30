// The package and its bond wires from the side and from the front, at one scale: how high the loops stand over the dies, how far past a die's edge
// each wire comes down, and the room the bonding tool has at a foot.
using CircuitRF.Core.Packages;
using CircuitRF.Design.Layout.Assembly;
using CircuitRF.Design.Layout.Drawings;
using SkiaSharp;
using static CircuitRF.Render.DrawingSheet;
using static CircuitRF.Render.ReportFurniture;

namespace CircuitRF.Render;

internal static class AssemblySideDrawing
{
    public static void Draw(SKCanvas c, AssemblyPlan plan, IReadOnlyList<SKColor> colors, float w, float h)
    {
        var rows = Loops(plan);
        float table = SlideDeckDocument.Table(null, rows, 0, 0, w), most = 0.45f * h, k = Math.Min(1, most / table);
        c.Save();
        c.Translate(0, h - table * k);
        c.Scale(k);
        SlideDeckDocument.Table(c, rows, 0, 0, w / k);
        c.Restore();
        // one device's wires run along one of the two ways as a rule: then that view has all of the height
        bool[] views = [.. new[] { false, true }.Where(front => plan.Only is null || plan.Wires.Any(a => plan.Shows(a) && Math.Abs(front ? a.Along.X : a.Along.Y) > 0.5))];
        float room = h - table * k - 10, first = views.Length < 2 ? room : plan.Only is null ? room / 2 : 0.6f * room;
        View(c, plan, colors, w, first, views[0]);
        if (views.Length > 1)
        {
            c.Save();
            c.Translate(0, first);
            View(c, plan, colors, w, room - first, views[1]);
            c.Restore();
        }
    }

    /// <summary>What a bonding house asks of every loop. A group is bonded before the one under it.</summary>
    private static SlideTable Loops(AssemblyPlan plan) => new(["Bonded", "Wires", "From", "To", "Pitch", "Loop over the start", "Loop over the end", "Foot past the start's edge", "Foot past the end's edge"],
        [.. plan.Wires.Select((a, i) => (a, i)).Where(q => plan.Shows(q.a)).Select(q => (IReadOnlyList<string>)Row(plan, q.a, q.i))]);

    private static string[] Row(AssemblyPlan plan, AssemblyWires a, int i) => [$"{i + 1}", $"{a.Item}, {a.Count}", a.From.On, a.To.On, a.Count < 2 ? "" : plan.Unit.With(a.PitchMm),
            AssemblyDrawing.Low(a, plan.Unit.With(a.Wires[0].Max(q => q.Z) - a.From.HeightMm)), plan.Unit.With(a.Wires[0].Max(q => q.Z) - a.To.HeightMm), Past(plan, a, a.From), Past(plan, a, a.To)];

    /// <summary>From the edge a wire crosses on its way to its other foot.</summary>
    private static string Past(AssemblyPlan plan, AssemblyWires a, AssemblyFoot over) => over.Part is null ? "lead" : plan.Unit.With(a.SpanMm - over.ToPartEdgeMm);

    private static void View(SKCanvas c, AssemblyPlan plan, IReadOnlyList<SKColor> colors, float w, float h, bool front)
    {
        var body = plan.Package;
        double Along((double X, double Y, double Z) q) => front ? q.X : q.Y;
        var shown = plan.Wires.Select((a, i) => (Wires: a, Color: colors[i % colors.Count])).Where(q => plan.Shows(q.Wires)).ToList();
        if (shown.Count == 0) return;
        double half = (double)(front ? body.BodyXMm : body.BodyYMm) / 2, metal = Math.Max(0.1, (double)body.LeadTMm), slug = (double)body.SlugTMm;
        double crest = shown.SelectMany(a => a.Wires.Wires).SelectMany(q => q).Max(q => q.Z), top = crest + 0.35, low = body.IsLeadless() ? metal : slug > 0 ? slug : metal;
        float scale = (float)Math.Min((w - 20) / (2 * half + 0.4), (h - 26) / (top + low));
        using var s = new DrawingSheet(c, scale, w / 2, h - 8 - (float)low * scale);
        // the leads stand along X on a small package's sides, along Y on a flanged one
        bool sides = body.Leads.Count(l => Math.Abs((double)l.Plan.Average(q => q.X)) / (double)body.BodyXMm > Math.Abs((double)l.Plan.Average(q => q.Y)) / (double)body.BodyYMm) * 2 > body.Leads.Count;
        s.Say(front == sides ? "Leads left and right" : "Seen from the leads", 4, 12, SKTextAlign.Left, bold: true, color: Ink);

        // the metal the dies stand on, and the leads
        var pad = body.SlugXMm > 0 ? ((double)body.SlugXMm / 2, (double)body.SlugYMm / 2) : body.Pad is { } p ? ((double)p.Max(q => q.X), (double)p.Max(q => q.Y)) : (half, half);
        s.Shape(Rect(-(front ? pad.Item1 : pad.Item2), -low, front ? pad.Item1 : pad.Item2, 0), Flange, Ink, 0.5f);
        foreach (var lead in body.Leads)
        {
            var v = lead.Plan.Select(q => (double)(front ? q.X : q.Y)).ToArray();
            double at = body.IsLeadless() ? 0 : (double)body.LeadZMm - slug + metal;
            s.Shape(Rect(Math.Max(v.Min(), -half - 0.2), at - metal, Math.Min(v.Max(), half + 0.2), at), Lead.WithAlpha(150), Ink, 0.4f);
        }
        foreach (var part in plan.Parts.Where(p => plan.Only is null || shown.Any(a => a.Wires.From.Part?.Item == p.Item || a.Wires.To.Part?.Item == p.Item)))
            s.Shape(Rect(front ? part.Box.X0 : part.Box.Y0, part.RestsMm, front ? part.Box.X1 : part.Box.Y1, part.RestsMm + part.ThickMm), Die.WithAlpha(110), Ink, 0.5f);

        // the bonding tool at both feet of each group's outer wire
        var tool = WireToolLimits.BuiltIn;
        double tip = tool.TipM * 500, open = Math.Tan(tool.ConeDegrees / 2 * Math.PI / 180);
        foreach (var (a, _) in shown)
            foreach (var q in new[] { a.Wires[0][0], a.Wires[0][^1] })
            {
                double x = Along(q), up = top - q.Z;
                s.Shape([(x - tip, q.Z), (x - tip - up * open, top), (x + tip + up * open, top), (x + tip, q.Z)], null, Muted, 0.35f, dashed: true);
            }
        foreach (var (a, color) in shown)
        {
            using var line = Stroke(color, Math.Clamp((float)a.DiameterMm * scale, 0.8f, 3));
            foreach (var wire in a.Wires)
            {
                using var path = new SKPath();
                for (int j = 0; j < wire.Length; j++)
                    if (j == 0) path.MoveTo(s.X(Along(wire[j])), s.Y(wire[j].Z)); else path.LineTo(s.X(Along(wire[j])), s.Y(wire[j].Z));
                c.DrawPath(path, line);
            }
        }
        // each group's mark over its highest point
        var said = new List<float>();
        foreach (var (a, color) in shown)
        {
            var peak = a.Wires[0].MaxBy(q => q.Z);
            float x = s.X(Along(peak)), y = s.Y(peak.Z) - 5;
            while (said.Any(v => Math.Abs(v - x) < s.Text.MeasureText(a.Item) + 4)) x += 6;
            said.Add(x);
            s.Say(a.Item, x, y, color: color);
        }
    }

    private static bool IsLeadless(this PackageBody body) => body.LeadZMm <= 0 && body.SlugTMm <= body.LeadTMm;
}
