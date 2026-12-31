using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Plugins;
using CircuitRF.Design.Schematic;
using CircuitRF.Engine.HarmonicBalance;
using RfCore.Data;

namespace CircuitRF.PaDesign.Tests;

/// <summary>DOH-12's two tests: a design placed as cells then run by HB gives the evaluator's answer, and a value changed
/// by hand in a placed cell is a conflict, not a casualty (D-8).</summary>
public sealed class PlaceTests
{
    internal const string Manifest = """
        { "apiVersion": 2, "id": "test.doherty", "name": "Doherty test", "version": "0.0.1", "kind": "panel",
          "run": { "osx-arm64": { "exe": "x" } }, "params": [] }
        """;

    /// <summary>Places every cell of a design through the platform's placement, leaves first, into <paramref name="ws"/>.</summary>
    internal static void PlaceAll(string ws, IReadOnlyList<PlacedCell> cells)
    {
        var manifest = PluginManifestReader.Read(Manifest).Manifest!;
        string staging = Path.Combine(ws, ".staging");
        Directory.CreateDirectory(staging);
        foreach (var c in cells)
        {
            string file = Path.Combine(staging, c.Name + ".cnl");
            File.WriteAllText(file, c.Cnl);
            var r = PluginPlacement.Place(new PluginPlacementRequest(ws, manifest, new PluginPlacedCell(c.Name, [file]), [], Replace: true));
            Assert.True(r.Outcome == PluginPlacementOutcome.Placed, c.Name + ": " + string.Join(" ", r.Refusals));
        }
    }

