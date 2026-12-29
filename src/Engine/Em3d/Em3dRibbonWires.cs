// A bond wire as a thin upright ribbon, for the finite-element solvers.
//
// A round wire costs a mesh some 500 tetrahedra and forty faces, so a power package with two hundred of them cannot be meshed on
// an ordinary computer. A loop lies in one upright plane, and in that plane it is one flat polygon: a conductor sheet.
//
// THE WIDTH IS WHAT MAKES IT THE SAME WIRE. A strip of width 4a, alone, has the inductance of a round wire of radius a. In a row at
// pitch p the neighbours squeeze the field between the strips, and the strip that is equal to the wire is narrower: mapping one
// period by sin(πz/p) turns an upright strip of half width c into a slit of conformal radius sinh(πc/p)/2, and the wire into one of
// πa/p, so
//
//     width = 2c = (2p/π)·asinh(2πa/p)        → 4a as p → ∞
//
// ITS LOSS IS NOT THE SAME BY ITSELF. The current crowds into a strip's two edges, so a ribbon of the wire's own metal is 1.2 times
// as resistive as the wire in a close row and 1.75 times in an open one. The ribbon's metal is therefore twice as conductive, which
// is 1/√2 of the RF resistance: within 10 % of round wires in a close row, 35 % in an open one. It is also half as thick as the
// round section's area over the width, so the resistance at 0 Hz is the wire's exactly.

namespace CircuitRF.Engine.Em3d;

/// <summary>What a finite-element run makes of a bond wire.</summary>
public enum Em3dBondWires
{
    /// <summary>The wire's own section, swept along its loop.</summary>
    Round,
    /// <summary>A thin upright ribbon with the wire's inductance and resistance: far fewer elements.</summary>
    Ribbon,
}

public static class Em3dRibbonWires
{
    // how many times the wire's conductivity gives a ribbon the wire's loss
    private const double Edges = 2;

    /// <summary>The width of the ribbon equal to a round wire of diameter <paramref name="d"/> in a row at <paramref name="pitch"/>
    /// (infinite: alone).</summary>
    public static double Width(double d, double pitch) =>
        double.IsFinite(pitch) && pitch > 0 ? 2 * pitch / Math.PI * Math.Asinh(Math.PI * d / pitch) : 2 * d;

    /// <summary>
    /// <paramref name="problem"/> with every bond wire a ribbon. A wire that a ribbon cannot be is left as it is: one with a ball, one
    /// whose loop is not in an upright plane, one that does not lie flat on its pads.
    /// </summary>
    public static Em3dProblem Apply(Em3dProblem problem, out string? note)
    {
        note = null;
        var wires = problem.Solids.Where(s => s.Primitive is Em3dSweep).ToList();
        if (wires.Count == 0) return problem;
        var balled = problem.Solids.Select(s => s.Name).Where(n => n.Contains("/ball/", StringComparison.Ordinal))
                            .Select(n => n[..n.LastIndexOf("/ball/", StringComparison.Ordinal)]).ToHashSet(StringComparer.Ordinal);
        var flat = wires.Where(s => !balled.Contains(s.Name)).Select(s => (Solid: s, Loop: Loop.Of((Em3dSweep)s.Primitive)))
                        .Where(x => x.Loop is not null).ToList();
        var sheets = new Dictionary<string, Em3dSheet>(StringComparer.Ordinal);
        foreach (var (solid, loop) in flat)
        {
            double pitch = loop!.Pitch(flat.Select(f => f.Loop!));
            double width = Width(loop.Diameter, pitch);
            if (loop.Outline(width / 2) is not { } outline) continue;
            sheets[solid.Name] = new Em3dSheet(solid.Name, solid.Material, outline, [], 0, Math.PI * loop.Diameter * loop.Diameter / 4 / width, solid.Order)
            {
                Frame = new Em3dPlaneFrame(loop.Origin, loop.Along, new Point3(0, 0, 1)),
            };
        }
        // metals of their own, more conductive than the wires' (see above); a problem whose materials do not hold the wire's keeps the wire's
        var metals = problem.Materials.Where(m => sheets.Values.Any(s => s.Material == m.Name)).ToDictionary(m => m.Name, m => m with { Name = m.Name + " (ribbon)", SigmaSm = m.SigmaSm * Edges });
        foreach (var (name, s) in sheets.ToList())
            if (metals.TryGetValue(s.Material, out var metal)) sheets[name] = s with { Material = metal.Name, ThicknessM = s.ThicknessM / Edges };
        var regions = Regions(flat.Where(f => sheets.ContainsKey(f.Solid.Name)).Select(f => f.Solid.Primitive), problem.MeshRegions);
        int round = wires.Count - sheets.Count;
        note = (sheets.Count == 0 ? "" : $"{sheets.Count} bond wire(s) are solved as upright ribbons of the same inductance and resistance (BondWires: Ribbon).")
             + (regions.Count == 0 ? "" : $" The mesh is at most {(regions.Max(r => r.SizeM) * 1e3).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} mm around them, in {regions.Count} region(s); a mesh region drawn over wires is used instead.")
             + (round == 0 ? "" : $"{(sheets.Count == 0 ? "" : " ")}{round} stay round: a ball end, or a loop that is not in one upright plane.");
        return sheets.Count == 0 ? problem : problem with
        {
            Solids = [.. problem.Solids.Where(s => !sheets.ContainsKey(s.Name))],
            Sheets = [.. problem.Sheets, .. sheets.Values],
            MeshRegions = [.. problem.MeshRegions, .. regions],
            Materials = [.. problem.Materials, .. metals.Values],
        };
    }

