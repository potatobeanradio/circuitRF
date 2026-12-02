// PCM-10 R-pcm10-2 — the pre-run check and the run give one verdict on an accelerated band run with wall vias whose port
// calibration steps the band aside to the staircase.

using System.Text.Json.Nodes;
using CircuitRF.Engine.Mom;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Em;

public class Pcm10StepAsideTests(ITestOutputHelper output)
{
    /// <summary>
    /// The shipped Schiffman steps a band run aside to the staircase (its coupled feeds calibrate with a neighbour the
    /// profile probe reads gridline by gridline; PCM-6). Here it also carries an isolated grounded pad whose via is a WALL
    /// under Band, and the accelerated solve is on: the check (<see cref="EmRunService.Preflight"/>) and the run must say the
    /// same thing about it, because both ask <see cref="PlanarBandMesh.AcceleratedRefusal"/> of the band mesh.
    /// </summary>
    [Fact]
    public void AcceleratedWallsAndABandStepAside_TheCheckAndTheRunGiveOneVerdict()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "circuitRF.slnx"))) root = Path.GetDirectoryName(root)!;
        string dir = Path.Combine(Path.GetTempPath(), "pcm10-stepaside-" + Guid.NewGuid().ToString("N"));
        try
        {
            CopyTree(Path.Combine(root, "examples", "Dividers and Couplers"), dir);
            AddGroundedPad(Path.Combine(dir, "Schiffman", "layout", "Schiffman.clay"));
            string cem = Path.Combine(dir, "Schiffman", "em", "Schiffman Planar.cem");
            var setup = EmSetupPersistence.LoadFromFile(cem);
            var source = EmSetupResolver.Resolve(cem, setup.LayoutRef, Path.Combine(dir, ".cws"), new TechnologyCache()).Source!;
            setup.PlanarMesh = setup.PlanarMesh with { BoundaryCells = PlanarBoundaryCells.Band };
            setup.AcceleratedSolve = true;
            setup.Frequency = new Core.Design.FrequencySpec(setup.Frequency.StopExpr, setup.Frequency.StopExpr, 1,
                                                            Core.Design.SweepKind.Linear, setup.Frequency.StopUnit, setup.Frequency.StopUnit);

            var pre = EmRunService.Preflight(setup, source, null, memoryCeilingBytes: 16_000_000_000L);
            Assert.True(PlanarBandMesh.HasWalls(Assert.IsType<PlanarMeshReport>(pre.PlanarMesh).Mesh), "the pad's via is not a wall");
            var run = EmRunService.Run(setup, source, Path.Combine(dir, "results"), memoryCeilingBytes: 16_000_000_000L);
            output.WriteLine($"check: {pre.Refusal ?? "solves"}\nrun: {run.Status} {run.Error}");

            Assert.Equal(pre.Refusal is null, run.Status == EmRunStatus.Ok);
            if (pre.Refusal is not null) Assert.Contains(pre.Refusal, run.Error);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }

    /// <summary>A 3 mm pad in the board's empty corner with the workspace's ground via at its centre.</summary>
    private static void AddGroundedPad(string clay)
    {
        var doc = JsonNode.Parse(File.ReadAllText(clay))!.AsObject();
        doc["Shapes"]!.AsArray().Add(JsonNode.Parse(
            """{"$type": "Poly", "Xy": [30500000, 7500000, 33500000, 7500000, 33500000, 10500000, 30500000, 10500000], "Layer": {"Layer": 1, "Datatype": 0}}"""));
        doc["Instances"]!.AsArray().Add(JsonNode.Parse(
            """{"CellRef": "../../.generated-cells/VIAGND_d4e05b13643e", "X": 32000000, "Y": 9000000, "Rot": "R0", "MirrorX": false, "Mag": 1, "Rows": 1, "Cols": 1, "PitchX": 0, "PitchY": 0}"""));
        File.WriteAllText(clay, doc.ToJsonString());
    }

    private static void CopyTree(string from, string to)
    {
        foreach (var d in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, d)));
        Directory.CreateDirectory(to);
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(f, Path.Combine(to, Path.GetRelativePath(from, f)));
    }
}
