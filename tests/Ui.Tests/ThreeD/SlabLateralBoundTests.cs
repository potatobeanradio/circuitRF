// ================================================================
//  SlabLateralBoundTests.cs — the lateral shape of a slab the stackup gives no outline. A layout placed in a .c3d
//  (the FEM/FDTD problem) and a planar setup's 3D preview (display only) share ONE rule: the board outline, else one
//  rectangle for every slab, the box round what the layout draws. Nothing reaches past the artwork.
// ================================================================

using CircuitRF.Core.Design;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine.Em3d;
using CircuitRF.Engine.Mom;
using CircuitRF.Render.Scene3D;
using Xunit;

namespace CircuitRF.Ui.Tests.ThreeD;

public sealed class SlabLateralBoundTests
{
    private const double Mm = 1e-3;

    /// <summary>No outline: the substrate is the box round the drawn copper, no margin, and the note says so.</summary>
    [Fact]
    public void APlacedLayoutWithNoOutline_BoundsItsSubstrateByTheDrawnBox_AndSaysSo()
    {
        var r = Em3dLayoutSolids.From(Source(Cpw(), "pcb-2layer_RO4350B_20mil_1oz"), Tech2(), null, Instance());
        Assert.True(r.Ok, r.Refusal);
        var slab = (Em3dExtrudedPolygon)r.Solids.Single(s => s.Role == Em3dRole.Dielectric).Primitive;
        Assert.Equal((0.0, -3 * Mm, 10 * Mm, 3 * Mm),
                     (slab.Outline.Min(p => p.X), slab.Outline.Min(p => p.Y), slab.Outline.Max(p => p.X), slab.Outline.Max(p => p.Y)),
                     new Tol(1e-12));
        Assert.Contains(r.Notes, n => n.Contains("bounded by the box round its drawn geometry", StringComparison.Ordinal));
    }

    /// <summary>A drawn board outline wins over the copper.</summary>
    [Fact]
    public void ABoardOutline_WinsOverTheCopper()
    {
        var r = Em3dLayoutSolids.From(Source(Cpw(outline: true), "pcb-2layer_RO4350B_20mil_1oz"), Tech2(), null, Instance());
        Assert.True(r.Ok, r.Refusal);
        var slab = (Em3dExtrudedPolygon)r.Solids.Single(s => s.Role == Em3dRole.Dielectric).Primitive;
        Assert.Equal((-5 * Mm, -10 * Mm, 15 * Mm, 10 * Mm),
                     (slab.Outline.Min(p => p.X), slab.Outline.Min(p => p.Y), slab.Outline.Max(p => p.X), slab.Outline.Max(p => p.Y)),
                     new Tol(1e-12));
        Assert.Contains(r.Notes, n => n.Contains("bounded by its board outline", StringComparison.Ordinal));
    }

    /// <summary>Every slab of a four-layer board is the same rectangle, whatever copper is next to it: a top trace over a
    /// bottom plane gives all three dielectrics the plane's box, not a shape of their own round the trace.</summary>
    [Fact]
    public void EverySlab_IsTheSameRectangle()
    {
        var tech = ShippedTechnologies.Load("pcb-4layer_FR-4_62mil_1oz");
        var view = LayoutPersistence.Deserialize(Clay(
            """{ "$type": "Rect", "Layer": { "Layer": 1, "Datatype": 0 }, "X1": 0, "Y1": -500000, "X2": 10000000, "Y2": 500000 }""",
            """{ "$type": "Rect", "Layer": { "Layer": 4, "Datatype": 0 }, "X1": 0, "Y1": -8000000, "X2": 10000000, "Y2": 8000000 }"""));
        var r = Em3dLayoutSolids.From(new EmLayoutSource("/nowhere/b.clay", view, tech, view.DbuPerMicron), tech, null, Instance());
        Assert.True(r.Ok, r.Refusal);
        var slabs = r.Solids.Where(s => s.Role == Em3dRole.Dielectric).Select(s => (Em3dExtrudedPolygon)s.Primitive).ToList();
        Assert.Equal(3, slabs.Count);
        Assert.All(slabs, slab => Assert.Equal((0.0, -8 * Mm, 10 * Mm, 8 * Mm),
            (slab.Outline.Min(p => p.X), slab.Outline.Min(p => p.Y), slab.Outline.Max(p => p.X), slab.Outline.Max(p => p.Y)), new Tol(1e-12)));
    }

    /// <summary>A planar setup's 3D preview draws its substrate to the same box — not across the air box — and shows
    /// it; without the display flag the generator's (3D solve's) slab still spans the air box.</summary>
    [Fact]
    public void APlanarPreview_DrawsItsSubstrateToTheDrawnBox_AndShowsIt()
    {
        var tech = Tech2();
        var source = Source(Cpw(), "pcb-2layer_RO4350B_20mil_1oz");
        var setup = new EmSetup
        {
            Name = "cpw", LayoutRef = "cpw/layout/cpw.clay",
            Frequency = new FrequencySpec("1", "10", 4, SweepKind.Linear, "GHz", "GHz"),
            Solver3D = Em3dSolverId.Palace, Problem3D = Em3dProblemType.Driven, Ports3D = [],
        };

        var solve = Em3dGenerator.Generate(setup, source, tech);
        Assert.True(solve.Ok, solve.Refusal);
        Assert.IsType<Em3dBox>(solve.Problem!.Solids.Single(s => s.Role == Em3dRole.Dielectric).Primitive);

        var preview = Em3dGenerator.Generate(setup, source, tech, displaySlabs: true);
        Assert.True(preview.Ok, preview.Refusal);
        var slab = preview.Problem!.Solids.Single(s => s.Role == Em3dRole.Dielectric);
        Assert.True(Poly(slab.Primitive).Contains(5 * Mm, 0.75 * Mm));
        Assert.False(Poly(slab.Primitive).Contains(5 * Mm, 6 * Mm));

        var scene = Scene3DBuilder.Build(preview.Problem, 1, preview.Origins, tech,
                                         options: new Scene3DBuildOptions(HideOutermostDielectric: false));
        Assert.True(scene.Objects.Single(o => o.Name == slab.Name).InitiallyVisible);
    }

