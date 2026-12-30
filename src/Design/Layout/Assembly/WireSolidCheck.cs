// Bond wires against the solids they are built among: metal that passes through something, and a foot the bonding tool cannot reach.
//
// It reads the RESOLVED wires and solids, what is drawn, meshed and solved. The .wBond's own numbers are not that: resolution sets each
// foot on its pad and leaves the loop where the file has it, so a loop drawn for a lower pad ends inside the die while both its feet are
// right. Everything that reports either finding calls Run (the .c3d check, the .clay check, the layout editor's DRC, the 3D editor and
// every 3D run), so none of them can pass what another refuses.
//
// WHAT IS NO OBSTACLE. The pads a wire lands on. Air. What is there after bonding: a dielectric that stands over a foot and reaches
// below its pad, or over both feet (a mould compound, a glob top). At a foot, whatever rises above the pad by less than a wire diameter:
// the die or board under the pad, its passivation, a mask. A foot under such a film has a warning of its own (C3dWires.CoveredEnd).
//
// THE TOOL is a cone standing on each foot, axis vertical. Only what was there when the wire was bonded can be in its way: every solid but
// a cover over the foot, and the wires before it in array order. A wire of the same array is held to less, that the tool's tip does not
// land on it: the pitch of an array is a rule of its own (foot_pitch), and a cone at full gap would report every array there is.
//
// There is no rule for a low loop. How high a loop must be is a house's statement (loop_height in a .wasm), and what a low one does wrong
// here is touch the die or leave the tool no room at the far foot, which these two find.
//
// THE LANDING an array states (WireArray.StartLanding) is about its circuit model, not about the solids: a foot on a die or a chip has the
// die's thickness in its current's path, a foot on a line or a lead has not. What it stands on is known here. A chip is a part built from
// a layout of its own, not in a board's technology, with something solid under the foot. A line is metal of a board; a lead is a
// package's. Of anything else nothing is said, nor of a foot that is on the plane or nearly.
//
// Cost: bounding boxes first, then steps along the wire no longer than the distance left. 600 wires over a board take milliseconds.
//
// Framework-free. Metres.

using System.Globalization;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Design.ThreeD;
using CircuitRF.Diagnostics;
using CircuitRF.Engine.Em3d;
using CircuitRF.Engine.Mom;
using CircuitRF.WBond;
using Point3 = CircuitRF.Engine.Em3d.Point3;

namespace CircuitRF.Design.Layout.Assembly;

/// <summary>The bonding tool at a foot: a cone <paramref name="TipM"/> wide at the pad, opening by <paramref name="ConeDegrees"/> (the full
/// angle), and the least gap it keeps.</summary>
/// <param name="House">The rule file that stated any of them; null when all are circuitRF's starting values.</param>
public sealed record WireToolLimits(double TipM, double ConeDegrees, double GapM, string? House)
{
    public static readonly WireToolLimits BuiltIn = new(150e-6, 30, 135e-6, null);

    public static WireToolLimits From(WasmFile? rules)
        => rules is null || (rules.CapillaryTipNm, rules.CapillaryConeDegrees, rules.CapillaryGapNm) is (null, null, null) ? BuiltIn
         : new(rules.CapillaryTipNm is > 0 and var t ? t * 1e-9 : BuiltIn.TipM,
               rules.CapillaryConeDegrees is > 0 and < 180 and var c ? c : BuiltIn.ConeDegrees,
               rules.CapillaryGapNm is >= 0 and var g ? g * 1e-9 : BuiltIn.GapM, rules.Name is { Length: > 0 } n ? n : "the .wasm");
}

public enum WireFault { Through, NoRoom, Landing }

/// <summary>What is wrong with the landing an array states; <see cref="None"/>: nothing.</summary>
public enum LandingIssue { None, NotStated, NotAChip, NotALine, Thin, Mixed }

/// <param name="End">Which end: the wires' last points, or their first.</param>
/// <param name="ThicknessM">The chip's, below the foot.</param>
/// <param name="TypedM">The thickness the array states, where that is what is wrong.</param>
/// <param name="Lead">What the feet stand on is a package's lead, not a board's line.</param>
public sealed record LandingFault(bool End, LandingIssue Issue, double ThicknessM, double TypedM, bool Lead)
{
    /// <summary>The landing that would be right; null when no single one is.</summary>
    public BondLanding? Right => Issue == LandingIssue.Mixed ? null : ThicknessM > 0 ? BondLanding.DieOrChip : BondLanding.LineOrLead;
}

