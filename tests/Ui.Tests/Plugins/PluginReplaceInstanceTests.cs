using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Plugins;
using CircuitRF.Design.Revision;
using CircuitRF.Design.Schematic;
using CircuitRF.Ui.Tests.Revision;
using Xunit;

namespace CircuitRF.Ui.Tests.Plugins;

/// <summary>
/// brief S2L-2 gates: a placed cell that replaces an S-parameter instance keeps every net (1), one restore returns the schematic byte for byte (2),
/// Revert to S-Parameters puts back an instance whose extraction equals the original's (3), <c>check</c>'s stale warning follows the file (4), and a
/// port-count mismatch writes nothing (5). The swapped schematic's picture is UiSnapshot's.
/// </summary>
[Collection(AppDataRootCollection.Name)]
public sealed class PluginReplaceInstanceTests
{
    private const string Touchstone2 = "# GHz S RI R 50\n1 0.1 0 0.5 0 0.5 0 0.1 0\n2 0.1 0 0.5 0 0.5 0 0.1 0\n";
    private const string Touchstone3 = "# GHz S RI R 50\n1 0.1 0 0.3 0 0.3 0 0.3 0 0.1 0 0.3 0 0.3 0 0.3 0 0.1 0\n2 0.1 0 0.3 0 0.3 0 0.3 0 0.1 0 0.3 0 0.3 0 0.3 0 0.1 0\n";

    private static readonly PluginManifest Manifest = PluginManifestReader.Read("""
        { "apiVersion": 3, "id": "example.convert", "name": "Convert", "version": "2.1.0",
          "run": { "python": { "entry": "x.py" } }, "kind": "action" }
        """).Manifest!;

    /// <summary>Adds an SnP at (x, y) with a short wire from each pin to a net label, named in pin order: the schematic a person draws, with every
    /// connection geometry.</summary>
    private static void AddSnp(SchematicEditModel model, string name, string file, bool refNode, double x, double y, params string[] nets)
    {
        var comp = new EditableComponent { InstanceName = name, Symbol = SymbolKind.Snp, X = x, Y = y };
        comp.Parameters.Add(new EditableParameter { Name = "NumPorts", Expression = (refNode ? nets.Length - 1 : nets.Length).ToString() });
        comp.Parameters.Add(new EditableParameter { Name = "File", Expression = file });
        comp.Parameters.Add(new EditableParameter { Name = "RefNode", Expression = refNode ? "true" : "false" });
        comp.Parameters.Add(new EditableParameter { Name = "PinConfig", Expression = "Standard" });
        comp.Parameters.Add(new EditableParameter { Name = "Pitch", Expression = "Loose" });
        comp.Parameters.Add(new EditableParameter { Name = "InterpMode", Expression = "Cubic" });
        comp.Parameters.Add(new EditableParameter { Name = "ExtrapMode", Expression = "NearestEdge" });
        model.Components.Add(comp);
        var pins = InstanceSwap.DeriveSymbol(comp, nets)!.Pins.OrderBy(p => p.PortIndex).ToList();
        Assert.Equal(nets.Length, pins.Count);
        for (int k = 0; k < pins.Count; k++)
        {
            double px = x + pins[k].LocalX, py = y + pins[k].LocalY, tx = px + (pins[k].LocalX < 0 ? -400 : 400);
            if (Math.Abs(pins[k].LocalY) > 50 && Math.Abs(pins[k].LocalX) < 50) { tx = px; py += 0; }
            var wire = new EditableWire();
            wire.Points.Add((px, py)); wire.Points.Add((tx, pins[k].LocalY > 50 && Math.Abs(pins[k].LocalX) < 50 ? py + 400 : py));
            model.Wires.Add(wire);
            model.NetLabels.Add(new EditableNetLabel { X = wire.Points[1].X, Y = wire.Points[1].Y, Name = nets[k] });
        }
    }

    /// <summary>A workspace holding a bench with a 2-port SnP (S1) and a 3-port one with a reference pin on a floating net (S2).</summary>
    private static string Bench(string root)
    {
        File.WriteAllText(Path.Combine(root, "part2.s2p"), Touchstone2);
        File.WriteAllText(Path.Combine(root, "part3.s3p"), Touchstone3);
        var model = new SchematicEditModel();
        AddSnp(model, "S1", "part2.s2p", false, 0, 0, "a", "b");
        AddSnp(model, "S2", "part3.s3p", true, 3000, 0, "c", "d", "e", "g");
        string path = Path.Combine(root, "bench.csch");
        SchematicPersistence.SaveToFile(path, model, "bench");
        return path;
    }

    private static string Staged(string name, int ports, string ground = "0")
    {
        string dir = PluginTestKit.NewScratch();
        var names = Enumerable.Range(1, ports).Select(i => "p" + i).ToList();
        var body = string.Join("\n", names.Select((n, i) => $"  R:R{i + 1} {n} {(i + 1 < names.Count ? names[i + 1] : names[0])} R={50 + i}"));
        string cnl = $"define {name} ({string.Join(' ', names)})\n{body}\nend {name}\n";
        string path = Path.Combine(dir, name + ".cnl");
        File.WriteAllText(path, cnl);
        return path;
    }

