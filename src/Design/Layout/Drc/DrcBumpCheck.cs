// The bump rules of a `.wasm`: what the assembly house can do with the bumps a technology defines (docs/design/flip-chip.md §8.1).
//
// The bumps come from `InsideParts`, which LVS, 3D and `check` read too, so a rule is never held against a joint the rest of circuitRF does not see.

using Clipper2Lib;
using CircuitRF.Design.Layout.Assembly;
using CircuitRF.Design.Layout.Footprints;

namespace CircuitRF.Design.Layout.Drc;

/// <param name="Assembly">The house's rules, or null when there are none.</param>
public sealed record BumpCheckContext(InsideParts Parts, WasmFile? Assembly, int DbuPerMicron, LayoutUnit Unit);

public static class DrcBumpCheck
{
    /// <summary>The names a set takes for a shape of bump. Anything else but <see cref="DrcPredicateParser.AllWiresSet"/> is a type's name.</summary>
    public const string Pillars = "pillar", Balls = "ball";

    internal const string NotNeededTail = " no bump of the type named.", NoRulesTail = " no assembly rules (.wasm) to check them against.";

    // One bump: between a part and what it stands on, or not yet mounted (no joint).
    private sealed record Candidate(string Name, string Group, TechBump Type, Paths64 Plan, (long X, long Y) At, BumpJoint? Joint, InsidePart? Part);

    /// <remarks>A rule that cannot be read, or names a table the file lacks, is passed over: <see cref="WasmResolution.Diagnostics"/> has said so.</remarks>
    public static WBondCheckResult Run(BumpCheckContext ctx)
    {
        var bumps = Read(ctx.Parts);
        if (bumps.Count == 0) return new([], 0, []);
        if (ctx.Assembly is not { } wasm) return new([], 0, [$"This layout has {bumps.Count:N0} bump(s) and{NoRulesTail}"]);

        var (found, notes, unused, evaluated) = (new List<DrcViolation>(), new List<string>(), new List<string>(), 0);
        foreach (var (section, rule) in wasm.AllRules())
        {
            if (!DrcPredicateParser.TryParse(rule.Expression, out var predicate, out _) || predicate is not { Domain: WasmDomain.Bump }
                || predicate.ReferencedEnvelopes().Any(t => wasm.EnvelopeByName(t) is null)) continue;
            string set = predicate.ReferencedSets()[0];
            var of = bumps.Where(b => IsIn(b, set)).ToList();
            if (of.Count == 0)
            {
                if (!Same(set, Pillars) && !Same(set, Balls)) unused.Add($"\"{rule.Name}\"");
                continue;
            }
            var calls = predicate.BumpCalls().Select(c => c.Fn).ToHashSet();
            // The gap under a part is one number, reported once.
            if (calls.SetEquals([WasmBumpFunction.UnderfillGap])) of = [.. of.DistinctBy(b => b.Group)];
            var pitch = calls.Contains(WasmBumpFunction.BumpPitch) ? Nearest(of) : [];
            double reach = calls.Contains(WasmBumpFunction.PlacementMargin) ? 2 * Largest(predicate, wasm) : 0;
            var reported = new HashSet<(int, int)>();
            bool held = false;
            for (int i = 0; i < of.Count; i++)
            {
                var values = new Dictionary<WasmBumpFunction, double>();
                foreach (var fn in calls)
                    values[fn] = fn switch
                    {
                        WasmBumpFunction.BumpPitch => pitch[i].Dbu * 1000 / ctx.DbuPerMicron,
                        WasmBumpFunction.UnderfillGap => GapNm(of[i], bumps),
                        _ => MarginNm(of[i], reach, ctx.DbuPerMicron),
                    };
                if (values.Values.Any(double.IsNaN)) continue;   // a die with one bump has no pitch, and one that is not underfilled no gap to fill
                held = true;
                var measured = new Measurements(values, wasm);
                if (predicate.Evaluate(measured)) continue;

                bool pair = calls.SetEquals([WasmBumpFunction.BumpPitch]);
                int other = pair ? pitch[i].Other : i;
                if (!reported.Add((Math.Min(i, other), Math.Max(i, other)))) continue;
                bool whole = calls.SetEquals([WasmBumpFunction.UnderfillGap]);
                var box = whole ? BoxOf(of[i].Part!.Outline) : BoxOf([.. of[i].Plan, .. of[other].Plan]);
                string what = whole ? of[i].Part!.Path : other == i ? of[i].Name : $"{of[i].Name} and {of[other].Name}";
                string sizes = string.Join(", ", values.OrderBy(v => v.Key).Select(v => $"{Spelled(v.Key)} {Spell(v.Value)}"));
                found.Add(Violation(rule, section, box, $"{what}: {sizes}. The rule: {rule.Expression.Trim()}"));
            }
            if (held) evaluated++;
        }
        if (unused.Count > 0) notes.Add($"Assembly rules not needed here, {string.Join(", ", unused)}:{NotNeededTail}");
        return new(found, evaluated, notes);

        string Spell(double nm) => LayoutUnits.Format((long)Math.Round(nm * ctx.DbuPerMicron / 1000), ctx.Unit, ctx.DbuPerMicron, Math.Max(0, LayoutUnits.SpellDecimals(ctx.Unit, ctx.DbuPerMicron) - 3)) + " " + LayoutUnits.Suffix(ctx.Unit);
    }

