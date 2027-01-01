using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.ThreeD;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine.Em3d;
using CircuitRF.Engine.Mom;

namespace CircuitRF.Design.Plugins;

/// <summary>
/// The 3D view of a package on its board, ready to solve (<c>derive.ports3d</c>, <c>plugins.md</c> §6.3): the board ends where the leads' lines
/// do, on two sides, or on all four where the bias leads leave the package's ends; each line is fed there by a wave or a wall port on the air box, its reference plane moved to the edge of the board's opening, or by a lumped sheet under its end, and each
/// bond pad of the parts inside has a lumped port from the metal under its die to its underside.
/// </summary>
public static class PackageView3d
{
    private const double BoardMarginMm = 3, RegionHeights = 8, OfGap = 0.45;

    /// <summary>Draws the board's outline: on a side with lines to their ends, on any other <see cref="BoardMarginMm"/> past the parts.
    /// The refusal when it cannot; an outline drawn already is left alone.</summary>
    public static string? EndBoardAtLines(string clayPath, string package)
    {
        var (layout, tech, pkg) = Read(clayPath, package);
        if (tech is null || Em3dGenerator.BoardOutlineLayers(tech) is not { Count: > 0 } keys)
            return "The PCB technology names no board outline layer, so the 3D view's ports are sheets under the lines.";
        if (pkg is null) return $"The layout places no {package}, so the 3D view's ports are sheets under the lines.";
        layout.Shapes.RemoveAll(s => s.Generated == BoardShape.ModuleEdgeTag);   // the one an earlier size had
        if (layout.Shapes.Any(s => keys.Contains(s.Layer) && !BoardShape.IsPackageOpening(s))) return null;
        var ends = layout.Shapes.OfType<LabelShape>().Where(l => l.IsPort).ToList();
        if (ends.Count < 2) return "The layout has no lines to end the board at.";

        string dir = Path.GetDirectoryName(clayPath)!;
        var all = Bbox.Empty;
        foreach (var inst in layout.Instances) all = all.Union(CellHierarchy.InstanceBbox(inst, dir));
        long margin = (long)Math.Round(BoardMarginMm * 1000 * layout.DbuPerMicron);
        var opening = Opening(pkg, layout.DbuPerMicron);
        long Edge(Func<LabelShape, bool> on, Func<LabelShape, long> at, long otherwise, bool high)
            => ends.Where(on).Select(at).ToList() is { Count: > 0 } o ? high ? o.Max() : o.Min() : otherwise;
        // a line runs off the board on x where it ends beyond the opening on x alone; one clear of a corner leaves by the leads' own way
        bool alongX = AlongX(pkg, layout.DbuPerMicron);
        bool OffX(LabelShape e) => (e.X < opening.MinX || e.X > opening.MaxX) && (alongX || e.Y >= opening.MinY && e.Y <= opening.MaxY);
        bool OffY(LabelShape e) => !OffX(e) && (e.Y < opening.MinY || e.Y > opening.MaxY);
        var box = new Bbox(Edge(e => OffX(e) && e.X < opening.MinX, e => e.X, all.MinX - margin, false), Edge(e => OffY(e) && e.Y < opening.MinY, e => e.Y, all.MinY - margin, false),
                           Edge(e => OffX(e) && e.X > opening.MaxX, e => e.X, all.MaxX + margin, true), Edge(e => OffY(e) && e.Y > opening.MaxY, e => e.Y, all.MaxY + margin, true));
        layout.Shapes.Add(new RectShape { Layer = tech.Layers.Select(l => l.Key).First(keys.Contains), X1 = box.MinX, Y1 = box.MinY, X2 = box.MaxX, Y2 = box.MaxY, Generated = BoardShape.ModuleEdgeTag });
        LayoutPersistence.SaveToFile(clayPath, layout);
        return null;
    }

