using System.Numerics;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Engine.HarmonicBalance;

/// <summary>
/// Lazy, cached back-solver for linear-interior node voltages and branch currents.
///
/// After HB convergence, combining the per-sweep-point source RHS (snapshotted during
/// the sweep loop while component state was current) with the converged NL currents
/// allows the full-MNA system to be solved for every linear-interior node voltage and
/// every linear branch current (IProbe, inductors, etc.).
///
/// The source RHS must be snapshotted during the sweep loop — it cannot be rebuilt
/// afterwards because ToneSourceModel._currentPhasors reflects only the last sweep
/// point at that point.
///
/// Cache key: (harmonicK, sweepIdx) → full solution vector x.
/// x[0..NonGroundCount-1] = node voltages; x[NonGroundCount..] = branch currents.
/// </summary>
public sealed class HbLinearBackSolver : ILinearBackSolver
{
    private readonly HbLinearExtractor _extractor;
    private readonly double            _f0;
    private readonly int               _K;
    private readonly Complex[][,]      _iNl;    // [sweepIdx][N, K+1]
    private readonly Complex[][][]     _bSrc;   // [sweepIdx][K+1][mnaSize] — per-sweep source RHS
    private readonly NodeMap           _nodes;
    private readonly double[]?         _omegas;  // signed ω per index (a mixing lattice); null = k·2πf0

    private readonly Dictionary<(int k, int si), Complex[]> _cache = new();

    public HbLinearBackSolver(
        HbLinearExtractor extractor,
        double            f0,
        int               K,
        Complex[][,]      iNl,
        Complex[][][]     bSrc,
        ElaboratedNetlist netlist,
        double[]?         omegas = null)
    {
        _omegas    = omegas;
        _extractor = extractor;
        _f0        = f0;
        _K         = K;
        _iNl       = iNl;
        _bSrc      = bSrc;
        _nodes     = netlist.Nodes;
    }

    // ── ILinearBackSolver ────────────────────────────────────────────────────

    public bool TryGetNodeNumber(string name, out int circNode)
    {
        if (_nodes.TryGetIndex(name, out circNode) && circNode > 0) return true;
        circNode = 0;
        return false;
    }

    public Complex GetNodeVoltage(int circNode, int harmonicK, int sweepIdx)
    {
        if (circNode <= 0) return Complex.Zero;
        var x   = GetSolution(harmonicK, sweepIdx);
        int idx = circNode - 1;
        return idx < x.Length ? x[idx] : Complex.Zero;
    }

    public int SweepCount     => _iNl.Length;
    public int NonGroundCount => _extractor.NonGroundCount;

    // ── Internal accessors for ILinearNetworkPayload ─────────────────────────

    internal HbLinearExtractor Extractor => _extractor;
    internal double             F0       => _f0;
    internal int                K        => _K;

    // Read-only view of the raw iNl and bSrc arrays for the payload.
    internal Complex[][,]    INlRaw  => _iNl;
    internal Complex[][][]   BSrcRaw => _bSrc;

    // ── Internal (also used by LinearBackSolveTests) ─────────────────────────

    /// <summary>
    /// Full solution vector for harmonic k at sweep index si (lazy + cached).
    /// x[0..NonGroundCount-1] = node voltages; x[NonGroundCount..] = branch currents.
    /// </summary>
    public Complex[] GetSolution(int k, int si)
    {
        var key = (k, si);
        if (_cache.TryGetValue(key, out var cached)) return cached;

        double omega = _omegas is { } w ? w[k] : k == 0 ? 0.0 : 2.0 * Math.PI * k * _f0;
        int    N     = _extractor.InterfaceCount;
        var    iNlK  = new Complex[N];

        if (si < _iNl.Length)
            for (int n = 0; n < N; n++)
                iNlK[n] = _iNl[si][n, k];

        // Use the per-sweep bSrc — snapshotted while component state was current.
        var bSrc = (si < _bSrc.Length && k < _bSrc[si].Length)
            ? _bSrc[si][k]
            : Array.Empty<Complex>();

        // A lattice product of negative frequency: the network is real, so solve at −ω on the conjugated injections and
        // conjugate the answer (RunMultiTone's own rule). bSrc is the RHS built at |ω|.
        if (omega < 0)
        {
            for (int n = 0; n < N; n++) iNlK[n] = Complex.Conjugate(iNlK[n]);
            var b = new Complex[bSrc.Length];
            for (int i = 0; i < b.Length; i++) b[i] = Complex.Conjugate(bSrc[i]);
            var xn = _extractor.SolveFullNetwork(-omega, iNlK, b);
            for (int i = 0; i < xn.Length; i++) xn[i] = Complex.Conjugate(xn[i]);
            return _cache[key] = xn;
        }

        var x = _extractor.SolveFullNetwork(omega, iNlK, bSrc);
        _cache[key] = x;
        return x;
    }
}
