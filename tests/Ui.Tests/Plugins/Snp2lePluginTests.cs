using CircuitRF.Ui.Plugins;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Plugins;
using CircuitRF.Design.Schematic;
using CircuitRF.Engine;
using CircuitRF.Ui.Tests.Layout.PCells;
using RfCore.Data;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Plugins;

/// <summary>Skips where the plugin's own repository is not here: beside circuitRF's, as <c>circuitrf-snp2le</c>, or where <c>CRF_SNP2LE_PLUGIN</c> says.</summary>
public class Snp2leRepoFactAttribute : FactAttribute
{
    public static string Folder { get; } = Environment.GetEnvironmentVariable("CRF_SNP2LE_PLUGIN") is { Length: > 0 } f ? f
        : Path.GetFullPath(Path.Combine(PluginTestKit.ExamplesRoot, "..", "..", "..", "circuitrf-snp2le"));

    public Snp2leRepoFactAttribute() { if (!File.Exists(Path.Combine(Folder, "plugin.json"))) Skip = "The snp2le plugin's repository is not here (CRF_SNP2LE_PLUGIN names its folder)."; }
}

/// <summary>Skips where no Python here has the plugin's requirement installed. <c>CRF_SNP2LE_PYTHON</c> names one that has.</summary>
public sealed class Snp2leFactAttribute : Snp2leRepoFactAttribute
{
    public static string? Python { get; } = new[] { Environment.GetEnvironmentVariable("CRF_SNP2LE_PYTHON"), PythonRunner.Interpreter }.FirstOrDefault(Has);

    public Snp2leFactAttribute() { if (Python is null) Skip ??= "No Python here has snp2le installed (CRF_SNP2LE_PYTHON names one)."; }

    /// <summary>Skips where no usable VACASK is discovered too.</summary>
    public bool Vacask { get; init { field = value; if (value && CircuitRF.Design.Circuit.VacaskLocator.Find() is null) Skip ??= "No usable VACASK is discovered here."; } }

    private static bool Has(string? python)
    {
        if (string.IsNullOrEmpty(python)) return false;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(python, ["-c", "import importlib.metadata as m; m.version('snp2le')"]) { RedirectStandardError = true })!;
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}

/// <summary>
/// brief S2L-4 gates 1 to 4, the plugin run as it ships: a placed macromodel is the fit it reports (1) with a passive's thermal noise (2), a
/// template with its values set is snp2le's own netlist (3), and the headless export is the include a simulator reads (4). The panel's pictures
/// are UiSnapshot's. The files are made here, from circuits, so no measured data is committed.
/// </summary>
public sealed class Snp2lePluginTests(ITestOutputHelper output)
{
    private static string Folder => Snp2leRepoFactAttribute.Folder;
    private static PluginEntry Entry { get; } = PluginCatalog.Read(Folder, PluginSource.Linked);

    private const string Filter = "L:L1 a m L=4 nH\nR:Q1 m n R=0.6\nC:C1 n b C=1.6 pF\nC:C2 b 0 C=5 pF\nL:L2 b q L=1.3 nH\nR:Q2 q 0 R=0.2\n";
    private const string Coil = "L:L1 a m L=0.9 nH\nR:R1 m b R=2.1\nC:C1 a s C=22 fF\nR:R2 s 0 R=240\nC:C2 b t C=25 fF\nR:R3 t 0 R=210\nC:C3 a b C=4 fF\n";
    private const string Ports = "Port:P1 a 0 Num=1 Z=50 Ohm\nPort:P2 b 0 Num=2 Z=50 Ohm\n";

    private static string Bench(string body, double start, double stop, string more = "")
        => Ports + body + $"analysis SP1 type=sparam start={start.ToString(CultureInfo.InvariantCulture)} stop={stop.ToString(CultureInfo.InvariantCulture)} npts=101 Unit=GHz {more}\n";

