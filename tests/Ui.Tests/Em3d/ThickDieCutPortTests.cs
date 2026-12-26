// brief-icf-6 — 3D on a thick die: where a cut pin's sheet lands, and the air box. A synthetic fixture: the shipped silicon RFIC
// technology with its substrate made 750 µm thick (the undrawn backside the floor), a 40 × 20 µm cell cut out of a 10 µm line.
// Assembled problems only, nothing solved.

using System.Text.Json.Nodes;
using CircuitRF.Core.Design;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Design.ThreeD;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine.Em3d;
using CircuitRF.Engine.Mom;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Em3d;

public sealed class ThickDieCutPortTests(ThickDieCutPortTests.Fixture fx, ITestOutputHelper output) : IClassFixture<ThickDieCutPortTests.Fixture>
{
    private const int Dbu = 1000;
    private static readonly LayerKey M1 = new(1, 0), M2 = new(2, 0), M3 = new(3, 0);
    private static long Um(double v) => (long)Math.Round(v * Dbu);

    // ── Gate 1 (R-icf6-1): a stated Return lands every sheet on it; without it, the walk lands them as before ───────────────

    [Fact]
    public void AStatedReturn_LandsEverySheetOnIt_AndWithoutIt_TheWalkDecides()
    {
        // Pins on Metal2 with plates of Metal3 above and Metal1 below each face: the walk takes the nearer, Metal1 (0.85 µm down
        // against 1 µm up); Return: Metal3 sends both up, and one pin's own Return overrides the entry's walk for that pin alone.
        var walked = Landings(fx.Stacked(), new EmComponentPort("X1"));
        Assert.All(walked, l => Assert.StartsWith("down to 'Metal1'", l.Landing));
        var stated = Landings(fx.Stacked(), new EmComponentPort("X1") { Return = "Metal3" });
        Assert.All(stated, l => Assert.StartsWith("up to 'Metal3'", l.Landing));
        var perPin = Landings(fx.Stacked(), new EmComponentPort("X1").WithPins(new Dictionary<string, EmPinOptions> { ["B"] = new() { Return = "Metal3" } }));
        Assert.StartsWith("down to 'Metal1'", perPin.Single(l => l.Pin == "A").Landing);
        Assert.StartsWith("up to 'Metal3'", perPin.Single(l => l.Pin == "B").Landing);

        // The .cem keys: the entry's Return and a pin's, read back as written.
        var setup = fx.Setup(new EmComponentPort("X1") { Return = "Metal3" }.WithPins(new Dictionary<string, EmPinOptions> { ["B"] = new() { Return = "Metal1" } }));
        var back = EmSetupPersistence.Deserialize(EmSetupPersistence.Serialize(setup));
        Assert.Equal(setup.ComponentPorts, back.ComponentPorts);
        Assert.Equal("Metal1", back.ComponentPorts[0].ReturnOf("B"));
        Assert.Equal("Metal3", back.ComponentPorts[0].ReturnOf("A"));
    }

    // ── Gate 2 (R-icf6-1): a Return that does not cover a face is refused, naming the pin and what it found ─────────────────

    [Fact]
    public void AReturnThatDoesNotCoverAFace_IsRefused_NamingThePin()
    {
        var g = Problem(fx.Die(), new EmComponentPort("X1") { Return = "Metal1" });
        var cut = g.ComponentPorts!.Ports.Where(p => p.Cutout).ToList();
        foreach (var p in cut) output.WriteLine(C3dComponentPorts.Describe(p));
        Assert.StartsWith("down to 'Metal1'", cut.Single(p => p.Pin == "A").Landing);
        var b = cut.Single(p => p.Pin == "B");
        Assert.False(b.Ok);
        Assert.StartsWith("X1.B: ", b.Refusal, StringComparison.Ordinal);
        Assert.Contains("finds no metal of 'Metal1' (as its cut entry's Return states)", b.Refusal, StringComparison.Ordinal);
        Assert.Contains("'Metal1' (no metal under the line's end)", b.Refusal, StringComparison.Ordinal);
    }

