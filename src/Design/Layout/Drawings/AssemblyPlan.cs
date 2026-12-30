// What a packaging house needs to know to build a package's inside, read off the placed layout: every part's place and size, every wire group's
// feet, pitch, span and loop, all from one datum, the package's centre. The sheets are drawn from it (AssemblyDrawing, in src/Render).
using System.Globalization;
using CircuitRF.Core.Packages;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.WBond;

namespace CircuitRF.Design.Layout.Drawings;

/// <summary>A box in the package's frame, millimetres.</summary>
public readonly record struct MmBox(double X0, double Y0, double X1, double Y1)
{
    public double W => X1 - X0;
    public double H => Y1 - Y0;
    public double Cx => (X0 + X1) / 2;
    public double Cy => (Y0 + Y1) / 2;
    public bool Has(double x, double y, double slack = 1e-6) => x >= X0 - slack && x <= X1 + slack && y >= Y0 - slack && y <= Y1 + slack;
    public MmBox With(double x, double y) => new(Math.Min(X0, x), Math.Min(Y0, y), Math.Max(X1, x), Math.Max(Y1, y));
    public MmBox With(MmBox b) => With(b.X0, b.Y0).With(b.X1, b.Y1);
    public static readonly MmBox Empty = new(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);

    /// <summary>How far from (<paramref name="x"/>, <paramref name="y"/>) inside it to its edge, going (<paramref name="ux"/>, <paramref name="uy"/>).</summary>
    public double Edge(double x, double y, double ux, double uy)
    {
        double tx = ux > 1e-9 ? (X1 - x) / ux : ux < -1e-9 ? (X0 - x) / ux : double.PositiveInfinity;
        double ty = uy > 1e-9 ? (Y1 - y) / uy : uy < -1e-9 ? (Y0 - y) / uy : double.PositiveInfinity;
        return Math.Min(tx, ty);
    }
}

public sealed record AssemblyPad(string Name, MmBox Box);

/// <summary>A die or a chip in the package.</summary>
/// <param name="Item">Its number on the drawing.</param>
/// <param name="Name">Its cell: what it is ordered as.</param>
/// <param name="What">What its schematic says it is; empty where it says nothing.</param>
/// <param name="RestsMm">What it stands on, above the flange.</param>
/// <param name="Turn">Degrees its cell is turned from the package's own axes, counter-clockwise.</param>
public sealed record AssemblyPart(int Item, string Ref, string Name, string What, MmBox Box, double ThickMm, double RestsMm, double Turn, IReadOnlyList<AssemblyPad> Pads);

/// <summary>Where one end of a wire group lands.</summary>
/// <param name="On">The part's pad, or the lead.</param>
/// <param name="Pad">The metal it lands on; null where that is not known.</param>
/// <param name="ToPadEdgeMm">From the foot to the metal's edge on the wire's own side: the edge the wire leaves over.</param>
/// <param name="ToPartEdgeMm">The same to the part's edge; NaN on a lead.</param>
/// <param name="BehindMm">From the foot to the metal's edge behind it.</param>
public sealed record AssemblyFoot(string On, AssemblyPart? Part, MmBox? Pad, double ToPadEdgeMm, double ToPartEdgeMm, double BehindMm, double HeightMm)
{
    /// <summary>Whether the wire is drawn to another height than the top of the part it lands on.</summary>
    public bool OffItsPart => Part is { } p && Math.Abs(p.RestsMm + p.ThickMm - HeightMm) > 0.05;
}

/// <summary>One group of like wires.</summary>
/// <param name="Item">Its mark on the drawing: its name, or a letter where the names are long or not all different.</param>
/// <param name="Wires">Each wire's points: x and y in the package's frame, z above the flange, millimetres.</param>
/// <param name="PitchMm">Between neighbours; the least and the most where they differ.</param>
public sealed record AssemblyWires(string Item, string Name, double DiameterMm, string Material, AssemblyFoot From, AssemblyFoot To,
                                   double PitchMm, double PitchMaxMm, double SpanMm, double LoopMm, double LengthMm, IReadOnlyList<(double X, double Y, double Z)[]> Wires)
{
    public int Count => Wires.Count;
    /// <summary>Asked for as low as possible: the sheets say so beside its height.</summary>
    public bool AsLowAsPossible { get; init; }
    /// <summary>The way a wire runs in plan, from its first foot.</summary>
    public (double X, double Y) Along
    {
        get
        {
            var (a, b) = (Wires[0][0], Wires[0][^1]);
            double l = Math.Max(1e-12, Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y)));
            return ((b.X - a.X) / l, (b.Y - a.Y) / l);
        }
    }
}

