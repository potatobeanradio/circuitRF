using System.Collections.Concurrent;

namespace CircuitRF.Core.Devices.Coupled;

/// <summary>
/// Two like strips side by side on one layer, in metres: a stripline pair, with a plane <see cref="Above"/> the strips and
/// one dielectric between the planes, or a pair on the surface of a board. Either may have ground copper a gap
/// <see cref="G"/> beyond each outer edge.
/// </summary>
/// <param name="H">The lower plane to the strips' underside.</param>
/// <param name="Above">The strips' top to the upper plane; null for none.</param>
/// <param name="G">Each outer edge to the ground copper beside it; null for none.</param>
/// <param name="Plane">There is a lower plane. Without one <paramref name="H"/> is the board, with air under it.</param>
public sealed record SideCoupledGeometry(double W, double S, double T, double H, double EpsR, double? Above, double? G, bool Plane = true)
{
    /// <summary>The ground copper drawn on each side: four times more moves neither impedance by 0.1 %. With no plane it is all the
    /// ground there is, and wider.</summary>
    private double GroundWidth => Plane ? H + W + S + (G ?? 0.0) : 4.0 * (Span + H);

    /// <summary>The air under a board with no plane, down to the floor the solver always has.</summary>
    private double Air => Plane ? 0.0 : 4.0 * (Span + H);

    public double Span => 2.0 * W + S + 2.0 * (G ?? 0.0);
    public double Height => H + T + (Above ?? 0.0);

    /// <summary>The two strips first, then any side grounds.</summary>
    public LayeredCrossSection ToCrossSection()
    {
        double inner = S / 2, outer = inner + W, foot = Air + H, top = foot + T;
        List<StripRect> strips = [new(-outer, -inner, foot, top), new(inner, outer, foot, top)];
        if (G is { } g)
        {
            strips.Add(new(-outer - g - GroundWidth, -outer - g, foot, top));
            strips.Add(new(outer + g, outer + g + GroundWidth, foot, top));
        }
        double? roof = Above is { } a ? top + a : null;
        return new([new DielectricLayer(Air, roof ?? foot, EpsR)], roof, strips);
    }
}

/// <summary>
/// The even and odd modes of a <see cref="SideCoupledGeometry"/> from <see cref="QuasiStaticSolver2D"/>, as
/// <see cref="BroadsideCoupledPair"/> forms them: the pair is symmetric, so they are exact. Side grounds are held at 0 V,
/// and their share of the conductor loss is in the loss factors. Solved once per geometry and cached process-wide.
/// </summary>
public static class SideCoupledPair
{
    private static readonly ConcurrentDictionary<SideCoupledGeometry, BroadsideModes> Cache = new();
    private const int CacheLimit = 512;

    public static BroadsideModes Solve(SideCoupledGeometry g)
    {
        if (Cache.TryGetValue(g, out var hit)) return hit;
        var section = g.ToCrossSection();
        BroadsideModes modes;
        if (g.Above is not null)
        {
            // One dielectric between the planes: the vacuum field is the same one, with C₀ = C/εr
            var air = QuasiStaticSolver2D.Solve(section, airOnly: true);
            var c = (double[,])air.C.Clone();
            for (int i = 0; i < 2; i++) for (int j = 0; j < 2; j++) c[i, j] *= g.EpsR;
            modes = BroadsideCoupledPair.ModesOf(c, air.C, air.SurfaceChargeSquare, g.EpsR);
        }
        else
        {
            var air = Task.Run(() => QuasiStaticSolver2D.Solve(section, airOnly: true));
            var filled = QuasiStaticSolver2D.Solve(section);
            modes = BroadsideCoupledPair.ModesOf(filled.C, air.Result.C, air.Result.SurfaceChargeSquare, null);
        }
        if (Cache.Count >= CacheLimit) Cache.Clear();
        Cache[g] = modes;
        return modes;
    }
}