    /// <summary>A pin on the lowest metal has only the backside under it. Its Return stated as the same layer, by that name or by the
    /// layer's own, is one flat sheet across to the ground beside the line, at a height both have metal at: the wide ground is drawn
    /// as a sheet at its level's face, the line as a solid.</summary>
    [Theory]
    [InlineData(EmPort3D.SameLayerReturn)]
    [InlineData("Metal1")]
    public void APinOnTheLowestMetal_ReturnsAcrossTheGapToGroundBesideIt(string stated)
    {
        var g = Problem(fx.Lowest(), new EmComponentPort("X1") { Return = stated });
        var cut = g.ComponentPorts!.Ports.Where(p => p.Cutout).ToList();
        Assert.Equal(2, cut.Count);
        foreach (var p in cut)
        {
            Assert.True(p.Ok, p.Refusal);
            Assert.Equal("across to 'Metal1' beside it, 5 µm", p.Landing);
            var sheet = g.Problem!.Ports.Single(q => q.Number == p.Port!.Number);
            Assert.Equal(sheet.Min.Z, sheet.Max.Z, 12);
            Assert.Equal(g.Problem.Sheets.Single(s => s.Name == sheet.NegativeObject).Z, sheet.Min.Z, 12);
        }
        Assert.DoesNotContain(g.Warnings, w => w.Contains("its sheet falls", StringComparison.Ordinal) && w.StartsWith("X1.", StringComparison.Ordinal));
    }

    /// <summary>An emitter on Metal2 over ground drawn on Metal1 that stops short of its face, and is joined to it by a via further on: one
    /// Return for the instance lands the base beside its line and the emitter straight down, on a tab of the ground drawn in the solved
    /// problem. The ground is on no backside, and the emitter's metal is not called unconnected: the base's port returns through it.</summary>
    [Fact]
    public void AnEmitterShortOfItsStatedGround_LandsOnATabOfIt()
    {
        var g = Problem(fx.Emitter(), new EmComponentPort("X1") { Return = "Metal1" });
        var cut = g.ComponentPorts!.Ports.Where(p => p.Cutout).ToDictionary(p => p.Pin!);
        Assert.All(cut.Values, p => Assert.True(p.Ok, p.Refusal));
        Assert.StartsWith("across to 'Metal1' beside it", cut["B"].Landing);
        Assert.Equal("down to 'Metal1', 1.85 µm", cut["E"].Landing);
        Assert.Contains(g.Notes, n => n.Contains("X1.E: 'Metal1', its Return, stops 3 µm from under its face", StringComparison.Ordinal));
        Assert.DoesNotContain(g.Warnings, w => w.StartsWith("X1.E", StringComparison.Ordinal));
    }

    /// <summary>With no net naming ground, the nearest metal beside a pin's line can be another pin's wire: it carries that pin's port,
    /// so it is not taken as this one's ground.</summary>
    [Fact]
    public void ASameLayerReturn_DoesNotTakeAnotherPortsWireAsGround()
    {
        // No pin keeps a port, so the problem itself is refused with the pin's reason.
        var g = Em3dSetupProblem.Of(fx.Setup(new EmComponentPort("X1") { Return = EmPort3D.SameLayerReturn }), fx.Source(fx.TwoWires()), fx.Tech);
        Assert.False(g.Ok);
        Assert.Contains("which is not ground (another port is on it)", g.Refusal, StringComparison.Ordinal);
    }