    /// <summary>§8.8's level-1 deck placed as its blocks, amplifier and drive-up bench, the bench's drawn schematic extracted
    /// as Simulate extracts it and run by HB at 2 GHz, full drive: output power within 1 % of the evaluator's and drain
    /// efficiency within 1 point (measured once: 187.29 W against 187.20 W, 46.33 % against 46.31 %).</summary>
    /// <summary>With the splitter placed (DOH-12b), one source drives both gates through it and an ideal transformer each,
    /// run 5 % below the centre, where the gates' reflections load the splitter: the evaluator must include that loading
    /// (DOH-12c, measured once: HB 17.939 W, the evaluator 17.930 W; with the gates' loading left out 17.05 W, 4.9 % low).
    /// Both cases are held to §11.3's 1 %.</summary>
    [Theory]
    [InlineData(false, 2e9, 40)]
    [InlineData(true, 1.9e9, 40)]
    [InlineData(false, 2e9, 56)]
    public void Placed_RunByHarmonicBalance_MatchesTheEvaluator(bool splitter, double f, double peakingVdd)
    {
        var p = PaHb.Feedback(0.04);
        // the peaking device on its own rail is fed from VDDP, its path blocked at the node
        if (peakingVdd != 40) p = p with { Devices = [p.Devices[0], (Level1Device)p.Devices[1] with { Vdd = peakingVdd }] };
        SplitterDesign? sd = null;
        var solved = p;
        if (splitter)
        {
            var devs = p.Devices.Cast<Level1Device>().ToArray();
            var wanted = InputDesign.WantedLag(p, [f], Evaluator.Linspace(0.04, 1, 10), new InputGoal());
            sd = Splitter.Fit(SplitterKind.Wilkinson, p.Centre, devs[1].Input.AvailablePower / devs[0].Input.AvailablePower, [f], wanted).Design;
            solved = Splitter.Apply(p, sd);
        }
        var cells = Placement.Cells(new PlaceSpec { Name = "DA", Problem = p, Frequencies = [2e9], Drives = [1.0], Splitter = sd });
        string ws = Path.Combine(Path.GetTempPath(), "doh12-place-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            PlaceAll(ws, cells);
            string cnl = SchematicCircuit.CnlTextOf(Path.Combine(ws, "DA_driveup", "schematic", "DA_driveup.csch"));
            cnl = System.Text.RegularExpressions.Regex.Replace(cnl, @"(?m)^RFfreq = .*$", "RFfreq = " + f.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            var (lib, tb) = new CnlReader().Read(cnl);
            var nl = new Elaborator(lib).Elaborate(tb);
            var par = HbEngine.Resolve(tb.Analyses.OfType<HarmonicBalanceAnalysis>().First(), nl.ResolvedGlobals);
            var ds = new HbEngine(nl, tb).Run(par).DataSet;
            var vo = Row(ds, "V", "out")[1];
            var io = Row(ds, "I", "IOUT")[1];
            double pout = 0.5 * (vo * System.Numerics.Complex.Conjugate(io)).Real;
            double pdc = 40 * Row(ds, "I", "IDD")[0].Real + (peakingVdd != 40 ? peakingVdd * Row(ds, "I", "IDDP")[0].Real : 0);

            var g = Evaluator.Solve(solved, [f], [1.0]);
            Assert.InRange(pout / g.Pout[0], 0.99, 1.01);
            Assert.InRange(pout / pdc - g.Pout[0] / g.Pdc[0], -0.01, 0.01);
        }
        finally { if (Directory.Exists(ws)) Directory.Delete(ws, recursive: true); }
    }

    /// <summary>One path places one path: its input, its device and its output, no splitter and no combiner, and HB gives the evaluator's answer.</summary>
    [Fact]
    public void ASinglePath_PlacesItsOwnCellsOnly_AndMatchesTheEvaluator()
    {
        var two = PaHb.Feedback(0.04);
        var one = two with
        {
            Devices = [((Level1Device)two.Devices[0]) with { Name = "final" }], Drives = [two.Drives[0]], SpecifiedPeak = 250,
            Network = new StarNetwork([((StarNetwork)two.Network).Paths[0]], [], new Termination(3.1846), 2e9),
        };
        var cells = Placement.Cells(new PlaceSpec { Name = "DA", Problem = one, Frequencies = [2e9], Drives = [1.0] });
        Assert.DoesNotContain(cells, c => System.Text.RegularExpressions.Regex.IsMatch(c.Name + c.Cnl, "main|peak(ing)?_|split|comb", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        string ws = Path.Combine(Path.GetTempPath(), "pa-one-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            PlaceAll(ws, cells);
            var (lib, tb) = new CnlReader().Read(SchematicCircuit.CnlTextOf(Path.Combine(ws, "DA_driveup", "schematic", "DA_driveup.csch")));
            var nl = new Elaborator(lib).Elaborate(tb);
            var ds = new HbEngine(nl, tb).Run(HbEngine.Resolve(tb.Analyses.OfType<HarmonicBalanceAnalysis>().First(), nl.ResolvedGlobals)).DataSet;
            double pout = 0.5 * (Row(ds, "V", "out")[1] * System.Numerics.Complex.Conjugate(Row(ds, "I", "IOUT")[1])).Real, pdc = 40 * Row(ds, "I", "IDD")[0].Real;
            var g = Evaluator.Solve(one, [2e9], [1.0]);
            Assert.InRange(pout / g.Pout[0], 0.99, 1.01);
            Assert.InRange(pout / pdc - g.Pout[0] / g.Pdc[0], -0.01, 0.01);
        }
        finally { if (Directory.Exists(ws)) Directory.Delete(ws, recursive: true); }
    }

    /// <summary>D-8, X7: a placed block's line impedance changed by hand, then Update Schematic with the tool's new value. The
    /// hand value is a conflict listed with both values and kept; another value that still holds what the tool wrote is
    /// changed; the hand value reads back; "use the tool's" overwrites it.</summary>
    [Fact]
    public void HandChange_IsAConflict_KeptAndReadBack()
    {
        var cells = Placement.Cells(new PlaceSpec { Name = "DA", Problem = PaHb.Feedback(0.04), Frequencies = [2e9], Drives = [1.0] });
        var block = cells.First(c => c.Name == "DA_out_main");
        string ws = Path.Combine(Path.GetTempPath(), "doh12-x7-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            PlaceAll(ws, [block]);
            string csch = PlacedCellValues.SchematicOf(ws, block.Name)!;
            var (model, view, name) = SchematicPersistence.LoadFromFile(csch);
            model.Components.Where(c => c.Symbol == SymbolKind.Var).SelectMany(c => c.Parameters).First(p => p.Name == "Z3").Expression = "3.3";
            SchematicPersistence.SaveToFile(csch, model, name, view.PanX, view.PanY, view.Zoom);

            var r = PlacedCellValues.Update(ws, block.Name,
                [new("Z3", block.Values["Z3"], "3.25"), new("E3", block.Values["E3"], "85")], "test");
            var c = Assert.Single(r.Conflicts);
            Assert.Equal(("Z3", "3.3", "3.25"), (c.Name, c.Found, c.Value));
            Assert.Equal(["E3"], r.Applied);
            var back = PlacedCellValues.Read(ws, block.Name, ["Z3", "E3"]);
            Assert.Equal(("3.3", "85"), (back["Z3"], back["E3"]));

            PlacedCellValues.Update(ws, block.Name, [new("Z3", block.Values["Z3"], "3.25", Force: true)], "test");
            Assert.Equal("3.25", PlacedCellValues.Read(ws, block.Name)["Z3"]);
        }
        finally { if (Directory.Exists(ws)) Directory.Delete(ws, recursive: true); }
    }

    private static System.Numerics.Complex[] Row(DataSet ds, string cube, string row)
    {
        var c = ds[cube];
        int r = Array.FindIndex(c.Axes[0].Labels!, l => l.EndsWith(row, StringComparison.OrdinalIgnoreCase));
        Assert.True(r >= 0, $"'{row}' is not in {cube}: {string.Join(", ", c.Axes[0].Labels!)}");
        int k = c.Axes[1].Length;
        return [.. c.ComplexValues.Skip(r * k).Take(k)];
    }
}
