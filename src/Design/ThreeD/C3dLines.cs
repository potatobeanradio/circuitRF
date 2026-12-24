// A transmission line as solids: the Line Calculator's cross-section pulled along x, with its planes, its dielectrics and its ports,
// carried as a 3D copy (C3dFragment), so placing one IS a paste: the target's own materials are used where they match, names give
// way to the ones already there, and it is one undo entry.
//
// THE GROUNDS ARE JOINED. The 2-D solve holds every ground at 0 V. In 3D two planes, or a plane and the copper beside the line, are
// separate pieces of metal unless something joins them, and the line would then have modes the 2-D one has not. So where there is
// more than one level of ground, a wall stands along each side of the model, in place of the row of vias a board has there.
//
// THE PORTS are lumped sheets. A line with copper beside it has the copper wrapped round its ends, and each port lies in the board's
// surface across that end gap: a port to one side's copper alone would drive the two sides unequally. Any other line's stands on
// its end face, between the strip and the plane. The upper of two stacked strips has the lower one between it and the plane, so there
// a wall stands on the plane past each end and every strip's port lies across the gap to it. An opening in the plane is as long as the line, so the plane is there for the port.

using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Engine.Em3d;
using CircuitRF.Engine.Mom.LineSolver;

namespace CircuitRF.Design.ThreeD;

public static class C3dLines
{
    /// <summary>A line of <paramref name="section"/>, <paramref name="lengthM"/> long, from x = 0 along +x, its lowest plane's top at
    /// z = 0, in a group called <paramref name="name"/>.</summary>
    /// <param name="target">The technology it is placed on: a material of the same values there is used by its name.</param>
    public static C3dFragment.Payload Planar(LineCrossSection section, double lengthM, string name, Technology? target)
    {
        var p = section.Problem;
        var b = new Build(name, target);
        var strips = p.SignalConductors;
        var lowest = strips.MinBy(s => Low(s.Outline))!.Outline;
        double foot = Low(lowest), head = High(lowest), t = head - foot;
        double outer = strips.Max(s => s.Outline.Max(pt => pt.X));
        var beside = p.GroundConductors.Where(g => Low(g.Outline) == foot).ToList();
        var opened = p.GroundConductors.Except(beside).ToList();
        double gap = beside.Count > 0 ? beside.Max(g => g.Outline.Min(pt => pt.X)) - outer : 0;
        double opening = opened.Count > 0 ? opened.Max(g => g.Outline.Min(pt => pt.X)) : 0;

        double floor = p.Slabs.Min(s => s.YBottom), ceiling = p.TopGround?.Y ?? foot;
        double height = Math.Max(foot - (opened.Count > 0 ? High(opened[0].Outline) : floor), ceiling - head);
        double half = Math.Max(outer, opening) + gap + 5 * Math.Max(height, gap);
        double end = beside.Count > 0 || opened.Count > 0 ? gap + Math.Max(3 * Math.Max(gap, t), height) : 0;
        bool stacked = p.TopGround is null && strips.Any(s => Low(s.Outline) > foot);
        double toWall = stacked ? strips.Min(s => Low(s.Outline)) - floor : 0, endWall = stacked ? Math.Max(t, half / 50) : 0;
        if (stacked) end = toWall + endWall;
        var (x0, x1) = (-end, lengthM + end);
        string metal = b.Conductor(strips[0].SigmaSm);

        int n = 0;
        foreach (var slab in p.Slabs.Where(s => !double.IsInfinity(s.YTop) && s.Material is { EpsRRef: > 1 }))
            b.Box($"dielectric{++n}", b.Dielectric(slab.Material), x0, x1, -half, half, slab.YBottom, slab.YTop);
        foreach (var coat in p.DielectricPolygons)
            b.Prism("mask", b.Dielectric(coat.Material), x0, x1, coat.Outline.Select(pt => (Math.Clamp(pt.X, -half, half), pt.Y)));

        // Each level of ground, as the heights of its foot and its head, lowest first
        var levels = new List<(double Foot, double Head)>();
        void Plane(string called, double from, double to)
        {
            b.Box(called, metal, x0, x1, -half, half, from, to);
            levels.Add((from, to));
        }
        if (p.BottomGround is not null) Plane("plane", -t, 0);
        // One sheet with a hole in it, so that a port on the hole's edge touches one conductor
        void Ring(IReadOnlyList<CrossSectionConductor> pair, string called, double inner, double open)
        {
            if (pair.Count == 0) return;
            var (from, to) = (Low(pair[0].Outline), High(pair[0].Outline));
            b.Ring(called, metal, (x0, x1, -half, half), (-open, lengthM + open, -inner, inner), from, to);
            levels.Add((from, to));
        }
        Ring(opened, "opened_plane", opening, 0);
        Ring(beside, "ground", outer + gap, gap);
        if (p.TopGround is { } roof) Plane("top_plane", roof.Y, roof.Y + t);
        for (int i = 1; i < levels.Count; i++)
        {
            double thick = Math.Max(t, half / 50);
            b.Box($"wall{2 * i - 1}", metal, x0, x1, -half, -half + thick, levels[i - 1].Head, levels[i].Foot);
            b.Box($"wall{2 * i}", metal, x0, x1, half - thick, half, levels[i - 1].Head, levels[i].Foot);
        }

        for (int i = 0; i < strips.Count; i++)
            b.Prism(strips.Count == 1 ? "strip" : $"strip{i + 1}", metal, 0, lengthM, strips[i].Outline.Select(pt => (pt.X, pt.Y)));

        if (stacked)
        {
            double top = strips.Max(s => High(s.Outline)) + height;
            b.Box("endwall1", metal, x0, x0 + endWall, -half, half, 0, top);
            b.Box("endwall2", metal, x1 - endWall, x1, -half, half, 0, top);
        }
        foreach (var strip in strips)
        {
            var o = strip.Outline;   // foot left, foot right, head right, head left
            foreach (double x in new[] { 0, lengthM })
                if (stacked) b.Port(C3dPlane.XY, Low(o), x == 0 ? -toWall : x, o[0].X, toWall, o[1].X - o[0].X);
                else if (beside.Count > 0) b.Port(C3dPlane.XY, foot, x == 0 ? -gap : x, o[0].X, gap, o[1].X - o[0].X);
                else if (Low(o) > foot) b.Port(C3dPlane.YZ, x, o[3].X, High(o), o[2].X - o[3].X, ceiling - High(o));
                else
                {
                    double plane = opened.Count > 0 ? High(opened[0].Outline) : 0;
                    b.Port(C3dPlane.YZ, x, o[0].X, plane, o[1].X - o[0].X, foot - plane);
                }
        }
        return b.Copy();
    }