    /// <summary>R-icf6-1 — Planar has no sheet to land: a stated Return changes nothing there and is said once.</summary>
    [Fact]
    public void Planar_IgnoresReturn_AndSaysSoOnce()
    {
        var planar = fx.Setup(new EmComponentPort("X1") { Return = "Metal1" }.WithPins(new Dictionary<string, EmPinOptions> { ["B"] = new() { Return = "Metal2" } }));
        planar.Solver3D = Em3dSolverChoice.None;
        planar.AnalysisKind = EmAnalysisKind.Planar;
        var build = EmPlanarComponentPorts.Build(planar, fx.Source(fx.Die()))!;
        Assert.Single(build.Notes, n => n.StartsWith("The cut entries' Return is not used on Planar", StringComparison.Ordinal));
        Assert.Equal(2, build.Ports.Count(p => p.Cutout && p.Ok));
    }

    // ── Gate 3 (R-icf6-2): check warns on a sheet falling ~755 µm, and not on one landing a few µm down ───────────────────────

    [Fact]
    public void Check_WarnsOnASheetFallingToTheFloor_NotOnOneLandingNearby()
    {
        string cem = fx.Cem("warn", fx.Die(), new EmComponentPort("X1"));
        var (_, stdout, stderr) = CliProcess.Run(RepoRoot(), [], "check", cem, "--json");
        output.WriteLine(stderr);
        var diagnostics = JsonNode.Parse(stdout)!["diagnostics"]!.AsArray()
            .Select(d => (Id: d!["id"]!.GetValue<string>(), Message: d["message"]!.GetValue<string>())).ToList();
        foreach (var d in diagnostics.Where(d => d.Message.Contains("X1.", StringComparison.Ordinal))) output.WriteLine($"{d.Id}: {d.Message}");
        var falls = Assert.Single(diagnostics, d => d.Id == "check.cem.component-port-warning" && d.Message.Contains("falls", StringComparison.Ordinal));
        Assert.Contains("X1.B (port ", falls.Message, StringComparison.Ordinal);
        Assert.Matches(@"falls 75\d(\.\d+)? µm to the floor \('Backside Metal'\)", falls.Message);
        Assert.Contains("State the cut entry's Return", falls.Message, StringComparison.Ordinal);
        // Each pin's landing and height, in its port's line: A on Metal1 a few µm down, B on the floor.
        Assert.Contains(diagnostics, d => d.Id == "check.cem.component-port" && d.Message.Contains("X1.A", StringComparison.Ordinal)
                                          && System.Text.RegularExpressions.Regex.IsMatch(d.Message, @"landing down to 'Metal1', [0-4](\.\d+)? µm"));
        Assert.Contains(diagnostics, d => d.Id == "check.cem.component-port" && d.Message.Contains("X1.B", StringComparison.Ordinal)
                                          && d.Message.Contains("landing down to the floor, 'Backside Metal', 75", StringComparison.Ordinal));
    }

    // ── Gate 4 (R-icf6-3): a sheet to the floor pads the sides from the column and runs the substrate to the box ─────────────

    [Fact]
    public void ASheetToTheFloor_PadsFromTheColumn_AndTheSubstrateReachesTheBox()
    {
        var g = Problem(fx.Die(), new EmComponentPort("X1"));
        var p = g.Problem!;
        double column = Assert.IsType<double>(p.PaddingColumnM);
        output.WriteLine($"column {column * 1e6:F2} µm; box x {p.Boundary.Min.X * 1e6:F1} … {p.Boundary.Max.X * 1e6:F1} µm");
        foreach (var n in g.Notes) output.WriteLine(n);
        Assert.InRange(column, 750e-6, 760e-6);
        var (lo, hi) = p.PaddedContent!.Value;
        foreach (double pad in new[] { lo.X - p.Boundary.Min.X, p.Boundary.Max.X - hi.X, lo.Y - p.Boundary.Min.Y, p.Boundary.Max.Y - hi.Y })
            Assert.InRange(pad, 0.9 * column, 1.1 * column);     // the cap: on a thick die the largest extent is the column
        Assert.Contains(g.Notes, n => n.StartsWith("A port sheet reaches the undrawn ground floor", StringComparison.Ordinal));
        var silicon = p.Solids.Single(s => g.Origins.TryGetValue(s.Name, out var o) && o.StackupEntry == "Silicon");
        var b = Em3dProblem.Bounds(silicon.Primitive);
        Assert.Equal((p.Boundary.Min.X, p.Boundary.Min.Y, p.Boundary.Max.X, p.Boundary.Max.Y), (b.X0, b.Y0, b.X1, b.Y1));
    }

