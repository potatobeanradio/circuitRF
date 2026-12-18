// ================================================================
//  DpdNeural.cs  —  neural-network DPD (time-delay networks), native, deterministic
//
//  Inputs at lags m = 0..M-1 of the complex input x:
//    RVTDNN : I(n-m), Q(n-m)                                         (2M inputs)
//    ARVTDNN: I, Q, |x|, |x|², |x|³ at every lag                       (5M inputs)
//             [Wang, Aziz, Helaoui & Ghannouchi, IEEE TNNLS 30(1), 242-254, 2019, doi:10.1109/TNNLS.2018.2838039]
//    R2TDNN : ARVTDNN inputs plus an identity shortcut, y = x(n) + net(·): the network learns only the nonlinear part
//             [Wu, Gustavsson, Graell i Amat & Wymeersch, IEEE GLOBECOM 2020, doi:10.1109/GLOBECOM42002.2020.9322327].
//  Fully connected hidden layers (tanh), linear output (I, Q). Inputs and outputs are scaled by the rms of the
//  training input / target. Training: mean squared error, Adam (β1 0.9, β2 0.999, ε 1e-8), mini-batches in a seeded
//  shuffle, cosine learning-rate decay to 1 %, the batch gradient summed over fixed slices in a fixed order (bit-identical for the same seed). The network
//  is used as the post-inverse in ILA (z = y/G → u, then copied in front) or fitted to the ILC input (x → u_opt).
// ================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace RfCore.Dpd
{
    public enum DpdNnKind { Rvtdnn, Arvtdnn, R2tdnn }

    public sealed record DpdNnSpec
    {
        public DpdNnKind Kind { get; init; } = DpdNnKind.Arvtdnn;
        public int Taps { get; init; } = 4;
        public int[] Hidden { get; init; } = [20, 20];
        public int Epochs { get; init; } = 60;
        public double LearningRate { get; init; } = 2e-3;
        public int Batch { get; init; } = 256;
        public int Seed { get; init; } = 1;
        public string Citation => Kind switch
        {
            DpdNnKind.Rvtdnn => "real-valued time-delay neural network",
            DpdNnKind.Arvtdnn => "Wang, Aziz, Helaoui & Ghannouchi, IEEE TNNLS 2019",
            _ => "Wu, Gustavsson, Graell i Amat & Wymeersch, IEEE GLOBECOM 2020",
        };
    }

    public sealed class DpdNeuralNet
    {
        public DpdNnSpec Spec { get; }
        private readonly int[] _sizes;
        private readonly double[][] _w, _b;            // layer l: w[l][o*in + i], b[l][o]
        private double _inScale = 1, _outScale = 1;
        public double LastTrainMseDb { get; private set; } = double.NaN;

        public DpdNeuralNet(DpdNnSpec spec)
        {
            Spec = spec;
            int nin = spec.Kind == DpdNnKind.Rvtdnn ? 2 * spec.Taps : 5 * spec.Taps;
            _sizes = [nin, .. spec.Hidden, 2];
            var rng = new Random(spec.Seed);
            _w = new double[_sizes.Length - 1][]; _b = new double[_sizes.Length - 1][];
            for (int l = 0; l < _w.Length; l++)
            {
                int fi = _sizes[l], fo = _sizes[l + 1];
                double lim = Math.Sqrt(6.0 / (fi + fo));
                _w[l] = new double[fi * fo];
                for (int k = 0; k < _w[l].Length; k++) _w[l][k] = (2 * rng.NextDouble() - 1) * lim;
                _b[l] = new double[fo];
            }
            if (spec.Kind == DpdNnKind.R2tdnn) Array.Clear(_w[^1]);                  // starts as the identity map
        }

        public int ParameterCount => _w.Sum(w => w.Length) + _b.Sum(b => b.Length);
        /// <summary>Multiplies and adds per sample (forward pass): 2 per weight, plus the input features and tanh (counted as 10).</summary>
        public int FlopsPerSample => 2 * _w.Sum(w => w.Length) + 10 * _sizes.Skip(1).Take(_sizes.Length - 2).Sum() + 4 * Spec.Taps;

        public DpdNeuralNet Clone()
        {
            var c = new DpdNeuralNet(Spec) { _inScale = _inScale, _outScale = _outScale };
            for (int l = 0; l < _w.Length; l++) { _w[l].CopyTo(c._w[l], 0); _b[l].CopyTo(c._b[l], 0); }
            return c;
        }

        private void Features(Complex[] x, int n, double[] f)
        {
            int len = x.Length, k = 0;
            for (int m = 0; m < Spec.Taps; m++)
            {
                var v = x[((n - m) % len + len) % len] / _inScale;
                f[k++] = v.Real; f[k++] = v.Imaginary;
                if (Spec.Kind != DpdNnKind.Rvtdnn) { double a = v.Magnitude; f[k++] = a; f[k++] = a * a; f[k++] = a * a * a; }
            }
        }

        private Complex Forward(double[] f, double[][] act)
        {
            act[0] = f;
            for (int l = 0; l < _w.Length; l++)
            {
                int fi = _sizes[l], fo = _sizes[l + 1];
                var o = act[l + 1] ??= new double[fo];
                var a = act[l]; var w = _w[l];
                for (int j = 0; j < fo; j++)
                {
                    double s = _b[l][j];
                    int off = j * fi;
                    for (int i = 0; i < fi; i++) s += w[off + i] * a[i];
                    o[j] = l < _w.Length - 1 ? Math.Tanh(s) : s;
                }
            }
            return new Complex(act[^1][0], act[^1][1]);
        }

        /// <summary>The network's output over the whole (periodic) record.</summary>
        public Complex[] Apply(Complex[] x)
        {
            var y = new Complex[x.Length];
            Parallel.For(0, (x.Length + 4095) / 4096, blk =>
            {
                var f = new double[_sizes[0]]; var act = new double[_sizes.Length][];
                for (int n = blk * 4096; n < Math.Min(x.Length, blk * 4096 + 4096); n++)
                {
                    Features(x, n, f);
                    var o = Forward(f, act) * _outScale;
                    y[n] = Spec.Kind == DpdNnKind.R2tdnn ? x[n] + o : o;
                }
            });
            return y;
        }

        /// <summary>Trains on rows [start, start+count) of the periodic records: x → d. Warm-starts from the current weights.</summary>
        public double Train(Complex[] x, Complex[] d, int start, int count, bool rescale = true)
        {
            if (rescale)
            {
                _inScale = Math.Sqrt(DpdMetrics.MeanPower(x));
                var t = Spec.Kind == DpdNnKind.R2tdnn ? x.Zip(d, (a, b) => b - a).ToArray() : d;
                _outScale = Math.Sqrt(Math.Max(DpdMetrics.MeanPower(t), 1e-30));
            }
            int L = _w.Length;
            var mw = _w.Select(w => new double[w.Length]).ToArray(); var vw = _w.Select(w => new double[w.Length]).ToArray();
            var mb = _b.Select(b => new double[b.Length]).ToArray(); var vb = _b.Select(b => new double[b.Length]).ToArray();
            var rng = new Random(Spec.Seed * 31 + 7);
            var idx = Enumerable.Range(start, count).ToArray();
            const int slices = 8;
            int step = 0; double mse = 0;
            for (int ep = 0; ep < Spec.Epochs; ep++)
            {
                for (int i = idx.Length - 1; i > 0; i--) { int j = rng.Next(i + 1); (idx[i], idx[j]) = (idx[j], idx[i]); }
                double epErr = 0;
                for (int b0 = 0; b0 < idx.Length; b0 += Spec.Batch)
                {
                    int bn = Math.Min(Spec.Batch, idx.Length - b0);
                    var gw = new double[slices][][]; var gb = new double[slices][][]; var err = new double[slices];
                    Parallel.For(0, slices, sl =>
                    {
                        var lw = _w.Select(w => new double[w.Length]).ToArray(); var lb = _b.Select(b => new double[b.Length]).ToArray();
                        var f = new double[_sizes[0]]; var act = new double[_sizes.Length][]; var delta = new double[_sizes.Length][];
                        for (int q = sl; q < bn; q += slices)
                        {
                            int n = idx[b0 + q];
                            Features(x, n, f);
                            var o = Forward(f, act);
                            var target = (Spec.Kind == DpdNnKind.R2tdnn ? d[n] - x[n] : d[n]) / _outScale;
                            double e0 = o.Real - target.Real, e1 = o.Imaginary - target.Imaginary;
                            err[sl] += e0 * e0 + e1 * e1;
                            delta[L] = [e0, e1];
                            for (int l = L - 1; l >= 0; l--)
                            {
                                int fi = _sizes[l], fo = _sizes[l + 1];
                                var a = act[l]; var dl = delta[l + 1];
                                var dprev = delta[l] ??= new double[fi];
                                Array.Clear(dprev);
                                for (int j = 0; j < fo; j++)
                                {
                                    double g = dl[j]; if (g == 0) continue;
                                    lb[l][j] += g;
                                    int off = j * fi;
                                    for (int i = 0; i < fi; i++) { lw[l][off + i] += g * a[i]; dprev[i] += g * _w[l][off + i]; }
                                }
                                if (l > 0) for (int i = 0; i < fi; i++) dprev[i] *= 1 - a[i] * a[i];       // tanh'
                            }
                        }
                        gw[sl] = lw; gb[sl] = lb;
                    });
                    step++;
                    // cosine decay of the rate to 1 % over the epochs: Adam's own noise floor would otherwise cap the fit near -45 dB
                    double frac = (ep + (double)b0 / idx.Length) / Spec.Epochs;
                    double sched = 0.01 + 0.99 * 0.5 * (1 + Math.Cos(Math.PI * frac));
                    double b1 = 0.9, b2 = 0.999, lr = sched * Spec.LearningRate * Math.Sqrt(1 - Math.Pow(b2, step)) / (1 - Math.Pow(b1, step));
                    for (int l = 0; l < L; l++)
                    {
                        for (int k = 0; k < _w[l].Length; k++)
                        {
                            double g = 0; for (int sl = 0; sl < slices; sl++) g += gw[sl][l][k];
                            g /= bn;
                            mw[l][k] = b1 * mw[l][k] + (1 - b1) * g; vw[l][k] = b2 * vw[l][k] + (1 - b2) * g * g;
                            _w[l][k] -= lr * mw[l][k] / (Math.Sqrt(vw[l][k]) + 1e-8);
                        }
                        for (int k = 0; k < _b[l].Length; k++)
                        {
                            double g = 0; for (int sl = 0; sl < slices; sl++) g += gb[sl][l][k];
                            g /= bn;
                            mb[l][k] = b1 * mb[l][k] + (1 - b1) * g; vb[l][k] = b2 * vb[l][k] + (1 - b2) * g * g;
                            _b[l][k] -= lr * mb[l][k] / (Math.Sqrt(vb[l][k]) + 1e-8);
                        }
                    }
                    for (int sl = 0; sl < slices; sl++) epErr += err[sl];
                }
                mse = epErr / idx.Length;
            }
            // training NMSE against the target (dB)
            double tp = 0;
            for (int i = start; i < start + count; i++) { var t = (Spec.Kind == DpdNnKind.R2tdnn ? d[i] - x[i] : d[i]) / _outScale; tp += t.Real * t.Real + t.Imaginary * t.Imaginary; }
            LastTrainMseDb = 10 * Math.Log10(Math.Max(mse, 1e-300) / Math.Max(tp / count, 1e-300));
            return LastTrainMseDb;
        }
    }

    public sealed record DpdNnIlaOptions
    {
        public required DpdNnSpec Net { get; init; }
        public int Iterations { get; init; } = 5;
        public double StopDeltaNmseDb { get; init; } = 0.1;
        public double RollbackDb { get; init; } = 0.5;
        public double TrainFraction { get; init; } = 0.5;
        public int MaxLag { get; init; } = 64;
    }

    public sealed class DpdNnIlaResult
    {
        public required DpdNeuralNet Net { get; init; }
        public required Complex Gain { get; init; }
        public required double DelaySamples { get; init; }
        public required Complex[] Y0 { get; init; }
        public required Complex[] U { get; init; }
        public required Complex[] Y { get; init; }
        public required double[] NmseDb { get; init; }
        public required int BestIteration { get; init; }
    }

    /// <summary>ILA with a neural post-inverse: each iteration trains the network on z = y/G → u (warm start), copies it in front.</summary>
    public static class DpdNnIla
    {
        public static DpdNnIlaResult Run(Func<Complex[], Complex[]> plant, ReadOnlySpan<Complex> x0, DpdNnIlaOptions o)
        {
            int n = x0.Length;
            var x = x0.ToArray();
            int te = (int)Math.Round(n * Math.Clamp(o.TrainFraction, 0.05, 1.0));
            var y0 = plant(x);
            var a0 = DpdAlign.Align(x, y0, o.MaxLag, true);
            var al = new DpdAlignResult(a0.DelaySamples, DpdIla.GainOf(DpdGainMode.TargetPout, x, DpdAlign.Undo(y0, a0, true, false), a0.Gain), 0);
            double Nmse(Complex[] yk) => DpdMetrics.NmseDbAligned(x[te..], DpdAlign.Undo(yk, al, true, true)[te..]);
            var nm = new List<double> { Nmse(y0) };
            var post = new DpdNeuralNet(o.Net);
            DpdNeuralNet? pre = null;
            var u = (Complex[])x.Clone(); var y = y0;
            var best = (k: 0, nm: nm[0], u, y, net: (DpdNeuralNet?)null);
            double prev = nm[0];
            for (int k = 1; k <= o.Iterations; k++)
            {
                var z = DpdAlign.Undo(y, al, true, true);
                post.Train(z, u, 0, te, rescale: k == 1);
                pre = post.Clone();
                u = pre.Apply(x);
                y = plant(u);
                double v = Nmse(y); nm.Add(v);
                if (v < best.nm) best = (k, v, u, y, pre);
                if (v > best.nm + o.RollbackDb) break;
                if (Math.Abs(v - prev) < o.StopDeltaNmseDb) break;
                prev = v;
            }
            return new DpdNnIlaResult
            {
                Net = best.net ?? post, Gain = al.Gain, DelaySamples = al.DelaySamples, Y0 = y0, U = best.u, Y = best.y, NmseDb = [.. nm], BestIteration = best.k,
            };
        }
    }
}