    private static DataSet Simulate(string cnl, string directory)
    {
        var (lib, tb) = new CnlReader().Read(cnl, "bench", directory);
        var nl = new Elaborator(lib).Elaborate(tb);
        var sp = tb.Analyses.OfType<SParameterAnalysis>().Single();
        return SParameterEngine.Run(nl, sp.Expand(nl.ResolvedGlobals), AnalysisSettings.Default.WithNoiseOf(sp));
    }

    /// <summary>S as [f·4 + ij], from the run's cube.</summary>
    private static IReadOnlyList<Complex> S(DataSet run) => run["S"].ComplexValues;

    /// <summary>The circuit's own S-parameters as a Touchstone file in <paramref name="dir"/>.</summary>
    private static string Touchstone(string dir, string name, string body, double start, double stop)
    {
        var run = Simulate(Bench(body, start, stop), dir);
        var s = S(run);
        var text = new StringBuilder("# Hz S RI R 50\n");
        for (int f = 0; f < 101; f++)
        {
            text.Append(((start + (stop - start) * f / 100) * 1e9).ToString("R", CultureInfo.InvariantCulture));
            foreach (int ij in new[] { 0, 2, 1, 3 })        // a .s2p's order: S11 S21 S12 S22
                text.Append(CultureInfo.InvariantCulture, $" {s[f * 4 + ij].Real:R} {s[f * 4 + ij].Imaginary:R}");
            text.Append('\n');
        }
        File.WriteAllText(Path.Combine(dir, name), text.ToString());
        return Path.Combine(dir, name);
    }

    private static async Task<PluginHeadlessRun> Run(string ws, Dictionary<string, string> given, string? instance = null, string? export = null)
    {
        var run = await PluginHeadless.RunAsync(Entry, new PluginHeadlessRequest(given, ws, PlaceInto: export is null ? ws : null) { Instance = instance, ExportTo = export },
            PluginTestKit.Allowed(Entry, PluginTestKit.NewScratch()) with { PythonCommand = Snp2leFactAttribute.Python });
        Assert.False(run.Failed, string.Join("; ", run.Refusals) + run.Failure?.Sentence + string.Join("; ", run.Placed?.Messages.Select(m => m.Text) ?? []));
        return run;
    }

    [Snp2leFact, Trait("Category", "Benchmark")]      // 9 s: two fits and two noise sweeps
    public async Task Gates1And2_APlacedMacromodel_HasTheFitsErrorAgainstTheFile_AndAPassivesThermalNoise()
    {
        string ws = CircuitRF.Design.Workspace.WorkspaceCreate.Create(PluginTestKit.NewScratch(), "ws", null).WorkspaceDir;
        Touchstone(ws, "filter.s2p", Filter, 0.5, 4);
        string cnl = Path.Combine(ws, "bench.cnl"), bench = Path.Combine(ws, "bench.csch");
        File.WriteAllText(cnl, Bench("SnP:S1 a b NumPorts=2 File=\"filter.s2p\"\n", 0.5, 4, "Noise=yes"));
        SchematicPersistence.SaveToFile(bench, NetlistSchematic.FromFile(cnl).Schematic!, "bench");
        var file = S(Simulate(File.ReadAllText(cnl), ws));

        await using var run = await Run(ws, new() { ["thermal_noise"] = "true", ["max_order"] = "8" }, bench + "#S1");
        Assert.True(Directory.Exists(Path.Combine(ws, "filter")), "the cell takes the file's name");
        var after = SchematicCircuit.Extract(SchematicPersistence.LoadFromFile(bench).model, "bench");
        Assert.Equal("filter", after.TestBench.Instances.Single(i => i.InstanceName == "S1").Reference);

        var ds = Simulate(CnlWriter.Write(after.TestBench, after.Library, "bench"), ws);
        var s = S(ds);
        double rms = Math.Sqrt(s.Zip(file, (a, b) => (a - b).Magnitude * (a - b).Magnitude).Average());
        double reported = (double)JsonNode.Parse(File.ReadAllText(Path.Combine(ws, "filter", ".ccell")))!["DerivedFrom"]!["Fit"]!["rms"]!;
        output.WriteLine($"RMS native {rms:E6}, reported {reported:E6}");
        Assert.Equal(reported, rms, 1e-8);

        // what a passive at 300 K, an element's default, sends out of its ports, over kT: I - S S^H
        var cs = ds["Cs"].ComplexValues;
        double worst = 0, scale = 0;
        for (int f = 0; f < 101; f++)
            for (int i = 0; i < 2; i++)
                for (int j = 0; j < 2; j++)
                {
                    Complex sum = i == j ? 1 : 0;
                    for (int k = 0; k < 2; k++) sum -= s[f * 4 + i * 2 + k] * Complex.Conjugate(s[f * 4 + j * 2 + k]);
                    sum *= 1.380649e-23 * 300;
                    worst = Math.Max(worst, (cs[f * 4 + i * 2 + j] - sum).Magnitude);
                    scale = Math.Max(scale, sum.Magnitude);
                }
        output.WriteLine($"noise: worst {worst / scale:E3} of the largest");
        Assert.True(worst / scale < 1e-4, $"noise differs from kT(I - S S^H) by {worst / scale:E3}");
    }