    /// <summary>On a thin die the column is the lines' height and the box is <see cref="Em3dGenerator.DefaultPaddingColumn"/> of them away on the
    /// sides and the top alike: at one, a line reads low in inductance. A stated face is used as stated.</summary>
    [Fact]
    public void AThinDie_PadsTheSidesAndTheTopByFiveColumns()
    {
        var setup = fx.Setup(new EmComponentPort("X1"));
        const double column = 80e-6, extent = 600e-6;
        var d = Em3dGenerator.DefaultFacePadding(setup, 2e9, extent, 0.1e-6, null, column);
        foreach (var (face, span) in new[] { ("xmin", extent), ("ymax", 60e-6), ("zmax", column) })
        {
            Assert.InRange(d.For(face, span), 4.7 * column, 5.3 * column);
            Assert.Contains("5 × the port column", d.Basis(face, span));
        }
        Assert.False(d.ColumnGoverns("zmin", column));
        setup.AirBox = new EmAirBox { ZMax = new EmAirBoxFace(40, null) };
        string note = Em3dGenerator.ColumnNote(setup, (0, 0, extent, 60e-6, 0, column), 2e9, 0.1e-6, null, column)!;
        Assert.DoesNotContain("zmax", note);
        Assert.Contains("xmin, xmax, ymin, ymax", note);
    }

    /// <summary>Gate 4's other half — with no sheet to the floor the box is the one the old call builds (no column passed), the slabs
    /// stop at the artwork and the problem carries no column or padded content: the code path is today's.</summary>
    [Fact]
    public void NoSheetToTheFloor_KeepsTodaysBox()
    {
        var g = Problem(fx.Die(metal1UnderB: true), new EmComponentPort("X1") { Return = "Metal1" });
        var p = g.Problem!;
        Assert.All(g.ComponentPorts!.Ports.Where(c => c.Cutout), c => Assert.StartsWith("down to 'Metal1'", c.Landing));
        Assert.Null(p.PaddingColumnM);
        Assert.Null(p.PaddedContent);
        Assert.DoesNotContain(g.Notes, n => n.Contains("port column", StringComparison.Ordinal) || n.Contains("run to the air box's sides", StringComparison.Ordinal));
        var silicon = p.Solids.Single(s => g.Origins.TryGetValue(s.Name, out var o) && o.StackupEntry == "Silicon");
        var b = Em3dProblem.Bounds(silicon.Primitive);
        var (lo, hi) = Em3dGenerator.ContentBounds(p);
        Assert.Equal((lo.X, lo.Y, hi.X, hi.Y), (b.X0, b.Y0, b.X1, b.Y1));
        var old = Em3dGenerator.PaddedAirBox(fx.Setup(new EmComponentPort("X1")), (lo.X, lo.Y, hi.X, hi.Y, lo.Z, hi.Z), 10e9, p.Boundary.Min.Z,
                                             [], [], out _, p.PaddingHeightM, p.PaddingHeightBelowM);
        Assert.Equal(old, p.Boundary with { Material = null });
    }