/// <summary>One array's worst case of one fault.</summary>
/// <param name="Array">The array as the view names it: <c>U1/DG1</c>, or a drawn wire's name.</param>
/// <param name="Wires">How many of its <paramref name="Total"/> wires have the fault with that object.</param>
/// <param name="Worst">The wire of the worst case, counted from 1.</param>
/// <param name="Object">What it is, in words: <c>U1/XM1</c>.</param>
/// <param name="ValueM">The depth of the metal in it, or the tool's gap to it (negative: they meet).</param>
/// <param name="At">Where.</param>
public sealed record WireSolidFinding(WireFault Fault, string Array, int Wires, int Total, int Worst, string Object, double ValueM, Point3 At,
                                      IReadOnlyList<string> Others, WireToolLimits Tool, bool SameArray = false)
{
    public bool IsError => Fault == WireFault.Through;

    /// <summary>For <see cref="WireFault.Landing"/>: which end, and what is wrong with it.</summary>
    public LandingFault? Landing { get; init; }

    /// <summary>The fault and its size, without the array: a DRC row's text.</summary>
    public string Detail => Fault switch
    {
        WireFault.Through => $"{Um(ValueM)} µm deep in {Object}{Wide}{Also}",
        WireFault.Landing => (Landing!.End ? "End landing" : "Start landing") + Landing.Issue switch
        {
            LandingIssue.NotStated => $" is not set: {Object} is a chip, {Mm(Landing.ThicknessM)} mm thick",
            LandingIssue.NotALine => $" is Line or lead: {Object} is a chip",
            LandingIssue.NotAChip => $" is Die or chip: {Object} is a {(Landing.Lead ? "lead" : "line")}",
            LandingIssue.Thin => $" is {Mm(Landing.TypedM)} mm thick: {Object} is {Mm(Landing.ThicknessM)} mm",
            _ => $": {Wires} of {Total} wires stand on a chip ({Object}), the others on a {(Landing.Lead ? "lead" : "line")}. Split the array",
        },
        _ when SameArray => $"{Um(ValueM)} µm from the wire before, less than the bonding tool's {Um(Tool.TipM)} µm tip needs{Wide}; {Whose}",
        _ => $"{Room} {Object}, {Um(Tool.GapM)} µm needed{Wide}; {Whose}",
    };

    public string Text => Fault == WireFault.Through
        ? (Total > 1 ? $"Bond wires {Array} go through {Object}: " : $"Bond wire {Array} goes through {Object}: ") + $"{Um(ValueM)} µm deep{Wide}{Also}. Raise the loop or move the feet."
        : (Total > 1 ? $"Bond wires {Array}: " : $"Bond wire {Array}: ") + $"{Detail}.";

    private string Wide => Total > 1 ? $" ({Wires} of {Total} wires, worst is wire {Worst})" : "";
    private string Room => ValueM > 0 ? $"the bonding tool has {Um(ValueM)} µm to" : "no room for the bonding tool beside";
    private string Also => Others.Count == 0 ? "" : $"; also through {string.Join(", ", Others.Take(3))}{(Others.Count > 3 ? $" and {Others.Count - 3} more" : "")}";
    private string Whose => Tool.House is { } house ? $"limits from '{house}'" : "a circuitRF starting value, not an assembly house's";

    public Diagnostic ToDiagnostic() => Fault == WireFault.Through
        ? Diagnostic.Create("wire.through-solid", DiagnosticSeverity.Error, "{text}", ("text", Text))
        : Fault == WireFault.Landing ? Diagnostic.Create("wire.landing", DiagnosticSeverity.Warning, "{text}", ("text", Text))
        : Diagnostic.Create("wire.tool-room", DiagnosticSeverity.Warning, "{text}", ("text", Text));

    private static string Um(double m) => (m * 1e6).ToString("0", CultureInfo.InvariantCulture);
    private static string Mm(double m) => (m * 1e3).ToString("0.0##", CultureInfo.InvariantCulture);
}

public static class WireSolidCheck
{
    /// <summary>Contact shallower than this is two surfaces meeting, not one in the other.</summary>
    private const double Touch = 1e-6;

    /// <summary>The faults of a 3D view's wires, as it is drawn: what is turned off (Model) is left out, a package drawn and not solved is not.</summary>
    public static IReadOnlyList<WireSolidFinding> Of(C3dElaboration e) => [.. All(e).Where(f => f.Landing is not { Issue: LandingIssue.None })];

    // The faults, and the landings that are right.
    private static IReadOnlyList<WireSolidFinding> All(C3dElaboration e)
    {
        if (e.Wires.Count == 0) return [];
        bool Kept(string name) => !e.NotModelled.Contains(name) || e.ShownPackageSolids.Contains(name);
        var wires = e.Wires.Where(w => !e.NotModelled.Contains(w.Name)).ToList();
        return Run(wires, [.. e.Solids.Where(s => Kept(s.Name))], [.. e.Sheets.Where(s => Kept(s.Name))], e.Materials, [.. e.Parts, .. e.Packages.Select(p => p.Path)], e.Boards, e.Packages.Select(p => p.Path).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>The faults of a layout's wires, its own and those of what is placed on it, built as its 3D view builds them. Nothing is built for a
    /// layout without wires. <paramref name="notChecked"/> says why wires there are were not read.</summary>
    /// <param name="wires">Its bond wires as they are now; null reads the <c>.wBond</c> beside it.</param>
    public static IReadOnlyList<WireSolidFinding> OfLayout(string clayPath, LayoutView view, WBondDesign? wires, string? workspaceCws, Technology? technology,
                                                           out string? notChecked)
    {
        notChecked = null;
        if ((wires ?? PlacedWires.Read(WBondCell.FindFor(clayPath))) is not { WireCount: > 0 } &&
            !(view.Instances.Count > 0 && PlacedWires.Of(view, Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(clayPath)))!).Wires.Count > 0)) return [];
        var e = LayoutIn3d.Elaborate(clayPath, view, wires, workspaceCws, technology);
        if (e.Wires.Count == 0) notChecked = $"The bond wires were not checked against the parts and the board: {(e.Refusals.Count > 0 ? e.Refusals[0] : e.Warnings.Count > 0 ? e.Warnings[0] : "none could be built")}";
        static string Local(string s) => s.Replace(LayoutIn3d.Root + "/", "", StringComparison.Ordinal);
        notChecked = notChecked is null ? null : Local(notChecked);
        return [.. Of(e).Select(f => f with { Array = Local(f.Array), Object = Local(f.Object), Others = [.. f.Others.Select(Local)] })];
    }

    /// <summary>What the feet of a layout's own arrays stand on, right or wrong now: an end that cannot be told is not in it.</summary>
    public static IReadOnlyList<(string Array, LandingFault End)> LandingsOf(string clayPath, LayoutView view, WBondDesign wires, string? workspaceCws, Technology? technology)
        => wires.WireCount == 0 ? [] : [.. All(LayoutIn3d.Elaborate(clayPath, view, wires, workspaceCws, technology)).Where(f => f.Landing is not null)
                                           .Select(f => (f.Array.Replace(LayoutIn3d.Root + "/", "", StringComparison.Ordinal), f.Landing!))];

