// A line with FieldSolve=yes: it is the line calculator's field solve, it takes the coat over its metal from the technology
// (a schematic's line and a netlist's alike), and without the switch nothing about a line changes.

using System.Globalization;
using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Devices.Planar;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine;
using CircuitRF.Engine.Transient;
using CircuitRF.Ui.LineCalc;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.ViewModels;

namespace CircuitRF.Ui.Tests.Schematic;

public sealed class FieldSolvedLineTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-field-" + Guid.NewGuid().ToString("N")[..12]);

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    /// <summary>Every part the switch is on, as the calculator places it, run against the calculator's own S-parameters — with a
    /// mask and an etch, so nothing a formula could give would pass.</summary>
    [Theory]
    [InlineData(LineCalcPart.Microstrip)]
    [InlineData(LineCalcPart.CoupledMicrostrip)]
    [InlineData(LineCalcPart.GroundedCoplanar)]
    [InlineData(LineCalcPart.CoupledGroundedCoplanar)]
    [InlineData(LineCalcPart.Coplanar)]
    [InlineData(LineCalcPart.CoupledCoplanar)]
    [InlineData(LineCalcPart.Stripline)]
    [InlineData(LineCalcPart.CoupledStripline)]
    [InlineData(LineCalcPart.GroundedStripline)]
    [InlineData(LineCalcPart.CoupledGroundedStripline)]
    [InlineData(LineCalcPart.BroadsideMicrostrip)]
    [InlineData(LineCalcPart.BroadsideStripline)]
    public void APlacedPart_HasTheCalculatorsSParameters(LineCalcPart which)
    {
        var e = LineCalcElements.Of(which);
        var vm = new LineCalcViewModel { Element = e };
        vm.Details.Single(d => d.Key == "Etch").Text = "0.02";
        var cut = vm.Details.Single(d => d.Key == "Cutout");
        if (cut.IsUsed) cut.Text = "2";
        vm["F"].Text = "1";   // where a placed part's εr and tan δ hold
        var part = vm.PartToPlace()!;
        Assert.Contains(part.Parameters, p => p is { Name: LineFields.Parameter, Expression: "yes" });
        Assert.Contains(part.Parameters, p => p is { Name: LineFields.EtchParameter, Expression: "0.02", Unit: "mm" });

        bool open = e.Details.HasFlag(LineDetailUse.Cover);
        string board = string.Join(" ", vm.Board.Where(b => b.Box.Quantity != LineCalcQuantity.Frequency)
            .Select(b => (b.Key, V: b.Value!.Value))
            // the calculator's one height between planes, or its two, are the parts' H1 above and H2 below
            .SelectMany(b => (b.Key, which) switch
            {
                ("H", LineCalcPart.Stripline) => [("H1", (b.V - vm["T"].Value!.Value) / 2), ("H2", (b.V - vm["T"].Value!.Value) / 2)],
                (_, LineCalcPart.BroadsideMicrostrip or LineCalcPart.BroadsideStripline) => [(b.Key, b.V)],
                ("Ha", _) => [("H1", b.V)],
                ("Hb", _) => [("H2", b.V)],
                _ => new[] { (b.Key, b.V) },
            })
            .Select(b => FormattableString.Invariant($"{b.Item1}={b.Item2:R}")));
        string rows = string.Join(" ", part.Parameters.Where(p => p.Expression.Length > 0).Select(p => $"{p.Name}={p.Expression}{(p.Unit is { Length: > 0 } u ? " " + u.Replace("µ", "u") : "")}"));
        int ports = vm.PortCount;
        var text = $"{ComponentTypeRegistry.EngineReference(part.Symbol)}:X {string.Join(" ", Enumerable.Range(1, ports).Select(i => "n" + i))} {rows} {board}"
                 + (open ? " MaskH=25e-6 MaskEr=3.4 MaskTanD=0.02\n" : "\n")
                 + string.Concat(Enumerable.Range(1, ports).Select(i => $"Port:P{i} n{i} 0 Num={i} Z=50 Ohm\n"));

        double[] f = [1e8, 1e9, 2e10];
        var (lib, tb) = new CnlReader().Read(text);
        using var nl = new Elaborator(lib).Elaborate(tb);
        var s = SParameterEngine.Run(nl, f)["S"];

        var v = new LineCalcValues(e.Physical.Concat(e.Substrate).ToDictionary(b => b.Key, b => vm[b.Key].Value ?? b.Default));
        var details = LineBoardDetails.Bare with { Etch = 20e-6, Cutout = cut.IsUsed ? 2e-3 : 0, Cover = open ? LineCover.SolderMask : LineCover.Air };
        var expected = e.Sweep(v, details, f, 50).SingleEndedSnp;
        for (int k = 0; k < f.Length; k++)
            for (int i = 0; i < ports; i++)
                for (int j = 0; j < ports; j++)
                    Assert.True(((Complex)s[k, i, j] - expected[k][i, j]).Magnitude < 2e-3,
                        $"{which} S{i + 1}{j + 1} at {f[k]:G3} Hz: {(Complex)s[k, i, j]} against {expected[k][i, j]}\n{text}");
    }

    [Fact]
    public void ALineTakesTheMaskOverIt_FromItsTechnology_OnlyWithTheSwitch()
    {
        var tech = PlanarLineInjectionTests.FourLayer();
        tech.Stackup.Layers.Insert(0, new StackupLayer { Kind = StackupKind.Dielectric, Name = "Mask", ThicknessDbu = 25_000, Epsr = 3.5, TanD = 0.025 });
        Directory.CreateDirectory(_root);
        string ws = WorkspaceCreate.Create(_root, "ws", null).WorkspaceDir;
        TechPersistence.SaveToFile(Path.Combine(ws, "four.ctech"), tech);
        var cws = WorkspacePersistence.LoadFromFile(Path.Combine(ws, ".cws"));
        cws.DefaultTechRef = "four.ctech";
        WorkspacePersistence.SaveToFile(Path.Combine(ws, ".cws"), cws);
        string cnl = Path.Combine(ws, "line.cnl");
        File.WriteAllText(cnl, """
            Port:P1 a 0 Num=1 Z=50 Ohm
            Port:P2 b 0 Num=2 Z=50 Ohm
            MLIN:M1 a b W=0.3mm L=5mm
            MLIN:M2 a b W=0.3mm L=5mm FieldSolve=yes
            MLIN:M3 a b W=0.3mm L=5mm FieldSolve=yes MaskH=0
            SLIN:S1 a b W=0.1mm L=5mm FieldSolve=yes
            """);

        var (lib, tb) = CnlTechnologyBinding.ReadFile(cnl);
        string? Mask(string name) => tb.Instances.Single(i => i.InstanceName == name).Overrides.FirstOrDefault(o => o.Name == "MaskH")?.Expression;
        Assert.Null(Mask("M1"));
        Assert.Equal(25e-6, double.Parse(Mask("M2")!, CultureInfo.InvariantCulture), 9);
        Assert.Equal("0", Mask("M3"));       // stated: the line's own answer
        Assert.Null(Mask("S1"));             // the outer mask is not over an inner line

        using var nl = new Elaborator(lib).Elaborate(tb);
        double Z(string name) => ((IPlanarLineModel)nl.Components.Single(c => c.InstancePath.EndsWith(name)).Model!).LineParameters(1e9).Z0;
        Assert.InRange(Z("M2") / Z("M3"), 0.90, 0.985);   // a mask lowers it

        // A schematic's extraction gives the same line
        var model = new SchematicEditModel { SchematicDirectory = ws };
        foreach (var (name, solve) in new[] { ("M1", false), ("M2", true) })
        {
            var c = new EditableComponent { Symbol = SymbolKind.Mlin, InstanceName = name };
            c.Parameters.Add(new EditableParameter { Name = "W", Expression = "0.3", Unit = "mm" });
            c.Parameters.Add(new EditableParameter { Name = "L", Expression = "5", Unit = "mm" });
            if (solve) c.Parameters.Add(new EditableParameter { Name = "FieldSolve", Expression = "yes" });
            model.Components.Add(c);
        }
        var drawn = NetExtractor.Extract(model).TestBench.Instances.ToDictionary(i => i.InstanceName, i => i.Overrides.Select(o => o.Name).ToList());
        Assert.DoesNotContain(drawn["M1"], n => LineFields.CoatParameters.Contains(n) || n == LineFields.Parameter);
        Assert.Superset(new HashSet<string> { "FieldSolve", "MaskH", "MaskEr", "MaskTanD" }, drawn["M2"].ToHashSet());
    }

    /// <summary>A strip on a board over whole metal has an exact heat path, and the solved one is it; over an opening the trace runs hotter, and a pair
    /// more than one strip of it.</summary>
    [Fact]
    public void ALineOverACutout_ReportsItsTemperature()
    {
        const double h = 0.5e-3, t = 35e-6, k = 0.6;
        foreach (double w in new[] { 0.3e-3, 1e-3 })
        {
            var g = new LineFieldGeometry(w, null, null, h, null, true, t, 4.4, 0.02, 5.8e7, 0, 0, 1, 0, 0, 1, 0, 0);
            double m = Math.Tanh(Math.PI * w / (4 * h));
            Assert.InRange(LineFields.Source!(g).HeatShape.Even * EllipticRatio.Of(Math.Sqrt(1 - m * m), m) / 2, 0.98, 1.02);
        }

        static CircuitRF.Core.ComponentModel Of(string type, double cutout, params (string, double)[] more) => ComponentModelFactory.TryCreate(type,
            (((string, double)[])[("W", 0.5e-3), ("L", 1e-2), ("H", h), ("T", t), ("Er", 4.4), ("Kth", k), ("FieldSolve", 1.0), ("Cutout", cutout), .. more]
                ).ToDictionary(x => x.Item1, x => new CircuitRF.Core.Expressions.Value(x.Item2)))!;
        static double Rise(CircuitRF.Core.ComponentModel m, double amps) => (m switch
        {
            ITraceHeated { Trace: { } one } => TraceTemperature.Solve(one, TraceDrive.Dc(amps)),
            ICoupledTraceHeated two => TraceTemperature.SolveCoupled(two, new([amps, amps], [], [], [])),
            _ => throw new InvalidOperationException(),
        }).PeakC - 25;
        double whole = Rise(Of("MLIN", 0), 2), cut = Rise(Of("MLIN", 1.5e-3), 2), wide = Rise(Of("MLIN", 3e-3), 2),
            over = Rise(Of("MLIN", 3e-3, ("CutoutH", 0.5e-3)), 2);
        Assert.True(whole < cut && cut < wide, $"{whole} {cut} {wide}");
        Assert.InRange(over, whole, wide);   // a plane under the opening takes heat too
        double pair = Rise(Of("MCLIN", 3e-3, ("S", 0.2e-3)), 2);
        Assert.True(pair > wide, $"{pair} {wide}");
        Assert.InRange(Rise(Of("MCLIN", 0, ("S", 0.2e-3)), 2), whole, pair);

        // At RF the solved line's own waves and loss; a matched line's current alone gives a finite answer near its DC one's
        var line = (ITraceHeated)Of("MLIN", 1.5e-3);
        double z = ((IPlanarLineModel)line).LineParameters(1e9).Z0;
        var hot = TraceTemperature.Solve(line.Trace!, new(0, [1e9], [2 * z], [2]));
        Assert.True(hot.Solved && hot.PeakC - 25 > Rise(Of("MLIN", 1.5e-3), Math.Sqrt(2)), $"{hot.PeakC}");
    }

    /// <summary>A strip over another takes the mask on the upper one's layer, and its two strips are not alike.</summary>
    [Fact]
    public void AStackedPair_TakesTheMaskOverItsUpperStrip()
    {
        var tech = PlanarLineInjectionTests.FourLayer();
        foreach (var l in tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor).SkipLast(1)) l.IsGroundReference = false;
        tech.Stackup.Layers.Insert(0, new StackupLayer { Kind = StackupKind.Dielectric, Name = "Mask", ThicknessDbu = 25_000, Epsr = 3.5, TanD = 0.025 });
        var names = tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor).Select(l => l.Name).ToList();
        double? Mask(string upper) => LineFieldInjection.Build(tech, SymbolKind.MBCLine, upper, null, _ => false)
            .FirstOrDefault(o => o.Name == "MaskH")?.Expression is { } e ? double.Parse(e, CultureInfo.InvariantCulture) : null;
        Assert.Equal(25e-6, Mask(names[0])!.Value, 9);
        Assert.Null(Mask(names[1]));

        var (lib, tb) = new CnlReader().Read("""
            MBCLIN:X n1 n2 n3 n4 W=0.4 mm O=0 L=8 mm Hs=0.1 mm Hb=0.2 mm Er=4.4 FieldSolve=yes
            Port:P1 n1 0 Num=1 Z=50 Ohm
            Port:P2 n2 0 Num=2 Z=50 Ohm
            Port:P3 n3 0 Num=3 Z=50 Ohm
            Port:P4 n4 0 Num=4 Z=50 Ohm
            """);
        using var nl = new Elaborator(lib).Elaborate(tb);
        var s = SParameterEngine.Run(nl, [2e9])["S"];
        Assert.True(((Complex)s[0, 0, 0] - (Complex)s[0, 2, 2]).Magnitude > 0.02);
        Assert.True(((Complex)s[0, 2, 0] - (Complex)s[0, 0, 2]).Magnitude < 1e-9);
    }

    /// <summary>A line over an opening finds the next plane down in its technology, with the board between them.</summary>
    [Fact]
    public void ALineOverACutout_TakesThePlaneUnderIt_FromItsTechnology()
    {
        var tech = PlanarLineInjectionTests.FourLayer();
        Dictionary<string, double> Rows(bool cut) => LineFieldInjection.Build(tech, SymbolKind.Mlin, "Top", null, n => cut && n == LineFields.CutoutParameter)
            .ToDictionary(o => o.Name, o => double.Parse(o.Expression, CultureInfo.InvariantCulture));
        Assert.Empty(Rows(false));
        var under = Rows(true);
        Assert.Equal(400e-6, under["CutoutH"], 1e-9);   // Prepreg and Core2, as far as Gnd4
        Assert.Equal((150 * 4.2 + 250 * 3.5) / 400, under["CutoutEr"], 1e-9);
        Assert.Equal(1, under["CutoutPlane"]);
    }

    [Fact]
    public void ARunSolvesOneGeometryOnce_AndTransientRefusesAPairByName()
    {
        string Line(string name) => $"MLIN:{name} a b W=0.7123mm L=5mm H=0.2mm Er=4.2 FieldSolve=yes\n";
        var (lib, tb) = new CnlReader().Read("Port:P1 a 0 Num=1 Z=50 Ohm\nPort:P2 b 0 Num=2 Z=50 Ohm\n" + Line("M1") + Line("M2"));
        using var nl = new Elaborator(lib).Elaborate(tb);
        int before = LineFieldSource.Solves;
        SParameterEngine.Run(nl, [1e9, 2e9, 3e9]);
        Assert.InRange(LineFieldSource.Solves - before, 1, 3);   // other tests may solve beside this one

        var (lib2, tb2) = new CnlReader().Read("V:V1 a 0 Vdc=1\nR:R1 b 0 R=50\nR:R2 c 0 R=50\nR:R3 d 0 R=50\n"
            + "MCLIN:C1 a b c d W=0.3mm S=0.2mm L=5mm FieldSolve=yes\nanalysis TR1 type=tran Stop=1n Step=0.01n\n");
        using var nl2 = new Elaborator(lib2).Elaborate(tb2);
        var run = TransientRunner.Resolve(tb2.Analyses.OfType<TransientAnalysis>().Single(), nl2.ResolvedGlobals);
        var ex = Assert.Throws<TransientRefusedException>(() => new TransientEngine(nl2).Run(run));
        Assert.Contains("C1 (MCLIN)", ex.Message);
    }

    /// <summary>The check box writes the switch and its Etch row, takes both away, and leaves the artwork's parameters alone; the Z0
    /// row reads and writes through the field solve.</summary>
    [Fact]
    public async Task TheEditorsCheckBox_WritesTheSwitch_AndZ0FollowsIt()
    {
        var model = new SchematicEditModel { SchematicDirectory = null };
        var comp = new EditableComponent { Symbol = SymbolKind.Mlin, InstanceName = "TL1" };
        comp.Parameters.Add(new EditableParameter { Name = "W", Expression = "3", Unit = "mm" });
        comp.Parameters.Add(new EditableParameter { Name = "L", Expression = "10", Unit = "mm" });
        model.Components.Add(comp);
        var vm = new SchematicViewModel(model);
        var editor = new ParameterEditorViewModel();
        editor.SetTargetDirect(vm, comp, showClose: false);
        string formula = editor.MlinZ0Text, eeff = editor.MlinEeffText;
        Assert.True(editor.ShowFieldSolveRow);
        Assert.False(editor.PartFieldSolve);

        editor.PartFieldSolve = true;
        Assert.Equal(["W", "L", "FieldSolve", "Etch", "Cutout"], comp.Parameters.Select(p => p.Name));
        await editor.FieldImpedance;
        Assert.InRange(double.Parse(editor.MlinZ0Text, CultureInfo.InvariantCulture) / double.Parse(formula, CultureInfo.InvariantCulture), 0.97, 1.03);
        Assert.NotEqual(eeff, editor.MlinEeffText);

        editor.MlinZ0Text = "40";
        editor.CommitMlinZ0Command.Execute(null);
        await editor.FieldImpedance;
        Assert.Equal(40, double.Parse(editor.MlinZ0Text, CultureInfo.InvariantCulture), 0.02);
        Assert.NotEqual("3", comp.Parameters[0].Expression);

        editor.PartFieldSolve = false;
        Assert.Equal(["W", "L"], comp.Parameters.Select(p => p.Name));
    }

    /// <summary>A stripline cell with no SignalLayer is on the conductor its model takes, not the outer copper.</summary>
    [Fact]
    public void Slin_IsDrawnBetweenThePlanes()
    {
        Assert.True(PCellRegistry.TryGet("SLIN", out var draw));
        var parameters = new Dictionary<string, PCellValue> { ["W"] = 0.1e-3, ["L"] = 1e-3 };
        LayerKey On(PCellLayerSelection s) => draw(parameters, PlanarLineInjectionTests.FourLayer(), s).Shapes.Select(x => x.Layer).Distinct().Single();
        Assert.Equal(new LayerKey(3, 0), On(PCellLayerSelection.Default));
        Assert.Equal(new LayerKey(1, 0), On(new PCellLayerSelection("Top", null)));   // named: what it says
    }
}
