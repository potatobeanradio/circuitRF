using CircuitRF.Core.Devices.Composed;
using CircuitRF.Engine.Optimization;

namespace CircuitRF.Engine.Modeling.Ann;

/// <summary>
/// One training point in the network's normalised coordinates. Its loss is
/// <c>ValueCoef·(ŷ − ValueTarget)² + Σⱼ DirCoef[j]·(DirAlpha[j]·∂ŷ/∂x̂_{Dirs[j]} − DirTarget[j])²</c>:
/// a value point has no directions, a derivative point has a zero value coefficient, and the anchor is a
/// value point of its own. A bound point adds, per bound b, <c>BoundCoef·min(0, Σⱼ Bound[b][j]·DirAlpha[j]·∂ŷ/∂x̂_{Dirs[j]} − BoundLower[b])²</c>:
/// nothing while the combination of derivatives is at or above its lower bound.
/// </summary>
internal sealed record AnnTrainingPoint(
    double[] XHat, double ValueCoef, double ValueTarget,
    int[] Dirs, double[] DirCoef, double[] DirAlpha, double[] DirTarget)
{
    public static AnnTrainingPoint Value(double[] xHat, double coef, double target)
        => new(xHat, coef, target, [], [], [], []);

    /// <summary>Non-null: the point is of <c>ŷ(x̂) − ŷ(XZero)</c>, the network less itself with input <see cref="ZeroInput"/>
    /// held (<see cref="AnnTrainingProblem.ZeroAt"/>). Its derivative along <see cref="ZeroInput"/> is the network's own, since
    /// the held point does not move along it.</summary>
    public double[]? XZero { get; init; }
    public int ZeroInput { get; init; } = -1;

    /// <summary>Per bound, one coefficient per direction; empty for a point with no bounds.</summary>
    public double[][] Bound { get; init; } = [];
    public double[] BoundLower { get; init; } = [];
    public double BoundCoef { get; init; }
}

/// <summary>
/// The training loss of an MLP over a set of points, and its exact gradient with respect to every
/// weight and bias (R-mc6-2, R-mc6-3, R-mc6-3b).
///
/// <para><b>The adjoint network.</b> The input derivatives <c>gⱼ = ∂ŷ/∂x̂ⱼ</c> are carried forward
/// through the layers with the value — the derivative network of [P1] §6.2.7: <c>u⁰ⱼ = eⱼ</c>,
/// <c>vˡⱼ = Wˡ uˡ⁻¹ⱼ</c>, <c>uˡⱼ = σ′(zˡ) ⊙ vˡⱼ</c>. The loss is then back-propagated through BOTH the
/// original and that derivative network at once ([X03] §II-E): with <c>ā</c> the adjoint of a layer's
/// activations and <c>ūⱼ</c> the adjoint of its tangents,</para>
/// <code>
///   z̄ = ā ⊙ σ′(z) + Σⱼ ūⱼ ⊙ σ″(z) ⊙ vⱼ      v̄ⱼ = ūⱼ ⊙ σ′(z)
///   ∂L/∂W += z̄ aˡ⁻¹ᵀ + Σⱼ v̄ⱼ uˡ⁻¹ⱼᵀ           ∂L/∂b += z̄
///   āˡ⁻¹ = Wᵀ z̄                               ūˡ⁻¹ⱼ = Wᵀ v̄ⱼ
/// </code>
/// <para>The three concurrent paths of [X03] eq. 17 are the first and second terms of <c>z̄</c> and
/// the tangent path <c>v̄</c>. Never a finite difference.</para>
///
/// <para><b>Fixed summation order.</b> The points are taken in fixed blocks of <see cref="BlockSize"/>;
/// each block's loss and gradient are summed in point order, and the blocks are added in block order —
/// whether the blocks ran on one thread or several. So the parallel mode adds no reduction of its own
/// (R-mc6-6).</para>
/// </summary>
internal sealed class AnnObjective
{
    public const int BlockSize = 64;

