using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Plugins;
using CircuitRF.Design.Schematic;
using CircuitRF.Engine;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Plugins;

/// <summary>
/// brief S2L-5's gates: every structure drawing of the snp2le plugin is its netlist (1); with what a fit lacks taken out it is that fit's
/// netlist (2), with the same S-parameters (3); and a drawing that disagrees with the fit is refused by the element's name (4). The fits are
/// written by the plugin's own <c>tools/template_cases.py</c>, from circuits snp2le builds.
/// </summary>
public sealed class Snp2leTemplateTests(ITestOutputHelper output)
{
    private static string Templates { get; } = Path.Combine(Snp2leRepoFactAttribute.Folder, "templates");

    private static string Written(string python, string tool)
    {
        string dir = PluginTestKit.NewScratch();
        using var p = Process.Start(new ProcessStartInfo(python, ["-B", Path.Combine(Snp2leRepoFactAttribute.Folder, "tools", tool), dir]) { RedirectStandardError = true })!;
        string said = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, said);
        return dir;
    }

    /// <summary>A sheet as the <c>.cnl</c> block a cell of it is: its Pins the ports, in their number's order.</summary>
    private static string Block(string sheet)
    {
        var x = SchematicCircuit.Extract(SchematicPersistence.LoadFromFile(sheet).model, "drawn");
        Assert.True(x.Conflicts.Count == 0, sheet + ": " + string.Join("; ", x.Conflicts));
        var body = CnlWriter.Write(x.TestBench, x.Library, "drawn").Split('\n').Where(l => !l.StartsWith("labelednets"));      // a bench's line, not a cell's
        return $"define drawn ( {string.Join(" ", x.CellPorts)} )\n{string.Join("\n", body)}\nend drawn\n";
    }

    private static Cell Read(string block) => Assert.Single(new CnlReader().Read(block, "bench", null).Item1.Cells);

    /// <summary>The elements with what each is given, and the nets as what they join: a net's own name is nobody's business.</summary>
    private static List<string> Circuit(Cell cell)
    {
        var nets = cell.Ports.Select((p, i) => (Net: p, At: $"port {i + 1}"))
            .Concat(cell.Instances.SelectMany(i => i.NetBindings.Select(n => (Net: n, At: i.InstanceName))))
            .GroupBy(x => x.Net, x => x.At).Select(g => (g.Key == "0" ? "ground: " : "net: ") + string.Join(" ", g.Order(StringComparer.Ordinal)));
        var elements = cell.Instances.Select(i => $"{i.Reference}:{i.InstanceName} " + string.Join(" ", i.Overrides.Select(o => $"{o.Name}={o.Expression}{o.Unit}").Order(StringComparer.Ordinal)));
        return [.. nets.Concat(elements).Order(StringComparer.Ordinal)];
    }

    private static IReadOnlyList<System.Numerics.Complex> S(string block, Cell cell, int ports)
    {
        string bench = string.Concat(Enumerable.Range(1, ports).Select(i => $"Port:P{i} a{i} 0 Num={i} Z=50 Ohm\n")) + block +
            $"{cell.Name}:X1 {string.Join(" ", cell.Ports.Select((_, i) => i < ports ? $"a{i + 1}" : "0"))}\nanalysis SP1 type=sparam start=1 stop=20 npts=20 Unit=GHz\n";
        var (lib, tb) = new CnlReader().Read(bench, "bench", null);
        var nl = new Elaborator(lib).Elaborate(tb);
        return SParameterEngine.Run(nl, tb.Analyses.OfType<SParameterAnalysis>().Single().Expand(nl.ResolvedGlobals), AnalysisSettings.Default)["S"].ComplexValues;
    }

    [Snp2leFact]
    public void Gate1_EveryTemplateIsItsNetlist()
    {
        string nets = Written(Snp2leFactAttribute.Python!, "make_template_netlists.py");
        var sheets = Directory.GetFiles(Templates, "*.csch").Order().ToList();
        Assert.Equal(sheets.Select(Path.GetFileNameWithoutExtension), Directory.GetFiles(nets, "*.cnl").Order().Select(Path.GetFileNameWithoutExtension));
        Assert.All(sheets, sheet =>
        {
            Cell drawn = Read(Block(sheet)), meant = Read(File.ReadAllText(Path.Combine(nets, Path.GetFileNameWithoutExtension(sheet) + ".cnl")));
            Assert.Equal(Circuit(meant), Circuit(drawn));
            Assert.Equal(meant.Variables.Select(v => v.Name).Order(), drawn.Variables.Select(v => v.Name).Order());
        });
    }

    [Snp2leFact]
    public void Gates2And3_AFitDrawnFromItsTemplate_IsItsNetlist()
    {
        string cases = Written(Snp2leFactAttribute.Python!, "template_cases.py");
        var all = Directory.GetFiles(cases, "*.cnl").Select(f => Path.GetFileNameWithoutExtension(f)!).Order().ToList();
        // the only fits with more in them than a drawing has
        Assert.Equal(["inductor-ct-segments", "inductor-wideband-segments", "tline-rlgc-3"], all.Where(c => !File.Exists(Path.Combine(cases, c + ".csch"))));
        Assert.All(all.Where(c => File.Exists(Path.Combine(cases, c + ".csch"))), c =>
        {
            string sheet = Path.Combine(cases, c + ".csch"), ours = Block(sheet), theirs = File.ReadAllText(Path.Combine(cases, c + ".cnl"));
            Cell drawn = Read(ours), meant = Read(theirs);
            Assert.Equal(Circuit(meant), Circuit(drawn));
            string[] Values(Cell x) => [.. x.Variables.Select(v => $"{v.Name}={v.Expression} {v.Unit}".TrimEnd()).Order(StringComparer.Ordinal)];
            Assert.Equal(Values(meant), Values(drawn));
            Assert.Equal(c is "branchline-lossless" or "branchline-stand-in", drawn.Instances.Any(i => i.Overrides.Any(o => o.Name == "Noise" && o.Expression == "off")));

            // nothing of what was taken out is left on the sheet: every end of a wire, and every ground, is on something
            var model = SchematicPersistence.LoadFromFile(sheet).model;
            var live = model.ComputeLiveConnectivity();
            Assert.All(model.Wires, w => Assert.True(live.IsWireEndpointConnected(w.Points[0].X, w.Points[0].Y) && live.IsWireEndpointConnected(w.Points[^1].X, w.Points[^1].Y)));
            Assert.All(model.Components.Where(x => x.Symbol == SymbolKind.Ground), g => Assert.True(live.IsPortConnected(g.X, g.Y)));

            int ports = drawn.Ports.Count - (c.EndsWith("-ref") ? 1 : 0);
            var s = S(ours, drawn, ports);
            Assert.True(s.Max(x => x.Magnitude) is > 0.1 and < 1.0001, "S is a passive circuit's, not nothing");
            double worst = s.Zip(S(theirs, meant, ports), (a, b) => (a - b).Magnitude).Max();
            output.WriteLine($"{c}: worst |dS| {worst:E2}");
            Assert.True(worst < 1e-9, $"S differs by {worst:E3}");
        });
    }

    /// <summary>A copy of the plugin whose drawing calls Rs something else: nothing is placed, and the message names both.</summary>
    [Snp2leFact]
    public async Task Gate4_ATemplateThatDisagreesWithTheFit_IsRefusedByTheElementsName()
    {
        string plugin = Path.Combine(PluginTestKit.NewScratch(), "plugin");
        foreach (string f in Directory.GetFiles(Snp2leRepoFactAttribute.Folder).Concat(Directory.GetFiles(Templates)).Concat(Directory.GetFiles(Path.Combine(Snp2leRepoFactAttribute.Folder, "circuitrf_plugin"))))
        {
            string to = Path.Combine(plugin, Path.GetRelativePath(Snp2leRepoFactAttribute.Folder, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
        string drawing = Path.Combine(plugin, "templates", "inductor-pi.csch");
        var sheet = JsonNode.Parse(File.ReadAllText(drawing))!;
        sheet["Components"]!.AsArray().Single(c => (string)c!["InstanceName"]! == "Rs")!["InstanceName"] = "Rq";
        File.WriteAllText(drawing, sheet.ToJsonString());

        string ws = CircuitRF.Design.Workspace.WorkspaceCreate.Create(PluginTestKit.NewScratch(), "ws", null).WorkspaceDir;
        File.WriteAllText(Path.Combine(ws, "coil.s2p"), "# GHz S RI R 50\n" + string.Concat(Enumerable.Range(1, 20).Select(f => $"{f} 0.1 {0.04 * f} 0.9 -{0.04 * f} 0.9 -{0.04 * f} 0.1 {0.04 * f}\n")));
        var before = Directory.GetFileSystemEntries(ws).Order().ToList();
        var entry = PluginCatalog.Read(plugin, PluginSource.Linked);
        await using var run = await PluginHeadless.RunAsync(entry, new PluginHeadlessRequest(new Dictionary<string, string>
            { ["file"] = Path.Combine(ws, "coil.s2p"), ["mode"] = "Structure-specific", ["structure"] = "Inductor" }, ws, PlaceInto: ws),
            PluginTestKit.Allowed(entry, PluginTestKit.NewScratch()) with { PythonCommand = Snp2leFactAttribute.Python });
        string said = string.Join("; ", (run.Reply?.Messages ?? []).Select(m => m.Text));
        output.WriteLine(said);
        Assert.True(run.Failed);
        Assert.Contains("inductor-pi.csch", said);
        Assert.Contains("not in the fit: Rq", said);
        Assert.Contains("not in the drawing: Rs", said);
        Assert.Equal(before, Directory.GetFileSystemEntries(ws).Order());
    }
}
