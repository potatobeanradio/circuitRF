using System.Numerics;
using CircuitRF.Core.Devices.Planar;

namespace CircuitRF.Engine.Mom.LineSolver;

/// <summary>One metal of a finish. Not magnetic, as electroless nickel with more than about 5 % phosphorus is.</summary>
public sealed record FinishLayer(double ThicknessM, double SigmaSm);

/// <summary>
/// The metals plated over a conductor's top and its sides, which its outline includes; its foot is on the board and has none. At RF the
/// current is in them first, so a poor conductor a skin depth thick is most of the loss.
/// </summary>
/// <param name="Layers">From the conductor's own metal outwards.</param>
/// <param name="Core">The outline of the conductor's own metal.</param>
public sealed record SurfaceFinish(IReadOnlyList<FinishLayer> Layers, IReadOnlyList<EmPoint> Core)
{
    /// <summary>The impedance seen at the finish's surface, Ω per square, with <paramref name="metal"/> the one at the conductor's own.</summary>
    public Complex Over(Complex metal, double omegaRadS)
    {
        var z = metal;
        foreach (var layer in Layers.Where(l => l.ThicknessM > 0))
        {
            double skin = PlanarSurfaceImpedance.SkinDepthM(layer.SigmaSm, omegaRadS);
            var own = new Complex(1, 1) / (layer.SigmaSm * skin);
            var tanh = Complex.Tanh(new Complex(1, 1) * (layer.ThicknessM / skin));
            z = own * (z + own * tanh) / (own + z * tanh);
        }
        return z;
    }

    /// <summary>The conductivity of one metal in the whole <paramref name="outline"/> with the same resistance at DC.</summary>
    internal double MeanSigma(double sigmaSm, IReadOnlyList<EmPoint> outline)
    {
        double all = Polygon2D.Area(Polygon2D.AsCcw(outline)), core = Math.Min(Polygon2D.Area(Polygon2D.AsCcw(Core)), all), t = Layers.Sum(l => l.ThicknessM);
        return !(all > 0 && t > 0) ? sigmaSm : (sigmaSm * core + (all - core) * Layers.Sum(l => l.SigmaSm * l.ThicknessM) / t) / all;
    }
}