    /// <summary>A cable along +x from the origin, its shell a tube, with a coaxial port at each end.</summary>
    public static C3dFragment.Payload Coaxial(double inner, double outer, double lengthM, double er, double tanD, double sigma, string name, Technology? target, double offset = 0,
        TechMaterial? dielectric = null, TechMaterial? conductor = null)
    {
        var b = new Build(name, target);
        string metal = conductor is null ? b.Conductor(sigma) : b.Named(conductor);
        C3dCylinder Rod(string called, string? material, double diameter) => new()
        {
            Name = called, Material = material, Axis = C3dAxis.X, Length = b.D(lengthM), Radius = b.D(diameter / 2),
        };
        b.Add(new C3dBoolean
        {
            Name = "shell", Op = C3dBooleanOp.Subtract,
            Blank = Rod("", metal, outer + Math.Max(inner, outer / 10)), Tools = [Rod("bore", null, outer)],
        });
        if (er > 1) b.Add(Rod("dielectric", dielectric is null ? b.Dielectric(new DispersiveDielectric(er, tanD)) : b.Named(dielectric), outer));
        var pin = Rod("pin", metal, inner);
        pin.Base = new(0, b.D(offset), 0);
        b.Add(pin);
        // A coaxial port is a ring on both conductors, so the pin must be centred
        foreach (double x in offset == 0 ? new[] { 0, lengthM } : [])
            b.Port(C3dPlane.YZ, x, new C3dPortAnnulus { Inner = b.D(inner / 2), Outer = b.D(outer / 2) });
        return b.Copy();
    }

    private static double Low(IReadOnlyList<CircuitRF.Engine.Mom.EmPoint> outline) => outline.Min(pt => pt.Y);
    private static double High(IReadOnlyList<CircuitRF.Engine.Mom.EmPoint> outline) => outline.Max(pt => pt.Y);

    private sealed class Build(string group, Technology? target)
    {
        private readonly C3dDocument _doc = new();
        private readonly Technology _made = new();

        public long D(double metres) => (long)Math.Round(metres * 1e6 * _doc.DbuPerMicron, MidpointRounding.AwayFromZero);

        public void Add(C3dObject o)
        {
            o.Group = group;
            _doc.Objects.Add(o);
        }

        public void Box(string name, string material, double x0, double x1, double y0, double y1, double z0, double z1)
        {
            var (a, b) = (new C3dPoint3(D(x0), D(y0), D(z0)), new C3dPoint3(D(x1), D(y1), D(z1)));
            if (b.X > a.X && b.Y > a.Y && b.Z > a.Z)
                Add(new C3dBox { Name = name, Material = material, Min = a, Size = new(b.X - a.X, b.Y - a.Y, b.Z - a.Z) });
        }

