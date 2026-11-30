// ================================================================
//  RunKeptCopyTests.cs — a 3D run keeps the document it solved as results/<run>/document.c3d, to tell whether its result
//  is out of date. Listed in the project tree it was a 3D View row, and opening it resolved the document's placed cell from
//  the run's folder: a cell named 'results' with no layout. It is recognised, names the view it was solved from, and is
//  not listed. And a thermal result with no curve in it opens no Data Display (SeedSlice.HasCurve).
// ================================================================

using CircuitRF.Design.ThreeD;
using CircuitRF.Design.Workspace;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.Schematic;
using RfCore.Data;
using Xunit;

namespace CircuitRF.Ui.Tests.ThreeD;

public sealed class RunKeptCopyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-kept-" + Guid.NewGuid().ToString("N")[..12]);

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    [Fact]
    public void AKeptCopy_IsRecognised_NamesItsView_AndIsNotListed()
    {
        Directory.CreateDirectory(_root);
        WorkspacePersistence.SaveToFile(Path.Combine(_root, ".cws"), new CwsFile());
        string view = Path.Combine(_root, "fab", "fab", "3d", "fab.c3d");
        Directory.CreateDirectory(Path.GetDirectoryName(view)!);
        var doc = new C3dDocument { Instances = [new C3dInstance { Name = "U1", CellRef = "..", View = C3dInstanceView.Layout }] };
        C3dPersistence.SaveToFile(view, doc);
        string run = Path.Combine(_root, "results", "fab T1.thermal");
        C3dRunInputs.Take(doc, view, [view]).KeepIn(run);
        string kept = C3dRunDocument.PathIn(run);

        Assert.True(C3dRunDocument.IsKeptCopy(kept));
        Assert.False(C3dRunDocument.IsKeptCopy(view));
        Assert.Equal(Path.GetFullPath(view), C3dRunDocument.OriginalOf(kept));

        static IEnumerable<ProjectTreeNode> All(ProjectTreeNode n) => n.Children.SelectMany(All).Prepend(n);
        var listed = All(WorkspaceScanner.Scan(_root)).Select(n => n.AbsolutePath).ToList();
        Assert.Contains(listed, p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(view), StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(listed, p => p.EndsWith(C3dRunDocument.FileName, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AThermalResultWithNoSweep_HasNoCurve_ASweptOneHas()
    {
        var single = new DataSet();
        single.AddToGroup("thermal", "Energy:in", DataCube.Scalar(1.0));
        single.AddToGroup("Notes", "Notes", new DataCube([new Axis("note", [0.0, 1.0], "", ["a.", "b."])], new double[2]));
        Assert.False(SeedSlice.HasCurve(single));

        var swept = new DataSet();
        swept.AddToGroup("thermal", "T:die", new DataCube([new Axis("P", [0.5, 1, 2], "W")], [40.0, 55, 85]));
        Assert.True(SeedSlice.HasCurve(swept));
    }
}
