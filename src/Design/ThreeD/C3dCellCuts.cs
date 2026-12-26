// Framework-free. No Avalonia, no SkiaSharp.
//
// brief-icp-3 R-icp3-1 … R-icp3-5 — a cell instance cut out of a 3D problem, on a .c3d placing a layout and on a 3D .cem (whose problem
// is built in an in-memory 3D view of its layout, Em3dSetupProblem), by one construction.
//
// ONE CUT. Each layout instance of the view gets the setup's entries in the layout's own frame — as written when the view places one
// layout, the instance's name stripped off the front (Board/X1/Q3 → X1/Q3) when it places several — and the cut is ICP-2's
// (EmPlanarComponentPorts.Of → EmCellCutout.Apply): the same instances left out, the same pin verdicts, names and numbers as a
// Planar run of the same entries. The elaborator lowers that layout through EmGeometry.ForSetup with the setup (C3dElaborationOptions
// .LayoutCuts), so the metal and vias leave the lowered problem and never the .clay.
//
// THE PORT IS A DRAWN EDGE PORT'S SHEET. The cut labels are edge ports driving their whole face; the generator builds a sheet at each
// exactly as it builds one at a drawn edge port (Em3dGenerator.GenerateCutPorts — the same return walk, width rule and refusals), and
// the sheet is carried into the view through the layout instance's own placement (its element transform, the one its solids were
// lowered with). No landing, no new port kind.

using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Engine.Em3d;

namespace CircuitRF.Design.ThreeD;

/// <summary>One placed layout's cut: the instance frame it is placed by, the setup in its own frame, and ICP-2's build of it.</summary>
public sealed record C3dCellCutLayout(C3dInstanceFrame Frame, EmSetup Setup, EmLayoutSource Source, Technology Technology,
                                      EmPlanarComponentPortBuild Build)
{
    /// <summary>What a port name and a sentence are prefixed with: the instance's path and a slash when the view places several
    /// layouts, nothing when it places one.</summary>
    public string Prefix { get; init; } = "";
}

/// <summary>A setup's cut over every layout a 3D view places, or why it cannot be made.</summary>
/// <param name="Layouts">Each placed layout whose entries name its cell instances, in the view's instance order.</param>
/// <param name="Claimed">The setup's entries the cut read: the footprint build leaves them out of its own list.</param>
/// <param name="Refusal">Why the setup's list cannot be cut (ICP-1's selection refusals, a layout placed twice and cut two ways).</param>
public sealed record C3dCellCutPlan(IReadOnlyList<C3dCellCutLayout> Layouts, IReadOnlySet<EmComponentPort> Claimed, string? Refusal)
{
    /// <summary>Whether any layout has an instance cut out of it.</summary>
    public bool Cuts => Layouts.Any(l => l.Build.Cut is not null);

    /// <summary>The setup each cut layout is lowered with, by full path (<see cref="C3dElaborationOptions.LayoutCuts"/>).</summary>
    public IReadOnlyDictionary<string, EmSetup> LayoutCuts
        => Layouts.Where(l => l.Build.Cut is not null)
                  .GroupBy(l => Path.GetFullPath(l.Frame.DocumentPath), StringComparer.Ordinal)
                  .ToDictionary(g => g.Key, g => g.First().Setup, StringComparer.Ordinal);
}

public static class C3dCellCuts
{
    /// <summary>brief-icf-6 R-icf6-2 — a cut port's sheet that falls to the floor through more than this fraction of the sweep's
    /// shortest wavelength in the dielectric it crosses is warned of: its column's inductance and delay are in the result.</summary>
    public const double TallLandingFraction = 1.0 / 20;

