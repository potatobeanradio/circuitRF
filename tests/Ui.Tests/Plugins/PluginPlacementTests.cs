using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CircuitRF.Design.Plugins;
using CircuitRF.Design.Revision;
using CircuitRF.Ui.Tests.Layout.PCells;
using CircuitRF.Ui.Tests.Revision;
using Xunit;

namespace CircuitRF.Ui.Tests.Plugins;

/// <summary>brief-plg-1 gate 5 — placement: the hello example places a cell, the checkpoint before it exists and
/// restoring it removes the cell; an invalid staged schematic is refused with the validator's sentence and nothing
/// is written.</summary>
[Collection(AppDataRootCollection.Name)]
public class PluginPlacementTests
{
    [PythonAndGitFact]
    public async Task HelloPlacesACellThatOneRestoreRemoves()
    {
        using var ws = new GitWorkspace();
        File.WriteAllText(ws.GlobalConfig, "[user]\n\tname = A Designer\n\temail = designer@example.invalid\n");
        Assert.True(WorkspaceArming.Arm(ws.Root, CheckpointOrigin.SavePoint, true, null, true).Armed);
        var git = ws.Git();

        var entry = PluginTestKit.Example("hello");
        var started = PluginSession.Start(entry, PluginTestKit.Allowed(entry, PluginTestKit.NewScratch()) with { WorkspaceDir = ws.Root });
        Assert.True(started.Ok, started.Failure?.Sentence);
        await using var session = started.Value!;
        Assert.True((await session.HelloAsync()).Ok);

        var (values, errors) = PluginParams.Resolve(entry.Manifest!.Params, new Dictionary<string, string> { ["r"] = "75 Ohm" }, new(ws.Root));
        Assert.Empty(errors);
        Assert.Equal(75.0, (double)values!["r"]!["value"]!);
        var reply = await session.UpdateAsync(values);
        Assert.True(reply.Ok, reply.Failure?.Sentence);
        var placed = await session.CommitAsync(values);
        Assert.True(placed.Ok, placed.Failure?.Sentence);

        var result = PluginPlacement.Place(new PluginPlacementRequest(ws.Root, entry.Manifest, placed.Value!.Cells.Single(), placed.Value.Messages));
        Assert.True(result.Outcome == PluginPlacementOutcome.Placed, string.Join("\n", result.Refusals));
        Assert.True(File.Exists(Path.Combine(ws.Root, "divider", "schematic", "divider.csch")));
        Assert.True(File.Exists(Path.Combine(ws.Root, "divider", "schematic", "divider.cnl")));
        Assert.Contains("Place Hello Divider 1.0.0", result.Checkpoint!.Label);

        // A second placement under the same name is a question, not an overwrite.
        Assert.Equal(PluginPlacementOutcome.NameTaken,
            PluginPlacement.Place(new PluginPlacementRequest(ws.Root, entry.Manifest, placed.Value.Cells.Single(), [])).Outcome);

        Assert.True(WorkspaceRestore.Restore(git, result.Checkpoint).Ok);
        Assert.False(Directory.Exists(Path.Combine(ws.Root, "divider")));
    }

    /// <summary>A plugin simulates a workspace's result and places a schematic on it: the block keeps naming the workspace's file, not one in the
    /// staging folder, which is gone after the session.</summary>
    [Fact]
    public void AnSnPFileOfTheWorkspaceStaysTheWorkspaces()
    {
        string ws = PluginTestKit.NewScratch(), staging = PluginTestKit.NewScratch();
        File.WriteAllText(Path.Combine(ws, ".cws"), "{}");
        Directory.CreateDirectory(Path.Combine(ws, "results"));
        File.WriteAllText(Path.Combine(ws, "results", "a b.s2p"), "# GHz S RI R 50\n1 0 0 1 0 1 0 0 0\n");
        string cnl = Path.Combine(staging, "em.cnl");
        File.WriteAllText(cnl, "define em (A B)\n  SnP:S1 A B NumPorts=2 File=\"results/a b.s2p\"\nend em\n");

        var (manifest, _) = PluginManifestReader.ReadFile(Path.Combine(PluginTestKit.ExamplesRoot, "hello", "plugin.json"));
        var result = PluginPlacement.Place(new PluginPlacementRequest(ws, manifest!, new PluginPlacedCell("em", [cnl]), []));

        Assert.True(result.Outcome == PluginPlacementOutcome.Placed, string.Join("\n", result.Refusals));
        Assert.Contains("\\u0022results/a b.s2p\\u0022", File.ReadAllText(Path.Combine(ws, "em", "schematic", "em.csch")));
    }

    /// <summary>A parameter the plugin's block no longer declares leaves the cell when it is placed again; one the designer added stays.</summary>
    [Fact]
    public void PlacedAgain_AParameterTheBlockDropped_IsGone()
    {
        string ws = PluginTestKit.NewScratch(), staging = PluginTestKit.NewScratch(), cnl = Path.Combine(staging, "die.cnl"), ccell = Path.Combine(ws, "die", ".ccell");
        File.WriteAllText(Path.Combine(ws, ".cws"), "{}");
        var (manifest, _) = PluginManifestReader.ReadFile(Path.Combine(PluginTestKit.ExamplesRoot, "hello", "plugin.json"));
        void Place(string parameters)
        {
            File.WriteAllText(cnl, $"define die (A B)\n  parameters {parameters}\n  R:R1 A B R=Rs\nend die\n");
            var r = PluginPlacement.Place(new PluginPlacementRequest(ws, manifest!, new PluginPlacedCell("die", [cnl]), [], Replace: true));
            Assert.True(r.Outcome == PluginPlacementOutcome.Placed, string.Join("\n", r.Refusals));
        }
        Place("Rs=5 Tdie=100");
        var cell = CircuitRF.Design.Cells.CellPersistence.LoadFromFile(ccell);
        Assert.Contains(cell.Parameters, p => p.Name == "Tdie");
        cell.Parameters.Add(new() { Name = "Mine", DefaultExpression = "1" });
        CircuitRF.Design.Cells.CellPersistence.SaveToFile(ccell, cell);
        Place("Rs=5");
        Assert.Equal(["Mine", "Rs"], CircuitRF.Design.Cells.CellPersistence.LoadFromFile(ccell).Parameters.Select(p => p.Name).Order());
    }

    [Fact]
    public void AnInvalidStagedSchematicIsRefusedWithTheValidatorsSentenceAndWritesNothing()
    {
        string ws = PluginTestKit.NewScratch();
        File.WriteAllText(Path.Combine(ws, ".cws"), "{}");
        string staging = PluginTestKit.NewScratch();
        string csch = Path.Combine(staging, "bad.csch");
        File.WriteAllText(csch, """{ "Shapes": [] }""");

        var (manifest, _) = PluginManifestReader.ReadFile(Path.Combine(PluginTestKit.ExamplesRoot, "hello", "plugin.json"));
        var result = PluginPlacement.Place(new PluginPlacementRequest(ws, manifest!, new PluginPlacedCell("bad", [csch]), []));

        Assert.Equal(PluginPlacementOutcome.Refused, result.Outcome);
        Assert.Contains(result.Refusals, r => r.StartsWith("bad.csch: it does not look like a .csch view"));
        Assert.Equal([".cws"], Directory.EnumerateFileSystemEntries(ws).Select(Path.GetFileName));
    }
}