public sealed record AssemblyPlan(string Name, PackageBody Package, IReadOnlyList<AssemblyPart> Parts, IReadOnlyList<AssemblyWires> Wires)
{
    /// <summary>What the sheets write lengths in.</summary>
    public SheetUnit Unit { get; init; } = SheetUnit.Mm;

    /// <summary>The start of the names of the wire groups a side view shows, with the parts they land on; null for all. Marks, colours and the bonding
    /// order stay the whole package's.</summary>
    public string? Only { get; init; }
    public bool Shows(AssemblyWires a) => Only is null || a.Name.StartsWith(Only, StringComparison.OrdinalIgnoreCase);

    /// <summary>The board the package stands on: its outline with any opening, and its top copper. Empty where the layout draws none.</summary>
    public IReadOnlyList<(double X, double Y)[][]> Board { get; init; } = [];
    public IReadOnlyList<(double X, double Y)[][]> Copper { get; init; } = [];

    /// <summary>All of it a quarter turn counter-clockwise: what stood at the left is at the bottom. Places, sizes and turns are then the drawing's, so
    /// a sheet's dimensions and its tables agree with its picture.</summary>
    public AssemblyPlan Turned()
    {
        static (double, double)[] Ring((double X, double Y)[] r) => [.. r.Select(q => (-q.Y, q.X))];
        static MmBox Box(MmBox b) => new(-b.Y1, b.X0, -b.Y0, b.X1);
        static (decimal, decimal)[] Edge(IEnumerable<(decimal X, decimal Y)> r) => [.. r.Select(q => (-q.Y, q.X))];
        var p = Package;
        var body = p with
        {
            BodyXMm = p.BodyYMm, BodyYMm = p.BodyXMm, SlugXMm = p.SlugYMm, SlugYMm = p.SlugXMm, WindowMm = (p.WindowMm.Y, p.WindowMm.X), CavityMm = (p.CavityMm.Y, p.CavityMm.X), Pad = p.Pad is { } pad ? Edge(pad) : null,
            Leads = [.. p.Leads.Select(l => l with { Side = Next(l.Side), End = Next(l.End), CentreMm = l.Side is SmtSide.Left or SmtSide.Right ? -l.CentreMm : l.CentreMm, Plan = Edge(l.Plan), Bond = Edge(l.Bond) })],
        };
        var parts = Parts.ToDictionary(q => q.Item, q => q with { Box = Box(q.Box), Turn = (q.Turn + 90) % 360, Pads = [.. q.Pads.Select(a => a with { Box = Box(a.Box) })] });
        AssemblyFoot Foot(AssemblyFoot f) => f with { Part = f.Part is { } on ? parts[on.Item] : null, Pad = f.Pad is { } metal ? Box(metal) : null };
        return this with
        {
            Package = body, Parts = [.. Parts.Select(q => parts[q.Item])],
            Wires = [.. Wires.Select(a => a with { From = Foot(a.From), To = Foot(a.To), Wires = [.. a.Wires.Select(w => w.Select(q => (-q.Y, q.X, q.Z)).ToArray())] })],
            Board = [.. Board.Select(a => a.Select(Ring).ToArray())], Copper = [.. Copper.Select(a => a.Select(Ring).ToArray())],
        };

        static SmtSide Next(SmtSide s) => s switch { SmtSide.Left => SmtSide.Bottom, SmtSide.Bottom => SmtSide.Right, SmtSide.Right => SmtSide.Top, _ => SmtSide.Left };
    }

