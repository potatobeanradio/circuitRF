// The "Flip Chip" example (FC-6): every cell's layout matches its schematic, a bump moved on to another net does not, each part of the stack
// stands at the height its bumps give, and the board's Gerber data holds the package's lands.

using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.Layout.Interchange;
using CircuitRF.Design.Layout.Lvs;
using CircuitRF.Design.Layout.PCells;
using Xunit;

namespace CircuitRF.Ui.Tests.Examples;

public sealed class FlipChipExampleTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-flip-chip-" + Guid.NewGuid().ToString("N"));

    public FlipChipExampleTests()
    {
        string from = Path.Combine(CircuitRF.Ui.Tests.Em3d.PalaceBackendTests.RepoRoot(), "examples", "Flip Chip");
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(from, file);
            if (rel.StartsWith("results", StringComparison.Ordinal) || rel.StartsWith(".generated", StringComparison.Ordinal)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_root, rel))!);
            File.Copy(file, Path.Combine(_root, rel));
        }
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Clay(string cell) => Path.Combine(_root, cell, "layout", cell + ".clay");

    private int Errors(string cell)
    {
        using var generated = GeneratedCellsRun.Prepare(Clay(cell));   // a fresh copy has none of the lines' cells
        return LvsRun.Run(Path.Combine(_root, cell)).Findings.Count(f => f.Severity is CircuitRF.Diagnostics.DiagnosticSeverity.Error);
    }

    [Fact]
    public void EveryCellMatchesItsSchematic()
        => Assert.All(["Line Die", "Bumped Die", "Compare", "Interposer", "Package", "Stack"], cell => Assert.Equal(0, Errors(cell)));

    /// <summary>The README's own steps: Add Bumps on Line Die puts a pillar on every pad.</summary>
    [Fact]
    public void AddBumpsOnLineDieBumpsEveryPad()
    {
        using var generated = GeneratedCellsRun.Prepare(Clay("Line Die"));
        var view = LayoutPersistence.LoadFromFile(Clay("Line Die"));
        var tech = TechPersistence.LoadFromFile(Path.Combine(Path.GetDirectoryName(Clay("Line Die"))!, view.TechRef!));
        var pads = BumpPlacer.PadsOf(view, Clay("Line Die"), tech, BumpPlacer.MetalOf(view, Clay("Line Die"), tech), tech.Bumps[0].DiameterDbu);
        Assert.All(pads, p => Assert.True(p.Fits, p.Name));
        Assert.Equal(6, pads.Count);
        // The signal pads are narrower than a pillar: it stands on the pin, half on the line.
        Assert.Equal([(-500_000L, 0L), (500_000L, 0L)], pads.Where(p => p.Name is "IN" or "OUT").Select(p => (p.X, p.Y)).Order());
    }

    /// <summary>Export a fresh copy as the CLI does, before the line's generated cell exists. The two signal pins sit on pad edges.</summary>
    [Fact]
    public void BumpMapKeepsBothSignalPinsAtThePadEdges()
    {
        string clay = Clay("Bumped Die");
        var view = LayoutPersistence.LoadFromFile(clay);
        var tech = TechPersistence.LoadFromFile(Path.Combine(Path.GetDirectoryName(clay)!, view.TechRef!));
        var nets = BumpTable.Of(view, clay, tech).ToDictionary(b => (b.X, b.Y), b => b.Net);

        Assert.Equal(6, nets.Count);
        Assert.Equal("IN", nets[(-500, 0)]);
        Assert.Equal("OUT", nets[(500, 0)]);
        foreach (int x in new[] { -500, 500 })
            foreach (int y in new[] { -150, 150 })
                Assert.Equal("GND", nets[(x, y)]);
    }

    /// <summary>Each bump of each level in turn, on to the next net: the die's between its signal and its ground pad, the others at the end of a
    /// strip of their own metal over the other net's copper.</summary>
    [Fact]
    public void AnyBumpOnAnotherNetFails()
    {
        // The bump at From is drawn at the last point of Path instead, its metal following from the first.
        void Moved(string cell, string parent, LayerKey metal, double width, (double X, double Y) from, params (double X, double Y)[] path)
        {
            var good = LayoutPersistence.LoadFromFile(Clay(cell));
            var type = TechPersistence.LoadFromFile(Path.Combine(_root, cell, "layout", good.TechRef!)).Bumps[0].Layer;
            var view = LayoutPersistence.LoadFromFile(Clay(cell));
            var bump = view.Shapes.OfType<CircleShape>().Single(c => c.Layer == type && (c.Cx, c.Cy) == ((long)(from.X * 1000), (long)(from.Y * 1000)));
            (bump.Cx, bump.Cy) = ((long)(path[^1].X * 1000), (long)(path[^1].Y * 1000));
            for (int i = 0; width > 0 && i < path.Length; i++)
            {
                var (a, b) = (i == 0 ? from : path[i - 1], path[i]);
                view.Shapes.Add(new RectShape
                {
                    Layer = metal,
                    X1 = (long)((Math.Min(a.X, b.X) - width / 2) * 1000), X2 = (long)((Math.Max(a.X, b.X) + width / 2) * 1000),
                    Y1 = (long)((Math.Min(a.Y, b.Y) - width / 2) * 1000), Y2 = (long)((Math.Max(a.Y, b.Y) + width / 2) * 1000),
                });
            }
            LayoutPersistence.SaveToFile(Clay(cell), view);
            Assert.True(Errors(parent) > 0, $"{cell}: the bump at {from}");
            LayoutPersistence.SaveToFile(Clay(cell), good);
        }

        foreach (int x in new[] { -500, 500 })
        {
            Moved("Bumped Die", "Interposer", default, 0, (x, 0), (x, 75));
            foreach (int y in new[] { -150, 150 }) Moved("Bumped Die", "Interposer", default, 0, (x, y), (x, y / 2));
        }
        var back = new LayerKey(30, 0);
        foreach (int side in new[] { -1, 1 })
        {
            Moved("Interposer", "Package", back, 40, (side * 900, 0), (side * 900, 600));
            foreach (int y in new[] { -700, 700 }) Moved("Interposer", "Package", back, 60, (side * 900, y), (side * 1050, y), (side * 1050, 0));
        }
        var balls = new LayerKey(4, 0);
        Moved("Package", "Stack", balls, 100, (-2100, 900), (-2100, 230));
        Moved("Package", "Stack", balls, 100, (-2100, -1000), (-2100, -330));
        Moved("Package", "Stack", balls, 100, (-2100, -50), (-2100, 600));
        foreach (int y in new[] { 900, -50, -1000 }) Moved("Package", "Stack", balls, 100, (2100, y), (2100, 1500), (-2700, 1500), (-2700, 900));
        Assert.Equal(0, Errors("Stack"));
    }

    /// <summary>Heights over the metal each part stands on, worked out from the stackups: a 220 µm ball, a 70 µm solder bump and a 60 µm pillar,
    /// under a 296 µm package, a 110.85 µm interposer and a 106 µm die, each measured to the top of what stands on it.</summary>
    [Fact]
    public void EveryPartStandsOnItsBumps_AndTheBoardHasTheLands()
    {
        (double Rests, double Thick)[] Of(string cell, params string[] names)
        {
            var view = LayoutPersistence.LoadFromFile(Clay(cell));
            var tech = TechPersistence.LoadFromFile(Path.Combine(_root, cell, "layout", view.TechRef!));
            var parts = PackageBonds.WithParts(view, Clay(cell), tech).Parts.Parts;
            double metal = InsideParts.Bands(tech).Where(b => b.Layer.Kind == StackupKind.Conductor).Max(b => b.TopNm);
            Assert.Equal(names.Length, parts.Count);
            Assert.All(parts, p => Assert.All(p.Joints, j => Assert.Equal(BumpEnd.Joined, j.End)));
            return [.. parts.Select(p => (Math.Round((p.RestsNm - metal) / 1000.0, 2), Math.Round((p.TopNm - p.RestsNm) / 1000.0, 2)))];
        }
        Assert.Equal([(60, 106)], Of("Interposer", "D1"));
        Assert.Equal([(70, 276.85), (60, 106)], Of("Package", "U1", "U2"));   // with the die on it
        Assert.Equal([(220, 642.85)], Of("Stack", "PKG1"));

        var board = LayoutPersistence.LoadFromFile(Clay("Stack"));
        var pcb = TechPersistence.LoadFromFile(Path.Combine(_root, "Stack", "layout", board.TechRef!));
        string dir = Path.Combine(_root, "gerbers");
        Directory.CreateDirectory(dir);
        GerberExport.Write(dir, "Stack", GerberExport.Analyze(Path.Combine(_root, "Stack"), pcb, board.DbuPerMicron, board, null));
        string copper = File.ReadAllText(Path.Combine(dir, "Stack.G1_0"));
        Assert.Equal(6, System.Text.RegularExpressions.Regex.Matches(copper, "D03").Count);
    }
}