    // the elements around the wires, in wire diameters. On a power package's rows, against a fine mesh: the mutual inductance of a gate row and a drain row
    // 4 % low instead of 6, self inductance 6 to 7 % low instead of 7 to 8, for a fifth more elements in the package; three quarters of the size adds two fifths
    private const double Around = 16;

    /// <summary>
    /// A mesh region over each group of wires. Rows standing within a loop's height of each other are one group, so a gate row and the drain row across the
    /// die are meshed as one field and keep their mutual inductance. A group that <paramref name="drawn"/> reaches is left to it.
    /// </summary>
    private static List<Em3dMeshRegion> Regions(IEnumerable<Em3dPrimitive> wires, IReadOnlyList<Em3dMeshRegion> drawn)
    {
        var groups = wires.OfType<Em3dSweep>().Select(w => (Lo: Least(w.Path), Hi: Most(w.Path), D: w.Diameter)).ToList();
        for (bool joined = true; joined;)
        {
            joined = false;
            for (int i = 0; i < groups.Count && !joined; i++)
                for (int j = i + 1; j < groups.Count && !joined; j++)
                {
                    var (a, b) = (groups[i], groups[j]);
                    double reach = Math.Max(a.Hi.Z - a.Lo.Z, b.Hi.Z - b.Lo.Z);
                    if (Apart(a.Lo.X, a.Hi.X, b.Lo.X, b.Hi.X) > reach || Apart(a.Lo.Y, a.Hi.Y, b.Lo.Y, b.Hi.Y) > reach) continue;
                    groups[i] = (Least([a.Lo, b.Lo]), Most([a.Hi, b.Hi]), Math.Max(a.D, b.D));
                    groups.RemoveAt(j);
                    joined = true;
                }
        }
        // out from the wires by four diameters, and coarser threefold a step beyond
        return [.. groups.Select((g, i) => new Em3dMeshRegion($"Bond wires {i + 1}", new(g.Lo.X - 4 * g.D, g.Lo.Y - 4 * g.D, g.Lo.Z - 4 * g.D), new(g.Hi.X + 4 * g.D, g.Hi.Y + 4 * g.D, g.Hi.Z + 4 * g.D), Around * g.D, 3))
            .Where(r => !drawn.Any(d => Apart(d.Min.X, d.Max.X, r.Min.X, r.Max.X) <= 0 && Apart(d.Min.Y, d.Max.Y, r.Min.Y, r.Max.Y) <= 0 && Apart(d.Min.Z, d.Max.Z, r.Min.Z, r.Max.Z) <= 0))];

        static double Apart(double lo1, double hi1, double lo2, double hi2) => Math.Max(lo1 - hi2, lo2 - hi1);
        static Point3 Least(IReadOnlyList<Point3> p) => new(p.Min(q => q.X), p.Min(q => q.Y), p.Min(q => q.Z));
        static Point3 Most(IReadOnlyList<Point3> p) => new(p.Max(q => q.X), p.Max(q => q.Y), p.Max(q => q.Z));
    }

    /// <summary>A wire's loop in its own upright plane: <see cref="Path"/> is (distance along, height).</summary>
    private sealed record Loop(Point3 Origin, Point3 Along, IReadOnlyList<Point2> Path, double Diameter, double StartPad, double EndPad)
    {
        private double Length => Path[^1].X;
        private double Top => Path.Max(p => p.Y);

