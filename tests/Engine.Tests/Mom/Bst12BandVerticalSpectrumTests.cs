// BST-12 Part B — the far-field transform of a post's vertical basis standing on a band element
// (RooftopSpectrum.OfVertical on a polygon foot). Each against a reference that is not itself: a rectangle foot against the
// grid via's closed form to 1e-12, and a triangle against a forced-high product quadrature.

using System.Numerics;
using CircuitRF.Engine.Mom;
using Xunit;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class Bst12BandVerticalSpectrumTests
{
    private static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);

    /// <summary>A two-level mesh of one foot: the cell on each level and the vertical between them.</summary>
    private static (PlanarMesh Mesh, PlanarBasis Vertical) Foot(PlanarCell lower, PlanarCell upper)
    {
        var v = new PlanarBasis(0, 0, 1, PlanarBasisDirection.Z);
        return (new PlanarMesh([lower, upper with { LayerIndex = 1 }], [v], ["Metal1", "Metal2"], [-1e-3, 1e-3], [-1e-3, 1e-3]), v);
    }

    private static PlanarCell BandCell(PlanarElementKind kind, params EmPoint[] ring) =>
        new(0, -1, -1, ring.Min(p => p.X), ring.Min(p => p.Y), ring.Max(p => p.X), ring.Max(p => p.Y))
        {
            Shape = new PlanarElementShape(kind, ring),
        };

    private static readonly (double Kx, double Ky)[] Directions =
        [(0, 0), (1.3e3, 0), (0, -2.2e3), (4.1e3, 2.7e3), (-6.3e4, 3.9e4), (2.1e5, -1.7e5)];

    [Fact]
    public void ARectangleFoot_TransformsAsTheGridViasFootCell()
    {
        var grid = new PlanarCell(0, 0, 0, 12e-6, -3e-6, 19.5e-6, 4.25e-6);
        var band = BandCell(PlanarElementKind.RotatedRectangle, P(12, -3), P(19.5, -3), P(19.5, 4.25), P(12, 4.25));
        var (gm, gv) = Foot(grid, grid);
        var (bm, bv) = Foot(band, band);
        foreach (var (kx, ky) in Directions)
        {
            Complex want = RooftopSpectrum.OfVertical(gm, gv, kx, ky), got = RooftopSpectrum.OfVertical(bm, bv, kx, ky);
            Assert.True((got - want).Magnitude <= 1e-12 * Math.Max(1, want.Magnitude), $"k = ({kx}, {ky}): {got} against {want}");
        }
    }

    [Fact]
    public void ATriangleFoot_MatchesAForcedHighQuadrature()
    {
        EmPoint a = P(3, -1), b = P(17.5, 2), c = P(6, 11.25);
        var band = BandCell(PlanarElementKind.Triangle, a, b, c);
        var (m, v) = Foot(band, band);
        double area = 0.5 * Math.Abs((b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y));
        var (gx, gw) = GaussLegendre(24);
        foreach (var (kx, ky) in Directions)
        {
            // the Duffy map of the unit square onto the triangle, 24 × 24 points: (1/A) ∫ e^{jk·r} dS
            Complex sum = 0;
            for (int i = 0; i < gx.Length; i++)
                for (int j = 0; j < gx.Length; j++)
                {
                    double u = 0.5 * (gx[i] + 1), t = 0.5 * (gx[j] + 1), w = 0.25 * gw[i] * gw[j] * u;
                    double x = a.X + u * (b.X - a.X) + u * t * (c.X - b.X), y = a.Y + u * (b.Y - a.Y) + u * t * (c.Y - b.Y);
                    sum += w * Complex.FromPolarCoordinates(1, kx * x + ky * y);
                }
            Complex want = sum * 2 * area / area;   // the map's Jacobian is 2A·u
            Complex got = RooftopSpectrum.OfVertical(m, v, kx, ky);
            Assert.True((got - want).Magnitude <= 1e-12 * Math.Max(1, want.Magnitude), $"k = ({kx}, {ky}): {got} against {want}");
        }
    }

    private static (double[] X, double[] W) GaussLegendre(int n)
    {
        var x = new double[n]; var w = new double[n];
        for (int i = 0; i < n; i++)
        {
            double z = Math.Cos(Math.PI * (i + 0.75) / (n + 0.5)), pp = 0;
            for (int it = 0; it < 100; it++)
            {
                double p1 = 1, p2 = 0;
                for (int k = 1; k <= n; k++) { double p3 = p2; p2 = p1; p1 = ((2 * k - 1) * z * p2 - (k - 1) * p3) / k; }
                pp = n * (z * p1 - p2) / (z * z - 1);
                double dz = p1 / pp; z -= dz;
                if (Math.Abs(dz) < 1e-16) break;
            }
            x[i] = z; w[i] = 2 / ((1 - z * z) * pp * pp);
        }
        return (x, w);
    }
}