    /// <summary>Feeds <paramref name="doc"/>, New 3D View from Layout's document for the layout beside it, and says what could not be.</summary>
    public static IReadOnlyList<string> Feed(C3dDocument doc, string clayPath, string c3dPath, string package, Em3dPortKind kind)
    {
        var notes = new List<string>();
        var (layout, tech, pkg) = Read(clayPath, package);
        if (pkg is null || tech is null) { notes.Add($"3D view: the layout places no {package}."); return notes; }
        int dbu = doc.DbuPerMicron;
        var opening = Opening(pkg, dbu);

        double per = C3dLowering.Metres(1, dbu);
        var metal = Metal(doc, clayPath, c3dPath);
        if (Ground(doc, metal, layout, tech, pkg) is { } no) { notes.Add(no); return notes; }

        // the lines' ends: each came as a sheet as wide as its line, from the ground under it up to it. Lines close to each other keep those: wave
        // ports a fraction of a millimetre apart share their fields, and the answer makes power
        var fed = kind == Em3dPortKind.Lumped ? [] : doc.Ports.Where(p => p.Kind == Em3dPortKind.Lumped && p.Plane is C3dPlane.YZ or C3dPlane.XZ && !p.Turned).ToList();
        foreach (var face in fed.GroupBy(p => (p.Plane, p.Offset)))
        {
            var (from, to) = face.Key.Plane == C3dPlane.YZ ? (opening.MinX, opening.MaxX) : (opening.MinY, opening.MaxY);
            var lines = face.OrderBy(p => p.Rect.Min.U).ToList();
            var spans = lines.Select(p => (Lo: p.Rect.Min.U, Hi: p.Rect.Min.U + p.Rect.Size.U)).ToList();
            for (int i = 0; i < lines.Count; i++)
            {
                var (p, (lo, hi)) = (lines[i], spans[i]);
                long h = p.Rect.Size.V, bottom = p.Rect.Min.V;
                double side = RegionHeights * h;
                if (i > 0) side = Math.Min(side, OfGap * (lo - spans[i - 1].Hi));
                if (i + 1 < lines.Count) side = Math.Min(side, OfGap * (spans[i + 1].Lo - hi));
                long more = kind == Em3dPortKind.Wave ? (long)side : 0;
                p.Kind = kind;
                p.Rect = new C3dRect { Min = new C3dPoint2(lo - more, bottom), Size = new C3dPoint2(hi - lo + 2 * more, kind == Em3dPortKind.Wave ? (long)(RegionHeights * h) : 2 * h) };
                p.DeembedUm = Math.Round(Math.Max(0, p.Offset < from ? from - p.Offset : p.Offset - to) / (double)dbu, 3);
            }
        }
        if (fed.Count > 0) EndAirBoxAt(doc, [.. fed.Select(p => (p.Plane == C3dPlane.YZ, p.Offset > (p.Plane == C3dPlane.YZ ? opening.MinX : opening.MinY))).Distinct()], kind);

        PadPorts(doc, metal, PartPinSheet.Of(layout, clayPath, tech, [pkg]), notes);
        return notes;
    }