    private static string Spelled(WasmBumpFunction fn) => fn switch
    {
        WasmBumpFunction.BumpPitch => "pitch",
        WasmBumpFunction.UnderfillGap => "gap",
        _ => "margin",
    };

    private static List<Candidate> Read(InsideParts parts)
    {
        var found = parts.Parts.SelectMany(p => p.Joints.Select(j => new Candidate(j.Name, GroupOf(j.Name), j.Bump.Type, j.Plan, j.At, j, p))).ToList();
        found.AddRange(parts.OpenBumps.Select(b => new Candidate(b.Path, GroupOf(b.Path), b.Type, b.Plan, Middle(b.Plan), null, null)));
        return found;

        // Every bump of one die: `U1/bump/3` is of `U1`, `U1[0,1]/bump/3` of that element of the array.
        static string GroupOf(string name) => name.LastIndexOf("bump/", StringComparison.Ordinal) is > 0 and var at ? name[..at] : "";
    }

    private static bool IsIn(Candidate b, string set)
        => Same(set, DrcPredicateParser.AllWiresSet) || Same(set, b.Type.Name)
        || Same(set, Pillars) && b.Type.Shape == TechBumpShape.Pillar || Same(set, Balls) && b.Type.Shape == TechBumpShape.Ball;

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // The nearest other bump of each one's die, middle to middle. NaN for one alone.
    private static (double Dbu, int Other)[] Nearest(List<Candidate> of)
    {
        var nearest = new (double, int)[of.Count];
        foreach (var die in Enumerable.Range(0, of.Count).GroupBy(i => of[i].Group))
        {
            var across = die.OrderBy(i => of[i].At.X).ToList();
            for (int k = 0; k < across.Count; k++)
            {
                var (at, best, other) = (of[across[k]].At, double.PositiveInfinity, across[k]);
                foreach (int step in (int[])[-1, 1])
                    for (int n = k + step; n >= 0 && n < across.Count && Math.Abs(of[across[n]].At.X - at.X) < best; n += step)
                        if (Distance(at, of[across[n]].At) is var d && d < best) (best, other) = (d, across[n]);
                nearest[across[k]] = (double.IsInfinity(best) ? double.NaN : best, other);
            }
        }
        return nearest;
    }

    // The shortest bump that holds up a part with a fill: what the underfill has to run through. NaN where nothing is filled.
    private static double GapNm(Candidate b, List<Candidate> all)
        => b.Part?.Placement.GapFill is not { Length: > 0 } ? double.NaN
         : all.Where(o => ReferenceEquals(o.Part, b.Part) && o.Group == b.Group && o.Joint!.Touches).Select(o => (double)(o.Joint!.ToNm - o.Joint.FromNm)).DefaultIfEmpty(double.NaN).Min();

    /// <summary>How far the part can be put down from its place, any way, with this bump's middle still over its own land and the bump clear of metal of
    /// another net. No more than <paramref name="reachNm"/> is told apart. NaN for a bump that meets nothing.</summary>
    private static double MarginNm(Candidate b, double reachNm, int dbuPerMicron)
    {
        if (b.Joint is not { Touches: true, Around: { } around }) return double.NaN;
        var box = Clipper.GetBounds(b.Plan);
        double reach = reachNm * dbuPerMicron / 1000, look = Math.Max(box.Width, box.Height) / 2.0 + reach * 1.05;
        if (around([Clipper.Ellipse(new Point64(b.At.X, b.At.Y), look, look, 64)]) is not { } there) return double.NaN;
        var pieces = DrcRegions.Components(there.Region);
        var own = pieces.Where(p => Clipper.Area(Clipper.Intersect(p, b.Plan, FillRule.NonZero)) > 0).ToList();
        var land = own.FirstOrDefault(p => p.Aggregate(false, (inside, ring) => inside ^ Clipper.PointInPolygon(new Point64(b.At.X, b.At.Y), ring) != PointInPolygonResult.IsOutside));
        double margin = land is null ? 0 : Math.Min(reach, ToEdge(b.At, land));
        foreach (var other in pieces.Except(own))
            if (Apart(b.Plan, other) is var d && d < margin && around([.. own.SelectMany(p => p), .. other])?.TwoNets() != false) margin = d;
        return margin * 1000 / dbuPerMicron;
    }