    /// <summary>What a 3D run refuses for, or null.</summary>
    public static string? Refusal(IReadOnlyList<WireSolidFinding> found)
        => found.Any(f => f.IsError) ? string.Join(" ", found.Where(f => f.IsError).Select(f => f.Text)) : null;

    /// <param name="wires">Each resolved wire. Its swept solid and its balls are in <paramref name="solids"/> under its name.</param>
    /// <param name="parts">The parts and packages, by the path their solids' names start with: one object each to the reader.</param>
    /// <returns>The faults, and with <paramref name="boards"/> the landings that are right.</returns>
    /// <param name="boards">Of the parts and the placed layouts, by the same path: a board (true), a chip (false), or not to be told. None: landings are not looked at.</param>
    /// <param name="packages">Which of <paramref name="parts"/> are packages.</param>
    public static IReadOnlyList<WireSolidFinding> Run(IReadOnlyList<Em3dWireReport> wires, IReadOnlyList<Em3dSolid> solids, IReadOnlyList<Em3dSheet> sheets,
                                                      IReadOnlyList<Em3dMaterial> materials, IReadOnlyList<string> parts, IReadOnlyDictionary<string, bool?>? boards = null,
                                                      IReadOnlySet<string>? packages = null)
    {
        if (wires.Count == 0) return [];
        var byName = new Dictionary<string, Em3dSolid>(StringComparer.Ordinal);
        foreach (var s in solids) byName.TryAdd(s.Name, s);
        var all = new List<W>(wires.Count);
        var own = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in wires)
        {
            own.Add(r.Name); own.Add(r.Name + "/ball/start"); own.Add(r.Name + "/ball/end");
            if (byName.TryGetValue(r.Name, out var s) && s.Primitive is Em3dSweep sweep) all.Add(new W(r, sweep, all.Count));
        }
        if (all.Count == 0) return [];

        var tools = new Dictionary<object, WireToolLimits>(ReferenceEqualityComparer.Instance);
        WireToolLimits Tool(W w)
        {
            if (w.Report.Process.AssemblyRules.Rules is not { } rules) return WireToolLimits.BuiltIn;
            return tools.TryGetValue(rules, out var t) ? t : tools[rules] = WireToolLimits.From(rules);
        }

