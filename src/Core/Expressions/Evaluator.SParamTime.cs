using System.Globalization;
using System.Numerics;
using RfCore;
using RfCore.Data;
using RfCore.Numerics;
using RfCore.Signals;

namespace CircuitRF.Core.Expressions;

/// <summary>
/// S-parameter data in time (docs/design/measurements.md §6): <c>impulse</c>, <c>step</c>, <c>tdr</c> and <c>timegate</c>.
/// Each reads complex data along a uniform <c>freq</c> axis and keeps every other axis.
///
/// <para><b>Low-pass</b> (the default) needs a grid that starts at DC or one step above it. The spectrum is extended to
/// negative frequency as its conjugate, so the response is real and a step exists. A missing DC point is extrapolated
/// from the first two: Re x(f) is even in f, so a + b·f² through them gives a = (4·Re x(Δf) − Re x(2Δf))/3, and Im x(0) = 0.
/// <b>Band-pass</b> takes any uniform grid and gives the magnitude of the impulse's envelope only.</para>
///
/// <para><b>The window</b> is Kaiser, β = <see cref="TimeDomainDefaultBeta"/> unless a call gives one; half of it over
/// DC…f_max in low-pass, all of it over the band in band-pass. An impulse is scaled so a constant 1 peaks at 1, and a step
/// ends at the DC value. The response is periodic in T = 1/Δf and is returned over −T/2 … T/2, at least four samples to a
/// resolution step.</para>
///
/// <para><b>The gate</b> is flat from t1 to t2 and falls to zero over a half cosine 4/B wide beyond each end, B the width
/// of the spectrum transformed (2·f_max low-pass, f_max − f_min band-pass), about the main lobe of a β = 6 impulse. The
/// windowed data is transformed, gated, transformed back and divided by the window. The gate's own response smears the
/// result by about 1/(t2 − t1) in frequency, which shows at the band edges.</para>
/// </summary>
public sealed partial class Evaluator
{
    /// <summary>The Kaiser β a time transform uses when the call gives none: sidelobes near −44 dB.</summary>
    public const double TimeDomainDefaultBeta = 6;

    internal static bool IsSParamTimeBuiltin(string name) => name is "impulse" or "step" or "tdr" or "timegate";

    /// <summary>Whether a call to <paramref name="name"/> returns a cube over <see cref="TimeAxisName"/> made from frequency
    /// data, so a time-domain function over it reads a waveform (<see cref="TimeDomainUse"/>).</summary>
    internal static bool MakesTimeAxis(string name) => name is "impulse" or "step" or "tdr";

    private Value EvalSParamTime(CallExpr cl, Scope scope)
    {
        string f = cl.Name;
        switch (f)
        {
            case "impulse":
            {
                TdArity(cl, 1, 3);
                var (cube, dim) = FreqOperand(cl, EvalExpr(cl.Args[0], scope));
                var t = new FreqToTime(cl, cube.Axes[dim].Values, LowPass(cl, scope, 1), Beta(cl, scope, 2));
                var y = Lines(cube, dim, t.Times.Length, x => t.Impulse(x));
                return OverAxis(cube, dim, new Axis(TimeAxisName, t.Times, "s"), y, cube.Unit);
            }
            case "step":
            {
                TdArity(cl, 1, 2);
                var (cube, dim) = FreqOperand(cl, EvalExpr(cl.Args[0], scope));
                var t = new FreqToTime(cl, cube.Axes[dim].Values, true, Beta(cl, scope, 1));
                var y = Lines(cube, dim, t.Times.Length, x => t.Step(x));
                return OverAxis(cube, dim, new Axis(TimeAxisName, t.Times, "s"), y, cube.Unit);
            }
            case "tdr":
                return EvalTdr(cl, scope);
            case "timegate":
            {
                TdArity(cl, 3, 5);
                var (cube, dim) = FreqOperand(cl, EvalExpr(cl.Args[0], scope));
                double t1 = NumberArg(cl, scope, 1, "the gate's start time, in seconds", _ => true);
                double t2 = NumberArg(cl, scope, 2, "the gate's end time, in seconds", _ => true);
                var t = new FreqToTime(cl, cube.Axes[dim].Values, LowPass(cl, scope, 3), Beta(cl, scope, 4));
                double half = 0.5 / t.Df, tol = 1e-9 * half;
                if (!(t2 > t1) || t1 < -half - tol || t2 > half + tol)
                    throw Refuse("measure.time-domain.gate",
                        "{f}(): the gate {t1} s to {t2} s must end after it starts and lie inside the time span, {lo} s to {hi} s (±1/(2Δf)).",
                        ("f", f), ("t1", G(t1)), ("t2", G(t2)), ("lo", G(-half)), ("hi", G(half)));
                var y = Lines(cube, dim, cube.Axes[dim].Length, x => t.Gate(x, t1, t2));
                return new Value(new DataCube([.. cube.Axes], y) { Unit = cube.Unit });
            }
        }
        throw new UnknownFunctionException(f);
    }

