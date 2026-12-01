// PCM-5 G5 — the preflight `circuitrf check`, `em --dry-run` and the panel take (EmRunService.Preflight) reports the mesh
// the run builds, on a curved PCell meshed with Boundary cells = Band.

using CircuitRF.Design.Layout.PCells;
using CircuitRF.Design.Layout.SchematicSync;
using CircuitRF.Design.Schematic;
using CircuitRF.Engine.Mom;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Em;

public class Pcm5BandPreflightTests(ITestOutputHelper output)
{
    private const string TechnologyId = "mmic-GaAs_2LM_100um";

    /// <summary>
    /// MCurvePCell at its defaults on the shipped MMIC technology, a port on each pin, Boundary cells = Band: the preflight
    /// meshes what the run meshes — the feed leads the run grows included — so its count is the run's, band and all. The
    /// run refuses after meshing (ports read the band from brief PCM-6) and carries the mesh it built.
    /// </summary>
    [Fact]
    public void G5_ThePreflightOnMCurve_ReportsTheUnknownsTheRunBuilds()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pcm5-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var tech = ShippedTechnologies.Load(TechnologyId);
            var p = SchematicLayoutPlanner.ResolveDefaultParameters(SymbolKind.MCurve, 2, tech);
            Assert.True(PCellRegistry.TryGet(MCurvePCell.GeneratorId, out var gen));
            var res = gen(new Dictionary<string, PCellValue>(p), tech, PCellLayerSelection.Default);
            var view = new LayoutView { DbuPerMicron = LayoutUnits.DefaultDbuPerMicron };
            foreach (var s in res.Shapes) view.Shapes.Add(s);
            int n = 0;
            foreach (var pin in res.Pins)
                view.Shapes.Add(new LabelShape
                {
                    Layer = pin.Layer, X = pin.X, Y = pin.Y, Text = $"P{++n}", Height = 4 * LayoutUnits.DefaultDbuPerMicron, IsPort = true,
                });
            string clay = Path.Combine(dir, "mcurve.clay");
            LayoutPersistence.SaveToFile(clay, view);
            var source = new EmLayoutSource(clay, LayoutPersistence.LoadFromFile(clay), tech, LayoutUnits.DefaultDbuPerMicron);
            var setup = new EmSetup
            {
                Name = "mcurve", LayoutRef = "mcurve.clay", AnalysisKind = EmAnalysisKind.Planar,
                Frequency = new Core.Design.FrequencySpec("10", "20", 2, Core.Design.SweepKind.Linear, "GHz", "GHz"),
                PlanarMesh = EmSetup.DefaultPlanarMesh with { BoundaryCells = PlanarBoundaryCells.Band },
            };

            var pre = EmRunService.Preflight(setup, source, null, memoryCeilingBytes: 16_000_000_000L);
            Assert.Null(pre.Refusal);
            var preMesh = Assert.IsType<PlanarMeshReport>(pre.PlanarMesh);
            // the arc is curved rows: the grown feed leads keep the ports' calibrated end runs off it
            Assert.Equal(1, preMesh.BandLevels.Sum(l => l.ArcPairs));

            var run = EmRunService.Run(setup, source, Path.Combine(dir, "results"), memoryCeilingBytes: 16_000_000_000L);
            output.WriteLine($"preflight N {preMesh.UnknownCount} ({preMesh.BandLevels.Sum(l => l.Elements)} band elements, " +
                             $"{preMesh.BandLevels.Sum(l => l.ArcPairs)} arc pair(s)); run {run.Status}: N {run.PlanarMesh?.UnknownCount}");
            foreach (var n2 in preMesh.Notes.Where(t => t.StartsWith("Boundary cells") || t.Contains("cut back"))) output.WriteLine("  " + n2);
            Assert.Equal(EmRunStatus.Refused, run.Status);
            var runMesh = Assert.IsType<PlanarMeshReport>(run.PlanarMesh);
            Assert.Equal(runMesh.UnknownCount, preMesh.UnknownCount);
            Assert.Equal(runMesh.CellCount, preMesh.CellCount);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