        // Only what is near a wire, or near a tool on one of its feet.
        double x0 = all.Min(w => w.Box.X0), y0 = all.Min(w => w.Box.Y0), z0 = all.Min(w => w.Box.Z0), x1 = all.Max(w => w.Box.X1), y1 = all.Max(w => w.Box.Y1), z1 = all.Max(w => w.Box.Z1);
        var longest = parts.OrderByDescending(p => p.Length).ToList();
        var air = materials.Where(m => m is { Epsr: 1, SigmaSm: 0 }).Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        var things = new List<Thing>();
        // Air built after an insulator is a hole in it: a package's lid is a block with the cavity in it.
        // A package that is drawn and not solved has no order of its own; it is listed as it is built.
        var hollows = solids.Select((Solid, At) => (Solid, At)).Where(h => h.Solid.Role == Em3dRole.Air || h.Solid.Role == Em3dRole.Dielectric && air.Contains(h.Solid.Material)).ToList();
        void Add(string name, string material, bool metal, (int Order, int At) built, Func<Shape> shape, (double X0, double Y0, double Z0, double X1, double Y1, double Z1) box)
        {
            double reach = 1e-3;
            if (box.X0 > x1 + reach || box.X1 < x0 - reach || box.Y0 > y1 + reach || box.Y1 < y0 - reach || box.Z1 < z0 - Touch) return;
            string? part = longest.FirstOrDefault(p => name.StartsWith(p + "/", StringComparison.Ordinal));
            // A layout's dielectrics are one board, however many layers it has.
            string group = part ?? (metal ? name : name.LastIndexOf('/') is > 0 and var cut ? name[..(cut + 1)] : name);
            var made = shape();
            things.Add(new Thing(name, material, metal, group, part, made, box)
            {
                Hollows = metal ? [] : [.. hollows.Where(a => (a.Solid.Order, a.At).CompareTo(built) > 0 && Near(Em3dProblem.Bounds(a.Solid.Primitive), box, 0)).Select(a => Shape.Of(a.Solid) is Prism h && made is Prism o ? h.OpenedAs(o) : Shape.Of(a.Solid))],
            });
        }
        foreach (var (s, at) in solids.Select((s, at) => (s, at)))
            if (s.Role != Em3dRole.Air && !own.Contains(s.Name) && s.Labels is null && s.Voxel is null && (s.Role == Em3dRole.Conductor || !air.Contains(s.Material)))
                Add(s.Name, s.Material, s.Role == Em3dRole.Conductor, (s.Order, at), () => Shape.Of(s), Em3dProblem.Bounds(s.Primitive));
        foreach (var s in sheets)
            Add(s.Name, s.Material, true, (s.Order, 0), () => s.Frame is null ? new Prism(s.Outline, s.Holes, s.Z, s.Z) : Mesh.Flat(s), s.WorldBounds());
        var groups = things.GroupBy(t => t.Group, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var hits = new List<Hit>();
        foreach (var w in all)
        {
            var tool = Tool(w);
            foreach (var t in things)
                if (t.Name != w.Report.Start.Pad && t.Name != w.Report.End.Pad && Near(w.Box, t.Box, 0) && !Encloses(t, w) && Through(w, t, groups[t.Group]) is { } deep)
                    hits.Add(new Hit(WireFault.Through, w, t.Group, t.Part ?? t.Name, deep.Depth, deep.At, tool, Part: t.Part is not null));
            foreach (var foot in w.Feet)
                foreach (var t in things)
                    if (t.Name != foot.Pad && t.Box.Z1 > foot.At.Z + w.D && !Encloses(t, w) && Gap(foot.At, w.D, t, tool) is { } gap && gap < tool.GapM)
                        hits.Add(new Hit(WireFault.NoRoom, w, t.Group, t.Part ?? t.Name, gap, foot.At, tool));
        }
        Pairs(all, Tool, hits);

        // One line per array: its worst case, how many wires have the fault, and what else it goes through.
        var totals = all.GroupBy(w => w.Array, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var found = new List<WireSolidFinding>();
        foreach (var g in hits.GroupBy(h => (h.Fault, h.Wire.Array, h.Same)))
        {
            // The wire's own spacing says nothing that a real obstacle at the same array does not say better.
            if (g.Key.Same && hits.Any(h => h.Fault == g.Key.Fault && h.Wire.Array == g.Key.Array && !h.Same)) continue;
            // A die or a part before the board it stands on: a loop too low for one is often too low for both.
            var worst = g.Key.Fault == WireFault.Through ? g.MaxBy(h => (h.Part, h.Value))! : g.MinBy(h => h.Value)!;
            found.Add(new WireSolidFinding(g.Key.Fault, g.Key.Array, g.Where(h => h.Group == worst.Group).Select(h => h.Wire.Index).Distinct().Count(), totals[g.Key.Array], worst.Wire.Member, worst.Object,
                worst.Value, worst.At, g.Key.Fault == WireFault.NoRoom ? [] : [.. g.Where(h => h.Group != worst.Group).GroupBy(h => h.Group).Select(o => o.MaxBy(h => h.Value)!).OrderByDescending(h => h.Value).Select(h => h.Object)],
                worst.Tool, g.Key.Same));
        }
        if (boards is { Count: > 0 }) found.AddRange(Landings(all, solids, boards, packages ?? new HashSet<string>(), totals));
        return [.. found.OrderBy(f => f.Fault).ThenBy(f => f.Array, StringComparer.Ordinal)];
    }

    // ── what a foot stands on, against what its array states ─────────────────

    private static IEnumerable<WireSolidFinding> Landings(List<W> all, IReadOnlyList<Em3dSolid> solids, IReadOnlyDictionary<string, bool?> boards, IReadOnlySet<string> packages,
                                                          Dictionary<string, int> totals)
    {
        var owners = boards.Keys.Concat(packages).OrderByDescending(p => p.Length).ToList();
        var bodies = new Dictionary<string, List<(Prism Shape, bool Solid)>>(StringComparer.Ordinal);
        // What a foot is on: the part's name and the thickness under the foot for a chip, 0 for a line or a lead; null when it cannot be told.
        (string On, double Thickness, bool Lead)? Under(W w, int end)
        {
            var (pad, at) = w.Feet[end];
            if (owners.FirstOrDefault(p => pad.StartsWith(p + "/", StringComparison.Ordinal)) is not { } owner) return null;
            if (packages.Contains(owner)) return IsFlange(owner, pad) ? null : (pad, 0, true);
            if (boards[owner] is not { } board) return null;
            if (board) return (pad, 0, false);
            double top = end == 0 ? w.Report.Start.PadTopM : w.Report.End.PadTopM;
            if (!bodies.TryGetValue(owner, out var body))
                bodies[owner] = body = [.. solids.Where(s => s.Role != Em3dRole.Air && s.Name.StartsWith(owner + "/", StringComparison.Ordinal) && s.Primitive is not Em3dSweep)
                                                 .Select(s => (Shape.Of(s) as Prism, s.Role != Em3dRole.Conductor)).Where(s => s.Item1 is not null).Select(s => (s.Item1!, s.Item2))];
            var below = body.Where(b => b.Shape.Z0 < top - Touch && b.Shape.InPlan(at.X, at.Y) <= 0).ToList();
            return below.Any(b => b.Solid) ? (owner, top - below.Min(b => b.Shape.Z0), false) : null;
        }
        // The metal the dies stand on: the package's largest, at its underside. A wire on it is on the ground.
        bool IsFlange(string package, string pad)
        {
            var metal = solids.Where(s => s.Role == Em3dRole.Conductor && s.Name.StartsWith(package + "/", StringComparison.Ordinal) && s.Primitive is not Em3dSweep)
                              .Select(s => (s.Name, Box: Em3dProblem.Bounds(s.Primitive))).ToList();
            return metal.FirstOrDefault(m => m.Name == pad) is { Name: not null } it && it.Box.Z0 <= metal.Min(m => m.Box.Z0) + Touch
                && metal.All(m => m.Name == pad || Area(m.Box) < 0.99 * Area(it.Box));
            static double Area((double X0, double Y0, double Z0, double X1, double Y1, double Z1) b) => (b.X1 - b.X0) * (b.Y1 - b.Y0);
        }
        foreach (var array in all.Where(w => w.Report.Landing is not null).GroupBy(w => w.Array, StringComparer.Ordinal))
            for (int end = 0; end < 2; end++)
            {
                var feet = array.Where(w => (end == 0 ? w.Report.Landing!.StartHeightNm : w.Report.Landing!.EndHeightNm) > WBondDesign.LandingNoteNm)
                                .Select(w => (Wire: w, On: Under(w, end))).Where(f => f.On is not null).Select(f => (f.Wire, On: f.On!.Value)).ToList();
                if (feet.Count == 0) continue;
                var chips = feet.Where(f => f.On.Thickness > 0).ToList();
                var stated = feet[0].Wire.Report.Landing!;
                var (said, typed) = end == 0 ? (stated.Start, stated.StartNm) : (stated.End, stated.EndNm);
                var (wire, on) = chips.Count > 0 ? chips.MaxBy(f => f.On.Thickness) : feet[0];
                bool mixed = chips.Count > 0 && chips.Count < feet.Count;
                var issue = mixed ? LandingIssue.Mixed
                    : chips.Count == 0 ? said == BondLanding.DieOrChip ? LandingIssue.NotAChip : LandingIssue.None
                    : said is null ? on.Thickness * 1e9 > WBondDesign.LandingNoteNm ? LandingIssue.NotStated : LandingIssue.None
                    : said == BondLanding.LineOrLead ? LandingIssue.NotALine
                    : typed is { } t && t * 1e-9 < 0.9 * on.Thickness ? LandingIssue.Thin : LandingIssue.None;
                yield return new WireSolidFinding(WireFault.Landing, array.Key, mixed ? chips.Count : feet.Count, totals[array.Key], wire.Member, on.On, on.Thickness, wire.Feet[end].At, [], WireToolLimits.BuiltIn)
                    { Landing = new LandingFault(end == 1, issue, on.Thickness, (typed ?? 0) * 1e-9, feet.Any(f => f.On.Lead)) };
            }
    }

    // ── a wire through a solid ──────────────────────────────────────────────

    /// <summary>What stands over a foot was put there after it, when it also reaches below the pad (a glob top on a die), or stands over both feet.</summary>
    private static bool Encloses(Thing t, W w)
    {
        if (t.Metal) return false;
        int over = 0;
        foreach (var f in w.Feet)
        {
            if (!(t.Distance(f.At with { Z = f.At.Z + 1.5 * w.D }) < 0)) continue;
            if (++over == 2 || t.Box.Z0 < f.At.Z - Touch) return true;
        }
        return false;
    }

    private static (double Depth, Point3 At)? Through(W w, Thing t, List<Thing> group)
    {
        (double Depth, Point3 At)? worst = null;
        double along = 0;
        for (int i = 0; i + 1 < w.Path.Count; i++)
        {
            var (a, b) = (w.Path[i], w.Path[i + 1]);
            double length = Dist(a, b);
            // The segment stays off the box: nothing to step through.
            if (length > 0 && Near(BoxOf(a, b, w.R), t.Box, 0))
                for (double s = 0; ;)
                {
                    var p = At(a, b, s / length);
                    double off = t.Distance(p) - w.R;
                    if (off < -Touch && !Seated(w, t, along + s))
                    {
                        double depth = Math.Max(-off, t.Shape is Prism ? Math.Min(Exit(p, t, group), t.ToHollow(p)) + w.R : 0);
                        if (worst is not { } old || depth > old.Depth) worst = (depth, p);
                    }
                    if (s >= length) break;
                    s = Math.Min(length, s + Math.Max(off, w.R / 2));
                }
            along += length;
        }
        return worst;
    }

    /// <summary>At a foot, what the pad lies on or in: no higher over the pad than a wire is thick.</summary>
    private static bool Seated(W w, Thing t, double along)
        => along <= w.StartSeat && t.Box.Z1 <= w.Feet[0].At.Z + w.D || w.Length - along <= w.EndSeat && t.Box.Z1 <= w.Feet[1].At.Z + w.D;

    /// <summary>How far a point inside is from getting out: sideways, or up or down through whatever of the same object is stacked there.</summary>
    private static double Exit(Point3 p, Thing t, List<Thing> group)
    {
        var shape = (Prism)t.Shape;
        double side = -shape.InPlan(p.X, p.Y);
        if (!(side > 0) || p.Z < shape.Z0 || p.Z > shape.Z1) return 0;
        double top = shape.Z1, bottom = shape.Z0;
        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (var g in group)
                if (g.Shape is Prism o && (o.Z1 > top + 1e-12 && o.Z0 <= top + 1e-9 || o.Z0 < bottom - 1e-12 && o.Z1 >= bottom - 1e-9) && o.InPlan(p.X, p.Y) < 0)
                {
                    (top, bottom, grew) = (o.Z0 <= top + 1e-9 ? Math.Max(top, o.Z1) : top, o.Z1 >= bottom - 1e-9 ? Math.Min(bottom, o.Z0) : bottom, true);
                }
        }
        return Math.Min(side, Math.Min(top - p.Z, p.Z - bottom));
    }