    private readonly int[] _widths;
    private readonly int[] _wOffset, _bOffset;
    private readonly AnnActivation _activation;
    private readonly AnnTrainingPoint[] _points;
    private readonly double _l2;
    private readonly bool _parallel;
    private readonly int _blocks;
    private readonly Scratch[] _scratch;
    private readonly double[] _blockLoss;

    public int ParameterCount { get; }
    public int[] Widths => _widths;

    /// <param name="widths">Inputs, each hidden layer's width, then 1.</param>
    /// <param name="l2">The weight penalty <c>λ·Σ W²</c> over the weights (not the biases); 0 for none.</param>
    public AnnObjective(int[] widths, AnnActivation activation, AnnTrainingPoint[] points, double l2, bool parallel)
    {
        _widths = widths;
        _activation = activation;
        _points = points;
        _l2 = l2;
        _parallel = parallel;
        int layers = widths.Length - 1;
        _wOffset = new int[layers];
        _bOffset = new int[layers];
        int offset = 0;
        for (int l = 0; l < layers; l++)
        {
            _wOffset[l] = offset; offset += widths[l + 1] * widths[l];
            _bOffset[l] = offset; offset += widths[l + 1];
        }
        ParameterCount = offset;
        _blocks = (points.Length + BlockSize - 1) / BlockSize;
        int maxDirs = points.Length == 0 ? 0 : points.Max(pt => pt.Dirs.Length);
        bool paired = points.Any(pt => pt.XZero is not null);
        _scratch = [.. Enumerable.Range(0, _blocks).Select(_ => new Scratch(widths, maxDirs, offset)
                                                             { Pair = paired ? new Scratch(widths, maxDirs, 0) : null })];
        _blockLoss = new double[_blocks];
    }

    /// <summary>The loss at <paramref name="p"/>; its gradient into <paramref name="grad"/> when not null.</summary>
    public double Evaluate(double[] p, double[]? grad)
    {
        if (_parallel && _blocks > 1)
            Parallel.For(0, _blocks, b => _blockLoss[b] = Block(b, p, grad is not null));
        else
            for (int b = 0; b < _blocks; b++) _blockLoss[b] = Block(b, p, grad is not null);

        double loss = 0.0;
        if (grad is not null) Array.Clear(grad);
        for (int b = 0; b < _blocks; b++)
        {
            loss += _blockLoss[b];
            if (grad is null) continue;
            var gb = _scratch[b].Grad;
            for (int i = 0; i < grad.Length; i++) grad[i] += gb[i];
        }

        if (_l2 > 0)
            for (int l = 0; l < _wOffset.Length; l++)
                for (int i = _wOffset[l]; i < _bOffset[l]; i++)
                {
                    loss += _l2 * p[i] * p[i];
                    if (grad is not null) grad[i] += 2.0 * _l2 * p[i];
                }
        return loss;
    }

    /// <summary>
    /// The Gauss–Newton normal equations at <paramref name="p"/>: with the loss written <c>Σ r²</c> over every value,
    /// derivative and active bound residual (and the weight penalty), <c>JᵀJ</c> into the upper triangle of
    /// <paramref name="jtj"/> (row-major, <see cref="ParameterCount"/> square) and <c>Jᵀr</c> into <paramref name="jtr"/>.
    /// Returns the loss. The points are summed in a fixed number of slices, added in slice order, so the sums do not depend
    /// on the thread count.
    /// </summary>
    public double Normal(double[] p, double[] jtj, double[] jtr)
    {
        int n = ParameterCount, count = Math.Min(NormalSlices, Math.Max(_blocks, 1));
        _slices ??= [.. Enumerable.Range(0, count).Select(_ => new Slice(n))];
        void Run(int i)
        {
            var slice = _slices[i];
            slice.Clear();
            for (int b = (int)((long)_blocks * i / count); b < (int)((long)_blocks * (i + 1) / count); b++)
            {
                int end = Math.Min(_points.Length, (b + 1) * BlockSize);
                for (int k = b * BlockSize; k < end; k++) Residuals(_points[k], p, _scratch[b], slice);
            }
            slice.Flush();
        }
        if (_parallel) Parallel.For(0, count, Run);
        else for (int i = 0; i < count; i++) Run(i);

        Array.Clear(jtj);
        Array.Clear(jtr);
        double loss = 0.0;
        foreach (var slice in _slices)
        {
            loss += slice.Loss;
            for (int i = 0; i < jtr.Length; i++) jtr[i] += slice.G[i];
            for (int i = 0; i < jtj.Length; i++) jtj[i] += slice.H[i];
        }
        if (_l2 > 0)
            for (int l = 0; l < _wOffset.Length; l++)
                for (int i = _wOffset[l]; i < _bOffset[l]; i++)
                {
                    loss += _l2 * p[i] * p[i];
                    jtr[i] += _l2 * p[i];
                    jtj[i * n + i] += _l2;
                }
        return loss;
    }

