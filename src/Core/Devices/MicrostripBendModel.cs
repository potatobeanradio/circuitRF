using System.Numerics;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Elaboration;

namespace CircuitRF.Core.Devices;

/// <summary>
/// MBEND — microstrip right-angle/general-angle bend, 2-port.
///
/// <b>Gap closed (2026-07-29, brief-mtaper-mklopf.md §1A): the L-C-L equivalent circuit is now
/// implemented</b>, replacing the earlier geometry-only (miter-length-as-line-shortening) stand-in.
/// Source: Kirschning, Jansen &amp; Koster 1983, as reproduced in Poole &amp; Darwazeh's <i>Lecture 3 -
/// Practical Transmission Lines</i> eqs (20)-(25) — see <see cref="MicrostripBendLC"/> for the
/// coefficients themselves and their own honesty notes (units verification, the Optimal-miter
/// coefficient gap, the validity-range inference).
///
/// <b>Topology — eq (25)'s own Z-matrix, stamped directly, no Y-matrix inversion needed:</b>
/// <c>Z = [[jωL+1/(jωC), 1/(jωC)], [1/(jωC), jωL+1/(jωC)]]</c> — a symmetric T-network (series L
/// each side, meeting at an internal node shunted to ground by C). Stamped via the SAME
/// branch-current Z-parameter technique <see cref="ZPortModel"/> already uses for an arbitrary
/// Z(ω) N-port (single-ended: each port's own node against ground, no internal MNA node needed —
/// the T-network's centre node is eliminated analytically by the Z-matrix itself).
///
/// <b>Chamfer geometry (R-bnd-1, unchanged from before this gap closed — it was already correct):
/// </b> <see cref="MicrostripDiscontinuities.MiterCutLength"/> already returns the per-outer-edge
/// LEG of the 45°-cut isoceles triangle (= (M/100)·W, where M/100 is Douville &amp; James's own
/// diagonal-referenced fraction and the √2 cancels between the diagonal distance and the per-edge
/// projection — see that class's own doc comment for the full derivation). This model does not use
/// that geometry directly (the electrical model no longer stands in for missing reactance data via
/// a length correction); the PCell (<c>MBendPCell</c>) uses it for the ARTWORK cut, independently.
///
/// <b>R-pc-18 (mitered vs. unmitered are distinct discontinuities) is now satisfied by real,
/// distinct published L/C values</b> (None vs. Fifty/Optimal-with-Fifty's-coefficients), not merely
/// by a geometric length proxy.
/// </summary>
public sealed class MicrostripBendModel : ComponentModel, IReportsWarnings, ILumpedNetwork, ITraceHeated
{
    public override int PortCount => 2;
    public override ModelKind Kind => ModelKind.Linear;

    private readonly double _wMeters, _hMeters, _epsR;
    private readonly MicrostripBendMiter _miter;
    private readonly MicrostripValidityReporter _reporter;
    private bool _warnedApproximated;
    private readonly string _instancePath;

    /// <summary>R-mk-7/8 (brief-mklopf-performance-and-messages.md): routes this instance's
    /// validity-range warnings into ElaboratedNetlist.Warnings via the engine's post-Stamp drain —
    /// see IReportsWarnings' own doc comment. The Optimal-miter approximation notice below is a
    /// separate, pre-existing direct console message, out of this brief's stated scope, and is
    /// untouched.</summary>
    public IReadOnlyList<(string Key, string Message)> DrainWarnings() => _reporter.Drain();

    public MicrostripBendModel(double wMeters, double angleDeg, MicrostripBendMiter miter,
        double hMeters, double tMeters, double epsR, double sigmaSPerM, double tanD, string instancePath,
        double roughnessMeters = 0.0, TraceThermal? thermal = null)
    {
        _wMeters = wMeters;
        _hMeters = hMeters;
        _epsR = epsR;
        _miter = miter;
        _instancePath = instancePath;
        _reporter = new MicrostripValidityReporter(instancePath);
        // The angle, thickness and loss reach only the trace's temperature: no verified dependence of L and C on them is available
        // (see MicrostripBendLC).
        if (thermal is not null)
            Trace = TraceBend.Corner(wMeters, hMeters, tMeters, epsR, sigmaSPerM, tanD, roughnessMeters, angleDeg, ChamferFraction(wMeters, hMeters, miter), thermal);
    }

    /// <summary>The chamfer MBendPCell draws, as MMITER's fraction of the corner's diagonal: its leg is half of MMITER's for the same number.</summary>
    private static double ChamferFraction(double wMeters, double hMeters, MicrostripBendMiter miter) => miter switch
    {
        MicrostripBendMiter.Fifty => 0.25,
        MicrostripBendMiter.Optimal => MicrostripDiscontinuities.MiterCutLength(wMeters, hMeters) / (2 * wMeters),
        _ => 0,
    };

    /// <summary>The bend as heat sees it, along its mean path, when it states its board's thermal conductivity (<c>Kth</c>).</summary>
    public TraceLine? Trace { get; }

    /// <summary>The first inductor's current, which is the current into pin 1.</summary>
    public int CurrentRow { get; private set; } = -1;

    public Complex PinCurrent(double freqHz, Complex v1, Complex v2)
    {
        var (l, cap, _) = MicrostripBendLC.Compute(_wMeters, _hMeters, _epsR, _miter, _reporter);
        double w = 2 * Math.PI * Math.Max(0, freqHz);
        var z = new Complex(LumpedNetwork.ShortOhms, w * l);
        return (v1 - (v1 + v2) / (2 + z * new Complex(0, w * cap))) / z;
    }

    /// <summary>brief TRN-6 R-trn6-10 — the L-C-L tee it stamps: a series L from each port to the centre node, C from the
    /// centre to ground. Its values are MicrostripBendLC's, of W, h and εr alone.</summary>
    public LumpedNetwork? Lumped
    {
        get
        {
            var (l, cap, _) = MicrostripBendLC.Compute(_wMeters, _hMeters, _epsR, _miter, _reporter);
            return new LumpedNetwork(2, 1,
            [
                new LumpedElement('L', 0, 2, l),
                new LumpedElement('L', 2, 1, l),
                new LumpedElement('C', 2, LumpedNetwork.Ground, cap),
            ]);
        }
    }

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        int n1 = c.Nodes[0], n2 = c.Nodes[1];

        if (!_warnedApproximated && MicrostripBendLC.Compute(_wMeters, _hMeters, _epsR, _miter, _reporter).Item3)
        {
            Console.Error.WriteLine(
                $"[circuitRF] MBEND:{_instancePath}: Optimal-miter geometry has no matching published " +
                "electrical coefficients (Douville-James characterised the geometry, not the residual " +
                "reactance, per their own 1978 paper being inaccessible here) — using the 50%-mitered " +
                "(Fifty) coefficients as the nearest available data point. See MicrostripBendLC's own " +
                "doc comment.");
            _warnedApproximated = true;
        }

        CurrentRow = Lumped!.Stamp(mna, [n1, n2], omega);
    }
}