    // ── the tool ────────────────────────────────────────────────────────────

    /// <summary>The tool's gap to a solid, or null when the solid is out of its way: below the foot, over it (put there later), or far off.</summary>
    private static double? Gap(Point3 foot, double film, Thing t, WireToolLimits tool)
    {
        double rise = t.Box.Z1 - foot.Z, half = tool.ConeDegrees / 2 * Math.PI / 180, tan = Math.Tan(half), cos = Math.Cos(half);
        double dx = Math.Max(0, Math.Max(t.Box.X0 - foot.X, foot.X - t.Box.X1)), dy = Math.Max(0, Math.Max(t.Box.Y0 - foot.Y, foot.Y - t.Box.Y1));
        if ((Math.Sqrt(dx * dx + dy * dy) - tool.TipM / 2 - rise * tan) * cos >= tool.GapM) return null;
        if (t.Shape is Prism p)
        {
            double off = p.InPlan(foot.X, foot.Y);
            // Inside its opening the wall of that is what is beside the tool. A cavity closed above is put on later.
            foreach (var h in t.Hollows)
                if (h is Prism o && o.InPlan(foot.X, foot.Y) is < 0 and var wall && o.Z0 <= foot.Z + film)
                {
                    if (o.Z1 < p.Z1) return null;
                    off = Math.Max(off, -wall);
                }
            return off <= 0 && p.Z0 > foot.Z + film ? null : (Math.Max(0, off) - tool.TipM / 2 - rise * tan) * cos;
        }
        return t.Shape.ConeGap(foot, film, tool.TipM / 2, tan, cos);
    }