    private const int NormalSlices = 16;
    private Slice[]? _slices;

    /// <summary>One point's residuals and their weight gradients, each residual back-propagated on its own.</summary>
    private void Residuals(AnnTrainingPoint pt, double[] p, Scratch s, Slice slice)
    {
        int layers = _wOffset.Length, m = pt.Dirs.Length;
        Forward(pt.XHat, pt.Dirs, p, s);
        var pair = pt.XZero is null ? null : s.Pair!;
        if (pair is not null) Forward(pt.XZero!, pt.Dirs, p, pair);
        double Tangent(int j) => s.U[layers][j][0]
            - (pair is not null && pt.Dirs[j] != pt.ZeroInput ? pair.U[layers][j][0] : 0.0);

        // The residual √c·r, whose derivative is `value` by ŷ and `direction(j)` by gⱼ.
        void Row(double residual, double value, int m, Func<int, double> direction)
        {
            var row = slice.Next();
            s.ABar[0] = value;
            for (int j = 0; j < m; j++) s.UBar[j][0] = direction(j);
            if (pair is not null)
            {
                pair.ABar[0] = -value;
                for (int j = 0; j < m; j++) pair.UBar[j][0] = pt.Dirs[j] == pt.ZeroInput ? 0.0 : -direction(j);
            }
            Backward(p, s, m, row);
            if (pair is not null) Backward(p, pair, m, row);
            slice.Added(residual);
        }

        if (pt.ValueCoef > 0)
        {
            double c = Math.Sqrt(pt.ValueCoef);
            Row(c * (s.A[layers][0] - (pair is not null ? pair.A[layers][0] : 0.0) - pt.ValueTarget), c, 0, static _ => 0.0);
        }
        for (int j = 0; j < m; j++)
        {
            if (!(pt.DirCoef[j] > 0)) continue;
            double c = Math.Sqrt(pt.DirCoef[j]);
            int at = j;
            Row(c * (pt.DirAlpha[j] * Tangent(j) - pt.DirTarget[j]), 0.0, m, i => i == at ? c * pt.DirAlpha[i] : 0.0);
        }
        for (int b = 0; b < pt.Bound.Length; b++)
        {
            double rb = -pt.BoundLower[b];
            for (int j = 0; j < m; j++) rb += pt.Bound[b][j] * pt.DirAlpha[j] * Tangent(j);
            if (rb >= 0 || !(pt.BoundCoef > 0)) continue;
            double c = Math.Sqrt(pt.BoundCoef);
            var bound = pt.Bound[b];
            Row(c * rb, 0.0, m, i => c * bound[i] * pt.DirAlpha[i]);
        }
    }

    /// <summary>One slice's share of the normal equations. The rows go in four at a time, each product added element by
    /// element, so the sums are the same at every vector width.</summary>
    private sealed class Slice(int n)
    {
        public readonly double[] H = new double[n * n], G = new double[n];
        public double Loss;
        private readonly double[][] _rows = [new double[n], new double[n], new double[n], new double[n]];
        private int _count;

        public void Clear() { Array.Clear(H); Array.Clear(G); Loss = 0; _count = 0; }

        public double[] Next()
        {
            if (_count == 4) Flush();
            var row = _rows[_count];
            Array.Clear(row);
            return row;
        }

        public void Added(double residual)
        {
            var row = _rows[_count++];
            Loss += residual * residual;
            for (int i = 0; i < row.Length; i++) G[i] += residual * row[i];
        }