    /// <summary>The lowest metal of a placed part stays solid where the skin depth would make the rest sheets: as a sheet at its
    /// underside it left air under the substrate and under whatever stands on it.</summary>
    [Fact]
    public void ThePlacedPartsBackMetal_StaysSolid()
    {
        var view = LayoutPersistence.Deserialize(Clay(
            """{ "$type": "Rect", "Layer": { "Layer": 1, "Datatype": 0 }, "X1": 0, "Y1": -500000, "X2": 10000000, "Y2": 500000 }""",
            """{ "$type": "Rect", "Layer": { "Layer": 2, "Datatype": 0 }, "X1": 0, "Y1": -8000000, "X2": 10000000, "Y2": 8000000 }"""));
        var r = Em3dLayoutSolids.From(new EmLayoutSource("/nowhere/b.clay", view, Tech2(), view.DbuPerMicron), Tech2(), null, new(1e6, 20, Instance: true));
        Assert.True(r.Ok, r.Refusal);
        Assert.Contains("Top", Assert.Single(r.Sheets).Name, StringComparison.Ordinal);
        Assert.Contains("Bottom", Assert.Single(r.Solids, x => x.Role == Em3dRole.Conductor).Name, StringComparison.Ordinal);
    }

    // ── fixtures ─────────────────────────────────────────────────────────────────────────────

    private static Em3dLayoutSolidsOptions Instance() => new(null, 20, Instance: true);

    private static Technology Tech2() => ShippedTechnologies.Load("pcb-2layer_RO4350B_20mil_1oz");

    private static EmLayoutSource Source(string clay, string techName)
    {
        var view = LayoutPersistence.Deserialize(clay);
        var tech = ShippedTechnologies.Load(techName);
        return new EmLayoutSource("/nowhere/cpw.clay", view, tech, view.DbuPerMicron);
    }

    /// <summary>A grounded-coplanar-style top layer (trace, two ground strips, 0.5 mm gaps), bottom plane undrawn.</summary>
    private static string Cpw(bool outline = false) => Clay(
        """{ "$type": "Rect", "Layer": { "Layer": 1, "Datatype": 0 }, "X1": 0, "Y1": -500000, "X2": 10000000, "Y2": 500000 }""",
        """{ "$type": "Rect", "Layer": { "Layer": 1, "Datatype": 0 }, "X1": 0, "Y1": 1000000, "X2": 10000000, "Y2": 3000000 }""",
        """{ "$type": "Rect", "Layer": { "Layer": 1, "Datatype": 0 }, "X1": 0, "Y1": -3000000, "X2": 10000000, "Y2": -1000000 }""",
        """{ "$type": "Label", "Layer": { "Layer": 1, "Datatype": 0 }, "X": 0, "Y": 0, "Text": "1", "Height": 400000, "IsPort": true, "PortDirection": "R0" }""",
        """{ "$type": "Label", "Layer": { "Layer": 1, "Datatype": 0 }, "X": 10000000, "Y": 0, "Text": "2", "Height": 400000, "IsPort": true, "PortDirection": "R180" }""",
        outline ? """{ "$type": "Rect", "Layer": { "Layer": 8, "Datatype": 0 }, "X1": -5000000, "Y1": -10000000, "X2": 15000000, "Y2": 10000000 }""" : null);

    private static string Clay(params string?[] shapes) =>
        """{ "FormatVersion": 1, "DbuPerMicron": 1000, "DisplayUnit": "Um", "SnapDbu": 1000, "Shapes": [ """ +
        string.Join(", ", shapes.Where(s => s is not null)) + """ ], "Instances": [] }""";

    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1)
        => new([new(x0 * Mm, y0 * Mm), new(x1 * Mm, y0 * Mm), new(x1 * Mm, y1 * Mm), new(x0 * Mm, y1 * Mm)]);

    private static PlanarPolygon Poly(Em3dPrimitive p)
    {
        var e = Assert.IsType<Em3dExtrudedPolygon>(p);
        return new PlanarPolygon([.. e.Outline.Select(q => new EmPoint(q.X, q.Y))],
                                 [.. e.Holes.Select(h => (IReadOnlyList<EmPoint>)[.. h.Select(q => new EmPoint(q.X, q.Y))])]);
    }

    private sealed class Tol(double eps) : IEqualityComparer<(double, double, double, double)>
    {
        public bool Equals((double, double, double, double) a, (double, double, double, double) b)
            => Math.Abs(a.Item1 - b.Item1) <= eps && Math.Abs(a.Item2 - b.Item2) <= eps &&
               Math.Abs(a.Item3 - b.Item3) <= eps && Math.Abs(a.Item4 - b.Item4) <= eps;
        public int GetHashCode((double, double, double, double) o) => 0;
    }
}
