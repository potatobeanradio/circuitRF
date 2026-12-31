using System.Text.Json.Nodes;
using CircuitRF.Cli;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.SchematicSync;
using CircuitRF.Design.Plugins;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Workspace;
using CircuitRF.PaDesign.Plugin;

namespace CircuitRF.PaDesign.Tests;

/// <summary>A single path on one die: what its page says of the area, and what its button designs.</summary>
[Collection("designer host")]
public sealed class DieTests : IDisposable
{
    private const string Tech = "mmic-GaN_2LM_100um";
    private readonly string _root = Directory.CreateTempSubdirectory("crf-die-").FullName;
    private readonly string _ws, _staging;

    public DieTests()
    {
        WorkspaceCreate.Create(_root, "ws", Tech);
        (_ws, _staging) = (Path.Combine(_root, "ws"), Directory.CreateDirectory(Path.Combine(_root, "staging")).FullName);
        var host = new PluginHostServices(_staging, _ws, PluginVerbs.Instance);
        Designer.Staging = _staging;
        Designer.Host = (_, call) => host.Answer(call, null, CancellationToken.None, fromButton: true);
    }

    public void Dispose()
    {
        (Designer.Host, Designer.Staging) = (null, null);
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }

    private static JsonObject Params() => new()
    {
        ["amplifier"] = "Single path", ["form"] = FormFactor.Mmic, ["bands"] = new JsonArray(new JsonObject { ["band"] = "n78", ["low"] = 3.3e9, ["high"] = 3.8e9 }),
        ["dieW"] = 3e-3, ["dieH"] = 2.5e-3,
    };

    private static DieSpec Spec(Inputs inp)
    {
        var h = Designer.Compute(inp, null);
        var p4 = Networks.Compute(inp, h, null);
        return DieStep.Spec(inp, p4, CircuitStep.Spec(inp, p4, InputStep.Compute(inp, p4, null))).Spec;
    }

    /// <summary>The area is worked out on the artwork a placed part gets: every part of every block is as large in the layout made from the block's schematic as the page took it to be.</summary>
    [Fact]
    public void TheAreaIsThatOfThePartsAsTheyAreDrawn()
    {
        var p = Params();
        Designer.Answer(new JsonObject { ["type"] = "update", ["id"] = 1, ["params"] = p });     // the form factor picks the process
        var inp = Inputs.Read(p);
        Assert.Equal(Tech, inp.DieTech);
        var spec = Spec(inp);
        var taken = DieStep.Drawn(inp, spec, null).Boxes.ToDictionary(b => (b.Block, b.Name));
        int seen = 0;
        foreach (var (block, a, z, tail) in PaDie.Blocks)
        {
            CellCreate.Create(_ws, tail);
            string csch = Path.Combine(_ws, tail, "schematic", tail + ".csch");
            // the block's own parts at the top level, between two ports
            string body = string.Join("\n", PaDie.Block(spec, block, tail).Cnl.Split('\n').Where(l => l.StartsWith("  ", StringComparison.Ordinal)).Select(l => l.Trim()));
            var (lib, tb) = new CnlReader().Read($"Port:P1 {a} 0 Num=1\n{body}\nPort:P2 {z} 0 Num=2\n", tail, _ws);
            SchematicPersistence.SaveToFile(csch, NetlistSchematic.Build(lib, tb, _ws).Schematic!, tail);
            var laid = LayoutFromSchematic.Run(csch);
            Assert.Null(laid.Refusal);
            foreach (var part in LayoutPersistence.LoadFromFile(laid.LayoutPath).Instances.Where(i => taken.ContainsKey((block, i.SchematicId ?? ""))))
            {
                var box = CellLayoutResolver.Resolve(part.CellRef, Path.GetDirectoryName(laid.LayoutPath)!).View!.Shapes.Select(LayoutGeometry.BboxOf).Aggregate((x, y) => x.Union(y));
                var want = taken[(block, part.SchematicId!)];
                Assert.Equal((want.W, want.H), ((box.MaxX - box.MinX) * 1e-9, (box.MaxY - box.MinY) * 1e-9), (x, y) => Math.Abs(x.Item1 - y.Item1) < 2e-9 && Math.Abs(x.Item2 - y.Item2) < 2e-9);
                seen++;
            }
        }
        Assert.Equal(taken.Count - 1, seen);        // all but the transistor
    }

    /// <summary>Design die: harmonic balance of the die that is placed gives the evaluator's power and average efficiency on the same output network, whose load is the one asked for.</summary>
    [Fact]
    public void ADesignedDie_GivesTheEvaluatorsNumbers_AndFits()
    {
        var p = Params();
        var (reply, _) = Designer.Answer(new JsonObject { ["type"] = "action", ["name"] = "die", ["id"] = 1, ["params"] = p });
        var rows = reply["state"]!["die"]!["rows"]!.AsArray().Select(r => r!.AsArray().Select(c => ((string)c!).Split(" / ").Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray()).ToArray()).ToList();
        Assert.Equal(3, rows.Count);
        foreach (var r in rows)
        {
            Assert.InRange(10 * Math.Log10(r[1][0] / r[1][1]), -0.4, 0.4);      // peak power, dB
            Assert.InRange(r[3][0] - r[3][1], -1, 1);                           // average efficiency, points
            Assert.InRange(r[6][0], 1, 1.15);                                   // the load, VSWR
        }
        Assert.DoesNotContain("does not fit", (string)reply["readouts"]!["dieFit"]!);
        Assert.NotEmpty(reply["set"]!["dieParts"]!.AsArray());
    }
}
