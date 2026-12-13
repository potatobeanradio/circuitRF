// BST-15 — the neutral fixture for the band's low-frequency error on a round stacked turn
// (docs/briefs/brief-bst-15-band-low-frequency.md). A half turn of a regular polygon (or of a spiral polygon) on two metal levels joined by a
// via ring along the turn, fed at each end by a straight stacked feed running -y, an edge port at each feed's far end.
// The polygon's vertices sit at half-facet angles, so both cuts (0° and 180°) fall between vertices and the feeds stay
// axis-aligned. Linked into tools/PcmBandSpike, which measures it.

using CircuitRF.Engine.Mom;

namespace CircuitRF.Engine.Tests.Mom.Support;

public static class RoundStackedTurnFixture
{
    public const int Sides = 24;
    public const double InnerUm = 55, OuterUm = 69, Enclosure = 1, FeedUm = 60, Gold = 4.1e7;

    /// <summary>The vertex at <paramref name="deg"/> (an odd multiple of half a facet) of the polygon of circumradius
    /// <paramref name="r"/> µm, grown by <paramref name="growth"/> µm a radian of turn from 0° (a spiral; 0 is the regular
    /// polygon), on the 1 nm grid.</summary>
    public static (double X, double Y) Vertex(double r, double deg, double growth = 0)
    {
        double th = deg * Math.PI / 180, rho = r + growth * th;
        return (Math.Round(rho * Math.Cos(th), 3), Math.Round(rho * Math.Sin(th), 3));
    }

    /// <summary>Where the facet through the x axis at 0° (<paramref name="atPi"/> false) or 180° crosses it, on the 1 nm grid.</summary>
    public static double Cut(double r, bool atPi, double growth = 0)
    {
        double h = 180.0 / Sides, c = atPi ? 180 : 0;
        var (x0, y0) = Vertex(r, c - h, growth); var (x1, y1) = Vertex(r, c + h, growth);
        return Math.Round(x0 - y0 * (x1 - x0) / (y1 - y0), 3);
    }

    /// <summary>The turn from 0° to 180° between <paramref name="ri"/> and <paramref name="ro"/>, with a feed of
    /// <paramref name="feedUm"/> below each cut (from <paramref name="y0"/>), counter-clockwise, µm.</summary>
    public static List<(double X, double Y)> Outline(double ri, double ro, double feedUm, double y0 = 0, double growth = 0)
    {
        double xo0 = Cut(ro, false, growth), xi0 = Cut(ri, false, growth), xoP = Cut(ro, true, growth), xiP = Cut(ri, true, growth);
        var pts = new List<(double, double)> { (xo0, y0 - feedUm) };
        for (int k = 0; k < Sides / 2; k++) pts.Add(Vertex(ro, (k + 0.5) * 360.0 / Sides, growth));
        pts.Add((xoP, y0 - feedUm));
        pts.Add((xiP, y0 - feedUm));
        for (int k = Sides / 2 - 1; k >= 0; k--) pts.Add(Vertex(ri, (k + 0.5) * 360.0 / Sides, growth));
        pts.Add((xi0, y0 - feedUm));
        return pts;
    }

    private static PlanarPolygon Poly(IEnumerable<(double X, double Y)> um)
        => new(um.Select(p => new EmPoint(p.X * 1e-6, p.Y * 1e-6)).ToList());

    /// <summary>
    /// The fixture. <paramref name="gapUm"/> is the dielectric between the levels (εr 6.8), Metal1 at 100 µm on 100 µm
    /// GaAs. <paramref name="twoLevel"/> false is the same outline on Metal1 alone (no Metal2, no via).
    /// <paramref name="crossLevels"/>: port 1 on Metal2 and port 2 on Metal1, so the whole current crosses between the levels
    /// through the post; otherwise both ports are on Metal1. <paramref name="growth"/> µm a radian makes the turn a spiral,
    /// whose edges are no longer concentric arcs, so the band triangulates each level on its own instead of laying curved rows.
    /// <paramref name="lowerInsetUm"/> narrows Metal1's turn by that much on each side, so the two levels' edges no longer coincide.
    /// <paramref name="feedUm"/> is each feed's length, port to turn.
    /// </summary>
    public static (PlanarProblem Problem, IReadOnlyList<PlanarPort> Ports) Build(double gapUm, bool twoLevel = true,
                                                                               bool crossLevels = true, double growth = 0,
                                                                               double maxFrequencyHz = 20e9, double lowerInsetUm = 0,
                                                                               double feedUm = FeedUm)
    {
        double g = gapUm * 1e-6;
        var stack = new LayerStack(Termination.Pec,
            [new MediumLayer(100e-6, new EmMaterial(12.9, 0.0006)), new MediumLayer(g, new EmMaterial(6.8, 0.001))],
            Termination.Air);
        var metal = Poly(Outline(InnerUm, OuterUm, feedUm, growth: growth));
        var lower = lowerInsetUm == 0 ? metal : Poly(Outline(InnerUm + lowerInsetUm, OuterUm - lowerInsetUm, feedUm, growth: growth));
        var m1 = new PlanarConductorLayer("Metal1", [lower], Gold, 1e-6, 100e-6);
        double x1 = Math.Round((Cut(OuterUm, false, growth) + Cut(InnerUm, false, growth)) / 2, 3);
        double x2 = Math.Round((Cut(OuterUm, true, growth) + Cut(InnerUm, true, growth)) / 2, 3);
        var ports = new List<PlanarPort>
        {
            new(1, new EmPoint(x1 * 1e-6, -feedUm * 1e-6), PlanarPortSide.MinY, 50, twoLevel && crossLevels ? 1 : 0),
            new(2, new EmPoint(x2 * 1e-6, -feedUm * 1e-6), PlanarPortSide.MinY, 50, 0),
        };
        if (!twoLevel)
            return (new PlanarProblem([m1], GroundedSlab.GaAsStarter, maxFrequencyHz, null,
                                      new LayerStack(Termination.Pec, [stack.Layers[0]], Termination.Air)), ports);
        var m2 = new PlanarConductorLayer("Metal2", [metal], Gold, 2e-6, 100e-6 + g);
        var post = new PlanarVia(0, 1, [Poly(Outline(InnerUm + Enclosure, OuterUm - Enclosure, feedUm - Enclosure, growth: growth))], Gold);
        return (new PlanarProblem([m1, m2], GroundedSlab.GaAsStarter, maxFrequencyHz, null, stack, Vias: [post]), ports);
    }

    /// <summary>The product's planar defaults (as <c>RoundStackedTurnBandTests</c>), band or staircase.</summary>
    public static PlanarMeshSettings Settings(bool band) =>
        new()
        {
            BoundaryCells = band ? PlanarBoundaryCells.Band : PlanarBoundaryCells.Staircase, LocalGrid = true, Auto = false,
            EdgeMesh = false, MinCellsAcrossConductor = 2, RooftopMerging = true, StackedRegions = true,
            PostSheet = PlanarPostSheet.Lower, PostVerticalsPerWavelength = PlanarMeshSettings.DefaultPostVerticalsPerWavelength,
            TwoLevelBand = true,
        };

    /// <summary>Uncalibrated (raw) edge ports with a ground return, as the product's planar run with de-embedding off.</summary>
    public static PlanarSolveSettings Raw => new(Fill: PlanarFillSettings.Default with { EdgePortReturn = PlanarEdgePortReturn.Ground },
                                                 Deembed: false);
}