        /// <summary>A sheet from <paramref name="z0"/> to <paramref name="z1"/> with a rectangular hole.</summary>
        public void Ring(string name, string material, (double X0, double X1, double Y0, double Y1) edge, (double X0, double X1, double Y0, double Y1) hole, double z0, double z1)
        {
            List<C3dPoint2> Loop((double X0, double X1, double Y0, double Y1) r) =>
                [new(D(r.X0), D(r.Y0)), new(D(r.X1), D(r.Y0)), new(D(r.X1), D(r.Y1)), new(D(r.X0), D(r.Y1))];
            Add(new C3dPrism { Name = name, Material = material, Plane = C3dPlane.XY, Offset = D(z0), Height = D(z1) - D(z0), Outline = Loop(edge), Holes = [Loop(hole)] });
        }

        /// <summary>An outline in (y, z), pulled along x; a box when it is a rectangle.</summary>
        public void Prism(string name, string material, double x0, double x1, IEnumerable<(double Y, double Z)> outline)
        {
            var points = new List<C3dPoint2>();
            foreach (var (y, z) in outline)
                if (new C3dPoint2(D(y), D(z)) is var at && (points.Count == 0 || points[^1] != at)) points.Add(at);
            if (points.Count > 1 && points[0] == points[^1]) points.RemoveAt(points.Count - 1);
            if (points is [var a, var b, var c, var d] && a.V == b.V && b.U == c.U && c.V == d.V && d.U == a.U)
                Add(new C3dBox { Name = name, Material = material, Min = new(D(x0), a.U, a.V), Size = new(D(x1) - D(x0), c.U - a.U, c.V - a.V) });
            else
                Add(new C3dPrism { Name = name, Material = material, Plane = C3dPlane.YZ, Offset = D(x0), Height = D(x1) - D(x0), Outline = points });
        }

        public void Port(C3dPlane plane, double offset, double u, double v, double width, double height) => Port(new C3dPort
        {
            Plane = plane, Offset = D(offset), Rect = new C3dRect { Min = new(D(u), D(v)), Size = new(D(u + width) - D(u), D(v + height) - D(v)) },
        });

        public void Port(C3dPlane plane, double offset, C3dPortAnnulus ring) => Port(new C3dPort { Plane = plane, Offset = D(offset), Annulus = ring });

        private void Port(C3dPort port)
        {
            port.Kind = Em3dPortKind.Lumped;
            port.Number = _doc.Ports.Count + 1;
            port.Name = "P" + port.Number;
            _doc.Ports.Add(port);
        }

        public string Dielectric(DispersiveDielectric m) => Material(
            FormattableString.Invariant($"Dielectric {m.EpsRRef:G4}"), new TechMaterial { Epsr = m.EpsRRef, TanD = m.TanDRef },
            at => at.Sigma20 is not > 0 && Same(at.Epsr, m.EpsRRef) && Same(at.TanD ?? 0, m.TanDRef));

        public string Conductor(double sigma) => Material(
            FormattableString.Invariant($"Conductor {sigma / 1e6:G4}"), new TechMaterial { Sigma20 = sigma }, at => Same(at.Sigma20, sigma));

        /// <summary>A material by its own name, for the paste to offer when the target has none of it.</summary>
        public string Named(TechMaterial m) => Material(m.Name, MaterialLibraryPersistence.Deserialize(MaterialLibraryPersistence.Serialize([m]))[0], at => at.Name.Equals(m.Name, StringComparison.OrdinalIgnoreCase) &&
            (at.Epsr ?? 0) == (m.Epsr ?? 0) && (at.TanD ?? 0) == (m.TanD ?? 0) && (at.Sigma20 ?? 0) == (m.Sigma20 ?? 0));

        private static bool Same(double? a, double b) => a is { } v && Math.Abs(v - b) <= 1e-6 * Math.Abs(b);

        /// <summary>The target's own material of these values, else one of this name for the paste to offer.</summary>
        private string Material(string name, TechMaterial made, Func<TechMaterial, bool> same)
        {
            if ((target?.ResolvedMaterials ?? []).Concat(_made.Materials).FirstOrDefault(same) is { } have) return have.Name;
            made.Name = name;
            for (int i = 2; target?.FindMaterial(made.Name) is not null || _made.FindMaterial(made.Name) is not null; i++) made.Name = $"{name} ({i})";
            _made.Materials.Add(made);
            return made.Name;
        }

        public C3dFragment.Payload Copy() => C3dFragment.Build(_doc, _made,
            new C3dCopySelection { Objects = [.. Enumerable.Range(0, _doc.Objects.Count)], Ports = [.. Enumerable.Range(0, _doc.Ports.Count)] },
            new C3dCopyContext("", null, new C3dCell(null, null, []), null));
    }
}