    // ── The field test's re-run on main ──────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A stated Return whose metal stops short of the face by more than a tenth of its width is refused, as a solve refuses
    /// it. It used to be moved in up to three widths (the .c3d's rule), silently: on the field test a capacitor pin's sheet slid
    /// 4 µm along its line onto a via stack of its own net. Automatic is unchanged.</summary>
    [Fact]
    public void AStatedReturnShortOfTheFace_IsRefused_NotMovedAlongTheLine()
    {
        var v = fx.Die();
        v.Shapes.Add(R(M1, 55, -20, 80, 20));                  // under B's line, 15 µm (1.5 widths) in from its face
        var cut = Problem(v, new EmComponentPort("X1") { Return = "Metal1" }).ComponentPorts!.Ports.Where(p => p.Cutout).ToList();
        foreach (var p in cut) output.WriteLine(C3dComponentPorts.Describe(p));
        Assert.StartsWith("down to 'Metal1'", cut.Single(p => p.Pin == "A").Landing);
        var b = cut.Single(p => p.Pin == "B");
        Assert.False(b.Ok);
        Assert.Matches(@"its metal stops 15(\.0+)? µm short of the port's end of the line", b.Refusal);
        Assert.StartsWith("down to the floor", Landings(v, new EmComponentPort("X1")).Single(l => l.Pin == "B").Landing);
    }

    /// <summary>Every sentence the generator makes about a cut port reaches the run under the pin's name: the possessive ones
    /// ("Port 2's return passes through an opening …", "Port 2's sheet is … inside its line's end") were dropped by a match on
    /// "Port 2 ".</summary>
    [Fact]
    public void TheGeneratorsNotesAboutACutPort_ReachTheRun_UnderItsPin()
    {
        var v = fx.Die();
        // An opening in Metal1 round B's face, metal all round it and none under it: the walk passes through it to the floor.
        v.Shapes.Add(new PolygonShape
        {
            Layer = M1, Xy = [Um(20), Um(-25), Um(60), Um(-25), Um(60), Um(25), Um(20), Um(25)],
            Holes = [[Um(30), Um(-15), Um(50), Um(-15), Um(50), Um(15), Um(30), Um(15)]],
        });
        var g = Problem(v, new EmComponentPort("X1"));
        foreach (var n in g.Notes.Where(n => n.StartsWith("X1.", StringComparison.Ordinal))) output.WriteLine(n);
        Assert.Contains(g.Notes, n => n.StartsWith("X1.B (port 2): its return passes through an opening in 'Metal1' round its line's end",
                                                   StringComparison.Ordinal));
    }

    /// <summary>A cut instance whose every sheet the generator refuses has no port, as one the cut leaves portless has none: it rides
    /// beside the ports, so the co-simulation netlist places it, and the run names it. Only the 3D build knows it, after the cut, and
    /// it used to drop out of <c>_cosim</c> without a word.</summary>
    [Fact]
    public void ACutInstanceWhoseEverySheetIsRefused_IsPlacedInTheNetlist_AndNamed()
    {
        var g = Problem(fx.Ported(metal1UnderA: false), new EmComponentPort("X1") { Return = "Metal1" });
        var parts = g.ComponentPorts!;
        Assert.All(parts.Ports.Where(p => p.Cutout), p => Assert.False(p.Ok));
        var x1 = Assert.Single(parts.Portless);
        Assert.Equal("X1", x1.Refdes);
        Assert.NotNull(x1.Cut);
        Assert.Contains(parts.Warnings, w => w.StartsWith("X1 is cut out of the problem and has no port left on it: the co-simulation netlist " +
                                                          "places its model", StringComparison.Ordinal));
        Assert.Equal("X1", Assert.Single(Assert.IsType<EmCoSimPortList>(g.CoSimPorts).Portless).Refdes);
    }

    /// <summary>A refused pin's sentence does not name the port number the cut gave it before the refusal, which the next pin is built
    /// with: on the field test "Q1.C: Port 5 …" was refused and Q1.E built as port 5.</summary>
    [Fact]
    public void ARefusedPin_IsNotNamedByTheNumberTheNextPinIsBuiltWith()
    {
        var cut = Problem(fx.Die(metal1UnderB: true, metal1UnderA: false), new EmComponentPort("X1") { Return = "Metal1" })
            .ComponentPorts!.Ports.Where(p => p.Cutout).ToList();
        foreach (var p in cut) output.WriteLine(C3dComponentPorts.Describe(p));
        Assert.Equal(1, cut.Single(p => p.Pin == "B").Port!.Number);
        var a = cut.Single(p => p.Pin == "A");
        Assert.StartsWith("X1.A: the port on 'Metal3' finds no metal of 'Metal1'", a.Refusal, StringComparison.Ordinal);
        Assert.DoesNotContain("Port 1", a.Refusal, StringComparison.Ordinal);
    }