    /// <summary>
    /// <c>tdr(S, port[, β[, vf]])</c> — the run's S cube and a port, referred to that port's own reference (its real part;
    /// a complex reference is renormalised to it first) — or <c>tdr(Γ, Z0[, β[, vf]])</c>, a reflection and the real
    /// reference it is on. Z(t) = Z0·(1 + ρ)/(1 − ρ), ρ the low-pass step. With vf the time axis becomes distance,
    /// c·vf·t/2 for the round trip; a vf above 1 is read as ε_eff, vf = 1/√ε_eff (the two agree at 1).
    /// </summary>
    private Value EvalTdr(CallExpr cl, Scope scope)
    {
        TdArity(cl, 1, 4);
        var first = EvalExpr(cl.Args[0], scope);
        bool network = first.Kind == ValueKind.Cube && first.AsCube() is { Rank: >= 3 } c
                       && c.Axes[^2].Name == "i" && c.Axes[^1].Name == "j";
        if (cl.Args.Length == 1)
            throw Refuse("measure.time-domain.reference",
                "tdr(): a reflection alone does not say what it is referred to; pass the S cube and the port, tdr(SP1.S, 1), or the reference, tdr(SP1.S(1, 1), 50).");

        DataCube cube;
        double[] z0;   // one reference per line along freq
        int dim;
        if (network)
        {
            var s = ReadSNetwork(cl, scope);
            int p = PortArg(cl, scope, 1, s.N) - 1;
            var line = new Complex[s.Mats.Length];
            z0 = new double[s.Mats.Length / Math.Max(1, s.FreqCount)];
            for (int slice = 0, o = 0; o < s.Mats.Length; slice++, o += s.FreqCount)
            {
                var zs = s.Z0PerSlice[slice];
                Complex[] zr = [.. zs.Select(z => new Complex(z.Real, 0))];
                bool real = zs.SequenceEqual(zr);
                for (int k = 0; k < s.FreqCount; k++)
                    line[o + k] = (real ? s.Mats[o + k] : RFNetwork.SToS(s.Mats[o + k], zs, zr))[p, p];
                z0[slice] = zr[p].Real;
            }
            cube = new DataCube(s.Leading, line);
            dim = s.Leading.Length - 1;
        }
        else
        {
            (cube, dim) = FreqOperand(cl, first);
            z0 = [NumberArg(cl, scope, 1, "the reference impedance in ohms, a positive number", r => r > 0)];
        }

        var t = new FreqToTime(cl, cube.Axes[dim].Values, true, Beta(cl, scope, 2));
        int at = 0;   // the network form has one line, and one reference, per sweep slice
        var y = Lines(cube, dim, t.Times.Length, x =>
        {
            double r = z0[Math.Min(z0.Length - 1, at++)];
            return [.. t.Step(x).Select(rho => (Complex)(r * (1 + rho.Real) / (1 - rho.Real)))];
        });

        var axis = new Axis(TimeAxisName, t.Times, "s");
        if (cl.Args.Length == 4)
        {
            double v = NumberArg(cl, scope, 3, "the velocity factor (up to 1) or the effective permittivity (above 1), a positive number", x => x > 0);
            double vf = v <= 1 ? v : 1 / Math.Sqrt(v);
            axis = new Axis("distance", [.. t.Times.Select(x => SpeedOfLight * vf * x / 2)], "m");
        }
        return OverAxis(cube, dim, axis, y, "Ohm");
    }

    // ── arguments ─────────────────────────────────────────────────────────────

    /// <summary>Argument 0, <paramref name="v"/>, as complex data along a <c>freq</c> axis, and that axis's position.</summary>
    private static (DataCube Cube, int Dim) FreqOperand(CallExpr cl, Value v)
    {
        int dim = v.Kind == ValueKind.Cube ? v.AsCube().Axes.ToList().FindIndex(a => a.Name == "freq") : -1;
        if (dim < 0 || v.AsCube().DataKind != DataKind.Complex)
            throw Refuse("measure.time-domain.operand",
                "{f}(): the first argument is S-parameter data over frequency, a complex cube with a 'freq' axis such as SP1.S(2, 1); this one is {got}.",
                ("f", cl.Name), ("got", v.Kind != ValueKind.Cube ? v.Kind.ToString()
                                        : $"{v.AsCube().DataKind} over ({AxesOf(v.AsCube())})"));
        return (v.AsCube(), dim);
    }