        public void Flush()
        {
            for (int k = _count; k < 4; k++) Array.Clear(_rows[k]);
            if (_count == 0) return;
            _count = 0;
            double[] r0 = _rows[0], r1 = _rows[1], r2 = _rows[2], r3 = _rows[3];
            int width = System.Numerics.Vector<double>.Count;
            for (int i = 0; i < n; i++)
            {
                double a0 = r0[i], a1 = r1[i], a2 = r2[i], a3 = r3[i];
                var h = H.AsSpan(i * n, n);
                int j = i;
                for (; j <= n - width; j += width)
                {
                    var sum = new System.Numerics.Vector<double>(h[j..])
                              + a0 * new System.Numerics.Vector<double>(r0, j) + a1 * new System.Numerics.Vector<double>(r1, j)
                              + a2 * new System.Numerics.Vector<double>(r2, j) + a3 * new System.Numerics.Vector<double>(r3, j);
                    sum.CopyTo(h[j..]);
                }
                for (; j < n; j++) h[j] = h[j] + a0 * r0[j] + a1 * r1[j] + a2 * r2[j] + a3 * r3[j];
            }
        }
    }

    /// <summary>The runtime network of MC-2 for the parameters <paramref name="p"/> and the given normalisation.</summary>
    public AnnEvaluator ToEvaluator(double[] p, double[] inOffset, double[] inScale, double outOffset, double outScale)
    {
        var (weights, biases) = Unpack(p);
        return new AnnEvaluator(inOffset, inScale, [.. weights.Select(Flatten)], biases, outOffset, outScale, _activation);
    }

    /// <summary>The parameter vector as per-layer <c>outputs × inputs</c> matrices and biases.</summary>
    public (double[][,] Weights, double[][] Biases) Unpack(double[] p)
    {
        int layers = _wOffset.Length;
        var weights = new double[layers][,];
        var biases = new double[layers][];
        for (int l = 0; l < layers; l++)
        {
            int rows = _widths[l + 1], cols = _widths[l];
            var w = new double[rows, cols];
            for (int r = 0; r < rows; r++) for (int c = 0; c < cols; c++) w[r, c] = p[_wOffset[l] + r * cols + c];
            weights[l] = w;
            biases[l] = p.AsSpan(_bOffset[l], rows).ToArray();
        }
        return (weights, biases);
    }

    /// <summary>Glorot-uniform weights (limit <c>√(6/(fan_in + fan_out))</c>) and zero biases, from <paramref name="rng"/>.</summary>
    public double[] Initial(SplitMix64 rng)
    {
        var p = new double[ParameterCount];
        for (int l = 0; l < _wOffset.Length; l++)
        {
            double limit = Math.Sqrt(6.0 / (_widths[l] + _widths[l + 1]));
            for (int i = _wOffset[l]; i < _bOffset[l]; i++) p[i] = (2.0 * rng.NextDouble() - 1.0) * limit;
        }
        return p;
    }

    private static double[] Flatten(double[,] w)
    {
        int rows = w.GetLength(0), cols = w.GetLength(1);
        var flat = new double[rows * cols];
        for (int r = 0; r < rows; r++) for (int c = 0; c < cols; c++) flat[r * cols + c] = w[r, c];
        return flat;
    }

    private double Block(int b, double[] p, bool wantGrad)
    {
        var s = _scratch[b];
        if (wantGrad) Array.Clear(s.Grad);
        double loss = 0.0;
        int end = Math.Min(_points.Length, (b + 1) * BlockSize);
        for (int k = b * BlockSize; k < end; k++) loss += Point(_points[k], p, s, wantGrad);
        return loss;
    }