    /// <summary>Reads the first package <paramref name="view"/> places and what stands inside it, or says why there is no drawing.</summary>
    /// <param name="what">What a part is, by its reference.</param>
    /// <param name="unit">Null for the technology's own.</param>
    public static (AssemblyPlan? Plan, string? Refusal) Of(LayoutView view, string clayPath, Technology? tech, Func<string, string?>? what = null, SheetUnit? unit = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        string name = Path.GetFileNameWithoutExtension(clayPath);
        var packages = PlacedPackages.Of(view, clayPath, tech);
        // a board that places the packaged part: what is in the package is the part's, the board and its copper this layout's
        AssemblyPlan? part = null;
        if (packages.FirstOrDefault(p => !p.Path.Contains('/')) is not { } pkg)
        {
            if (packages.OrderBy(p => p.Path.Count(ch => ch == '/')).FirstOrDefault() is not { } deeper) return (null, $"'{name}' places no package.");
            pkg = deeper;
            string first = pkg.Path[..pkg.Path.IndexOf('/')];
            int at = view.Instances.Select((inst, i) => (inst, i)).Where(q => LayoutDesignFlatten.PathOf(q.inst, q.i) == first).Select(q => q.i).DefaultIfEmpty(-1).First();
            if (at < 0 || CellLayoutResolver.Resolve(view.Instances[at], Path.GetDirectoryName(Path.GetFullPath(clayPath))!, tech).ResolvedCellDir is not { } dir || PlacedWires.ClayOf(dir) is not { } clay)
                return (null, $"'{name}' places no package.");
            var (made, refusal) = Of(LayoutPersistence.LoadFromFile(clay), clay, tech, p => what?.Invoke($"{first}/{p}"), unit ?? SheetUnit.For(tech, view));
            if (made is null) return (null, refusal);
            part = made;
        }
        var inside = PackageBonds.PartsOf(view, clayPath, tech).Parts.Where(p => p.Package?.Path == pkg.Path && !p.Path.Contains('/')).ToList();
        if (inside.Count == 0 && part is null) return (null, $"Nothing stands inside {pkg.Path}.");
        double perMm = 1000.0 * view.DbuPerMicron;
        var (cos, sin) = LayoutAngle.CosSin(pkg.Placement.RotationDegrees);
        int mirror = pkg.Placement.MirrorX ? -1 : 1;

        // the other way round from PlacedPackage.At
        (double X, double Y) In(double x, double y)
        {
            double dx = (x - pkg.Placement.X) / perMm / pkg.Placement.Mag, dy = (y - pkg.Placement.Y) / perMm / pkg.Placement.Mag;
            return (mirror * (dx * cos + dy * sin), -dx * sin + dy * cos);
        }
        MmBox Box(IEnumerable<(double X, double Y)> pts) => pts.Select(q => In(q.X, q.Y)).Aggregate(MmBox.Empty, (b, q) => b.With(q.X, q.Y));
        double top = (double)pkg.Body.PadTopMm;

        var parts = new List<AssemblyPart>();
        foreach (var p in inside)
        {
            var box = Box(p.Outline.SelectMany(r => r).Select(q => ((double)q.X, (double)q.Y)));
            var pads = new List<AssemblyPad>();
            if (File.Exists(p.Clay))
            {
                var cell = LayoutPersistence.LoadFromFile(p.Clay);
                foreach (var pin in cell.Pins)
                    if (cell.Shapes.Where(s => s.Layer.Equals(pin.Layer) && s is not LabelShape).Select(ViaLanding.PathsOf)
                            .FirstOrDefault(r => r.Any(q => Clipper2Lib.Clipper.PointInPolygon(new(pin.X, pin.Y), q) != Clipper2Lib.PointInPolygonResult.IsOutside)) is { } metal)
                        pads.Add(new AssemblyPad(pin.Name, Box(metal.SelectMany(r => r).Select(q =>
                        {
                            var (x, y) = LayoutInstanceTransform.TransformPoint(q.X, q.Y, p.Placement, 0, 0);
                            return ((double)x, (double)y);
                        }))));
            }
            double turn = ((p.Placement.RotationDegrees - pkg.Placement.RotationDegrees) * mirror % 360 + 360) % 360;
            string cellName = Path.GetFileNameWithoutExtension(p.Clay);
            parts.Add(new AssemblyPart(parts.Count + 1, p.Path, cellName, what?.Invoke(p.Path) ?? "", box, (p.TopNm - p.RestsNm) / 1e6, p.RestsNm / 1e6 - top, turn, pads));
        }

        IReadOnlyList<(double X, double Y)[][]> board = [], copper = [];
        if (tech is not null)
        {
            var top_ = tech.Stackup?.Layers.FirstOrDefault(l => l.Kind == StackupKind.Conductor)?.DrawingLayers.ToHashSet() ?? [];
            copper = [.. Em.EmGeometry.Flatten(view, clayPath, tech).Shapes.Where(s => s is not (LabelShape or BitmapShape) && top_.Contains(s.Layer))
                          .Select(s => ViaLanding.PathsOf(s).Select(r => r.Select(q => In(q.X, q.Y)).ToArray()).ToArray())];
            var outline = Em3d.Em3dGenerator.BoardOutlineLayers(tech);
            var openings = BoardShape.OpeningsOf(view.Shapes, view.Instances, Path.GetDirectoryName(Path.GetFullPath(clayPath))!, tech, view.DbuPerMicron)
                               .Select(o => o.Outer.Select(q => In(q.X, q.Y)).ToArray()).ToArray();
            board = [.. BoardShape.Read([.. view.Shapes.Where(s => outline.Contains(s.Layer))], tech, 1.0).Regions.Select(r => (((double, double)[][])[r.Outer.Select(q => In(q.X, q.Y)).ToArray(), .. openings]))];
        }

        if (part is not null) return (part with { Name = name, Board = board, Copper = copper }, null);

        var groups = new List<AssemblyWires>();
        var design = PlacedWires.Read(WBondCell.FindFor(clayPath));
        // the design's names where they fit on a drawing, letters where they do not
        bool named = design is not null && design.Arrays.All(a => a.Name.Length is > 0 and <= 6) && design.Arrays.Select(a => a.Name).Distinct().Count() == design.Arrays.Count;
        foreach (var a in design?.Arrays ?? [])
        {
            if (a.Wires.Count == 0 || a.Wires[0].Points.Count < 2) continue;
            double floor = (a.PlaneZNm ?? 0) / 1e6;
            double nm = view.DbuPerMicron / 1000.0;
            var wires = a.Wires.Select(w => w.Points.Select(q => { var (x, y) = In(q.X * nm, q.Y * nm); return (X: x, Y: y, Z: q.Z / 1e6 - floor); }).ToArray()).ToList();
            var (f, l) = (wires[0][0], wires[0][^1]);
            double span = Math.Max(1e-9, Math.Sqrt((l.X - f.X) * (l.X - f.X) + (l.Y - f.Y) * (l.Y - f.Y))), ux = (l.X - f.X) / span, uy = (l.Y - f.Y) / span;
            AssemblyFoot Foot((double X, double Y, double Z) at, double dx, double dy)
            {
                // the highest part under it, whatever height the wire is stored at: a foot inside a die's outline is not on the flange
                foreach (var p in parts.OrderByDescending(q => q.RestsMm + q.ThickMm))
                    if (p.Box.Has(at.X, at.Y))
                    {
                        var pad = p.Pads.Where(q => q.Box.Has(at.X, at.Y)).OrderBy(q => q.Box.W * q.Box.H).FirstOrDefault();
                        return new AssemblyFoot(pad is { Name.Length: > 0 } ? $"{p.Ref} pad {pad.Name}" : p.Ref, p, pad?.Box, pad?.Box.Edge(at.X, at.Y, dx, dy) ?? double.NaN, p.Box.Edge(at.X, at.Y, dx, dy),
                                                pad?.Box.Edge(at.X, at.Y, -dx, -dy) ?? double.NaN, at.Z);
                    }
                foreach (var lead in pkg.Body.Leads)
                {
                    var land = lead.Bond.Aggregate(MmBox.Empty, (b, q) => b.With((double)q.X, (double)q.Y));
                    if (land.Has(at.X, at.Y, 1e-3)) return new AssemblyFoot($"Lead {lead.Name}", null, land, land.Edge(at.X, at.Y, dx, dy), double.NaN, land.Edge(at.X, at.Y, -dx, -dy), at.Z);
                }
                return new AssemblyFoot("Flange", null, null, double.NaN, double.NaN, double.NaN, at.Z);
            }
            var gaps = wires.Zip(wires.Skip(1), (p, q) => Math.Sqrt(Math.Pow(q[0].X - p[0].X, 2) + Math.Pow(q[0].Y - p[0].Y, 2))).DefaultIfEmpty(0).ToArray();
            groups.Add(new AssemblyWires(named ? a.Name : Letter(groups.Count), a.Name, a.Wires[0].DiameterNm / 1e6, a.Wires[0].Material, Foot(f, ux, uy), Foot(l, -ux, -uy), gaps.Min(), gaps.Max(), span,
                                         a.Wires.Average(w => w.LoopHeightNm) / 1e6, a.Wires.Average(w => w.PathLengthMetres()) * 1e3, wires) { AsLowAsPossible = a.AsLowAsPossible });
        }
        return (new AssemblyPlan(name, pkg.Body, parts, groups) { Unit = unit ?? SheetUnit.For(tech, view), Board = board, Copper = copper }, null);
    }

