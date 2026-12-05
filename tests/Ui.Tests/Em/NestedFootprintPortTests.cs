// ================================================================
//  NestedFootprintPortTests.cs
//
//  Issue 116. The Hierarchy example's Board places its pi pad twice, as X1 and X2, and each Pad places three 0402 resistors.
//  "*" on Board.cem found no part at all: the board's part projection read the top level only, and the instance walk passes
//  over a footprint it meets inside a copper sub-cell. The parts inside a copper sub-cell are now projected too, named by
//  their instance path, and the co-simulation netlist makes that path a legal instance name.
// ================================================================

using System.IO;
using System.Linq;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Design.Workspace;
using CircuitRF.Ui.Tests.Em3d;
using Xunit;

namespace CircuitRF.Ui.Tests.Em;

public sealed class NestedFootprintPortTests
{
    [Fact]
    public void Everything_OnTheBoard_TakesTheResistorsInsideBothPads()
    {
        string ws  = Path.Combine(PalaceBackendTests.RepoRoot(), "examples", "Hierarchy");
        string cem = Path.Combine(ws, "em", "Board.cem");
        var setup  = new EmSetup { Name = "Board", LayoutRef = "Board/layout/Board.clay", ComponentPorts = [new EmComponentPort(EmSetup.AllComponents)] };
        var resolved = EmSetupResolver.Resolve(cem, setup.LayoutRef, WorkspaceRootFinder.FindAncestorCws(ws), new TechnologyCache());
        using var generated = GeneratedCellsRun.Prepare(resolved.LayoutPath!);

        var build = EmPlanarComponentPorts.Build(setup, resolved.Source!)!;

        Assert.Null(build.Refusal);
        string[] expected = ["X1/R1", "X1/R2", "X1/R3", "X2/R1", "X2/R2", "X2/R3"];
        Assert.Equal(expected, build.Ports.Where(p => p.Ok).Select(p => p.Refdes).ToArray());

        // Their placeholders in the co-simulation netlist carry legal names.
        var ports = build.Ports.Select(p => new EmCoSimPort(p.Number, p.Name, "50",
            new EmCoSimPart(p.Refdes, null, null, ["1", "2"], null, resolved.LayoutPath, (null, null), false))).ToList();
        var names = EmCoSimNetlist.Closures(ports, EmCoSimModels.None).Select(c => c.Instance!.InstanceName).ToList();
        Assert.Equal(["X1_R1", "X1_R2", "X1_R3", "X2_R1", "X2_R2", "X2_R3"], names);
    }
}