    /// <summary>A drawn port's sheet that falls to the floor past λ/20 is warned of as a cut pin's is, by the same check: on the
    /// generator's own problem, and through the 3D view a .cem naming cell instances is built in. Port 2, landing on local Metal1, is
    /// not. Before, only cut pins were checked, and the field test's four drawn ports fell 755 µm without a word.</summary>
    [Fact]
    public void ADrawnPortsSheetFallingToTheFloor_IsWarnedOf_AsACutPinsIs()
    {
        var plain = fx.Setup(new EmComponentPort("X1"));
        plain.ComponentPorts = [];
        var generated = Em3dGenerator.Generate(plain, fx.Source(fx.Ported(metal1UnderA: true)), fx.Tech);
        var throughView = Problem(fx.Ported(metal1UnderA: true), new EmComponentPort("X1"));
        foreach (var g in new[] { generated, throughView })
        {
            Assert.True(g.Ok, g.Refusal);
            foreach (var w in g.Warnings) output.WriteLine(w);
            var falls = Assert.Single(g.Warnings, w => w.StartsWith("Port 1: its sheet falls", StringComparison.Ordinal));
            Assert.Matches(@"falls 75\d(\.\d+)? µm to the floor \('Backside Metal'\), 0\.\d+ of a wavelength", falls);
            Assert.Contains("State its Return in the setup's 3D port table", falls, StringComparison.Ordinal);
            Assert.DoesNotContain(g.Warnings, w => w.StartsWith("Port 2:", StringComparison.Ordinal));
        }
        Assert.Contains(throughView.Warnings, w => w.StartsWith("X1.B (port ", StringComparison.Ordinal) && w.Contains("its sheet falls", StringComparison.Ordinal));
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────────────────────────────────

    private Em3dGenerationResult Problem(LayoutView view, EmComponentPort entry)
    {
        var g = Em3dSetupProblem.Of(fx.Setup(entry), fx.Source(view), fx.Tech);
        Assert.True(g.Ok, g.Refusal);
        return g;
    }

    private List<(string Pin, string Landing)> Landings(LayoutView view, EmComponentPort entry)
    {
        var cut = Problem(view, entry).ComponentPorts!.Ports.Where(p => p.Cutout).ToList();
        foreach (var p in cut) output.WriteLine(C3dComponentPorts.Describe(p));
        Assert.Equal(2, cut.Count);
        Assert.All(cut, p => Assert.True(p.Ok, p.Refusal));
        return [.. cut.Select(p => (p.Pin!, p.Landing!))];
    }

    private static RectShape R(LayerKey l, double x0, double y0, double x1, double y1)
        => new() { Layer = l, X1 = Um(Math.Min(x0, x1)), Y1 = Um(Math.Min(y0, y1)), X2 = Um(Math.Max(x0, x1)), Y2 = Um(Math.Max(y0, y1)) };

    private static LabelShape Edge(double x, LayoutRotation dir, string text) => new()
    {
        Layer = M3, PortLayer = M3, X = Um(x), Y = 0, Text = text, Height = Um(5), IsPort = true, PortKind = PlanarPortKind.Edge,
        PortDirection = dir,
    };

    private static string RepoRoot()
    {
        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "circuitRF.slnx"))) repo = Path.GetDirectoryName(repo)!;
        return repo;
    }

    public sealed class Fixture : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("icf6-").FullName;
        public Technology Tech { get; }
        private int _n;

        public Fixture()
        {
            Tech = ShippedTechnologies.Load("rfic-Si_3LM_TFR_100um");
            Tech.Stackup.Layers.Single(l => l.Name == "Silicon").ThicknessDbu = Um(750);
            TechPersistence.SaveToFile(Path.Combine(_root, "tech.ctech"), Tech);
            WorkspacePersistence.SaveToFile(Path.Combine(_root, ".cws"), new CwsFile { DefaultTechRef = "tech.ctech" });
            // A 40 × 20 µm cell, pin A on its left face and B on its right, 10 µm wide: on Metal3 (Q3) and on Metal2 (Q2).
            foreach (var (name, layer) in new[] { ("Q3", M3), ("Q2", M2), ("Q1", M1) })
                Cell(name, v =>
                {
                    v.Pins.Add(new LayoutPin { Name = "A", X = 0, Y = 0, WidthDbu = Um(10), OutwardDeg = 180, Layer = layer });
                    v.Pins.Add(new LayoutPin { Name = "B", X = Um(40), Y = 0, WidthDbu = Um(10), OutwardDeg = 0, Layer = layer });
                    v.Shapes.Add(R(layer, 0, -10, 40, 10));
                });
        }

        private void Cell(string name, Action<LayoutView> draw)
        {
            string dir = CellFolder.CreateCellFolder(_root, name);
            var v = new LayoutView { DbuPerMicron = Dbu };
            draw(v);
            CellCreate.WriteLayoutView(dir, name, v);
        }

        private static LayoutView Line(string cell, LayerKey layer)
        {
            var v = new LayoutView { DbuPerMicron = Dbu };
            v.Shapes.Add(R(layer, -100, -5, 0, 5));
            v.Shapes.Add(R(layer, 40, -5, 140, 5));
            v.Instances.Add(new LayoutInstance { CellRef = "../../" + cell, X = 0, Y = 0, Mag = 1.0, SchematicId = "X1" });
            return v;
        }

        /// <summary>The field test's shape: a Metal3 line through Q3, local Metal1 under A's face only (under B's too, or only, when
        /// asked).</summary>
        public LayoutView Die(bool metal1UnderB = false, bool metal1UnderA = true)
        {
            var v = Line("Q3", M3);
            if (metal1UnderA) v.Shapes.Add(R(M1, -20, -20, 10, 20));
            if (metal1UnderB) v.Shapes.Add(R(M1, 30, -20, 60, 20));
            return v;
        }

        /// <summary>The Metal3 line through Q3 with a drawn edge port at each end: port 1's end over nothing (its sheet falls to the
        /// floor), port 2's over local Metal1; local Metal1 under A's face too, when asked.</summary>
        public LayoutView Ported(bool metal1UnderA)
        {
            var v = Line("Q3", M3);
            if (metal1UnderA) v.Shapes.Add(R(M1, -20, -20, 10, 20));
            v.Shapes.Add(R(M1, 120, -20, 150, 20));
            v.Shapes.Add(Edge(-100, LayoutRotation.R0, "1"));
            v.Shapes.Add(Edge(140, LayoutRotation.R180, "2"));
            return v;
        }

        /// <summary>A Metal1 line through Q1, the lowest metal, with Metal1 ground 5 µm to each side of it.</summary>
        public LayoutView Lowest()
        {
            var v = Line("Q1", M1);
            v.Shapes.Add(R(M1, -100, 10, 140, 40));
            v.Shapes.Add(R(M1, -100, -40, 140, -10));
            return v;
        }

        /// <summary>A cell with both pins on its left face, 20 µm apart, each on its own Metal1 wire, and no ground drawn.</summary>
        public LayoutView TwoWires()
        {
            if (!Directory.Exists(Path.Combine(_root, "QW")))
                Cell("QW", c =>
                {
                    c.Pins.Add(new LayoutPin { Name = "A", X = 0, Y = 0, WidthDbu = Um(10), OutwardDeg = 180, Layer = M1 });
                    c.Pins.Add(new LayoutPin { Name = "B", X = 0, Y = Um(20), WidthDbu = Um(10), OutwardDeg = 180, Layer = M1 });
                    c.Shapes.Add(R(M1, 0, -5, 40, 5));
                    c.Shapes.Add(R(M1, 0, 15, 40, 25));
                });
            var v = new LayoutView { DbuPerMicron = Dbu };
            v.Shapes.Add(R(M1, -100, -5, 0, 5));
            v.Shapes.Add(R(M1, -100, 15, 0, 25));
            v.Instances.Add(new LayoutInstance { CellRef = "../../QW", X = 0, Y = 0, Mag = 1.0, SchematicId = "X1" });
            return v;
        }

        /// <summary>A transistor's base wire on Metal1 and emitter lead on Metal2, the lead ending on Metal1 ground through a via 4 µm from its face.</summary>
        public LayoutView Emitter()
        {
            if (!Directory.Exists(Path.Combine(_root, "QE")))
                Cell("QE", c =>
                {
                    c.Pins.Add(new LayoutPin { Name = "B", X = 0, Y = 0, WidthDbu = Um(4), OutwardDeg = 180, Layer = M1 });
                    c.Pins.Add(new LayoutPin { Name = "E", X = Um(5), Y = Um(-6), WidthDbu = Um(3), OutwardDeg = 270, Layer = M2 });
                    c.Shapes.Add(R(M1, 0, -2, 3, 2));
                    c.Shapes.Add(R(M2, 3.5, -6, 6.5, 2));
                });
            var v = new LayoutView { DbuPerMicron = Dbu };
            v.Shapes.Add(R(M1, -60, -2, 0, 2));
            v.Shapes.Add(R(M1, -60, -36, 60, -9));
            v.Shapes.Add(R(M2, 3.5, -16, 6.5, -6));
            v.Shapes.Add(R(new LayerKey(5, 0), 4, -13, 6, -10));
            v.Instances.Add(new LayoutInstance { CellRef = "../../QE", X = 0, Y = 0, Mag = 1.0, SchematicId = "X1" });
            return v;
        }

        /// <summary>A Metal2 line through Q2, with a Metal3 plate over and a Metal1 plate under each face.</summary>
        public LayoutView Stacked()
        {
            var v = Line("Q2", M2);
            foreach (var layer in new[] { M1, M3 })
            {
                v.Shapes.Add(R(layer, -20, -20, 10, 20));
                v.Shapes.Add(R(layer, 30, -20, 60, 20));
            }
            return v;
        }

        public EmLayoutSource Source(LayoutView view)
        {
            string name = $"L{Interlocked.Increment(ref _n)}";
            string dir = CellFolder.CreateCellFolder(_root, name);
            CellCreate.WriteLayoutView(dir, name, view);
            string clay = Directory.GetFiles(dir, "*.clay", SearchOption.AllDirectories).Single();
            return new EmLayoutSource(clay, LayoutPersistence.LoadFromFile(clay), Tech, Dbu);
        }

        public EmSetup Setup(EmComponentPort entry) => new()
        {
            Name = "cut", LayoutRef = "line.clay", Solver3D = Em3dSolverId.Palace,
            Frequency = new FrequencySpec("10", "40", 4, SweepKind.Linear, "GHz", "GHz"),
            ComponentPorts = [entry],
        };

        /// <summary>A .cem beside the workspace's root naming a new layout of <paramref name="view"/>, for the CLI.</summary>
        public string Cem(string name, LayoutView view, EmComponentPort entry)
        {
            var source = Source(view);
            var setup = Setup(entry);
            setup.Name = name;
            setup.LayoutRef = Path.GetRelativePath(_root, source.AbsolutePath).Replace('\\', '/');
            string path = Path.Combine(_root, name + ".cem");
            EmSetupPersistence.SaveToFile(path, setup);
            return path;
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
        }
    }
}
