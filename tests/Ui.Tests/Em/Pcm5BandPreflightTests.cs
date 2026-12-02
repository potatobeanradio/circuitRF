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
            // PCM-6 — the MMIC technology's stack is layered, which the band's fill does not take yet: the preflight refuses
            // exactly as the run does, by name, and still carries the mesh it built.
            Assert.Equal(PlanarBandMesh.MultiLevelRefusal().Message, pre.Refusal);
            var preMesh = Assert.IsType<PlanarMeshReport>(pre.PlanarMesh);
            // the arc is curved rows: the grown feed leads keep the ports' calibrated end runs off it
            Assert.Equal(1, preMesh.BandLevels.Sum(l => l.ArcPairs));

            var run = EmRunService.Run(setup, source, Path.Combine(dir, "results"), memoryCeilingBytes: 16_000_000_000L);
            output.WriteLine($"preflight N {preMesh.UnknownCount} ({preMesh.BandLevels.Sum(l => l.Elements)} band elements, " +
                             $"{preMesh.BandLevels.Sum(l => l.ArcPairs)} arc pair(s)); run {run.Status}: N {run.PlanarMesh?.UnknownCount}");
            foreach (var n2 in preMesh.Notes.Where(t => t.StartsWith("Boundary cells") || t.Contains("cut back"))) output.WriteLine("  " + n2);
            Assert.Equal(EmRunStatus.Refused, run.Status);
            Assert.Equal(pre.Refusal, run.Error);
            var runMesh = Assert.IsType<PlanarMeshReport>(run.PlanarMesh);
            Assert.Equal(runMesh.UnknownCount, preMesh.UnknownCount);
            Assert.Equal(runMesh.CellCount, preMesh.CellCount);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>
    /// PCM-6, found by the every-example run: the shipped Delay line (straights joined by semicircles) meshed with the
    /// band is ONE conductor. Its arcs' drawn end faces are not radial, so part of each first end column lies at an angle
    /// just below the arc's θ₀; <c>BlockColumnAt</c> wrapped that to nearly 2π, the region triangles beside that column found
    /// no partner, and the line was severed at one end of every arc — which the run's severed-conductor guard then answered
    /// by re-meshing it as the staircase, so the band never ran on it.
    /// </summary>
    [Fact]
    public void TheDelayLine_OnTheBand_IsOneConductor()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "circuitRF.slnx"))) root = Path.GetDirectoryName(root)!;
        string cem = Path.Combine(root, "examples", "Dividers and Couplers", "Delay", "em", "Delay Planar.cem");
        string cws = Path.Combine(root, "examples", "Dividers and Couplers", ".cws");
        var setup = EmSetupPersistence.LoadFromFile(cem);
        var source = EmSetupResolver.Resolve(cem, setup.LayoutRef, cws, new TechnologyCache()).Source!;
        setup.PlanarMesh = setup.PlanarMesh with { BoundaryCells = PlanarBoundaryCells.Band };
        var mesh = EmRunService.Preflight(setup, source, null, memoryCeilingBytes: 16_000_000_000L).PlanarMesh!;
        Assert.True(mesh.BandLevels.Sum(l => l.ArcPairs) >= 2);
        var conn = PlanarConductors.Of(mesh.Mesh);
        Assert.Single(Enumerable.Range(0, mesh.Mesh.Cells.Count).Where(conn.CarriesCurrent).Select(conn.LabelOf).Distinct());
    }

    /// <summary>
    /// PCM-6 R-pcm6-7: the shipped Schiffman's coupled feeds calibrate with a neighbour in their profile, which the probe
    /// reads gridline by gridline and the band's elements are not; the band run is answered on the staircase, and says so
    /// first, rather than refused by the clearance rule the staircase run passes. One frequency, on a copy.
    /// </summary>
    [Trait("Category", "Benchmark")]   // a refused band setup, then a staircase solve, ~20 s in Debug
    [Fact]
    public void TheSchiffman_OnTheBand_StepsAsideToTheStaircase_AndSaysSo()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "circuitRF.slnx"))) root = Path.GetDirectoryName(root)!;
        string dir = Path.Combine(Path.GetTempPath(), "pcm6-schiffman-" + Guid.NewGuid().ToString("N"));
        try
        {
            CopyTree(Path.Combine(root, "examples", "Dividers and Couplers"), dir);
            string cem = Path.Combine(dir, "Schiffman", "em", "Schiffman Planar.cem");
            var setup = EmSetupPersistence.LoadFromFile(cem);
            var source = EmSetupResolver.Resolve(cem, setup.LayoutRef, Path.Combine(dir, ".cws"), new TechnologyCache()).Source!;
            setup.PlanarMesh = setup.PlanarMesh with { BoundaryCells = PlanarBoundaryCells.Band };
            setup.Frequency = new Core.Design.FrequencySpec(setup.Frequency.StopExpr, setup.Frequency.StopExpr, 1,
                                                            Core.Design.SweepKind.Linear, setup.Frequency.StopUnit, setup.Frequency.StopUnit);
            var run = EmRunService.Run(setup, source, Path.Combine(dir, "results"), memoryCeilingBytes: 16_000_000_000L);
            Assert.True(run.Status == EmRunStatus.Ok, run.Error);
            Assert.Contains(PlanarKernel.BandSteppedAsideNote, (run.Notes ?? []).Concat(run.Warnings));
            Assert.DoesNotContain(run.PlanarMesh!.Mesh.Cells, c => c.IsBand);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }

        static void CopyTree(string from, string to)
        {
            foreach (var d in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, d)));
            Directory.CreateDirectory(to);
            foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
                File.Copy(f, Path.Combine(to, Path.GetRelativePath(from, f)));
        }
    }
}
