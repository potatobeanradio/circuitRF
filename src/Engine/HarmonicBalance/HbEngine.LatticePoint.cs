using System.Numerics;
using CircuitRF.Core.Design;

namespace CircuitRF.Engine.HarmonicBalance;

public sealed partial class HbEngine
{
    /// <summary>
    /// The multi-tone twin of <see cref="RunSinglePoint"/>, for a two-tone loadpull: one Newton solve over the mixing lattice
    /// of <paramref name="p"/>'s tones at the netlist's current state, the caller having set the tuners' roles, band ruler
    /// and drive. Like the single-tone point it has no drive ramp, no tone-context pass and no warnings: the loadpull's
    /// ladder owns continuation.
    ///
    /// <para>Returns <c>V</c> and <c>INl</c> over <c>[N, M]</c> mixing products and a back-solver whose index is the mix
    /// index (<see cref="HbLinearBackSolver"/> with the products' signed ω). The setup mirrors <see cref="RunMultiTone"/>'s;
    /// fold the two together when nothing else is editing that method.</para>
    /// </summary>
    public SinglePointResult RunSinglePointLattice(
        HbAnalysisParams  p,
        Complex[,]?       warmStart        = null,
        AnalysisSettings? settingsOverride = null)
    {
        BiasFreeze.Ensure(_netlist, settingsOverride ?? _settings);
        var settings = SolveSettings(settingsOverride ?? _settings, p);

        double[] f = p.ToneFreqsHz;
        CheckMultiToneCeiling(f.Length, p.MaxMixOrder);
        var apft    = HbApft.Get(f.Length, p.MaxMixOrder, _settings.HbApftOversample);
        var lattice = apft.Lattice;
        int M       = lattice.MixCount;
        var tonesW  = f.Select(x => 2.0 * Math.PI * x).ToArray();
        var omegas  = Enumerable.Range(0, M).Select(m => lattice.OmegaOf(m, tonesW)).ToArray();

        var extractor = GetExtractor(settings);
        int N         = extractor.InterfaceCount;
        int[] ifNodes = extractor.InterfaceNodes;

        // A source drives only the lowest-order product at its frequency (SourceDrivenProducts); ω < 0 is extracted at |ω|
        // and conjugated, as RunMultiTone does.
        var drives = SourceDrivenProducts(M, m => lattice.FrequencyOf(m, f));
        var yNN    = new Complex[M][,];
        var iSrc   = new Complex[M][];
        try
        {
            (yNN[0], iSrc[0]) = extractor.ExtractDC();
        }
        catch (SingularMatrixException ex)
        {
            return new SinglePointResult(new Complex[N, M], new Complex[N, M], false, 0, $"DC extraction singular: {ex.Message}", []);
        }
        for (int m = 1; m < M; m++)
        {
            var (y, s) = extractor.Extract(Math.Abs(omegas[m]));
            if (omegas[m] < 0) (y, s) = (ConjugateMatrix(y), ConjugateVector(s));
            (yNN[m], iSrc[m]) = (y, drives[m] ? s : new Complex[s.Length]);
        }

        var V  = SeedLattice(warmStart, N, M, ifNodes, settings);
        var sr = HbNewtonNd.Solve(V, yNN, iSrc, apft, f, N, _netlist, ifNodes, settings, p.Tol, p.Lambda, p.GuardHarmonic);
        string? failReason = sr.Converged ? null
            : $"Newton non-convergence: ‖F‖={sr.IterTrace.LastOrDefault()?.ResidualNorm:E3} after {sr.Iterations} iters";

        // The back-solver's source RHS, snapshotted now while the drive is current, at |ω| (it conjugates for ω < 0).
        var bSrc = new Complex[M][];
        for (int m = 0; m < M; m++)
        {
            bSrc[m] = extractor.BuildSourceRhs(Math.Abs(omegas[m]));
            if (!drives[m]) Array.Clear(bSrc[m]);
        }
        var back = new HbLinearBackSolver(extractor, f[0], M - 1, [LinearSideInjection(V, yNN, iSrc)], [bSrc], _netlist, omegas);
        return new SinglePointResult(V, sr.INl, sr.Converged, sr.Iterations, failReason, sr.IterTrace, back);
    }
}
