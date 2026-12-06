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

    /// <summary>Issue 118 — "*" on a 3D setup of the same board took the two Pad instances as two-pad parts as well, built a port
    /// across the gap closest to each Pad's IN and OUT pins, and refused the run because X1's port lay on X1/R2's sheet. A module is a
    /// cell instance, not a part, as on a Planar run: "*" builds the six resistors' ports and nothing else, as naming them does.</summary>
    [Fact]
    public void Everything_OnA3DSetup_TakesTheResistorsAndNotThePadsThemselves()
    {
        string ws  = Path.Combine(PalaceBackendTests.RepoRoot(), "examples", "Hierarchy");
        string cem = Path.Combine(ws, "em", "Board.cem");
        var setup  = new EmSetup { Name = "Board", LayoutRef = "Board/layout/Board.clay", Solver3D = Em3dSolverId.Emerge,
                                   ComponentPorts = [new EmComponentPort(EmSetup.AllComponents)] };
        var resolved = EmSetupResolver.Resolve(cem, setup.LayoutRef, WorkspaceRootFinder.FindAncestorCws(ws), new TechnologyCache());
        using var generated = GeneratedCellsRun.Prepare(resolved.LayoutPath!);

        var all = CircuitRF.Design.ThreeD.Em3dSetupProblem.Of(setup, resolved.Source!, resolved.Source!.Technology!);

        Assert.True(all.Ok, all.Refusal);
        string[] expected = ["X1/R1", "X1/R2", "X1/R3", "X2/R1", "X2/R2", "X2/R3"];
        Assert.Equal(expected, all.ComponentPorts!.Ports.Where(p => p.Ok).Select(p => p.Refdes).ToArray());
        Assert.Equal(6, all.Problem!.Ports.Count);
    }

    [Fact]
    public void TheCoSimulation_GivesEachNestedResistor_ItsPadsValueAtThatPadsAttenuation()
    {
        string ws  = Path.Combine(PalaceBackendTests.RepoRoot(), "examples", "Hierarchy");
        string cem = Path.Combine(ws, "em", "Board.cem");
        var setup  = new EmSetup { Name = "Board", LayoutRef = "Board/layout/Board.clay", ComponentPorts = [new EmComponentPort(EmSetup.AllComponents)] };
        var resolved = EmSetupResolver.Resolve(cem, setup.LayoutRef, WorkspaceRootFinder.FindAncestorCws(ws), new TechnologyCache());
        using var generated = GeneratedCellsRun.Prepare(resolved.LayoutPath!);
        var build = EmPlanarComponentPorts.Build(setup, resolved.Source!)!;
        var ports = build.Ports.Where(p => p.Ok).Select(p => new EmCoSimPort(p.Number, p.Name, "50", EmCoSimPart.Of(p))).ToList();

        var closes = EmCoSimNetlist.Closures(ports, EmCoSimNetlist.ModelsFor(resolved.LayoutPath));

        // Pad's VAR: K = 10^(dB/20), shunt arms R1 and R3 = Z0(K+1)/(K-1), series arm R2 = Z0(K^2-1)/(2K); X1 is dB=3, X2 dB=6.
        static double Shunt(double dB) { double k = System.Math.Pow(10, dB / 20); return 50 * (k + 1) / (k - 1); }
        static double Series(double dB) { double k = System.Math.Pow(10, dB / 20); return 50 * (k * k - 1) / (2 * k); }
        var expected = new (string Name, double R)[]
        {
            ("X1_R1", Shunt(3)), ("X1_R2", Series(3)), ("X1_R3", Shunt(3)),
            ("X2_R1", Shunt(6)), ("X2_R2", Series(6)), ("X2_R3", Shunt(6)),
        };
        Assert.All(closes, c => Assert.Equal(EmCoSimCloseKind.Model, c.Kind));
        Assert.Equal(expected.Select(e => e.Name), closes.Select(c => c.Instance!.InstanceName));
        foreach (var (c, e) in closes.Zip(expected))
        {
            double r = double.Parse(c.Instance!.Overrides.Single(o => o.Name == "R").Expression, System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(System.Math.Abs(r - e.R) < 1e-9 * e.R, $"{e.Name}: R = {r}, expected {e.R}");
        }
        // The top schematic holds none of them, so the cell is drawn from the netlist.
        Assert.True(EmCoSimNetlist.DrawnFromNetlist(ports));
    }
}
