using System.Numerics;
using System.Runtime.InteropServices;
using CircuitRF.Core;
using CircuitRF.Core.Elaboration;

namespace CircuitRF.Engine.Envelope;

/// <summary>
/// The nonlinear devices of one envelope run, evaluated on the RF cycle's time grid: <see cref="HarmonicBalance.HbNewton.EvaluateNonlinear"/>
/// for a run that calls it a million times. It holds every buffer it needs, because an evaluation that allocates stops all of a run's
/// parallel segments for each collection, and it gives the currents and charges without their derivatives
/// (<see cref="Values"/>): most Newton iterations keep the Jacobian they have. The few harmonics are read off the grid by their own sums
/// instead of a transform of all of them.
///
/// <para>The spectra are <see cref="HarmonicBalance.HbFft"/>'s, to round-off.</para>
/// </summary>
internal sealed class EnvelopeDevices
{
    private sealed class Device
    {
        public required ElaboratedComponent Part;
        public required int Ports;
        public required int[] Plus, Minus;                     // interface index of each port's two nets, −1 off the interface
        public readonly GridResult Grid = new();
        public required double[] I, Q, I1, Q1;
        public bool ValuesAlone = true, Gave;                  // false once the model has said it has no such form
    }

    private readonly Device[] _devices;
    private readonly int _n, _k, _kj, _s;
    private readonly double[] _cos, _sin;                      // of every harmonic over the grid, one row each
    private readonly double[] _v, _pv, _lane, _re, _im;

    private EnvelopeDevices(Device[] devices, int n, int k, int samples)
    {
        _devices = devices; _n = n; _k = k; _s = samples;
        _kj = Math.Min(2 * k, samples / 2);
        double[] Rows(Func<double, double> f) =>
            [.. from h in Enumerable.Range(0, _kj + 1) from t in Enumerable.Range(0, samples) select f(2 * Math.PI * (h * t % samples) / samples)];
        _cos = Rows(Math.Cos); _sin = Rows(Math.Sin);
        _v = new double[n * samples];
        _pv = new double[Math.Max(1, devices.Max(d => d.Ports)) * samples];
        _lane = new double[samples];
        _re = new double[_kj + 1]; _im = new double[_kj + 1];
    }

    /// <summary>True when every device has given its currents and charges without a derivative.</summary>
    public bool ValuesAlone => _devices.All(d => d.Gave);

    /// <summary>The highest harmonic <see cref="Jacobian"/> gives.</summary>
    public int JacobianHarmonics => _kj;

    /// <summary>
    /// The devices of <paramref name="nl"/>, or null when one of them needs the general evaluation: a model evaluated in batches in another
    /// process, one with a control current or a weighted term. <paramref name="v0"/> is a point every device can be evaluated at.
    /// </summary>
    public static EnvelopeDevices? For(ElaboratedNetlist nl, int[] ifNodes, int n, int k, int samples, Complex[,] v0)
    {
        if (nl.NonlinearComponents.Count == 0) return null;
        var list = new List<Device>();
        foreach (int at in nl.NonlinearComponents)
        {
            var ec = nl.Components[at];
            if (ec.PrefersBatchEvaluate || !ec.PrefersGridEvaluate) return null;
            int ports = ec.Model.PortCount;
            int Net(int j) => ec.Nodes.Length > j ? Array.IndexOf(ifNodes, ec.Nodes[j]) : -1;
            list.Add(new Device
            {
                Part = ec, Ports = ports, I = new double[ports * samples], Q = new double[ports * samples],
                I1 = new double[ports * samples], Q1 = new double[ports * samples],
                Plus = [.. Enumerable.Range(0, ports).Select(p => Net(2 * p))], Minus = [.. Enumerable.Range(0, ports).Select(p => Net(2 * p + 1))],
            });
        }
        var all = new EnvelopeDevices([.. list], n, k, samples);
        all.Synthesise(v0);
        foreach (var d in all._devices)
        {
            d.Part.EvaluateGrid(all.PortVoltages(d), [], samples, d.Grid);
            if (d.Grid.LiveTerms.Length > 0) return null;
        }
        return all;
    }

    private void Synthesise(Complex[,] V)
    {
        int s = _s;
        for (int a = 0; a < _n; a++)
        {
            var v = _v.AsSpan(a * s, s);
            v.Fill(V[a, 0].Real);
            for (int k = 1; k <= _k; k++) Add(v, V[a, k].Real, _cos.AsSpan(k * s, s), -V[a, k].Imaginary, _sin.AsSpan(k * s, s));
        }
    }