    [Snp2leFact]
    public async Task Gate3_AnInductorFromItsTemplate_IsSnp2lesOwnNetlist()
    {
        string ws = CircuitRF.Design.Workspace.WorkspaceCreate.Create(PluginTestKit.NewScratch(), "ws", null).WorkspaceDir;
        string file = Touchstone(ws, "coil.s2p", Coil, 1, 30);
        var given = new Dictionary<string, string> { ["file"] = file, ["mode"] = "Structure-specific", ["structure"] = "Inductor" };
        await using var placed = await Run(ws, given);
        string sheet = Path.Combine(ws, "coil", "schematic", "coil.csch");
        Assert.True(File.Exists(sheet), "drawn from the template");
        Assert.False(File.Exists(Path.ChangeExtension(sheet, ".cnl")));
        await using var exported = await Run(ws, new(given) { ["format"] = "ngspice", ["name"] = "own" }, export: Path.Combine(ws, "own.lib"));

        var cell = SchematicCircuit.Extract(SchematicPersistence.LoadFromFile(sheet).model, "coil");
        var body = CnlWriter.Write(cell.TestBench, cell.Library, "coil");
        output.WriteLine(body);
        var ours = S(Simulate(Ports.Replace(" a ", " p1 ").Replace(" b ", " p2 ") + body + "analysis SP1 type=sparam start=1 stop=30 npts=101 Unit=GHz\n", ws));
        string theirs = Path.Combine(ws, "own.cnl");
        File.WriteAllText(theirs, Bench("SpiceModel:X1 a b File=\"own.lib\" Name=own\n", 1, 30));
        var (lib, tb) = CnlTechnologyBinding.ReadFile(theirs, out _);
        var nl = new Elaborator(lib).Elaborate(tb);
        var own = S(SParameterEngine.Run(nl, tb.Analyses.OfType<SParameterAnalysis>().Single().Expand(nl.ResolvedGlobals), AnalysisSettings.Default));
        double worst = ours.Zip(own, (a, b) => (a - b).Magnitude).Max();
        output.WriteLine($"worst |dS| {worst:E3}");
        Assert.True(worst < 1e-9, $"the template and snp2le's netlist differ by {worst:E3}");
    }