        public static Loop? Of(Em3dSweep w)
        {
            var (a, b) = (w.Path[0], w.Path[^1]);
            double dx = b.X - a.X, dy = b.Y - a.Y, len = Math.Sqrt(dx * dx + dy * dy);
            if (w.Path.Count < 4 || len < w.Diameter) return null;
            var u = new Point3(dx / len, dy / len, 0);
            // in one upright plane, and flat on the pad at both ends
            if (w.Path.Any(p => Math.Abs((p.X - a.X) * u.Y - (p.Y - a.Y) * u.X) > 1e-3 * w.Diameter)) return null;
            if (Math.Abs(w.Path[1].Z - a.Z) > 1e-3 * w.Diameter || Math.Abs(w.Path[^2].Z - b.Z) > 1e-3 * w.Diameter) return null;
            var path = w.Path.Select(p => new Point2((p.X - a.X) * u.X + (p.Y - a.Y) * u.Y, p.Z)).ToList();
            for (int i = 1; i < path.Count; i++) if (path[i].X <= path[i - 1].X) return null;
            return new Loop(new Point3(a.X, a.Y, 0), u, path, w.Diameter, w.Rings[0].Min(q => q.Z), w.Rings[^1].Min(q => q.Z));
        }

        /// <summary>The mean distance to the wires of the same loop either side; infinite for a wire with none.</summary>
        public double Pitch(IEnumerable<Loop> all)
        {
            double left = double.PositiveInfinity, right = double.PositiveInfinity;
            foreach (var o in all)
            {
                if (ReferenceEquals(o, this) || Math.Abs(o.Along.X * Along.Y - o.Along.Y * Along.X) > 0.02) continue;
                double dx = o.Origin.X - Origin.X, dy = o.Origin.Y - Origin.Y, across = dx * -Along.Y + dy * Along.X;
                double along = dx * Along.X + dy * Along.Y, other = o.Along.X * Along.X + o.Along.Y * Along.Y > 0 ? along : along - o.Length;
                if (Math.Abs(other) > 0.1 * Length || Math.Abs(o.Length - Length) > 0.1 * Length || Math.Abs(o.Top - Top) > Diameter) continue;
                if (across > 0.5 * Diameter) left = Math.Min(left, across);
                else if (across < -0.5 * Diameter) right = Math.Min(right, -across);
            }
            return double.IsFinite(left) && double.IsFinite(right) ? (left + right) / 2 : Math.Min(left, right);
        }

        /// <summary>The ribbon's outline, <paramref name="half"/> its width, standing on both pads; null where its bends would cross.</summary>
        public IReadOnlyList<Point2>? Outline(double half)
        {
            int n = Path.Count;
            var over = new Point2[n];
            var under = new Point2[n];
            for (int i = 0; i < n; i++)
            {
                (double X, double Y) before = Unit(Math.Max(i - 1, 0)), after = Unit(Math.Min(i, n - 2));
                double nx = -(before.Y + after.Y), ny = before.X + after.X, size = Math.Sqrt(nx * nx + ny * ny);
                (nx, ny) = (nx / size, ny / size);
                double reach = half / Math.Max(nx * -after.Y + ny * after.X, 0.25);      // a mitre
                double floor = i < 2 ? StartPad : i >= n - 2 ? EndPad : double.NegativeInfinity;
                over[i] = new Point2(Path[i].X + reach * nx, Path[i].Y + reach * ny);
                under[i] = new Point2(Path[i].X - reach * nx, Math.Max(Path[i].Y - reach * ny, floor));
            }
            // the feet stand on their pads for the foot's whole length
            under[0] = new Point2(Path[0].X, StartPad);
            under[^1] = new Point2(Path[^1].X, EndPad);
            under[1] = new Point2(Path[1].X, StartPad);
            under[^2] = new Point2(Path[^2].X, EndPad);
            for (int i = 1; i < n; i++)
                if (over[i].X <= over[i - 1].X && over[i].Y <= over[i - 1].Y || under[i].X <= under[i - 1].X) return null;
            return [.. under, .. over.Reverse()];

            (double X, double Y) Unit(int i)
            {
                double dx = Path[i + 1].X - Path[i].X, dy = Path[i + 1].Y - Path[i].Y, l = Math.Sqrt(dx * dx + dy * dy);
                return (dx / l, dy / l);
            }
        }
    }
}