    private double Point(AnnTrainingPoint pt, double[] p, Scratch s, bool wantGrad)
    {
        int layers = _wOffset.Length;
        int m = pt.Dirs.Length;

        Forward(pt.XHat, pt.Dirs, p, s);
        var pair = pt.XZero is null ? null : s.Pair!;
        if (pair is not null) Forward(pt.XZero!, pt.Dirs, p, pair);
        double Tangent(int j) => s.U[layers][j][0]
            - (pair is not null && pt.Dirs[j] != pt.ZeroInput ? pair.U[layers][j][0] : 0.0);

        // Loss and its derivative with respect to ŷ and to each gⱼ.
        double y = s.A[layers][0] - (pair is not null ? pair.A[layers][0] : 0.0);
        double loss = 0.0;
        var abar = s.ABar; var ubar = s.UBar;
        double ry = y - pt.ValueTarget;
        loss += pt.ValueCoef * ry * ry;
        abar[0] = 2.0 * pt.ValueCoef * ry;
        for (int j = 0; j < m; j++)
        {
            double rj = pt.DirAlpha[j] * Tangent(j) - pt.DirTarget[j];
            loss += pt.DirCoef[j] * rj * rj;
            ubar[j][0] = 2.0 * pt.DirCoef[j] * rj * pt.DirAlpha[j];
        }
        for (int b = 0; b < pt.Bound.Length; b++)
        {
            double rb = -pt.BoundLower[b];
            for (int j = 0; j < m; j++) rb += pt.Bound[b][j] * pt.DirAlpha[j] * Tangent(j);
            if (rb >= 0) continue;
            loss += pt.BoundCoef * rb * rb;
            for (int j = 0; j < m; j++) ubar[j][0] += 2.0 * pt.BoundCoef * rb * pt.Bound[b][j] * pt.DirAlpha[j];
        }
        if (!wantGrad) return loss;

        // Backward through the original and the derivative network together — and, for a zeroed point, through the held
        // point's with the adjoints negated (a tangent along the held input has none there).
        if (pair is not null)
        {
            pair.ABar[0] = -abar[0];
            for (int j = 0; j < m; j++) pair.UBar[j][0] = pt.Dirs[j] == pt.ZeroInput ? 0.0 : -ubar[j][0];
        }
        Backward(p, s, m, s.Grad);
        if (pair is not null) Backward(p, pair, m, s.Grad);
        return loss;
    }

    /// <summary>Values and tangents of every layer at <paramref name="xHat"/> into <paramref name="s"/>.</summary>
    private void Forward(double[] xHat, int[] dirs, double[] p, Scratch s)
    {
        int layers = _wOffset.Length;
        int m = dirs.Length;
        bool tanh = _activation == AnnActivation.Tanh;

        var a0 = s.A[0];
        for (int i = 0; i < _widths[0]; i++) a0[i] = xHat[i];
        for (int j = 0; j < m; j++)
        {
            var u0 = s.U[0][j];
            Array.Clear(u0, 0, _widths[0]);
            u0[dirs[j]] = 1.0;
        }

        for (int l = 0; l < layers; l++)
        {
            int nIn = _widths[l], nOut = _widths[l + 1];
            int wo = _wOffset[l], bo = _bOffset[l];
            var aIn = s.A[l]; var aOut = s.A[l + 1]; var z = s.Z[l + 1];
            var d1 = s.D1[l + 1]; var d2 = s.D2[l + 1];
            bool hidden = l < layers - 1;
            for (int r = 0; r < nOut; r++)
            {
                int row = wo + r * nIn;
                double zr = p[bo + r];
                for (int c = 0; c < nIn; c++) zr += p[row + c] * aIn[c];
                z[r] = zr;
                double f1 = 1.0, f2 = 0.0;
                if (hidden)
                {
                    double f;
                    if (tanh) { f = DeterministicMath.Tanh(zr); f1 = 1.0 - f * f; f2 = -2.0 * f * f1; }
                    else      { f = DeterministicMath.Sigmoid(zr); f1 = f * (1.0 - f); f2 = f1 * (1.0 - 2.0 * f); }
                    aOut[r] = f;
                }
                else aOut[r] = zr;
                d1[r] = f1; d2[r] = f2;

                for (int j = 0; j < m; j++)
                {
                    var uIn = s.U[l][j];
                    double vr = 0.0;
                    for (int c = 0; c < nIn; c++) vr += p[row + c] * uIn[c];
                    s.V[l + 1][j][r] = vr;
                    s.U[l + 1][j][r] = f1 * vr;
                }
            }
        }
    }

