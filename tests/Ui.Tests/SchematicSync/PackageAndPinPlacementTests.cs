// brief DOH-8, DOH-7's fifth failure: what a cell made with no hand edit needs from Update Layout — its Pins drawn as layout pins
// and port labels, and a part inside a package placed in the package's own frame.

using CircuitRF.Design.Layout.Footprints;
using Xunit;

namespace CircuitRF.Ui.Tests.SchematicSync;

public sealed class PackageAndPinPlacementTests : IDisposable
{
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "crf-doh8-" + Guid.NewGuid().ToString("N")[..12]);

    public void Dispose()
    {
        try { Directory.Delete(_scratch, recursive: true); } catch { /* best-effort */ }
    }

    /// <summary>
    /// A cell's Pins become layout pins named as its ports are, each where its numbered port label is, so the cell's terminals name
    /// pins its layout has; and a second run writes the same bytes (a pin re-written every run would make every run a change).
    /// </summary>
    [Fact]
    public void ACellsPinsBecomeLayoutPinsAtTheirPortLabels_AndTheTerminalsResolve()
    {
        string from = Path.Combine(RepoRoot(), "examples", "Hierarchy");
        foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            string to = Path.Combine(_scratch, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
        string board = Path.Combine(_scratch, "Board");
        File.Delete(Path.Combine(board, "layout", "Board.clay"));

        var made = LayoutFromSchematic.Run(Path.Combine(board, "schematic", "Board.csch"));
        Assert.Null(made.Refusal);
        var layout = LayoutPersistence.LoadFromFile(made.LayoutPath);

        Assert.Equal(["IN", "OUT"], layout.Pins.Select(p => p.Name).Order());
        var labels = layout.Shapes.OfType<LabelShape>().Where(l => l.IsPort).ToList();
        Assert.Equal(["1", "2"], labels.Select(l => l.Text).Order());
        foreach (var pin in layout.Pins)
            Assert.Single(labels, l => l.X == pin.X && l.Y == pin.Y);
        Assert.DoesNotContain(TerminalMap.ValidateCell(board), d => d.Id == "check.terminals.unknown-layout-pin");

        byte[] first = File.ReadAllBytes(made.LayoutPath);
        Assert.Null(LayoutFromSchematic.Run(Path.Combine(board, "schematic", "Board.csch")).Refusal);
        Assert.Equal(first, File.ReadAllBytes(made.LayoutPath));
    }

    /// <summary>A pose in a package's frame lands where the package's own placement takes that point, its mirror included: an
    /// instance is mirrored then turned, so in a mirrored package a part's turn runs the other way.</summary>
    [Fact]
    public void APoseInAMirroredTurnedPackage_IsCarriedIntoTheLayout()
    {
        Assert.True(FootprintRef.TryParse("smt:CER-780S-4-2@N", out var reference, out _));
        var placement = new LayoutInstance { X = 5_000_000, Y = 1_000_000, RotationDegrees = 90, MirrorX = true, Mag = 1 };
        var package = new PlacedPackage("PKG1", reference!, reference!.Body!, placement, new LayerKey(1, 0), 0);

        var (x, y, rot, mirror) = PackagePlacement.ToLayout(package, 2m, 0m, 30, LayoutUnits.DefaultDbuPerMicron);

        // (2, 0) mm mirrored is (-2, 0); turned 90° it is (0, -2): 2 mm below the package's origin.
        Assert.Equal(5_000_000, x);
        Assert.Equal(1_000_000 - 2_000 * LayoutUnits.DefaultDbuPerMicron, y);
        Assert.Equal(60, rot, 9);
        Assert.True(mirror);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "circuitRF.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