    private ReadOnlySpan<double> PortVoltages(Device d)
    {
        int s = _s;
        for (int p = 0; p < d.Ports; p++)
        {
            var v = _pv.AsSpan(p * s, s);
            if (d.Plus[p] >= 0) _v.AsSpan(d.Plus[p] * s, s).CopyTo(v); else v.Clear();
            if (d.Minus[p] >= 0) Add(v, -1, _v.AsSpan(d.Minus[p] * s, s), 0, v);
        }
        return _pv.AsSpan(0, d.Ports * s);
    }

    /// <summary>The devices' current and charge spectra at <paramref name="V"/>, into <paramref name="iNl"/> and <paramref name="qNl"/>.</summary>
    public void Values(Complex[,] V, Complex[,] iNl, Complex[,] qNl)
    {
        Array.Clear(iNl); Array.Clear(qNl);
        Synthesise(V);
        foreach (var d in _devices)
        {
            var pv = PortVoltages(d);
            double[] i = d.I, q = d.Q;
            if (d.ValuesAlone && d.Part.EvaluateGridValues(pv, _s, i, q)) d.Gave = true;
            else
            {
                d.Part.EvaluateGrid(pv, [], _s, d.Grid);          // names what is not finite, where that is why there were no values
                d.ValuesAlone = d.Gave;
                i = d.Grid.I; q = d.Grid.Q;
            }
            for (int p = 0; p < d.Ports; p++)
            {
                Spread(i.AsSpan(p * _s, _s), iNl, d.Plus[p], d.Minus[p]);
                Spread(q.AsSpan(p * _s, _s), qNl, d.Plus[p], d.Minus[p]);
            }
        }
    }

    private void Spread(ReadOnlySpan<double> x, Complex[,] to, int plus, int minus)
    {
        if ((plus < 0 && minus < 0) || !x.ContainsAnyExcept(0.0)) return;
        Harmonics(x, _k);
        for (int k = 0; k <= _k; k++)
        {
            var c = new Complex(_re[k], _im[k]);
            if (plus >= 0) to[plus, k] += c;
            if (minus >= 0) to[minus, k] -= c;
        }
    }

    /// <summary>
    /// The derivative spectra <c>∂i/∂v + alpha·∂q/∂v</c> into <paramref name="g"/> and <c>∂q/∂v</c> into <paramref name="c"/>, on the
    /// residual's own grid: a trap state captures in a spike a sample or two wide, and a Jacobian read on half the grid missed it, so ten
    /// times as many steps had to be retaken. A device that gives its values alone is differenced, a fraction of the cost of its
    /// derivatives: the residual alone decides what a step converges to.
    /// </summary>
    public void Jacobian(Complex[,] V, double alpha, Complex[,,] g, Complex[,,] c)
    {
        int s = _s;
        Array.Clear(g); Array.Clear(c);
        Synthesise(V);
        foreach (var d in _devices)
        {
            var pv = PortVoltages(d);
            if (d.Gave && Differences(d, alpha, g, c)) continue;
            d.Part.EvaluateGrid(pv, [], s, d.Grid);
            for (int p = 0; p < d.Ports; p++)
                for (int q = 0; q < d.Ports; q++)
                {
                    int at = d.Grid.JacBase(p, q);
                    Corners(d.Grid.Dg.AsSpan(at, s), g, null, 0, d.Plus[p], d.Minus[p], d.Plus[q], d.Minus[q]);
                    Corners(d.Grid.Dc.AsSpan(at, s), c, g, alpha, d.Plus[p], d.Minus[p], d.Plus[q], d.Minus[q]);
                }
        }
    }

    /// <summary>Moved port by port by this, in volts or kelvin: the current's own curvature over it is far below what a held Jacobian drifts by.</summary>
    private const double Nudge = 1e-6;