    /// <summary>The least of (distance from the axis − the cone's radius there) along a segment, above the tip's plane. It is convex along a line.</summary>
    internal static double ConeGap(Point3 foot, Point3 a, Point3 b, double tip, double tan, double cos)
    {
        if (a.Z < foot.Z && b.Z < foot.Z) return double.PositiveInfinity;
        if (a.Z < foot.Z) a = At(a, b, (foot.Z - a.Z) / (b.Z - a.Z));
        else if (b.Z < foot.Z) b = At(b, a, (foot.Z - b.Z) / (a.Z - b.Z));
        double F(double t)
        {
            var q = At(a, b, t);
            return (Math.Sqrt((q.X - foot.X) * (q.X - foot.X) + (q.Y - foot.Y) * (q.Y - foot.Y)) - tip - (q.Z - foot.Z) * tan) * cos;
        }
        double lo = 0, hi = 1;
        for (int k = 0; k < 24; k++)
        {
            double m = lo + (hi - lo) / 3, n = hi - (hi - lo) / 3;
            if (F(m) < F(n)) hi = n; else lo = m;
        }
        return Math.Min(F((lo + hi) / 2), Math.Min(F(0), F(1)));
    }

    // ── wires against wires ─────────────────────────────────────────────────

    private static void Pairs(List<W> all, Func<W, WireToolLimits> toolOf, List<Hit> hits)
    {
        // Along x, so a wire meets only its neighbours.
        const double reach = 1e-3;
        var order = all.OrderBy(w => w.Box.X0).ToList();
        for (int i = 0; i < order.Count; i++)
            for (int j = i + 1; j < order.Count && order[j].Box.X0 <= order[i].Box.X1 + reach; j++)
            {
                var (first, second) = order[i].Index < order[j].Index ? (order[i], order[j]) : (order[j], order[i]);
                if (!Near(first.Box, second.Box, reach)) continue;
                bool same = first.Array == second.Array;
                var tool = toolOf(second);
                if (Near(first.Box, second.Box, 0) && Closest(first, second) is var (apart, at) && apart < -Touch)
                    hits.Add(new Hit(WireFault.Through, second, first.Array, same ? $"wire {first.Member} beside it" : $"bond wire {first.Array}", -apart, at, tool));
                double half = tool.ConeDegrees / 2 * Math.PI / 180, tan = Math.Tan(half), cos = Math.Cos(half);
                foreach (var foot in second.Feet)
                {
                    if (same)
                    {
                        // Its own neighbour: the tip alone, against the foot it would land beside.
                        foreach (var f in first.Feet)
                            if (Math.Abs(f.At.Z - foot.At.Z) < first.D && Math.Sqrt(Sq(f.At.X - foot.At.X) + Sq(f.At.Y - foot.At.Y)) is var pitch && pitch < tool.TipM / 2 + first.R)
                                hits.Add(new Hit(WireFault.NoRoom, second, first.Array, "", pitch, foot.At, tool, true));
                        continue;
                    }
                    double gap = double.PositiveInfinity;
                    for (int k = 0; k + 1 < first.Path.Count; k++) gap = Math.Min(gap, ConeGap(foot.At, first.Path[k], first.Path[k + 1], tool.TipM / 2, tan, cos) - first.R);
                    if (gap < tool.GapM) hits.Add(new Hit(WireFault.NoRoom, second, first.Array, $"bond wire {first.Array}", gap, foot.At, tool));
                }
            }
    }

    private static (double Apart, Point3 At) Closest(W a, W b)
    {
        (double Apart, Point3 At) best = (double.PositiveInfinity, default);
        for (int i = 0; i + 1 < a.Path.Count; i++)
        {
            var box = BoxOf(a.Path[i], a.Path[i + 1], a.R);
            for (int j = 0; j + 1 < b.Path.Count; j++)
                if (Near(box, BoxOf(b.Path[j], b.Path[j + 1], b.R), 0))
                {
                    double d = WireGeometry3D.SegmentDistance(In(a.Path[i]), In(a.Path[i + 1]), In(b.Path[j]), In(b.Path[j + 1])) * 1e-12 - a.R - b.R;
                    if (d < best.Apart) best = (d, a.Path[i]);
                }
        }
        return best;
        // Whole picometres: the wire library's points are integers.
        static CircuitRF.WBond.Point3 In(Point3 p) => new((long)Math.Round(p.X * 1e12), (long)Math.Round(p.Y * 1e12), (long)Math.Round(p.Z * 1e12));
    }

    // ── what is compared ────────────────────────────────────────────────────

    private sealed record Hit(WireFault Fault, W Wire, string Group, string Object, double Value, Point3 At, WireToolLimits Tool, bool Same = false, bool Part = false);

    private sealed record Thing(string Name, string Material, bool Metal, string Group, string? Part, Shape Shape, (double X0, double Y0, double Z0, double X1, double Y1, double Z1) Box)
    {
        /// <summary>The air inside it.</summary>
        public IReadOnlyList<Shape> Hollows { get; init; } = [];

        /// <summary>The signed distance to what is left of it.</summary>
        public double Distance(Point3 p)
        {
            double d = Shape.Distance(p);
            foreach (var h in Hollows) d = Math.Max(d, -h.Distance(p));
            return d;
        }

        /// <summary>How far a point in it is from the air inside it.</summary>
        public double ToHollow(Point3 p) => Hollows.Count == 0 ? double.PositiveInfinity : Hollows.Min(h => h.Distance(p));
    }