    /// <summary>The same view's carrier alone, for a board that a cell with a package in it stands on, at any depth.</summary>
    /// <param name="pads">Also a lumped port on each bond pad of the parts in the package, named by the cell's path (<c>XP/XM1.D</c>).</param>
    /// <param name="standing">With <paramref name="pads"/>: the parts placed on the layout itself, whose pads have a port too.</param>
    public static string? Seat(C3dDocument doc, string clayPath, string c3dPath, bool pads = false, List<string>? notes = null, IReadOnlySet<string>? standing = null)
    {
        var layout = LayoutPersistence.LoadFromFile(clayPath);
        var (tech, _) = TechnologyResolver.ResolveForDocument(layout.TechRef, clayPath, WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(clayPath)!), new TechnologyCache());
        if (tech.Tech is not { } t) return null;
        // a leadless package stands on the board's own ground: no pocket to make, and its parts have their ports all the same
        var pkg = PlacedPackages.Of(layout, clayPath, t).FirstOrDefault(p => p.Body.Cutout);
        if (pkg is null && !pads) return null;
        var metal = Metal(doc, clayPath, c3dPath);
        if (pkg is not null && Ground(doc, metal, layout, t, pkg) is { } no) return no;
        if (pads) PadPorts(doc, metal, NestedPads(layout, clayPath).Concat(standing is null ? [] : PartPinSheet.Of(layout, clayPath, t, [], standing)), notes ??= []);
        return null;
    }

    /// <summary>The pads of the parts in a package one level down, where the board has them.</summary>
    private static IEnumerable<PartPinSheet> NestedPads(LayoutView layout, string clayPath)
    {
        string dir = Path.GetDirectoryName(clayPath)!, cws = WorkspaceRootFinder.FindAncestorCws(dir) ?? "";
        foreach (var inst in layout.Instances)
        {
            if (C3dHierarchy.ViewFile(Path.GetFullPath(inst.CellRef, dir), C3dInstanceView.Layout) is not { } under) continue;
            var cell = LayoutPersistence.LoadFromFile(under);
            var (tech, _) = TechnologyResolver.ResolveForDocument(cell.TechRef, under, cws.Length > 0 ? cws : null, new TechnologyCache());
            if (tech.Tech is not { } t || PlacedPackages.Of(cell, under, t) is not { Count: > 0 } packages) continue;
            var (c, s) = LayoutAngle.CosSin(inst.RotationDegrees);
            double mx = inst.MirrorX ? -1 : 1;
            foreach (var p in PartPinSheet.Of(cell, under, t, [.. packages]))
            {
                double x = inst.X + p.X * mx * c - p.Y * s, y = inst.Y + p.X * mx * s + p.Y * c;
                // a quarter turn takes one upright plane to the other
                bool yz = p.Plane == C3dPlane.YZ == Math.Abs(c) > 0.5;
                yield return new PartPinSheet($"{inst.SchematicId}/{p.Pin}", x, y, yz ? C3dPlane.YZ : C3dPlane.XZ, (long)Math.Round(yz ? x : y), (long)Math.Round(yz ? y : x) - p.Width / 2, p.Width);
            }
        }
    }

    /// <summary>The package's flange stands in a pocket of the carrier the board is on: without it neither shares a ground with the other. What stopped
    /// it, or null.</summary>
    private static string? Ground(C3dDocument doc, List<C3dPortContext.Conductor> metal, LayoutView layout, Technology tech, PlacedPackage pkg)
    {
        int dbu = doc.DbuPerMicron;
        double per = C3dLowering.Metres(1, dbu);
        var under = metal.Where(m => m.Prism is not null && m.Box.Z0 < doc.Ports.Select(p => p.Rect.Min.V * per).DefaultIfEmpty(0).Min()).ToList();
        if (under.Count == 0) return "3D view: the board has no ground under its lines.";
        var ground = under.MaxBy(m => (m.Box.X1 - m.Box.X0) * (m.Box.Y1 - m.Box.Y0))!;
        long boardBottom = (long)Math.Round(ground.Box.Z0 / per), floor = (long)Math.Round(metal.Min(m => m.Box.Z0) / per);
        string metalName = tech.Stackup.Layers.LastOrDefault(l => l.Kind == StackupKind.Conductor)?.Material ?? "Copper";
        if (floor >= boardBottom) return null;
        var board = BoardOf(layout, tech) ?? new Bbox((long)(ground.Box.X0 / per), (long)(ground.Box.Y0 / per), (long)(ground.Box.X1 / per), (long)(ground.Box.Y1 / per));
        doc.Objects.Add(Carrier(pkg, metalName, board, floor, boardBottom, dbu));
        // one piece of metal: whole under the flange, the pocket's floor, as well as under the board
        doc.Objects.Add(new C3dPrism
        {
            Name = "Heat sink", Material = metalName, Role = Em3dRole.Conductor, Offset = floor - (long)(HeatSinkMm * 1000 * dbu), Height = (long)(HeatSinkMm * 1000 * dbu),
            Outline = [new(board.MinX, board.MinY), new(board.MaxX, board.MinY), new(board.MaxX, board.MaxY), new(board.MinX, board.MaxY)],
        });
        return null;
    }

    /// <summary>How thick the metal under the flange is drawn. The air box stops at its underside, so an EM solve gives it no more than a wall.</summary>
    private const double HeatSinkMm = 3;

    private static Bbox? BoardOf(LayoutView layout, Technology tech)
    {
        var keys = Em3dGenerator.BoardOutlineLayers(tech);
        return layout.Shapes.OfType<RectShape>().FirstOrDefault(s => keys.Contains(s.Layer)) is { } r ? new Bbox(Math.Min(r.X1, r.X2), Math.Min(r.Y1, r.Y2), Math.Max(r.X1, r.X2), Math.Max(r.Y1, r.Y2)) : null;
    }

    /// <summary>The metal the board and the flange stand on: under the whole board, with a pocket the size of the board's opening.</summary>
    private static C3dPrism Carrier(PlacedPackage pkg, string material, Bbox board, long from, long to, int dbu)
    {
        static C3dPoint2 P(double x, double y) => new((long)Math.Round(x), (long)Math.Round(y));
        var (ox, oy) = CutoutLandPattern.OpeningHalfMm(pkg.Body);
        return new C3dPrism
        {
            Name = "Carrier", Material = material, Role = Em3dRole.Conductor, Offset = from, Height = to - from,
            Outline = [new(board.MinX, board.MinY), new(board.MaxX, board.MinY), new(board.MaxX, board.MaxY), new(board.MinX, board.MaxY)],
            Holes = [[.. new[] { (-ox, -oy), (ox, -oy), (ox, oy), (-ox, oy) }.Select(q => pkg.At(q.Item1, q.Item2, dbu)).Select(q => P(q.X, q.Y))]],
        };
    }

    /// <summary>The air box stops at the board's fed edges and on the carrier's underside, in every setup of the view. A wall port's line is
    /// solved over a stack of layers that reaches the box's sides, so beside one it stops at the board's other edges too.</summary>
    private static void EndAirBoxAt(C3dDocument doc, IReadOnlyList<(bool X, bool High)> fed, Em3dPortKind kind)
    {
        var at = new EmAirBoxFace(0, kind == Em3dPortKind.Wall ? Em3dBoundaryKind.Pec : Em3dBoundaryKind.Absorbing);
        for (int i = 0; i < doc.Setups.Count; i++)
        {
            var setup = EmSetupPersistence.FromEmbedded(doc.Setups[i]);
            var box = setup.AirBox ?? new EmAirBox();
            var open = new EmAirBoxFace(0, Em3dBoundaryKind.Absorbing);
            EmAirBoxFace? Face(bool x, bool high, EmAirBoxFace? now) => fed.Contains((x, high)) ? at : kind == Em3dPortKind.Wall ? open : now;
            setup.AirBox = box with
            {
                XMin = Face(true, false, box.XMin), XMax = Face(true, true, box.XMax), YMin = Face(false, false, box.YMin), YMax = Face(false, true, box.YMax),
                ZMin = new EmAirBoxFace(0, Em3dBoundaryKind.Pec),
            };
            doc.Setups[i] = EmSetupPersistence.ToEmbedded(setup);
        }
    }

    /// <summary>A lumped port on each pin of each part standing in the package, numbered on from the lines': an upright sheet as wide as the pad,
    /// from the metal under the part's substrate to the pad's underside.</summary>
    private static void PadPorts(C3dDocument doc, List<C3dPortContext.Conductor> metal, IEnumerable<PartPinSheet> pads, List<string> notes)
    {
        double per = C3dLowering.Metres(1, doc.DbuPerMicron);
        long D(double m) => (long)Math.Round(m / per, MidpointRounding.AwayFromZero);
        int number = doc.Ports.SelectMany(C3dPorts.Numbers).DefaultIfEmpty(0).Max();
        string layoutInstance = doc.Instances.First(i => i.View == C3dInstanceView.Layout).Name;
        foreach (var at in pads)
        {
            var here = metal.Where(m => Inside(m, at.X * per, at.Y * per)).OrderBy(m => m.Box.Z1).ToList();
            if (here.Count < 2 || here[^1].Box.Z0 <= here[^2].Box.Z1) { notes.Add($"3D view: no port on {at.Pin}, which has no metal over the flange."); continue; }
            long lo = D(here[^2].Box.Z1), hi = D(here[^1].Box.Z0);
            var port = new C3dPort
            {
                Number = ++number, Name = at.Pin, Kind = Em3dPortKind.Lumped, Plane = at.Plane,
                Offset = at.Offset, Rect = new C3dRect { Min = new C3dPoint2(at.Across, lo), Size = new C3dPoint2(at.Width, hi - lo) },
            };
            // the link: Update Ports from Layout moves the port with its part
            port.FromLayout = C3dPortSource.Of(layoutInstance, 0, port);
            port.FromLayout.Pin = at.Pin;
            doc.Ports.Add(port);
        }
    }

    private static (LayoutView Layout, Technology? Tech, PlacedPackage? Package) Read(string clayPath, string package)
    {
        var layout = LayoutPersistence.LoadFromFile(clayPath);
        var (tech, _) = TechnologyResolver.ResolveForDocument(layout.TechRef, clayPath, WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(clayPath)!), new TechnologyCache());
        return (layout, tech.Tech, PlacedPackages.Of(layout, clayPath, tech.Tech)
            .FirstOrDefault(p => p.Placement.SchematicId == package || p.Placement.RefDes == package || p.Path == package));
    }

    /// <summary>The view's metal, its bond wires left out.</summary>
    private static List<C3dPortContext.Conductor> Metal(C3dDocument doc, string clayPath, string c3dPath)
        => [.. new C3dPortContext(C3dElaborator.ElaborateOnce(doc, c3dPath, WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(clayPath)!)), doc.DbuPerMicron, null, [])
                   .Conductors.Where(c => c.Closed && c.Name.IndexOf("/wire/", StringComparison.Ordinal) < 0)];

    // anything but an outline pulled up is a box: the flange and the leads' straights
    private static bool Inside(C3dPortContext.Conductor c, double x, double y)
    {
        if (x < c.Box.X0 || x > c.Box.X1 || y < c.Box.Y0 || y > c.Box.Y1) return false;
        if (c.Prism is not { } p) return true;
        static PlanarPolygon Ring(IReadOnlyList<Point2> r) => new([.. r.Select(q => new EmPoint(q.X, q.Y))]);
        return Ring(p.Outline).Contains(x, y) && !p.Holes.Any(h => Ring(h).Contains(x, y));
    }

    /// <summary>The board's opening as the package stands.</summary>
    private static Bbox Opening(PlacedPackage pkg, int dbu)
    {
        var (ox, oy) = CutoutLandPattern.OpeningHalfMm(pkg.Body);
        var (a, b) = (pkg.At(-ox, -oy, dbu), pkg.At(ox, oy, dbu));
        return new Bbox((long)Math.Round(Math.Min(a.X, b.X)), (long)Math.Round(Math.Min(a.Y, b.Y)), (long)Math.Round(Math.Max(a.X, b.X)), (long)Math.Round(Math.Max(a.Y, b.Y)));
    }

    // the drain and gate leads leave the package along its own y
    private static bool AlongX(PlacedPackage pkg, int dbu)
    {
        var (a, b) = (pkg.At(0, 0, dbu), pkg.At(0, 1, dbu));
        return Math.Abs(b.X - a.X) > Math.Abs(b.Y - a.Y);
    }
}