    /// <summary>
    /// The cut <paramref name="setup"/> makes of the layouts <paramref name="drawn"/> places. Null when the setup names no component
    /// port or the view places no layout (the footprint build says so). Reads the layouts — the one
    /// <paramref name="layoutsInMemory"/> holds for a path first, as the elaborator does — and writes nothing.
    /// </summary>
    /// <param name="layoutRegions">The elaborator's <see cref="C3dElaborator.LayoutRegions"/>: a layout solved only inside a region is
    /// cut inside it, as a Planar <c>.cem</c>'s is.</param>
    public static C3dCellCutPlan? Plan(EmSetup setup, C3dElaboration drawn, TechnologyCache cache, string? workspaceCws,
                                       IReadOnlyDictionary<string, LayoutView>? layoutsInMemory = null,
                                       IReadOnlyDictionary<string, EmSolveRegion>? layoutRegions = null)
    {
        ArgumentNullException.ThrowIfNull(setup);
        ArgumentNullException.ThrowIfNull(drawn);
        if (setup.ComponentPorts.Count == 0) return null;
        var frames = drawn.Instances.Where(f => f.Layout && File.Exists(f.DocumentPath)).ToList();
        if (frames.Count == 0) return null;
        bool several = frames.Count > 1;
        var claimed = new HashSet<EmComponentPort>();
        var layouts = new List<C3dCellCutLayout>();
        C3dCellCutPlan Refuse(string why) => new([], claimed, why);

        foreach (var frame in frames)
        {
            // The entries in this layout's frame: as written with one layout; with several, those that start with this instance's name.
            var mine = new List<(EmComponentPort Written, EmComponentPort Original)>();
            foreach (var c in setup.ComponentPorts)
            {
                if (!several || c.Cell is not null || c.Refdes.Trim() == EmSetup.AllComponents) { mine.Add((c, c)); continue; }
                string key = c.Refdes.Trim().Trim('/');
                string prefix = frame.Path + "/";
                if (key.Length > prefix.Length && key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    mine.Add((c with { Refdes = key[prefix.Length..] }, c));
            }
            if (mine.Count == 0) continue;

            string full = Path.GetFullPath(frame.DocumentPath);
            LayoutView view;
            if (layoutsInMemory?.GetValueOrDefault(full) is { } inMemory) view = inMemory;
            else try { view = LayoutPersistence.LoadFromFile(frame.DocumentPath); }
                catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
                { continue; }     // the elaboration refused it already, naming the instance
            if (TechnologyResolver.ResolveForDocument(view.TechRef, frame.DocumentPath, workspaceCws, cache).Resolution.Tech is not { } tech)
                continue;

            var own = setup.Clone();
            own.ComponentPorts = [.. mine.Select(m => m.Written)];
            // A .c3d instance takes the whole layout; only the in-memory view a .cem is built through hands its layout a region.
            own.SolveRegion = layoutRegions?.GetValueOrDefault(full);
            var source = new EmLayoutSource(frame.DocumentPath, view, tech, view.DbuPerMicron);
            if (EmPlanarComponentPorts.Of(own, source) is not { } build) continue;
            string at = several ? frame.Path + "/" : "";
            if (build.Refusal is { } refused) return Refuse(several ? $"{frame.Path}: {refused}" : refused);
            foreach (var (written, original) in mine)
                if (!ReferenceEquals(written, original) || build.InstanceEntries.Contains(written)) claimed.Add(original);
            layouts.Add(new C3dCellCutLayout(frame, own, source, tech, build) { Prefix = at });
        }

        // A layout placed twice is lowered once per cut: two placements cut two ways cannot share it.
        foreach (var g in layouts.Where(l => l.Build.Cut is not null).GroupBy(l => Path.GetFullPath(l.Frame.DocumentPath), StringComparer.Ordinal))
            if (g.Select(l => EmPlanarComponentPorts.SetupKey(l.Setup)).Distinct(StringComparer.Ordinal).Skip(1).Any())
                return Refuse($"'{Path.GetFileName(g.Key)}' is placed more than once in this 3D view ({string.Join(", ", g.Select(l => l.Frame.Path))}), " +
                              "and the cell instances named for each placement differ; a layout placed several times is cut the same way in each.");
        return new C3dCellCutPlan(layouts, claimed, null);
    }

    /// <summary>
    /// brief-icf-1 R-icf1-1 — <paramref name="plan"/> with every pin whose gap sheet cannot be built in <paramref name="drawn"/> (the
    /// elaboration with the cut applied) built against ground instead, by the cut's own rule (<see cref="EmSetup.CutGroundFallbacks"/>):
    /// its reference takes a port of its own when nothing else returns through it, and the generator puts an edge sheet at its face.
    /// The cut geometry does not change, so <paramref name="drawn"/> stays the elaboration of the plan returned. The same plan when
    /// every gap sheet builds.
    /// </summary>
    public static C3dCellCutPlan FallBackToGround(C3dCellCutPlan plan, C3dElaboration drawn, C3dDocument document)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(drawn);
        double per = C3dLowering.Metres(1, document.DbuPerMicron);
        long D(double m) => (long)Math.Round(m / per, MidpointRounding.AwayFromZero);
        var layouts = new List<C3dCellCutLayout>(plan.Layouts.Count);
        bool changed = false;
        foreach (var layout in plan.Layouts)
        {
            var element = drawn.Provenance.Values.FirstOrDefault(p => p.InstancePath == layout.Frame.Path && p.Element is not null)?.Element;
            var fell = new Dictionary<string, string>(layout.Setup.CutGroundFallbacks, StringComparer.Ordinal);
            int scratch = 0;
            foreach (var cp in layout.Build.Ports.Where(p => p.Cutout && p.Ok && p.ReferencePin is not null))
                if (GapSheet(cp, cp.ReferencePin!, layout, drawn, element, "", cp.Name, ref scratch, D) is { Verdict: var why, Refusal: not null })
                    fell[cp.Name] = $"{cp.Name}: {why.TrimEnd('.')}.";
            if (fell.Count == layout.Setup.CutGroundFallbacks.Count) { layouts.Add(layout); continue; }
            var setup = layout.Setup.Clone();
            setup.CutGroundFallbacks = fell;
            if (EmPlanarComponentPorts.Of(setup, layout.Source) is not { Refusal: null } build) { layouts.Add(layout); continue; }
            layouts.Add(layout with { Setup = setup, Build = build });
            changed = true;
        }
        return changed ? plan with { Layouts = layouts } : plan;
    }