    /// <summary>A resolved wire: its axis, its half thickness and its two feet (the point under the tool, on the pad).</summary>
    private sealed class W
    {
        public W(Em3dWireReport report, Em3dSweep sweep, int index)
        {
            (Report, Path, Index, D, R) = (report, sweep.Path, index, report.DiameterM, Math.Min(report.Size.Width, report.Size.Height) / 2);
            int cut;
            // A layout's array by its name in the view, a drawn one without its element.
            (Array, Member) = report.Array.Length > 0 && (cut = report.Name.LastIndexOf('/')) > 0 ? (Plain(report.Name[..cut]), report.Member)
                            : (cut = report.Name.LastIndexOf('[')) > 0 && int.TryParse(report.Name.AsSpan(cut + 1, report.Name.Length - cut - 2), out int k) ? (report.Name[..cut], k + 1)
                            : (report.Name, 1);
            for (int i = 0; i + 1 < Path.Count; i++) Length += Dist(Path[i], Path[i + 1]);
            var box = (X0: double.PositiveInfinity, Y0: double.PositiveInfinity, Z0: double.PositiveInfinity, X1: double.NegativeInfinity, Y1: double.NegativeInfinity, Z1: double.NegativeInfinity);
            foreach (var p in Path)
                box = (Math.Min(box.X0, p.X - R), Math.Min(box.Y0, p.Y - R), Math.Min(box.Z0, p.Z - R), Math.Max(box.X1, p.X + R), Math.Max(box.Y1, p.Y + R), Math.Max(box.Z1, p.Z + R));
            Box = box;
            Feet = [Foot(report.Start, Path[0], Path[1]), Foot(report.End, Path[^1], Path[^2])];
            (StartSeat, EndSeat) = ((report.Start.FootLengthM ?? 0) + D, (report.End.FootLengthM ?? 0) + D);
        }

        public Em3dWireReport Report { get; }
        public IReadOnlyList<Point3> Path { get; }
        public int Index { get; }
        public int Member { get; }
        public string Array { get; }
        public double D { get; }
        public double R { get; }
        public double Length { get; }
        public double StartSeat { get; }
        public double EndSeat { get; }
        public (double X0, double Y0, double Z0, double X1, double Y1, double Z1) Box { get; }
        public (string Pad, Point3 At)[] Feet { get; }

        private static (string, Point3) Foot(Em3dWireEnd end, Point3 tip, Point3 heel)
            => (end.Pad, end.Style == BondStyle.Wedge ? new Point3((tip.X + heel.X) / 2, (tip.Y + heel.Y) / 2, end.PadTopM) : tip with { Z = end.PadTopM });

        private static string Plain(string name) => name.StartsWith("wire/", StringComparison.Ordinal) ? name[5..] : name.Replace("/wire/", "/", StringComparison.Ordinal);
    }

    /// <summary>A solid's signed distance: negative inside.</summary>
    private abstract class Shape
    {
        public abstract double Distance(Point3 p);

        /// <summary>The tool's gap to it, or null when it stands over the foot.</summary>
        public virtual double? ConeGap(Point3 foot, double film, double tip, double tan, double cos) => null;

        public static Shape Of(Em3dSolid s) => s.Primitive switch
        {
            Em3dBox b => new Prism([new(b.Min.X, b.Min.Y), new(b.Max.X, b.Min.Y), new(b.Max.X, b.Max.Y), new(b.Min.X, b.Max.Y)], [], b.Min.Z, b.Max.Z),
            Em3dExtrudedPolygon e => new Prism(e.Outline, e.Holes, e.ZBottom, e.ZTop),
            _ => new Mesh(Em3dTessellation.Of(s), closed: true),
        };
    }

    /// <summary>An upright prism: nearly everything a layout makes.</summary>
    private sealed class Prism(IReadOnlyList<Point2> outline, IReadOnlyList<IReadOnlyList<Point2>> holes, double z0, double z1) : Shape
    {
        private readonly Point2[][] _rings = [[.. outline], .. holes.Select(h => h.ToArray())];
        public double Z0 => z0;
        public double Z1 => z1;

        /// <summary>This as a hole in <paramref name="solid"/>: where it comes out at the top or the bottom there is no wall to be near.</summary>
        public Prism OpenedAs(Prism solid) => new(outline, holes, z0 <= solid.Z0 + Touch ? solid.Z0 - 1 : z0, z1 >= solid.Z1 - Touch ? solid.Z1 + 1 : z1);

        public override double Distance(Point3 p)
        {
            double z = Math.Max(z0 - p.Z, p.Z - z1);
            // Far above or below: the outline cannot bring it nearer.
            if (z > 100e-6) return z;
            double d = InPlan(p.X, p.Y);
            return z <= 0 && d <= 0 ? Math.Max(z, d) : Math.Sqrt(Sq(Math.Max(0, z)) + Sq(Math.Max(0, d)));
        }

        /// <summary>The distance to the outline or a hole's edge, negative inside.</summary>
        public double InPlan(double x, double y)
        {
            double best = double.PositiveInfinity;
            bool inside = false;
            foreach (var ring in _rings)
                for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
                {
                    double ax = ring[j].X, ay = ring[j].Y, dx = ring[i].X - ax, dy = ring[i].Y - ay, l2 = dx * dx + dy * dy;
                    double t = l2 > 0 ? Math.Clamp(((x - ax) * dx + (y - ay) * dy) / l2, 0, 1) : 0;
                    best = Math.Min(best, Sq(ax + t * dx - x) + Sq(ay + t * dy - y));
                    if (ring[i].Y > y != ay > y && x < (ax - ring[i].X) * (y - ring[i].Y) / (ay - ring[i].Y) + ring[i].X) inside = !inside;
                }
            return inside ? -Math.Sqrt(best) : Math.Sqrt(best);
        }
    }