    /// <summary>What each part placed in a cell is: a transistor's model and size, a capacitor's value.</summary>
    /// <param name="netlist">The same bench elaborated: where a value is an expression, what it comes to.</param>
    public static IReadOnlyDictionary<string, string> WhatOf(Core.Design.Library library, Core.Design.TestBench bench, Core.Elaboration.ElaboratedNetlist netlist)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(bench);
        ArgumentNullException.ThrowIfNull(netlist);
        var said = new Dictionary<string, string>(StringComparer.Ordinal);
        var values = netlist.Components.GroupBy(c => c.InstancePath).ToDictionary(g => g.Key, g => g.First().Parameters, StringComparer.Ordinal);
        foreach (var placed in bench.Instances)
        {
            if (library.Cells.FirstOrDefault(c => c.Name == placed.Reference) is not { } cell) continue;
            string? Of(Core.Design.Instance i)
            {
                string? Text(string name) => i.Overrides.FirstOrDefault(o => o.Name == name)?.Expression.Trim('"');
                if (i.Reference == "C")
                    return "Capacitor" + (values.TryGetValue($"{placed.InstanceName}.{i.InstanceName}", out var v) && v.TryGetValue("C", out var f) && f.Kind == Core.Expressions.ValueKind.Real ? ", " + SheetValue.Of(f.AsReal(), "F") : "");
                if (i.Reference is "R" or "L" or "Short" || library.Cells.Any(c => c.Name == i.Reference)) return null;
                return Text("File") is { Length: > 0 } file ? $"{Path.GetFileNameWithoutExtension(file)}" + (Text("N") is { } n ? $", N = {n}" : "") : i.Reference;
            }
            if (cell.Instances.Select(Of).Where(s => s is not null).Distinct().ToArray() is { Length: > 0 and <= MostSaid } all) said[placed.InstanceName] = string.Join("; ", all);
        }
        return said;
    }

    // a cell of more parts than this is a die drawn as its circuit, which names nothing it is ordered as
    private const int MostSaid = 2;

    // I and O are left out: they read as numbers
    private static string Letter(int i)
    {
        const string All = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        return i < All.Length ? All[i].ToString() : All[i / All.Length - 1] + All[i % All.Length].ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>A part's value as a parts list writes it: 1.2e-11 F is 12 pF.</summary>
public static class SheetValue
{
    public static string Of(double v, string unit)
    {
        foreach (var (k, prefix) in new[] { (1e6, "M"), (1e3, "k"), (1, ""), (1e-3, "m"), (1e-6, "µ"), (1e-9, "n"), (1e-12, "p") })
            if (Math.Abs(v) >= k * 0.99999 || (k == 1e-12 && Math.Abs(v) >= 1e-15)) return string.Create(CultureInfo.InvariantCulture, $"{v / k:0.###} {prefix}{unit}");
        return string.Create(CultureInfo.InvariantCulture, $"{v:0.###e0} {unit}");
    }
}