    /// <summary>
    /// R-icp3-2 — the sheet at each routed pin face of the plan's cut layouts, as component ports numbered from
    /// <paramref name="firstNumber"/> in the cut's own order (ICP-2's: entry, then hierarchy, then pin), each carried into the view
    /// through its layout instance's placement. A pin the cut left out is not here (its sentence is among the warnings, word for word
    /// as a Planar run says it); a face the generator cannot put a sheet at is here, refused naming <c>path.pin</c>.
    /// </summary>
    public static (List<C3dComponentPort> Ports, List<string> Notes, List<string> Warnings) Ports(
        C3dCellCutPlan plan, C3dElaboration drawn, C3dDocument document, int firstNumber)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var ports = new List<C3dComponentPort>();
        var notes = new List<string>();
        var warnings = new List<string>();
        int next = firstNumber;
        double per = C3dLowering.Metres(1, document.DbuPerMicron);
        long D(double m) => (long)Math.Round(m / per, MidpointRounding.AwayFromZero);

        foreach (var layout in plan.Layouts)
        {
            var build = layout.Build;
            string at = layout.Prefix;
            notes.AddRange(build.Notes.Select(n => at.Length == 0 ? n : $"{layout.Frame.Path}: {n}"));
            warnings.AddRange(build.Warnings.Select(w => at.Length == 0 ? w : $"{layout.Frame.Path}: {w}"));
            var cut = build.Ports.Where(p => p.Cutout && p.Ok).ToList();
            if (cut.Count == 0) continue;

            // The generator over the cut layout: its drawn ports are built again and dropped; a cut port's number states no wave
            // kind or return of the setup's own ports (those name the setup's numbers, not these).
            var genSetup = layout.Setup.Clone();
            int firstCut = cut.Min(p => p.Number);
            // brief-icf-6 R-icf6-1 — a cut port's stated Return is handed to the generator as a drawn 3D port's is, so the one return
            // walk (ReturnStated, ReturnWalk) lands it, or refuses it naming what it found.
            genSetup.Ports3D = [.. genSetup.Ports3D.Where(p => p.Port < firstCut),
                                .. cut.Where(p => p.ReferencePin is null && p.Return is not null).Select(p => new EmPort3D(p.Number, Return: p.Return))];
            var g = Em3dGenerator.GenerateCutPorts(genSetup, layout.Source, layout.Technology);
            // The element transform the layout's solids were lowered with: its metres to the view's.
            var element = drawn.Provenance.Values.FirstOrDefault(p => p.InstancePath == layout.Frame.Path && p.Element is not null)?.Element;
            double fMax;
            try { fMax = layout.Setup.ExpandFrequencies().DefaultIfEmpty(0).Max(); }
            catch (Exception) { fMax = 0; }
            var bands = PlanarExtractor.StackBands(layout.Technology.Stackup);

            foreach (var cp in cut)
            {
                string name = at + cp.Name;
                C3dComponentPort Refused(string why)
                    => new(at + cp.Refdes, cp.Pin, null, null, 0, cp.WidthM, cp.AlongX, [], $"{name}: {why}", false)
                       { Cutout = true, Cell = cp.Cell, CutPart = cp.CutPart, ClayPath = layout.Frame.DocumentPath, SchematicId = cp.SchematicId, Verdict = why };
                // brief-icp-4 R-icp4-2/3 — a pin referenced to another: a gap sheet between the two faces, not an edge sheet.
                if (cp.ReferencePin is { } refPin)
                {
                    ports.Add(GapSheet(cp, refPin, layout, drawn, element, at, name, ref next, D));
                    continue;
                }
                // The generator names the port by the number the cut gave it, which a refused pin does not keep: the next pin is built
                // with it ("Q1.C: Port 5 …" refused, Q1.E built as port 5). The sentence starts with the pin's name, so the number goes.
                string? why = Unnumbered(g.Problem is null ? g.Refusal ?? "the layout's 3D problem could not be built."
                                                           : g.PortsLeftOut.FirstOrDefault(l => l.Port == cp.Number)?.Why, cp.Number);
                var sheet = g.Problem?.Ports.FirstOrDefault(p => p.Number == cp.Number);
                if (why is null && sheet is null) why = "no sheet was built at its face.";
                if (why is null && element is null) why = "its layout instance places no solid to carry the sheet's position by.";
                if (why is not null) { ports.Add(Refused(why)); continue; }

                var t = element!.Value;
                (double X, double Y, double Z) W(Point3 q) => (t.M00 * q.X + t.M01 * q.Y + t.M02 * q.Z + t.Tx,
                                                               t.M10 * q.X + t.M11 * q.Y + t.M12 * q.Z + t.Ty,
                                                               t.M20 * q.X + t.M21 * q.Y + t.M22 * q.Z + t.Tz);
                var (ax, ay, az) = W(sheet!.Min);
                var (bx, by, bz) = W(sheet.Max);
                var ca = new C3dPoint3(D(Math.Min(ax, bx)), D(Math.Min(ay, by)), D(Math.Min(az, bz)));
                var cb = new C3dPoint3(D(Math.Max(ax, bx)), D(Math.Max(ay, by)), D(Math.Max(az, bz)));
                int flat = ca.X == cb.X ? 0 : ca.Y == cb.Y ? 1 : ca.Z == cb.Z ? 2 : -1;
                if (sheet.Annulus is not null || sheet.Quad is not null || flat < 0)
                { ports.Add(Refused("its sheet is not one flat rectangle in the 3D view (the layout instance is turned off the axes).")); continue; }
                var (plane, offset, u0, v0, u1, v1) = flat switch
                {
                    0 => (C3dPlane.YZ, ca.X, ca.Y, ca.Z, cb.Y, cb.Z),
                    1 => (C3dPlane.XZ, ca.Y, ca.X, ca.Z, cb.X, cb.Z),
                    _ => (C3dPlane.XY, ca.Z, ca.X, ca.Y, cb.X, cb.Y),
                };
                var port = new C3dPort
                {
                    Number = next++,
                    Name = name,
                    Kind = Em3dPortKind.Lumped,
                    Plane = plane,
                    Offset = offset,
                    Rect = new C3dRect { Min = new C3dPoint2(u0, v0), Size = new C3dPoint2(u1 - u0, v1 - v0) },
                    Z0 = cp.Z0 is { } z ? C3dPorts.FormatZ0(z) : "50",
                };
                // brief-icf-1 R-icf1-7 — where the sheet landed, said with it: the generator's return walk decided it, and a sheet that
                // fell to the floor through a thick substrate is a different port from one that stops on metal a few µm down.
                // A coplanar return's sheet lies flat: what it spans is the gap to the ground beside the line.
                bool beside = g.PortReturns.TryGetValue(cp.Number, out var ret) && ret.Coplanar;
                double tall = !beside ? Math.Abs(sheet.Max.Z - sheet.Min.Z)
                            : Math.Abs(sheet.Direction.X) > 0.5 ? sheet.Max.X - sheet.Min.X : sheet.Max.Y - sheet.Min.Y;
                string? landing = beside
                    ? $"across to '{ret!.Layer}' beside it, {C3dComponentPorts.Um(tall)} µm"
                    : ret is not null
                    ? $"{(ret.Above ? "up" : "down")} to {(ret.Floor ? "the floor, " : "")}'{ret.Layer}', {C3dComponentPorts.Um(tall)} µm"
                    : null;
                ports.Add(new C3dComponentPort(at + cp.Refdes, cp.Pin, null, port, tall, cp.WidthM, cp.AlongX, [],
                                               null, false)
                {
                    Cutout = true, Cell = cp.Cell, CutPart = cp.CutPart, ClayPath = layout.Frame.DocumentPath, SchematicId = cp.SchematicId,
                    Verdict = landing is null ? "verified" : $"verified, landing {landing}", Landing = landing,
                });
                // Every one of the generator's sentences about this port, "Port 6 returns …" and "Port 6's sheet is …" alike: the
                // possessive ones (a sheet moved in, a return through an opening) were dropped by a match on "Port 6 ".
                string own = $"Port {cp.Number}";
                foreach (string moved in g.PortsMoved)
                    if (moved.StartsWith(own + " ", StringComparison.Ordinal)) notes.Add($"{name} (port {port.Number}){moved[own.Length..]}");
                    else if (moved.StartsWith(own + "'s ", StringComparison.Ordinal)) notes.Add($"{name} (port {port.Number}): its {moved[(own.Length + 3)..]}");
                // brief-icf-6 R-icf6-2 — a sheet that falls to the floor through a thick substrate is a different port from one that stops
                // on metal a few µm down; past λ/20 of the shortest wavelength in what it crosses, said as a warning with the remedy.
                if (ret is { Floor: true } && TallLanding(sheet.Min.Z, sheet.Max.Z, bands, fMax) is { } fraction)
                    warnings.Add(TallLandingWarning($"{name} (port {port.Number})", tall, ret.Layer, fraction, fMax,
                                                    "State the cut entry's Return (or the pin's own, in its Pins) to land the sheet on nearer metal, or on the ground beside " +
                                                    $"the line on its own layer ('{EmPort3D.SameLayerReturn}')."));
            }
        }
        foreach (var r in ports.Where(p => p.Refusal is not null))
            warnings.Add($"{r.Refusal} {PinName(r)} is left out of this run; the other component ports are built.");
        // A pin the cut itself left out is listed too, with its reason, as a refused part is; its sentence is among the build's warnings.
        foreach (var layout in plan.Layouts)
            foreach (var cp in layout.Build.Ports.Where(p => p.Cutout && !p.Ok))
                ports.Add(new C3dComponentPort(layout.Prefix + cp.Refdes, cp.Pin, cp.ReferencePin, null, 0, cp.WidthM, cp.AlongX, [],
                                               layout.Prefix.Length == 0 ? cp.Refusal : $"{layout.Frame.Path}: {cp.Refusal}", false)
                          { Cutout = true, Cell = cp.Cell, CutPart = cp.CutPart, ClayPath = layout.Frame.DocumentPath, Verdict = cp.Refusal ?? "" });
        int built = ports.Count(p => p.Ok);
        if (built > 0)
            notes.Add($"{built} cut face(s) of cell instances left out of the problem carry a lumped sheet from the face to its return, as a " +
                      "drawn edge port's does, as wide as the face; the instances and the sheets are in the solved problem only, not the layout.");
        return (ports, notes, warnings);

