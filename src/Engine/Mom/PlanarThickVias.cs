// The walls of thick metal against a via's vertical current. A via's field pushes a level's current sideways (the ẑû entry,
// PlanarFill.MixedEntry), and it pushes the current on a side wall exactly as hard as the current on the face beside it. With
// that entry on the faces alone, the difference drives a current round the metal, down the walls and back along the faces, for
// as far as the via's field reaches: it moves no charge and no net current, and all it does is lose power.

using System.Numerics;

namespace CircuitRF.Engine.Mom;

internal sealed partial class PlanarThickFill
{
    /// <summary>One vertical unknown: its height span, and where its current runs, as points that weigh 1 together.</summary>
    private sealed record ViaSource(int Unknown, int Span, double X, double Y, double Diam, Rule Near, Rule Mid, Rule Far);

    private ViaSource[]? _vias;
    private readonly List<ViaZIntegral.Span> _viaSpans = [];

    private ViaSource[] Vias()
    {
        lock (_viaSpans)
        {
            if (_vias is not null) return _vias;
            var bases = Mesh.Faces.Bases;
            var r = new List<ViaSource>();
            var rules = new Dictionary<int, (Rule Near, Rule Mid, Rule Far)>();
            for (int i = 0; i < bases.Count; i++)
            {
                var b = bases[i];
                if (b.Direction != PlanarBasisDirection.Z) continue;
                var span = b.AttachesToGround ? new ViaZIntegral.Span(Mesh.Levels.GroundZ, Mesh.Levels.Of(b.LayerIndex))
                                              : new ViaZIntegral.Span(Mesh.Levels.Of(b.LayerIndex), Mesh.Levels.Of(b.LayerIndex + 1));
                int k = _viaSpans.IndexOf(span);
                if (k < 0) { k = _viaSpans.Count; _viaSpans.Add(span); }
                if (b.IsWall)
                {
                    var (p, q) = (b.EdgeStart!.Value, b.EdgeEnd!.Value);
                    double len = Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y));
                    r.Add(new ViaSource(i, k, 0.5 * (p.X + q.X), 0.5 * (p.Y + q.Y), len,
                                        AlongEdge(p, q, Clustered, 3), AlongEdge(p, q, Plain, 3), AlongEdge(p, q, Plain, 2)));
                    continue;
                }
                int s = _of[i][0].Support;
                var foot = _supports[s];
                if (!rules.TryGetValue(s, out var f)) rules[s] = f = (Mean(foot, 0), Mean(foot, 1), Mean(foot, 2));
                r.Add(new ViaSource(i, k, foot.X, foot.Y, foot.Diam, f.Near, f.Mid, f.Far));
            }
            return _vias = [.. r];
        }

        static Rule Mean(Support s, int kind)
        {
            var q = RuleOf(s, kind);
            return new Rule(q.U, q.V, [.. q.W.Select(w => w / s.Area)]);
        }

        static Rule AlongEdge(EmPoint p, EmPoint q, double[] cuts, int nodes)
        {
            var (x, w) = Legendre.Nodes(nodes);
            var at = Enumerable.Range(0, cuts.Length - 1).SelectMany(i => x.Select((u, k) =>
                (T: cuts[i] + 0.5 * (1 + u) * (cuts[i + 1] - cuts[i]), W: 0.5 * w[k] * (cuts[i + 1] - cuts[i])))).ToArray();
            return new Rule([.. at.Select(a => p.X + a.T * (q.X - p.X))], [.. at.Select(a => p.Y + a.T * (q.Y - p.Y))], [.. at.Select(a => a.W)]);
        }
    }

    /// <summary>ρ·dG/dρ of the mixed kernel, averaged over a via's height, per via span and per class of support. Bounded at
    /// ρ = 0, where dG itself is not. A wall takes the mean of its two ends, as it does for the vector kernel.</summary>
    private sealed class ViaTable(double scale, double step, Complex[,][] value)
    {
        public Complex Of(int span, int cls, double rho) => Interpolated(value[span, cls], rho, scale, step);
    }

    private ViaTable? BuildViaTable(PlanarKernelSet set)
    {
        if (Vias().Length == 0) return null;
        var (scale, step, rho) = RadialGrid();
        var used = _wallSupports.Where(s => _on[s].Any(h => h.Unknown >= Mesh.Faces.Bases.Count && h.Carries))
                                .Select(s => _supports[s].Class).Distinct().ToArray();
        var heights = used.SelectMany(c => new[] { _classes[c].Lo, _classes[c].Hi }).Distinct().ToArray();
        var made = new Complex[_viaSpans.Count, heights.Length][];
        PlanarFill.ForRowsOf(_st, made.Length, w =>
        {
            int k = w / heights.Length, h = w % heights.Length;
            var span = _viaSpans[k];
            var subs = ViaZIntegral.SubSpans(span, set.Stack);
            var dG = subs.Length == 1 ? ViaZIntegral.AveragedMixedDerivative(set, span, heights[h], _st.ViaZNodes)
                                      : ViaZIntegral.AveragedMixedDerivativeSplit(set, span, subs, heights[h], _st.ViaZNodes);
            made[k, h] = [.. rho.Select(r => r * dG(r))];
        }, serialAtOrBelow: 1);

        var value = new Complex[_viaSpans.Count, _classes.Count][];
        for (int k = 0; k < _viaSpans.Count; k++)
            foreach (int c in used)
            {
                var lo = made[k, Array.IndexOf(heights, _classes[c].Lo)]; var hi = made[k, Array.IndexOf(heights, _classes[c].Hi)];
                value[k, c] = ReferenceEquals(lo, hi) ? lo : [.. lo.Zip(hi, (p, q) => 0.5 * (p + q))];
            }
        return new ViaTable(scale, step, value);
    }

    /// <summary>Adds every wall unknown's entry against every vertical one: <c>jωµ₀·ℓ·∫∫ j·G′(ρ)·(r_via − r)·J/ρ</c>, the faces' own form.</summary>
    private void WallsToVias(BlockLowerMatrix z, ViaTable table, Complex sv, object[] gate)
    {
        int nf = Mesh.Faces.Bases.Count;
        var vias = Vias();
        PlanarFill.ForRowsOf(_st, _wallSupports.Length, k =>
        {
            int a = _wallSupports[k];
            var s = _supports[a];
            var mine = _on[a].Where(h => h.Unknown >= nf && h.Carries).ToArray();
            if (mine.Length == 0) return;
            var rows = new Complex[mine.Length][];
            for (int i = 0; i < rows.Length; i++) rows[i] = new Complex[vias.Length];
            for (int j = 0; j < vias.Length; j++)
            {
                var via = vias[j];
                double d = Math.Sqrt((s.X - via.X) * (s.X - via.X) + (s.Y - via.Y) * (s.Y - via.Y)), diam = Math.Max(s.Diam, via.Diam);
                var on = RuleOf(s, d < NearRatio * diam ? 1 : 2);
                var of = d < TouchingRatio * diam ? via.Near : d < NearRatio * diam ? via.Mid : via.Far;
                Complex x0 = default, x1 = default, x2 = default, y0 = default, y1 = default, y2 = default;
                for (int p = 0; p < on.W.Length; p++)
                {
                    s.At(on.U[p], on.V[p], out double x, out double y, out _);
                    Complex gx = default, gy = default;
                    for (int q = 0; q < of.W.Length; q++)
                    {
                        double dx = of.U[q] - x, dy = of.V[q] - y, r2 = dx * dx + dy * dy;
                        if (r2 < 1e-30) continue;                     // odd about the point: the limit is 0
                        Complex g = table.Of(via.Span, s.Class, Math.Sqrt(r2)) * (of.W[q] / r2);
                        gx += g * dx; gy += g * dy;
                    }
                    double u = on.U[p] - s.Cu, v = s.Upright ? 0 : on.V[p] - s.Cv, w = on.W[p];
                    gx *= w; gy *= w;
                    x0 += gx; x1 += u * gx; x2 += v * gx;
                    y0 += gy; y1 += u * gy; y2 += v * gy;
                }
                Complex scale = sv * Complex.ImaginaryOne * _viaSpans[via.Span].Length;
                for (int i = 0; i < mine.Length; i++)
                {
                    var m = mine[i];
                    rows[i][j] = scale * (m.X0 * x0 + m.X1 * x1 + m.X2 * x2 + m.Y0 * y0 + m.Y1 * y1 + m.Y2 * y2);
                }
            }
            for (int i = 0; i < mine.Length; i++)
            {
                int u = mine[i].Unknown;
                lock (gate[u - nf]) for (int j = 0; j < vias.Length; j++) z.Lower(u, vias[j].Unknown) += rows[i][j];
            }
        });
    }
}