    /// <summary>Argument <paramref name="index"/> as a number that passes <paramref name="ok"/>.</summary>
    private double NumberArg(CallExpr cl, Scope scope, int index, string what, Func<double, bool> ok)
    {
        var v = EvalExpr(cl.Args[index], scope);
        if (v.Kind != ValueKind.Real || !ok(v.AsReal()))
            throw Refuse("measure.time-domain.argument", "{f}(): argument {n} is {what}.", ("f", cl.Name),
                ("n", (index + 1).ToString(CultureInfo.InvariantCulture)), ("what", what));
        return v.AsReal();
    }

    private bool LowPass(CallExpr cl, Scope scope, int index)
    {
        if (cl.Args.Length <= index) return true;
        var v = EvalExpr(cl.Args[index], scope);
        return (v.Kind == ValueKind.String ? v.AsString().Trim().ToLowerInvariant() : "") switch
        {
            "lowpass" => true,
            "bandpass" => false,
            _ => throw Refuse("measure.time-domain.mode", "{f}(): the mode is \"lowpass\" or \"bandpass\".", ("f", cl.Name)),
        };
    }

    private double Beta(CallExpr cl, Scope scope, int index)
    {
        return cl.Args.Length <= index ? TimeDomainDefaultBeta
             : NumberArg(cl, scope, index, "the Kaiser window's β, a number of 0 or more", b => b >= 0);
    }

    // ── every line along freq ───────────────────────────────────────────────────

    /// <summary>Each line of <paramref name="cube"/> along axis <paramref name="dim"/> through <paramref name="f"/>, which
    /// returns <paramref name="outLen"/> values; laid out as the cube with that axis <paramref name="outLen"/> long.</summary>
    private static Complex[] Lines(DataCube cube, int dim, int outLen, Func<Complex[], Complex[]> f)
    {
        var raw = cube.ComplexValues;
        int len = cube.Axes[dim].Length, inner = 1;
        for (int d = dim + 1; d < cube.Rank; d++) inner *= cube.Axes[d].Length;
        int outer = raw.Length / (len * inner);
        var result = new Complex[outer * outLen * inner];
        var line = new Complex[len];
        for (int o = 0; o < outer; o++)
            for (int i = 0; i < inner; i++)
            {
                for (int s = 0; s < len; s++) line[s] = raw[(o * len + s) * inner + i];
                var y = f(line);
                for (int s = 0; s < outLen; s++) result[(o * outLen + s) * inner + i] = y[s];
            }
        return result;
    }

    /// <summary>A real cube: <paramref name="cube"/>'s axes with axis <paramref name="dim"/> replaced by <paramref name="axis"/>.</summary>
    private static Value OverAxis(DataCube cube, int dim, Axis axis, Complex[] y, string unit)
    {
        Axis[] axes = [.. cube.Axes];
        axes[dim] = axis;
        return new Value(new DataCube(axes, y.Select(z => z.Real).ToArray()) { Unit = unit });
    }

    // ── the transform ───────────────────────────────────────────────────────────

    /// <summary>One call's transform, fixed by the frequency axis and the options: the window, the FFT length, the time
    /// axis. Refuses a grid it cannot transform.</summary>
    private sealed class FreqToTime
    {
        public readonly double Df;
        public readonly double[] Times;
        private readonly bool _lowPass, _dcAdded;
        private readonly int _m, _l;          // spectrum points (low-pass: DC…f_max), FFT length
        private readonly double[] _w;
        private readonly double _wSum, _edge;  // the window's sum over the whole spectrum; the gate's edge width

