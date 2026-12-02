// PCM-10 R-pcm10-2 — the pre-run check and the run give one verdict on an accelerated band run with wall vias whose port
// calibration steps the band aside to the staircase.

using System.Text.Json.Nodes;
using CircuitRF.Engine;
using CircuitRF.Engine.Mom;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Em;

public class Pcm10StepAsideTests(ITestOutputHelper output)
{
    /// <summary>
    /// The shipped Schiffman steps a band run aside to the staircase (its coupled feeds calibrate with a neighbour the
    /// profile probe reads gridline by gridline; PCM-6). Here it also carries an isolated grounded pad whose via is a WALL
    /// under Band, and the accelerated solve is on: the check (<see cref="EmRunService.Preflight"/>) and the run must give
    /// one verdict. Since R-pcm10-3 the accelerated solve refuses no wall mesh, so neither refuses: the run is stopped once
    /// its sweep starts (the first frequency's Green's function), which it reaches only past every refusal — the context
    /// it builds on the band mesh, the feed-clearance check and the step aside. (R-pcm10-2 had both refuse, with one
    /// sentence; RESOLVED.md §PCM-10.)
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

            using var cts = new CancellationTokenSource();
            var stages = new List<string>();
            var control = new RunControl
            {
                Token = cts.Token,
                Progress = new Sync(p =>
                {
                    if (stages.Count == 0 || stages[^1] != p.Stage) stages.Add(p.Stage);
                    if (p.Stage.Contains("Green's function", StringComparison.Ordinal)) cts.Cancel();
                }),
            };
            var run = EmRunService.Run(setup, source, Path.Combine(dir, "results"), cts.Token, control,
                                       memoryCeilingBytes: 16_000_000_000L);
            output.WriteLine($"check: {pre.Refusal ?? "solves"}\nrun: {run.Status} {run.Error}\n  " + string.Join("\n  ", stages));

            Assert.Null(pre.Refusal);
            Assert.Equal(EmRunStatus.Cancelled, run.Status);                 // stopped in its sweep, not refused before it
            Assert.Contains(stages, s => s.Contains("Green's function", StringComparison.Ordinal));
            // and it stepped aside on the way: the band mesh with its walls, then the staircase's before the sweep
            int band = stages.IndexOf("meshing the wall vias"), regrid = stages.LastIndexOf("building the grid");
            Assert.True(band >= 0 && regrid > band, "the run did not step aside");
            Assert.DoesNotContain("building the conforming band", stages.Skip(regrid));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }

    private sealed class Sync(Action<RunProgress> report) : IProgress<RunProgress>
    {
        public void Report(RunProgress value) => report(value);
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
