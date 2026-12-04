using System.Numerics;
using CircuitRF.Engine.Mom;
using Xunit;

namespace CircuitRF.Engine.Tests.Mom;

/// <summary>
/// A direct kernel table's samples are independent Sommerfeld integrals, so they run on the fill's own row loop when the
/// caller passes its settings. Every sample is written to its own slot, so the table must be the same bit for bit as the
/// one built in order.
/// </summary>
public class ParallelDirectTableTests
{
    private static bool Same(Complex a, Complex b) =>
        BitConverter.DoubleToInt64Bits(a.Real) == BitConverter.DoubleToInt64Bits(b.Real) &&
        BitConverter.DoubleToInt64Bits(a.Imaginary) == BitConverter.DoubleToInt64Bits(b.Imaginary);

    /// <summary>The builder with a parallel loop is the builder without one, bit for bit, on and between the samples.</summary>
    [Fact]
    public void BuildFrom_WithAParallelLoop_IsTheTableBuiltInOrder()
    {
        Func<double, Complex> f = rho => Complex.Exp(new Complex(-3e3 * rho, 7e3 * rho)) / (1 + 1e4 * rho);
        var st = PlanarFillSettings.Default with { MaxDegreeOfParallelism = 4 };
        var inOrder  = RadialRemainderTable.BuildFrom(f, 1e-3, 1e-3 / 200, 1 << 22);
        var parallel = RadialRemainderTable.BuildFrom(f, 1e-3, 1e-3 / 200, 1 << 22,
                                                      (n, body) => PlanarFill.ForRowsOf(st, n, body));
        for (int i = 1; i < 2000; i++)
        {
            double rho = i * 1e-3 / 2000;
            Assert.True(Same(inOrder.Evaluate(rho), parallel.Evaluate(rho)), $"ρ = {rho:G6}");
        }
    }

    /// <summary>A real direct ẑẑ table — inside a GaAs substrate, the shape a backside via's span pair takes — is the same
    /// bit for bit with the fill's settings (cap 4) as without them. Two kernel sets, so neither reads the other's cache.</summary>
    [Fact]
    public void DirectVerticalTable_WithTheFillsSettings_IsTheTableBuiltInOrder()
    {
        const double f = 30e9, rhoMax = 1.5e-3;
        const int samples = 12;
        var stack = new LayerStack(Termination.Pec,
            [new MediumLayer(100e-6, new EmMaterial(12.9, 0.002)), new MediumLayer(6e-6, EmMaterial.Air)], Termination.Air);
        PlanarKernelTerms Table(PlanarFillSettings? st) =>
            new PlanarKernelSet(new LayeredSpectralGreens(stack, f))
                .GetDirectMinusStaticAsymptotes(GreensKernel.VerticalVectorPotential, 30e-6, 70e-6, rhoMax, samples, st);

        var inOrder  = Table(null);
        var parallel = Table(PlanarFillSettings.Default with { MaxDegreeOfParallelism = 4 });
        for (int i = 1; i <= 64; i++)
        {
            double rho = i * rhoMax / 64;
            Assert.True(Same(inOrder.Remainder(rho), parallel.Remainder(rho)), $"ρ = {rho:G6}");
        }
    }
}