    /// <summary>Gate 4, live: the exported include in a deck of its own, its S-parameters from VACASK against the file's.</summary>
    [Snp2leFact(Vacask = true)]
    public async Task Gate4_VacaskRunsTheExportedInclude()
    {
        var vacask = CircuitRF.Design.Circuit.VacaskLocator.Find()!;
        string ws = PluginTestKit.NewScratch();
        string file = Touchstone(ws, "filter.s2p", Filter, 0.5, 4);
        await using var run = await Run(ws, new() { ["file"] = file, ["format"] = "vacask" }, export: Path.Combine(ws, "filter.inc"));
        double[] f = [1e9, 2e9, 3e9];
        File.WriteAllText(Path.Combine(ws, "bench.sim"), $"""
            the exported include

            load "resistor.osdi"
            load "capacitor.osdi"
            model resistor resistor
            model capacitor capacitor
            model vsource vsource
            model vccs vccs
            model cccs cccs
            ground GND
            include "filter.inc"

            V_1 (d1 GND) vsource dc=0
            R_1 (d1 a) resistor r=50.0
            V_2 (d2 GND) vsource dc=0
            R_2 (d2 b) resistor r=50.0
            X1 (a b) filter

            control
              analysis SP1 acsp ports=["V_1", "R_1", "V_2", "R_2"] values=[{string.Join(", ", f.Select(x => x.ToString("F1", CultureInfo.InvariantCulture)))}]
            endc

            """);
        using var p = Process.Start(new ProcessStartInfo(vacask.Path, "bench.sim") { WorkingDirectory = ws, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var err = p.StandardError.ReadToEndAsync();
        string said = await p.StandardOutput.ReadToEndAsync() + await err;
        await p.WaitForExitAsync();
        var plot = Directory.GetFiles(ws, "*.raw").SelectMany(RfCore.Spice.RawFileReader.Read).FirstOrDefault(x => x.IsComplex && x.Find("s(1,1)") is not null);
        Assert.True(plot is not null, said);
        var file3 = S(Simulate(Bench(Filter, 1, 3), ws));       // 1, 2 and 3 GHz are points 0, 50 and 100
        for (int k = 0; k < f.Length; k++)
            for (int i = 0; i < 2; i++)
                for (int j = 0; j < 2; j++)
                    Assert.True((plot!.Complex![plot.Find($"s({i + 1},{j + 1})")!.Index][k] - file3[k * 50 * 4 + i * 2 + j]).Magnitude < 1e-6, $"S{i + 1}{j + 1} at {f[k]:G3} Hz");
    }

    [Snp2leFact]
    public async Task Gate4_TheHeadlessExport_WritesTheIncludeAndItsFigures()
    {
        string ws = PluginTestKit.NewScratch();
        string file = Touchstone(ws, "filter.s2p", Filter, 0.5, 4), include = Path.Combine(ws, "out", "filter.inc");
        await using var run = await Run(ws, new() { ["file"] = file, ["format"] = "vacask" }, export: include);
        Assert.Equal([include], run.Exported);
        Assert.Contains("subckt filter (p1 p2)", File.ReadAllText(include));
        Assert.True((double)run.Placed!.Report!["rms"]! < 0.05);
        Assert.StartsWith("snp2le ", (string)run.Placed.Report["toolVersion"]!);
        Assert.Equal(["filter.s2p", "out"], Directory.GetFileSystemEntries(ws).Select(Path.GetFileName).Order());
    }

    /// <summary>The manifest and panel read, and the plugin's copy of the helper is the one circuitRF ships.</summary>
    [Snp2leRepoFact]
    public void TheManifestAndPanelRead_AndTheHelperIsCircuitRFs()
    {
        Assert.NotNull(Entry.Manifest);
        Assert.Empty(Entry.Diagnostics);
        var (layout, problems) = PluginLayoutReader.Read(Entry.Manifest!);
        Assert.Empty(problems);
        Assert.All(layout!.Toolbar, b => Assert.NotNull(b.Icon));
        string ours = Path.Combine(Path.GetDirectoryName(PluginTestKit.ExamplesRoot)!, "plugin-python", "circuitrf_plugin");
        foreach (string f in Directory.GetFiles(ours, "*.py"))
            Assert.True(File.ReadAllText(f) == File.ReadAllText(Path.Combine(Folder, "circuitrf_plugin", Path.GetFileName(f))), Path.GetFileName(f) + " differs from tools/plugin-python's");
    }

    /// <summary>Its toolbar, icons, labels above and optional file are version 3's: a manifest that states 2 is refused each of them by name.</summary>
    [Fact]
    public void WhatThePanelUsesNeedsApiVersion3()
    {
        const string text = """
            { "apiVersion": 2, "id": "example.old", "name": "Old", "version": "1.0.0", "run": { "python": { "entry": "m.py", "requiresPython": ">=3.10" } }, "kind": "panel",
              "params": [ { "name": "f", "label": "F", "kind": "file"@ }, { "name": "n", "label": "N", "kind": "int" } ],
              "ui": { "toolbar": [ { "button": "Go", "icon": "run", "action": "go" } ],
                      "layout": { "column": [ { "row": [ { "param": "n" } ], "labels": "above" }, { "button": "Go", "icon": "run", "action": "go" } ] } } }
            """;
        Assert.Contains(PluginManifestReader.Read(text.Replace("@", ", \"optional\": true")).Diagnostics, x => x.Field.EndsWith(".optional"));
        var fields = PluginManifestReader.Read(text.Replace("@", "")).Diagnostics.Select(x => x.Field).ToList();
        Assert.Contains("ui.toolbar", fields);
        Assert.Contains(fields, x => x.EndsWith(".labels"));
        Assert.Contains(fields, x => x.EndsWith(".icon"));
    }

    /// <summary>A frequency box holds the number in the unit beside it and sends the text with its unit; a variable is already a frequency.</summary>
    [Theory]
    [InlineData("120 GHz", "MHz", "120000", "120000 MHz")]
    [InlineData("0.12 THz", "GHz", "0.12 THz", "0.12 THz")]
    [InlineData("120.3 GHz", "MHz", "120300", "120300 MHz")]
    [InlineData("10 MHz", "GHz", "0.01", "0.01 GHz")]
    [InlineData("2*1.2", "GHz", "2*1.2", "(2*1.2) GHz")]
    [InlineData("2*fc", "GHz", "2*fc", "2*fc")]
    public void AFrequencyBoxKeepsItsUnitBesideIt(string text, string unit, string shown, string sent)
    {
        Assert.Equal(shown, PluginParamControls.InUnit(text, unit));
        Assert.Equal(sent, PluginParamControls.WithUnit(shown, unit));
    }

    /// <summary>What a person changed on a plugin's plot goes onto the next one the plugin draws, and nothing else does.</summary>
    [Fact]
    public void APersonsPlotChangesStayOnTheNextReplysPlot()
    {
        static CircuitRF.Render.DataDisplay.PlotContainerConfig Drawn(string title, string trace) => new()
        {
            CustomTitle = title, Legend = CircuitRF.Render.DataDisplay.LegendPlacement.Inside,
            Traces = [new() { Label = "file" }, new() { Label = trace, CubeName = trace }],
        };
        var was = CircuitRF.Render.DataDisplay.PlotEdits.Of(Drawn("S11", "model"));
        var now = Drawn("S11", "model");
        (now.Legend, now.LegendLeft, now.LegendTop) = (CircuitRF.Render.DataDisplay.LegendPlacement.Floating, 40, 60);
        now.Traces[0].Label = "measured";
        var next = CircuitRF.Render.DataDisplay.PlotEdits.Apply(Drawn("S22", "order 8"), was, CircuitRF.Render.DataDisplay.PlotEdits.Of(now));
        Assert.Equal((CircuitRF.Render.DataDisplay.LegendPlacement.Floating, 40.0, 60.0), (next.Legend, next.LegendLeft!.Value, next.LegendTop!.Value));
        Assert.Equal(("S22", "measured", "order 8", "order 8"), (next.CustomTitle, next.Traces[0].Label, next.Traces[1].Label, next.Traces[1].CubeName));
    }

    /// <summary>What a person accepts by allowing the plugin is snp2le's license, and the plugin's own is beside it.</summary>
    [Snp2leRepoFact]
    public void ThePromptShowsSnp2lesLicense()
    {
        Assert.StartsWith("Apache License", PluginTrustDialog.LicenseText(Folder)!.TrimStart());
        Assert.StartsWith("MIT License", File.ReadAllText(Path.Combine(Folder, "LICENSE-plugin.txt")));
    }
}