        public FreqToTime(CallExpr cl, double[] f, bool lowPass, double beta)
        {
            int n = f.Length;
            if (n < 3)
                throw Refuse("measure.time-domain.grid-short",
                    "{f}(): the frequency grid has {n} point(s); a time transform needs at least three, equally spaced.",
                    ("f", cl.Name), ("n", n.ToString(CultureInfo.InvariantCulture)));
            Df = (f[^1] - f[0]) / (n - 1);
            for (int k = 1; k < n; k++)
                if (!(Math.Abs(f[k] - f[k - 1] - Df) <= 1e-6 * Df))
                    throw Refuse("measure.time-domain.grid",
                        "{f}(): the frequency grid is not uniform (the step is {a} Hz at {at} Hz, {b} Hz on average); a time transform needs equally spaced samples, and resampling would itself smooth the data.",
                        ("f", cl.Name), ("a", G(f[k] - f[k - 1])), ("at", G(f[k])), ("b", G(Df)));
            _lowPass = lowPass;
            if (lowPass)
            {
                if (Math.Abs(f[0]) <= 1e-6 * Df) _dcAdded = false;
                else if (Math.Abs(f[0] - Df) <= 1e-6 * Df) _dcAdded = true;
                else throw Refuse("measure.time-domain.harmonic",
                    "{f}(): low-pass needs a grid that starts at DC or one step above it; this one starts at {f0} Hz with a {df} Hz step. impulse() and timegate() take \"bandpass\" on any uniform grid; step() and tdr() need the low-pass grid.",
                    ("f", cl.Name), ("f0", G(f[0])), ("df", G(Df)));
            }
            _m = n + (_dcAdded ? 1 : 0);
            _l = 1;
            while (_l < 8 * _m) _l <<= 1;

            var kw = new KaiserWindow(beta);
            _w = new double[_m];
            double c = lowPass ? 0 : (_m - 1) / 2.0, span = lowPass ? _m : (_m + 1) / 2.0;
            for (int k = 0; k < _m; k++) _w[k] = kw.At((k - c) / span);
            _wSum = lowPass ? 2 * _w.Sum() - _w[0] : _w.Sum();
            _edge = 4 / (lowPass ? 2 * (_m - 1) * Df : (_m - 1) * Df);

            Times = new double[_l];
            for (int j = 0; j < _l; j++) Times[j] = (j - _l / 2) / (_l * Df);
        }

        /// <summary>The windowed response, Σ W·X·e^{j2πkn/L} (no 1/L), in FFT order: sample n at n/(L·Δf), periodic.</summary>
        private Complex[] Forward(Complex[] x)
        {
            var a = new Complex[_l];
            if (_lowPass)
            {
                int o = _dcAdded ? 1 : 0;
                if (_dcAdded) a[0] = (4 * x[0].Real - x[1].Real) / 3;
                for (int k = 0; k < x.Length; k++) a[k + o] = x[k];
                for (int k = 0; k < _m; k++) a[k] *= _w[k];
                a[0] = a[0].Real;
                for (int k = 1; k < _m; k++) a[_l - k] = Complex.Conjugate(a[k]);
            }
            else
                for (int k = 0; k < _m; k++) a[k] = x[k] * _w[k];
            Fft.Transform(a, inverse: true);
            return a;
        }

        /// <summary>FFT order to the time axis's order, −T/2 first.</summary>
        private Complex[] Centred(Complex[] a)
        {
            var y = new Complex[_l];
            for (int j = 0; j < _l; j++) y[j] = a[(j + _l / 2) % _l];
            return y;
        }

        /// <summary>Low-pass: the real impulse. Band-pass: the magnitude of its envelope. A constant 1 peaks at 1.</summary>
        public Complex[] Impulse(Complex[] x)
            => [.. Centred(Forward(x)).Select(h => (Complex)(_lowPass ? h.Real / _wSum : h.Magnitude / _wSum))];

        /// <summary>The low-pass step: the running sum of the impulse from −T/2, ending at the DC value.</summary>
        public Complex[] Step(Complex[] x)
        {
            var h = Centred(Forward(x));
            double sum = 0;
            for (int j = 0; j < _l; j++) { sum += h[j].Real / _l; h[j] = sum; }
            return h;
        }

        /// <summary>The data with only the response between <paramref name="t1"/> and <paramref name="t2"/> kept, on the
        /// input's own frequencies.</summary>
        public Complex[] Gate(Complex[] x, double t1, double t2)
        {
            var a = Forward(x);
            double period = 1 / Df;
            for (int k = 0; k < _l; k++)
            {
                double t = k / (_l * Df);
                if (k >= _l / 2) t -= period;
                double d = t < t1 ? t1 - t : t > t2 ? t - t2 : 0;
                a[k] *= d <= 0 ? 1 : d >= _edge ? 0 : 0.5 * (1 + Math.Cos(Math.PI * d / _edge));
            }
            Fft.Transform(a, inverse: false);
            int o = _lowPass && _dcAdded ? 1 : 0;
            var y = new Complex[x.Length];
            for (int k = 0; k < y.Length; k++) y[k] = a[k + o] / (_l * _w[k + o]);
            return y;
        }
    }
}