    private static PluginPlacementResult Place(string ws, string cnl, string cell, string schematic, string instance, string? derivedFile = null)
        => PluginPlacement.Place(new PluginPlacementRequest(ws, Manifest,
            new PluginPlacedCell(cell, [cnl])
            {
                Replaces = new PluginReplaces(Path.GetRelativePath(ws, schematic), instance),
                DerivedFrom = new PluginDerivedFrom(null, derivedFile, "snp2le 1.0", System.Text.Json.Nodes.JsonNode.Parse("""{"order": 3}"""), System.Text.Json.Nodes.JsonNode.Parse("""{"rms": 0.002}""")),
            }, []));

    private static IReadOnlyList<string> NetsOf(string schematic, string instance)
    {
        var (model, _, name) = SchematicPersistence.LoadFromFile(schematic);
        var result = SchematicCircuit.Extract(model, name.Length > 0 ? name : "bench");
        var inst = result.TestBench.Instances.Single(i => i.InstanceName == instance);
        // an SnP's reference pin is bound beside its ports; a cell's is its last port
        return [.. inst.NetBindings, .. inst.RefNetBinding is { } reference ? [reference] : Array.Empty<string>()];
    }

    [Fact]
    public void Gate1_EveryPinStaysOnTheNetItWasOn_ForATwoPortAndAThreePortWithAFloatingReference()
    {
        string ws = PluginTestKit.NewScratch();
        File.WriteAllText(Path.Combine(ws, ".cws"), "{}");
        string csch = Bench(ws);
        var s1 = NetsOf(csch, "S1"); var s2 = NetsOf(csch, "S2");
        Assert.Equal(2, s1.Count);
        Assert.Equal(4, s2.Count);   // three ports and the reference pin, last

        var r1 = Place(ws, Staged("snp1", 2), "snp1", csch, "S1");
        Assert.True(r1.Outcome == PluginPlacementOutcome.Placed, string.Join("; ", r1.Refusals));
        var r2 = Place(ws, Staged("snp2", 4), "snp2", csch, "S2");
        Assert.True(r2.Outcome == PluginPlacementOutcome.Placed, string.Join("; ", r2.Refusals));

        Assert.Equal(s1, NetsOf(csch, "S1"));
        Assert.Equal(s2, NetsOf(csch, "S2"));

        // the cell's symbol is the part's own: same pins at the same places, named as the cell's ports
        var (model, _, _) = SchematicPersistence.LoadFromFile(csch);
        Assert.All(model.Components.Where(c => c.InstanceName is "S1" or "S2"), c => Assert.NotNull(c.CellRef));
        var symbol = CircuitRF.Design.Symbol.SymbolPersistence.LoadFromFile(Path.Combine(ws, "snp2", "symbol", "snp2.csym"));
        Assert.Equal(["p1", "p2", "p3", "p4"], symbol.Pins.OrderBy(p => p.PortIndex).Select(p => p.Name));
    }