    private bool Differences(Device d, double alpha, Complex[,,] g, Complex[,,] c)
    {
        int s = _s;
        var pv = _pv.AsSpan(0, d.Ports * s);
        var lane = _lane.AsSpan(0, s);
        if (!d.Part.EvaluateGridValues(pv, s, d.I, d.Q)) return false;
        for (int q = 0; q < d.Ports; q++)
        {
            if (d.Plus[q] < 0 && d.Minus[q] < 0) continue;
            var at = pv.Slice(q * s, s);
            at.CopyTo(lane);
            foreach (ref double x in at) x += Nudge;
            bool gave = d.Part.EvaluateGridValues(pv, s, d.I1, d.Q1);
            lane.CopyTo(at);
            if (!gave) { d.I1.AsSpan().Clear(); d.Q1.AsSpan().Clear(); continue; }   // not finite just beside the point: the column is left out, and the next refresh is elsewhere
            for (int p = 0; p < d.Ports; p++)
            {
                var i = d.I1.AsSpan(p * s, s); var y = d.Q1.AsSpan(p * s, s);
                for (int t = 0; t < s; t++) { i[t] = (i[t] - d.I[p * s + t]) / Nudge; y[t] = (y[t] - d.Q[p * s + t]) / Nudge; }
                Corners(i, g, null, 0, d.Plus[p], d.Minus[p], d.Plus[q], d.Minus[q]);
                Corners(y, c, g, alpha, d.Plus[p], d.Minus[p], d.Plus[q], d.Minus[q]);
            }
        }
        return true;
    }

    private void Corners(ReadOnlySpan<double> x, Complex[,,] to, Complex[,,]? also, double times, int ip, int im, int jp, int jm)
    {
        if (!x.ContainsAnyExcept(0.0)) return;
        Harmonics(x, _kj);
        for (int k = 0; k <= _kj; k++)
        {
            var c = new Complex(_re[k], _im[k]);
            void Put(int i, int j, Complex v)
            {
                if (i < 0 || j < 0) return;
                to[i, j, k] += v;
                if (also is not null) also[i, j, k] += times * v;
            }
            Put(ip, jp, c); Put(ip, jm, -c); Put(im, jp, -c); Put(im, jm, c);
        }
    }

    /// <summary>Harmonics 0..<paramref name="top"/> of <paramref name="x"/> in the amplitude convention: the mean, then twice the mean of x·e^(−jkθ).</summary>
    private void Harmonics(ReadOnlySpan<double> x, int top)
    {
        int s = _s;
        for (int k = 0; k <= top; k++)
        {
            Dot2(x, _cos.AsSpan(k * s, s), _sin.AsSpan(k * s, s), out double c, out double q);
            double w = k == 0 ? 1.0 / s : 2.0 / s;
            _re[k] = w * c;
            _im[k] = k == 0 ? 0 : -w * q;
        }
    }

    private static void Add(Span<double> to, double a, ReadOnlySpan<double> x, double b, ReadOnlySpan<double> y)
    {
        ref double o = ref MemoryMarshal.GetReference(to), p = ref MemoryMarshal.GetReference(x), q = ref MemoryMarshal.GetReference(y);
        int w = Vector<double>.Count, t = 0;
        var va = new Vector<double>(a); var vb = new Vector<double>(b);
        for (; t + w <= to.Length; t += w)
            (Vector.LoadUnsafe(ref o, (nuint)t) + va * Vector.LoadUnsafe(ref p, (nuint)t) + vb * Vector.LoadUnsafe(ref q, (nuint)t)).StoreUnsafe(ref o, (nuint)t);
        for (; t < to.Length; t++) to[t] += a * x[t] + b * y[t];
    }

    private static void Dot2(ReadOnlySpan<double> x, ReadOnlySpan<double> a, ReadOnlySpan<double> b, out double xa, out double xb)
    {
        ref double o = ref MemoryMarshal.GetReference(x), p = ref MemoryMarshal.GetReference(a), q = ref MemoryMarshal.GetReference(b);
        int w = Vector<double>.Count, t = 0;
        Vector<double> a0 = default, a1 = default, b0 = default, b1 = default;
        for (; t + 2 * w <= x.Length; t += 2 * w)
        {
            var x0 = Vector.LoadUnsafe(ref o, (nuint)t); var x1 = Vector.LoadUnsafe(ref o, (nuint)(t + w));
            a0 += x0 * Vector.LoadUnsafe(ref p, (nuint)t); a1 += x1 * Vector.LoadUnsafe(ref p, (nuint)(t + w));
            b0 += x0 * Vector.LoadUnsafe(ref q, (nuint)t); b1 += x1 * Vector.LoadUnsafe(ref q, (nuint)(t + w));
        }
        xa = Vector.Sum(a0 + a1); xb = Vector.Sum(b0 + b1);
        for (; t < x.Length; t++) { xa += x[t] * a[t]; xb += x[t] * b[t]; }
    }
}