    // From a point inside a land to its edge. A round land is drawn with many short sides, each a little inside the circle it stands for: that much is
    // given back, or a 90 µm land would measure 44.9 from its middle.
    private static double ToEdge((long X, long Y) at, Paths64 land)
    {
        double least = double.PositiveInfinity;
        foreach (var ring in land)
            for (int i = 0; i < ring.Count; i++)
            {
                var (p, q) = (ring[i], ring[(i + 1) % ring.Count]);
                double d = Apart([[new Point64(at.X, at.Y)]], [[p, q]]), side = Distance((p.X, p.Y), (q.X, q.Y));
                least = Math.Min(least, side < d / 4 ? d + side * side / (8 * d) : d);
            }
        return least;
    }

    // Between the edges of two outlines that do not meet.
    private static double Apart(Paths64 a, Paths64 b)
    {
        return Math.Min(Corners(a, b), Corners(b, a));

        static double Corners(Paths64 of, Paths64 to)
        {
            double least = double.PositiveInfinity;
            foreach (var ring in to.Where(r => r.Count > 1))
                for (int i = 0; i < ring.Count; i++)
                {
                    var (p, q) = (ring[i], ring[(i + 1) % ring.Count]);
                    double dx = q.X - p.X, dy = q.Y - p.Y, length = dx * dx + dy * dy;
                    foreach (var c in of.SelectMany(r => r))
                    {
                        double t = length > 0 ? Math.Clamp(((c.X - p.X) * dx + (c.Y - p.Y) * dy) / length, 0, 1) : 0;
                        least = Math.Min(least, Math.Sqrt(Math.Pow(p.X + t * dx - c.X, 2) + Math.Pow(p.Y + t * dy - c.Y, 2)));
                    }
                }
            return least;
        }
    }

    // The largest length a rule states: looking further than that decides nothing.
    private static double Largest(WasmPredicate rule, WasmFile wasm)
        => rule.Literals().Concat(rule.ReferencedEnvelopes().SelectMany(t => wasm.EnvelopeByName(t)!.Points).Select(p => (double)p.Y)).Append(10_000).Max();

    private static double Distance((long X, long Y) a, (long X, long Y) b) => Math.Sqrt(Math.Pow(a.X - (double)b.X, 2) + Math.Pow(a.Y - (double)b.Y, 2));

    private static (long X, long Y) Middle(Paths64 plan) => Clipper.GetBounds(plan) is var b ? ((b.left + b.right) / 2, (b.top + b.bottom) / 2) : default;

    private static Bbox BoxOf(Paths64 plan) => Clipper.GetBounds(plan) is var b ? new Bbox(b.left, b.top, b.right, b.bottom) : default;

    private static DrcViolation Violation(WasmRule rule, WasmSection section, Bbox at, string measured)
        => new(rule.Name, DrcRuleKind.MinSpacing, rule.Severity, Layer: null, RequiredDbu: 0,
               [[at.MinX, at.MinY, at.MaxX, at.MinY, at.MaxX, at.MaxY, at.MinX, at.MaxY]], at, NetA: null, NetB: null,
               Key: $"bump|{rule.Name}|{at.MinX},{at.MinY},{at.MaxX},{at.MaxY}") { Section = section, MeasuredText = measured };

    private sealed class Measurements(Dictionary<WasmBumpFunction, double> values, WasmFile wasm) : IWasmMeasurements
    {
        public double Bump(WasmBumpFunction fn) => values[fn];
        public double Envelope(string table, double x) => wasm.EnvelopeByName(table)!.ValueAt(x);
        // The parser refuses a rule that measures wires and bumps together.
        public double Pair(WasmPairFunction fn, string setA, string setB) => double.NaN;
        public double Wire(WasmWireFunction fn, string set, DrcLayerExpr? region) => double.NaN;
    }
}