    /// <summary>Back-propagates the output adjoints <c>s.ABar[0]</c>, <c>s.UBar[j][0]</c> through the state
    /// <see cref="Forward"/> left in <paramref name="s"/>, adding into <paramref name="grad"/>.</summary>
    private void Backward(double[] p, Scratch s, int m, double[] grad)
    {
        int layers = _wOffset.Length;
        var abar = s.ABar; var ubar = s.UBar;
        for (int l = layers - 1; l >= 0; l--)
        {
            int nIn = _widths[l], nOut = _widths[l + 1];
            int wo = _wOffset[l], bo = _bOffset[l];
            var aIn = s.A[l];
            var d1 = s.D1[l + 1]; var d2 = s.D2[l + 1];
            var zbar = s.ZBar; var vbar = s.VBar;

            for (int r = 0; r < nOut; r++)
            {
                double zb = abar[r] * d1[r];
                for (int j = 0; j < m; j++)
                {
                    zb += ubar[j][r] * d2[r] * s.V[l + 1][j][r];
                    vbar[j][r] = ubar[j][r] * d1[r];
                }
                zbar[r] = zb;

                int row = wo + r * nIn;
                grad[bo + r] += zb;
                for (int c = 0; c < nIn; c++)
                {
                    double gw = zb * aIn[c];
                    for (int j = 0; j < m; j++) gw += vbar[j][r] * s.U[l][j][c];
                    grad[row + c] += gw;
                }
            }

            if (l == 0) break;
            var abarNext = s.ABarNext; var ubarNext = s.UBarNext;
            for (int c = 0; c < nIn; c++)
            {
                double ab = 0.0;
                for (int r = 0; r < nOut; r++) ab += p[wo + r * nIn + c] * zbar[r];
                abarNext[c] = ab;
                for (int j = 0; j < m; j++)
                {
                    double ub = 0.0;
                    for (int r = 0; r < nOut; r++) ub += p[wo + r * nIn + c] * vbar[j][r];
                    ubarNext[j][c] = ub;
                }
            }
            (abar, abarNext) = (abarNext, abar);
            (ubar, ubarNext) = (ubarNext, ubar);
            (s.ABar, s.ABarNext, s.UBar, s.UBarNext) = (abar, abarNext, ubar, ubarNext);
        }
    }

    /// <summary>One block's buffers: per layer the activations, pre-activations, σ′, σ″ and per direction
    /// the tangents; the adjoints of the current and next layer; and the block's gradient.</summary>
    private sealed class Scratch
    {
        public readonly double[][] A, Z, D1, D2;
        public readonly double[][][] V, U;
        public double[] ABar, ABarNext;
        public double[][] UBar, UBarNext;
        public readonly double[] ZBar;
        public readonly double[][] VBar;
        public readonly double[] Grad;
        /// <summary>The held point's state for a zeroed point (<see cref="AnnTrainingPoint.XZero"/>); its gradient adds into
        /// this one's.</summary>
        public Scratch? Pair { get; init; }

        public Scratch(int[] widths, int maxDirs, int parameters)
        {
            int wide = widths.Max();
            A  = [.. widths.Select(w => new double[w])];
            Z  = [.. widths.Select(w => new double[w])];
            D1 = [.. widths.Select(w => new double[w])];
            D2 = [.. widths.Select(w => new double[w])];
            V  = [.. widths.Select(w => Enumerable.Range(0, maxDirs).Select(_ => new double[w]).ToArray())];
            U  = [.. widths.Select(w => Enumerable.Range(0, maxDirs).Select(_ => new double[w]).ToArray())];
            ABar = new double[wide]; ABarNext = new double[wide];
            UBar     = [.. Enumerable.Range(0, maxDirs).Select(_ => new double[wide])];
            UBarNext = [.. Enumerable.Range(0, maxDirs).Select(_ => new double[wide])];
            ZBar = new double[wide];
            VBar = [.. Enumerable.Range(0, maxDirs).Select(_ => new double[wide])];
            Grad = new double[parameters];
        }
    }
}