        static string PinName(C3dComponentPort p) => p.Pin is { } pin ? $"{p.Refdes}.{pin}" : p.Refdes;

        static string? Unnumbered(string? why, int n)
            => why is null ? null
             : why.StartsWith($"Port {n}'s ", StringComparison.Ordinal) ? "its " + why[$"Port {n}'s ".Length..]
             : why.StartsWith($"Port {n} ", StringComparison.Ordinal) ? "the port " + why[$"Port {n} ".Length..]
             : why;
    }

    /// <summary>brief-icf-6 R-icf6-2 — the fraction of a wavelength at <paramref name="fMaxHz"/> a vertical sheet from
    /// <paramref name="z0"/> to <paramref name="z1"/> (the layout's own metres) spans in the dielectric it crosses (each band's height
    /// times √(εr·μr)), when it is past <see cref="TallLandingFraction"/>; null otherwise.</summary>
    internal static double? TallLanding(double z0, double z1, IReadOnlyList<PlanarExtractor.StackBand> bands, double fMaxHz)
    {
        if (!(fMaxHz > 0)) return null;
        double lo = Math.Min(z0, z1), hi = Math.Max(z0, z1), optical = 0;
        foreach (var b in bands.Where(b => b.Layer.Kind == StackupKind.Dielectric))
            optical += Math.Max(0, Math.Min(hi, b.TopM) - Math.Max(lo, b.BottomM)) * Math.Sqrt(Math.Max(1, b.Layer.Epsr) * Math.Max(1, b.Layer.Mur));
        double fraction = optical * fMaxHz / 299_792_458.0;
        return fraction > TallLandingFraction ? fraction : null;
    }

    /// <summary>brief-icf-6 R-icf6-2 — the warning for a sheet <see cref="TallLanding"/> found past λ/20, a cut pin's or a drawn port's:
    /// <paramref name="who"/> names it, <paramref name="remedy"/> is the sentence that says where its return is stated.</summary>
    internal static string TallLandingWarning(string who, double heightM, string floor, double fraction, double fMaxHz, string remedy)
        => $"{who}: its sheet falls {C3dComponentPorts.Um(heightM)} µm to the floor ('{floor}'), " +
           $"{fraction.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} of a wavelength in the dielectric it " +
           $"crosses at {(fMaxHz / 1e9).ToString("G4", System.Globalization.CultureInfo.InvariantCulture)} GHz, past λ/20, so the port " +
           $"carries that column's inductance and delay into the result. {remedy}";

    /// <summary>
    /// brief-icp-4 R-icp4-2 — the gap sheet between a cut pin's face and its reference pin's face (the cut has checked that they face
    /// each other across one axis on one layer): flat, at mid-copper height, from face to face across the width the two share, its
    /// positive end the signal pin's conductor and its negative end the reference pin's. Verified as the 3D gap sheet is: no copper
    /// inside it (R-icp3-3's addition — a sheet crossing other metal is refused naming it).
    /// </summary>
    private static C3dComponentPort GapSheet(EmPlanarComponentPort cp, string refPin, C3dCellCutLayout layout, C3dElaboration drawn,
                                              C3dTransform? element, string at, string name, ref int next, Func<double, long> d)
    {
        C3dComponentPort Refused(string why)
            => new(at + cp.Refdes, cp.Pin, refPin, null, 0, cp.WidthM, cp.AlongX, [], $"{name}: {why}", false)
               { Cutout = true, Cell = cp.Cell, CutPart = cp.CutPart, ClayPath = layout.Frame.DocumentPath, SchematicId = cp.SchematicId, Verdict = why };
        var cutPins = layout.Build.Cut!.Pins;
        var sPin = cutPins.FirstOrDefault(p => p.Path == cp.Refdes && p.Pin == cp.Pin);
        var rPin = cutPins.FirstOrDefault(p => p.Path == cp.Refdes && p.Pin.Equals(refPin, StringComparison.OrdinalIgnoreCase));
        if (sPin?.Face is not { } sf || rPin?.Face is not { } rf) return Refused($"its face or its Reference {refPin}'s face was not found.");
        if (element is not { } t) return Refused("its layout instance places no solid to carry the sheet's position by.");
        if (Math.Abs(t.M02) > 1e-12 || Math.Abs(t.M12) > 1e-12 || Math.Abs(t.M20) > 1e-12 || Math.Abs(t.M21) > 1e-12 || Math.Abs(t.M22 - 1) > 1e-12)
            return Refused("its layout instance is turned out of the horizontal, and a gap sheet lies flat on the copper.");
        double per = C3dLowering.Metres(1, layout.Source.DbuPerMicron);
        bool alongX = sf.X0 == sf.X1;                       // the faces' normal runs along x
        double sAt = (alongX ? sf.X0 : sf.Y0) * per, rAt = (alongX ? rf.X0 : rf.Y0) * per;
        double lo = Math.Max(alongX ? sf.Y0 : sf.X0, alongX ? rf.Y0 : rf.X0) * per;
        double hi = Math.Min(alongX ? sf.Y1 : sf.X1, alongX ? rf.Y1 : rf.X1) * per;
        (double X, double Y) Plan(double n, double tr) => alongX ? (n, tr) : (tr, n);
        (double X, double Y) World((double X, double Y) q) => (t.M00 * q.X + t.M01 * q.Y + t.Tx, t.M10 * q.X + t.M11 * q.Y + t.Ty);

        // The conductor just outside each face, on its own layer where the elaboration says which layer a conductor came from.
        string prefix = layout.Frame.Path + "/";
        var conductors = drawn.Solids.Where(x => x.Role == Em3dRole.Conductor && x.Primitive is Em3dExtrudedPolygon).ToList();
        double nudge = Math.Max(1e-9, 0.01 * (hi - lo));
        double mid = (lo + hi) / 2;
        Em3dSolid? At(double faceAt, double outward, LayerKey layer)
        {
            var w = World(Plan(faceAt + outward * nudge, mid));
            var holding = conductors.Where(x => x.Name.StartsWith(prefix, StringComparison.Ordinal) && x.Primitive is Em3dExtrudedPolygon ep &&
                                                C3dThermal.Inside(ep, new Point3(w.X, w.Y, (ep.ZBottom + ep.ZTop) / 2), 0)).ToList();
            return holding.FirstOrDefault(x => drawn.Origins.TryGetValue(x.Name, out var o) && o.DrawingLayer == layer) ?? holding.FirstOrDefault();
        }
        double sOut = Math.Sign(sAt - rAt), rOut = -sOut;     // each conductor lies beyond its own face, away from the other
        var sSolid = At(sAt, sOut, sPin.Layer);
        var rSolid = At(rAt, rOut, rPin.Layer);
        if (sSolid is null || rSolid is null)
            return Refused($"no conductor of the 3D model meets {(sSolid is null ? "its face" : $"its Reference {refPin}'s face")}.");
        var sp = (Em3dExtrudedPolygon)sSolid.Primitive;
        var rp = (Em3dExtrudedPolygon)rSolid.Primitive;
        if (Math.Abs(sp.ZBottom - rp.ZBottom) > per || Math.Abs(sp.ZTop - rp.ZTop) > per)
            return Refused($"its conductor '{sSolid.Name}' and its Reference {refPin}'s '{rSolid.Name}' are at two heights; a gap sheet lies between two faces on one copper layer.");
        double z = (sp.ZBottom + sp.ZTop) / 2;
        // No copper inside the sheet: sampled across it, strictly inside its edges.
        for (int i = 1; i < 6; i++)
            for (int j = 1; j < 6; j++)
            {
                var w = World(Plan(sAt + (rAt - sAt) * i / 6.0, lo + (hi - lo) * j / 6.0));
                if (conductors.FirstOrDefault(x => x.Primitive is Em3dExtrudedPolygon ep && ep.ZBottom < z && z < ep.ZTop &&
                                                   C3dThermal.Inside(ep, new Point3(w.X, w.Y, z), 0)) is { } inside)
                    return Refused($"copper of '{inside.Name}' lies inside its gap sheet, between its face and its Reference {refPin}'s face.");
            }
        var a = World(Plan(Math.Min(sAt, rAt), lo));
        var b = World(Plan(Math.Max(sAt, rAt), hi));
        long x0 = d(Math.Min(a.X, b.X)), y0 = d(Math.Min(a.Y, b.Y)), x1 = d(Math.Max(a.X, b.X)), y1 = d(Math.Max(a.Y, b.Y));
        var port = new C3dPort
        {
            Number = next++,
            Name = name,
            Kind = Em3dPortKind.Lumped,
            Plane = C3dPlane.XY,
            Offset = d(z),
            Rect = new C3dRect { Min = new C3dPoint2(x0, y0), Size = new C3dPoint2(x1 - x0, y1 - y0) },
            Z0 = cp.Z0 is { } z0 ? C3dPorts.FormatZ0(z0) : "50",
            Positive = sSolid.Name,
            Negative = rSolid.Name,
        };
        return new C3dComponentPort(at + cp.Refdes, cp.Pin, refPin, port, Math.Abs(rAt - sAt), hi - lo, alongX, [], null, false)
        {
            Cutout = true, Cell = cp.Cell, CutPart = cp.CutPart, ClayPath = layout.Frame.DocumentPath, SchematicId = cp.SchematicId, Verdict = "verified",
        };
    }
}