    [Fact]
    public void Gate1_TheCellRecordsWhatItWasDerivedFrom_AndTheCircuitRFWritesIt()
    {
        string ws = PluginTestKit.NewScratch();
        File.WriteAllText(Path.Combine(ws, ".cws"), "{}");
        string csch = Bench(ws);
        Assert.Equal(PluginPlacementOutcome.Placed, Place(ws, Staged("snp1", 2), "snp1", csch, "S1").Outcome);
        var derived = DerivedCheck.Recorded(Path.Combine(ws, "snp1"))!;
        Assert.Equal(("snp", "part2.s2p", "example.convert", "2.1.0", "snp2le 1.0"), (derived.Kind, derived.File, derived.Plugin, derived.PluginVersion, derived.ToolVersion));
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(ws, "part2.s2p")))).ToLowerInvariant(), derived.Sha256);
        Assert.Equal(3, (int)derived.Options!["order"]!);
        Assert.Equal("SnP", derived.ReplacedType);
    }

    [GitFact]
    public void Gate2_OneRestoreReturnsTheSchematicByteForByte()
    {
        using var ws = new GitWorkspace();
        File.WriteAllText(ws.GlobalConfig, "[user]\n\tname = A Designer\n\temail = designer@example.invalid\n");
        Assert.True(WorkspaceArming.Arm(ws.Root, CheckpointOrigin.SavePoint, true, null, true).Armed);
        string csch = Bench(ws.Root);
        byte[] before = File.ReadAllBytes(csch);

        var result = Place(ws.Root, Staged("snp1", 2), "snp1", csch, "S1");
        Assert.True(result.Outcome == PluginPlacementOutcome.Placed, string.Join("; ", result.Refusals));
        Assert.NotEqual(before, File.ReadAllBytes(csch));
        Assert.True(WorkspaceRestore.Restore(ws.Git(), result.Checkpoint!).Ok);
        Assert.Equal(before, File.ReadAllBytes(csch));
        Assert.False(Directory.Exists(Path.Combine(ws.Root, "snp1")));
    }

    [Fact]
    public void Gate3_Revert_PutsBackAnInstanceWhoseExtractionEqualsTheOriginals_AndLeavesTheCell()
    {
        string ws = PluginTestKit.NewScratch();
        File.WriteAllText(Path.Combine(ws, ".cws"), "{}");
        // in a cell folder, where a schematic is: a part's File is relative to the workspace, not to the schematic
        string csch = Path.Combine(Directory.CreateDirectory(Path.Combine(ws, "bench", "schematic")).FullName, "bench.csch");
        File.Move(Bench(ws), csch);
        string original = SchematicCircuit.CnlTextOf(csch);
        Assert.Equal(PluginPlacementOutcome.Placed, Place(ws, Staged("snp2", 4), "snp2", csch, "S2").Outcome);
        Assert.NotEqual(original, SchematicCircuit.CnlTextOf(csch));

        var reverted = PluginRevert.Revert(ws, csch, "S2");
        Assert.True(reverted.Ok, reverted.Refusal);
        Assert.Equal(original, SchematicCircuit.CnlTextOf(csch));
        Assert.True(Directory.Exists(Path.Combine(ws, "snp2")), "Revert leaves the cell in the workspace");
    }

    [Fact]
    public void Gate4_TheFileChanging_MakesCheckWarn_AndRestoringItClearsTheWarning()
    {
        string ws = PluginTestKit.NewScratch();
        File.WriteAllText(Path.Combine(ws, ".cws"), "{}");
        string csch = Bench(ws);
        string cell = Path.Combine(ws, "snp1");
        Assert.Equal(PluginPlacementOutcome.Placed, Place(ws, Staged("snp1", 2), "snp1", csch, "S1").Outcome);
        Assert.Empty(DerivedCheck.Validate(cell));

        string file = Path.Combine(ws, "part2.s2p");
        File.AppendAllText(file, "3 0.1 0 0.5 0 0.5 0 0.1 0\n");
        var stale = Assert.Single(DerivedCheck.Validate(cell));
        Assert.Equal("derived.stale", stale.Id);
        Assert.Contains("has changed", stale.Render());

        File.WriteAllText(file, Touchstone2);
        Assert.Empty(DerivedCheck.Validate(cell));

        File.Delete(file);
        Assert.Contains("missing", Assert.Single(DerivedCheck.Validate(cell)).Render());
    }

    [Fact]
    public void Gate5_APortCountMismatch_WritesNothing()
    {
        string ws = PluginTestKit.NewScratch();
        File.WriteAllText(Path.Combine(ws, ".cws"), "{}");
        string csch = Bench(ws);
        byte[] before = File.ReadAllBytes(csch);
        var result = Place(ws, Staged("wrong", 3), "wrong", csch, "S1");   // S1 has two pins
        Assert.Equal(PluginPlacementOutcome.Refused, result.Outcome);
        Assert.Contains("2 pins and wrong has 3 ports", Assert.Single(result.Refusals));
        Assert.Equal(before, File.ReadAllBytes(csch));
        Assert.False(Directory.Exists(Path.Combine(ws, "wrong")));
    }

    [Fact]
    public void APlacementOverACellDerivedBefore_KeepsItsSymbol_AndRefusesADifferentPortCount()
    {
        string ws = PluginTestKit.NewScratch();
        File.WriteAllText(Path.Combine(ws, ".cws"), "{}");
        string csch = Bench(ws);
        Assert.Equal(PluginPlacementOutcome.Placed, Place(ws, Staged("snp1", 2), "snp1", csch, "S1").Outcome);
        string symbolPath = Path.Combine(ws, "snp1", "symbol", "snp1.csym");
        byte[] symbol = File.ReadAllBytes(symbolPath);

        // Convert Again: the plugin places over the same cell, with no replaces
        var again = PluginPlacement.Place(new PluginPlacementRequest(ws, Manifest, new PluginPlacedCell("snp1", [Staged("snp1", 2)]), [], Replace: true));
        Assert.True(again.Outcome == PluginPlacementOutcome.Placed, string.Join("; ", again.Refusals));
        Assert.Equal(symbol, File.ReadAllBytes(symbolPath));
        Assert.NotNull(DerivedCheck.Recorded(Path.Combine(ws, "snp1")));

        var wrong = PluginPlacement.Place(new PluginPlacementRequest(ws, Manifest, new PluginPlacedCell("snp1", [Staged("snp1", 3)]), [], Replace: true));
        Assert.Equal(PluginPlacementOutcome.Refused, wrong.Outcome);
        Assert.Contains("instances of snp1 are wired to the pins it has", Assert.Single(wrong.Refusals));
    }
}
