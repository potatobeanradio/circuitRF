using System.Numerics;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using NumFlat;
using Xunit;

namespace CircuitRF.Engine.Tests.Mom;

/// <summary>
/// The two per-point costs a many-port planar run pays after its factor, made cheaper without changing a bit: the
/// multi-port substitution runs its right-hand sides in groups over the factor's own cap, and the far field reads each
/// grid rooftop's spectrum from per-direction factors evaluated once per distinct mesh value.
/// </summary>
public class ManyPortSpeedTests
{
    private static bool Same(Complex a, Complex b) =>
        BitConverter.DoubleToInt64Bits(a.Real) == BitConverter.DoubleToInt64Bits(b.Real) &&
        BitConverter.DoubleToInt64Bits(a.Imaginary) == BitConverter.DoubleToInt64Bits(b.Imaginary);

    private static Mat<Complex> Synthetic(int n, int seed)
    {
        var rng = new Random(seed);
        var a = new Mat<Complex>(n, n);
        for (int i = 0; i < n; i++)
            for (int j = i; j < n; j++)
            {
                double scale = 1.0 / (1.0 + Math.Abs(i - j));
                var v = new Complex(scale * (2 * rng.NextDouble() - 1), scale * (2 * rng.NextDouble() - 1));
                if (i == j) v += new Complex(n * 0.05 + 2.0, 1.0);
                a[i, j] = v;
                a[j, i] = v;
            }
        return a;
    }

    /// <summary>One group (no parallelism), cap 1, cap 3 and cap 4 give the same solutions bit for bit, on a port count
    /// that does not divide evenly into the groups, with a zero right-hand side among them (the forward sweep's skip).</summary>
    [Fact]
    public void MultiPortSubstitution_IsTheSameForAnyCap_BitForBit()
    {
        const int n = 203, p = 7;
        var a = Synthetic(n, 11);
        var rng = new Random(5);
        var rhs = new List<Vec<Complex>>();
        for (int r = 0; r < p; r++)
        {
            var b = new Vec<Complex>(n);
            if (r != 3)
                for (int i = 0; i < n; i++) b[i] = new Complex(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5);
            rhs.Add(b);
        }

        Vec<Complex>[] SolveWith(PlanarFillSettings st) => SymmetricFactorization.Factor(a, st).Solve(rhs);
        var reference = SolveWith(PlanarFillSettings.Default with { Parallel = false });
        foreach (var st in new[]
                 {
                     PlanarFillSettings.Default with { MaxDegreeOfParallelism = 1 },
                     PlanarFillSettings.Default with { MaxDegreeOfParallelism = 3 },
                     PlanarFillSettings.Default with { MaxDegreeOfParallelism = 4 },
                 })
        {
            var x = SolveWith(st);
            for (int r = 0; r < p; r++)
                for (int i = 0; i < n; i++)
                    Assert.True(Same(reference[r][i], x[r][i]), $"cap {st.MaxDegreeOfParallelism}, port {r}, entry {i}");
        }
    }

    /// <summary>The far field's plan returns <see cref="RooftopSpectrum.Of"/>'s value bit for bit for every grid rooftop it
    /// plans, over directions across the hemisphere at a frequency where every cell takes the series and one where
    /// cells take the closed form.</summary>
    [Fact]
    public void GridPlan_IsRooftopSpectrumOf_BitForBit()
    {
        var problem = PlanarLineFixtures.Fr4Line(10e-3, 5e9);
        var mesh = SurfaceMesher.Mesh(problem, PlanarLineFixtures.Coarse).Mesh;
        var plan = new RooftopSpectrum.GridPlan(mesh);
        var fac = new RooftopSpectrum.GridPlan.Factors(plan);
        int planned = Enumerable.Range(0, mesh.Bases.Count).Count(plan.Planned);
        Assert.True(planned > 0, "the line's grid rooftops are planned");

        foreach (double fHz in new[] { 1e9, 400e9 })
        {
            double k0 = 2 * Math.PI * fHz / 299_792_458.0;
            for (double th = 0; th <= 90; th += 7.5)
                for (double ph = 0; ph < 360; ph += 22.5)
                {
                    double kRho = k0 * Math.Sin(th * Math.PI / 180);
                    double kx = kRho * Math.Cos(ph * Math.PI / 180), ky = kRho * Math.Sin(ph * Math.PI / 180);
                    plan.At(fac, kx, ky);
                    for (int b = 0; b < mesh.Bases.Count; b++)
                        if (plan.Planned(b))
                            Assert.True(Same(RooftopSpectrum.Of(mesh, mesh.Bases[b], kx, ky), plan.Spectrum(fac, b)),
                                        $"{fHz:G3} Hz, θ {th}, φ {ph}, basis {b}");
                }
        }
    }
}
