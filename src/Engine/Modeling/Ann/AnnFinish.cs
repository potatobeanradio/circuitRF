namespace CircuitRF.Engine.Modeling.Ann;

/// <summary>
/// The trainer's finishing stage: Levenberg–Marquardt on <see cref="AnnObjective.Normal"/>, from where L-BFGS stopped.
///
/// <para>On a network of a few hundred weights each step solves the whole Gauss–Newton system, which L-BFGS's short memory
/// only approaches over thousands of iterations. From a random start it is the poorer of the two on several inputs, so it
/// finishes a fit and never begins one.</para>
///
/// <para>Each step solves <c>(JᵀJ + λ·diag JᵀJ)·δ = −Jᵀr</c> and is kept only if it lowers the loss, so finishing never makes
/// a fit worse. Deterministic, like the rest of the trainer.</para>
/// </summary>
internal static class AnnFinish
{
    /// <summary>Stop after <see cref="Patience"/> steps in a row that each lower the loss by less than this fraction.</summary>
    private const double SmallestGain = 1e-5;
    private const int Patience = 5, MaxTries = 14;

    /// <summary>Lowers the loss in place from <paramref name="p"/>, in at most <paramref name="steps"/> steps; returns the steps taken.</summary>
    public static int Run(AnnObjective objective, double[] p, int steps, Action? onStep = null)
    {
        int n = p.Length;
        double[] jtj = new double[n * n], jtr = new double[n], factor = new double[n * n], delta = new double[n], trial = new double[n];
        double lambda = 1e-3;
        int idle = 0;
        for (int step = 0; step < steps; step++)
        {
            double loss = objective.Normal(p, jtj, jtr);
            double trace = 0.0;
            for (int i = 0; i < n; i++) trace += jtj[i * n + i];
            if (!double.IsFinite(loss) || !(trace > 0)) return step;
            double ridge = 1e-9 * trace / n, lowered = 0.0;
            bool taken = false;
            for (int t = 0; t < MaxTries && !taken; t++)
            {
                if (!Solve(jtj, jtr, lambda, ridge, factor, delta)) { lambda *= 10; continue; }
                for (int i = 0; i < n; i++) trial[i] = p[i] + delta[i];
                double next = objective.Evaluate(trial, null);
                if (!(next < loss)) { lambda *= 4; continue; }
                Array.Copy(trial, p, n);
                lambda = Math.Max(lambda / 5, 1e-12);
                lowered = (loss - next) / loss;
                taken = true;
            }
            onStep?.Invoke();
            if (!taken) return step;
            idle = lowered < SmallestGain ? idle + 1 : 0;
            if (idle >= Patience) return step + 1;
        }
        return steps;
    }

    /// <summary>δ from the damped system by Cholesky; false when it is not positive definite.</summary>
    private static bool Solve(double[] h, double[] g, double lambda, double ridge, double[] u, double[] delta)
    {
        int n = g.Length;
        for (int i = 0; i < n; i++)
        {
            Array.Copy(h, i * n + i, u, i * n + i, n - i);
            u[i * n + i] += lambda * (h[i * n + i] + ridge);
        }
        for (int k = 0; k < n; k++)
        {
            double pivot = u[k * n + k];
            if (!(pivot > 0) || double.IsInfinity(pivot)) return false;
            double inv = 1.0 / Math.Sqrt(pivot);
            for (int j = k; j < n; j++) u[k * n + j] *= inv;
            for (int i = k + 1; i < n; i++)
            {
                double f = u[k * n + i];
                if (f == 0) continue;
                for (int j = i; j < n; j++) u[i * n + j] -= f * u[k * n + j];
            }
        }
        for (int i = 0; i < n; i++)
        {
            double v = -g[i];
            for (int k = 0; k < i; k++) v -= u[k * n + i] * delta[k];
            delta[i] = v / u[i * n + i];
        }
        for (int i = n - 1; i >= 0; i--)
        {
            double v = delta[i];
            for (int j = i + 1; j < n; j++) v -= u[i * n + j] * delta[j];
            delta[i] = v / u[i * n + i];
        }
        return true;
    }
}
