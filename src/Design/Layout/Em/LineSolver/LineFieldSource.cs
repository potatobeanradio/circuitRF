using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Planar;
using CircuitRF.Engine.Mom.LineSolver;

namespace CircuitRF.Design.Layout.Em.LineSolver;

/// <summary>
/// Fills <see cref="LineFields.Source"/>: a placed line with <c>FieldSolve=yes</c> is solved by the cross-section Tools ▸ Line
/// Calculator draws and solves, so the two cannot disagree. A geometry is solved once, over a band wide enough for any run
/// (the dielectric's dispersion is smooth in log f, so the wide band costs no accuracy); a frequency after that is a fraction
/// of a millisecond.
/// </summary>
internal static class LineFieldSource
{
    private const int GeometriesKept = 256, FrequenciesKept = 20000;
    private static readonly double[] Band = [1e6, CausalLoss.DielectricReferenceHz, 2e11];
    private static readonly ConcurrentDictionary<LineFieldGeometry, Lazy<ILineFields>> Solved = new();

    /// <summary>How many cross-sections have been solved: what a test counts to see that a run reuses one.</summary>
    internal static int Solves => _solves;
    private static int _solves;

    // A module initializer, as ArrayRadiationSource's: every path that elaborates passes through this assembly first.
    [ModuleInitializer]
    [SuppressMessage("Usage", "CA2255:The 'ModuleInitializer' attribute should not be used in libraries",
                     Justification = "Fills a seam src/Core declares; see the comment above.")]
    internal static void Install() => LineFields.Source = Solve;

    private static ILineFields Solve(LineFieldGeometry g)
    {
        if (Solved.Count >= GeometriesKept) Solved.Clear();
        return Solved.GetOrAdd(g, static key => new(() => new Fields(key))).Value;
    }

    /// <summary>The cross-section of <paramref name="g"/>. εr and tan δ hold at the frequency the formula models state them at.</summary>
    internal static LineCrossSection Section(LineFieldGeometry g)
    {
        var details = LineBoardDetails.Bare with { Etch = g.Etch, Roughness = g.RoughnessMeters };
        if (g.MaskH > 0) details = details with { Cover = LineCover.SolderMask, CoverH = g.MaskH, CoverEr = g.MaskEr, CoverTanD = g.MaskTanD };
        else if (g.CoverH > 0) details = details with { Cover = LineCover.Dielectric, CoverH = g.CoverH, CoverEr = g.CoverEr, CoverTanD = g.CoverTanD };
        if (g.Cutout > 0) details = details with { Cutout = g.Cutout, LowerH = g.CutoutH, LowerEr = g.CutoutEr, LowerTanD = g.CutoutTanD, LowerPlane = g.CutoutPlane };
        // Between two planes there is no surface to coat
        if (g.Above is not null) details = details with { Cover = LineCover.Air };
        return LineCrossSection.Planar(new(g.H, g.T, g.EpsR, g.TanD, g.SigmaSPerM, CausalLoss.DielectricReferenceHz), details,
            g.W, g.S, g.G, g.Plane, g.Above, ("H", "H1"));
    }

    private sealed class Fields : ILineFields
    {
        private readonly CrossSectionFields _fields;
        private readonly ConcurrentDictionary<double, (LineFieldMode, LineFieldMode)> _at = new();

        public Fields(LineFieldGeometry g)
        {
            Interlocked.Increment(ref _solves);
            _fields = CrossSectionBemSolver.Prepare(Section(g).Problem, Band);
        }

        public (LineFieldMode Even, LineFieldMode Odd) At(double freqHz)
        {
            if (_at.Count >= FrequenciesKept) _at.Clear();
            return _at.GetOrAdd(freqHz, f =>
            {
                var (even, odd) = CrossSectionBemSolver.ModesAt(_fields, f);
                return (Of(even), Of(odd));
            });
        }

        private static LineFieldMode Of(LineMode m) => new(m.Z0, m.Zc, m.GammaPerM, m.ConductorNpPerM, m.Eeff);
    }
}