    /// <summary>Anything else, by its triangles.</summary>
    private sealed class Mesh(Em3dTriangleMesh mesh, bool closed) : Shape
    {
        private readonly (Point3 A, Point3 B, Point3 C)[] _faces = [.. mesh.Triangles.Select(t => (mesh.Vertices[t.A], mesh.Vertices[t.B], mesh.Vertices[t.C]))];

        /// <summary>A sheet that is not horizontal. It has no inside, so a wire is in it when its metal reaches it.</summary>
        public static Mesh Flat(Em3dSheet s)
        {
            var solid = Em3dTessellation.Of(new Em3dSolid(s.Name, s.Material, Em3dRole.Conductor, new Em3dExtrudedPolygon(s.Outline, s.Holes, s.Z, s.Z + 1e-9), 0));
            return new Mesh(solid with { Vertices = [.. solid.Vertices.Select(v => s.Frame!.World(v.X, v.Y, v.Z))] }, closed: false);
        }

        public override double Distance(Point3 p)
        {
            double best = double.PositiveInfinity;
            bool inside = false;
            foreach (var (a, b, c) in _faces)
            {
                best = Math.Min(best, ToTriangle(p, a, b, c));
                if (closed && Crosses(p, a, b, c) is { } z && z > p.Z) inside = !inside;
            }
            return inside ? -Math.Sqrt(best) : Math.Sqrt(best);
        }

        public override double? ConeGap(Point3 foot, double film, double tip, double tan, double cos)
        {
            double best = double.PositiveInfinity;
            foreach (var (a, b, c) in _faces)
            {
                if (Crosses(foot, a, b, c) is { } z && z > foot.Z + film) return null;
                best = Math.Min(best, Math.Min(WireSolidCheck.ConeGap(foot, a, b, tip, tan, cos), Math.Min(WireSolidCheck.ConeGap(foot, b, c, tip, tan, cos), WireSolidCheck.ConeGap(foot, c, a, tip, tan, cos))));
            }
            return double.IsPositiveInfinity(best) ? null : best;
        }

        /// <summary>Where the vertical through a point meets a triangle. Half-open, so an edge two triangles share is met once.</summary>
        private static double? Crosses(Point3 p, Point3 a, Point3 b, Point3 c)
        {
            bool inside = false;
            foreach (var (s, e) in new[] { (a, b), (b, c), (c, a) })
                if (s.Y > p.Y != e.Y > p.Y && p.X < (e.X - s.X) * (p.Y - s.Y) / (e.Y - s.Y) + s.X) inside = !inside;
            double area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
            if (!inside || area == 0) return null;
            double u = ((p.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (p.Y - a.Y)) / area, v = ((b.X - a.X) * (p.Y - a.Y) - (p.X - a.X) * (b.Y - a.Y)) / area;
            return a.Z + u * (b.Z - a.Z) + v * (c.Z - a.Z);
        }

        /// <summary>The squared distance to a triangle.</summary>
        private static double ToTriangle(Point3 p, Point3 a, Point3 b, Point3 c)
        {
            var (ab, ac, ap) = (Sub(b, a), Sub(c, a), Sub(p, a));
            var n = new Point3(ab.Y * ac.Z - ab.Z * ac.Y, ab.Z * ac.X - ab.X * ac.Z, ab.X * ac.Y - ab.Y * ac.X);
            double nn = Dot(n, n);
            if (nn > 0)
            {
                double u = Dot(new Point3(ap.Y * ac.Z - ap.Z * ac.Y, ap.Z * ac.X - ap.X * ac.Z, ap.X * ac.Y - ap.Y * ac.X), n) / nn;
                double v = Dot(new Point3(ab.Y * ap.Z - ab.Z * ap.Y, ab.Z * ap.X - ab.X * ap.Z, ab.X * ap.Y - ab.Y * ap.X), n) / nn;
                if (u >= 0 && v >= 0 && u + v <= 1) return Sq(Dot(ap, n)) / nn;
            }
            return Math.Min(ToSegment(p, a, b), Math.Min(ToSegment(p, b, c), ToSegment(p, c, a)));
        }

        private static double ToSegment(Point3 p, Point3 a, Point3 b)
        {
            var (ab, ap) = (Sub(b, a), Sub(p, a));
            double l2 = Dot(ab, ab);
            var q = Sub(p, At(a, b, l2 > 0 ? Math.Clamp(Dot(ap, ab) / l2, 0, 1) : 0));
            return Dot(q, q);
        }
    }

    private static bool Near((double X0, double Y0, double Z0, double X1, double Y1, double Z1) a, (double X0, double Y0, double Z0, double X1, double Y1, double Z1) b, double by)
        => a.X0 <= b.X1 + by && b.X0 <= a.X1 + by && a.Y0 <= b.Y1 + by && b.Y0 <= a.Y1 + by && a.Z0 <= b.Z1 + by && b.Z0 <= a.Z1 + by;

    private static (double X0, double Y0, double Z0, double X1, double Y1, double Z1) BoxOf(Point3 a, Point3 b, double r)
        => (Math.Min(a.X, b.X) - r, Math.Min(a.Y, b.Y) - r, Math.Min(a.Z, b.Z) - r, Math.Max(a.X, b.X) + r, Math.Max(a.Y, b.Y) + r, Math.Max(a.Z, b.Z) + r);

    private static Point3 At(Point3 a, Point3 b, double t) => new(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y), a.Z + t * (b.Z - a.Z));
    private static Point3 Sub(Point3 a, Point3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    private static double Dot(Point3 a, Point3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    private static double Dist(Point3 a, Point3 b) => Math.Sqrt(Dot(Sub(a, b), Sub(a, b)));
    private static double Sq(double v) => v * v;
}
