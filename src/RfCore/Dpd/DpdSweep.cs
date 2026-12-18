// ================================================================
//  DpdSweep.cs  —  model auto-sweep and the accuracy / complexity Pareto front
//
//  Offline, on one captured record pair: the post-inverse of every candidate model
//  (z = y/G → u, the ILA identification problem) is fitted on the training rows and
//  scored on the validation rows:
//    NMSE_val = 10 log10( Σ|u − Φ(z)c|² / Σ|u|² )  over the validation rows,
//  with the coefficient count and the FLOPs per sample of the model. A candidate is on
//  the Pareto front when no other candidate has both fewer (or as many) coefficients and
//  a lower (or equal) validation NMSE, one of them strictly. The sweep costs no circuit
//  runs; the caller verifies the front's picks in the loop (ACPR / EVM need the plant).
//  Pruned candidates (OMP) come from one large model: its greedy path gives the NMSE of
//  every term count at once, refitted on the kept terms for the validation score.
// ================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;

namespace RfCore.Dpd
{
    public sealed record DpdSweepRow(string Label, DpdModelSpec Spec, int Coeffs, int Flops, double NmseTrainDb, double NmseValDb,
                                     double Seconds)
    {
        public bool Pareto { get; set; }
    }

    public static class DpdSweep
    {
        /// <summary>Short label of a model spec: "MP K9 M4", "GMP K5 M3 b3/2/2 c3/2/2", "DDR K7 M4 R1", "Volterra K5 M3",
        /// with " OMP n" / " LASSO n" for a pruned one.</summary>
        public static string Label(DpdModelSpec s, string? prune = null)
        {
            string b = s.Kind switch
            {
                DpdModelKind.Memoryless => $"Poly K{s.Ka}",
                DpdModelKind.MemoryPolynomial => $"MP K{s.Ka} M{s.La}",
                DpdModelKind.Gmp => $"GMP K{s.Ka} M{s.La} b{s.Kb}/{s.Lb}/{s.Mb} c{s.Kc}/{s.Lc}/{s.Mc}",
                DpdModelKind.Volterra => $"Volterra K{s.Ka} M{s.La}",
                DpdModelKind.MVolterra => $"MVolterra K{s.Ka} M{s.La}",
                DpdModelKind.MDdr => $"MDDR K{s.Ka} M{s.La} R{s.R}",
                DpdModelKind.Dvr => $"DVR K{s.Ka} M{s.La}",
                _ => $"DDR K{s.Ka} M{s.La} R{s.R}",
            };
            if (s.OddOnly) b += " odd";
            if (s.Kq > 0) b += $" conj K{s.Kq} M{s.Lq}";
            return s.Keep is null ? b : $"{b} {prune ?? "pruned"} {s.Keep.Length}";
        }

        /// <summary>The grid of candidates: every kind in <paramref name="kinds"/> (MP, GMP, DDR, MDDR, Volterra, MVolterra, DVR) at every K and M;
        /// GMP uses cross terms (Kb, Lb, Mb) = (Kc, Lc, Mc) = (min(K,3), 2, <paramref name="cross"/>); DDR and MDDR use dynamic order
        /// <paramref name="r"/>. Candidates whose full model would exceed <paramref name="maxTerms"/> are left out.</summary>
        public static List<DpdModelSpec> Grid(IEnumerable<string> kinds, IEnumerable<int> ks, IEnumerable<int> ms, int r = 1, int cross = 2,
                                              int maxTerms = 400)
        {
            var list = new List<DpdModelSpec>();
            foreach (var kind in kinds)
                foreach (int k in ks)
                    foreach (int m in ms)
                    {
                        DpdModelSpec s = kind.ToUpperInvariant() switch
                        {
                            "GMP" => DpdModelSpec.Gmp(k, m, Math.Min(k, 3), 2, cross, Math.Min(k, 3), 2, cross),
                            "DDR" => DpdModelSpec.Ddr(k, m, r),
                            "MDDR" => DpdModelSpec.MDdr(k, m, r),
                            "MVOLTERRA" => DpdModelSpec.MVolterra(k, m),
                            "DVR" => DpdModelSpec.DvrModel(k, m),
                            "VOLTERRA" => DpdModelSpec.Volterra(k, m),
                            "POLY" or "MEMORYLESS" => DpdModelSpec.Memoryless(k),
                            _ => DpdModelSpec.Mp(k, m),
                        };
                        if (s.Kind == DpdModelKind.Memoryless && m != ms.First()) continue;
                        if (DpdBasis.FullCount(s) > maxTerms) continue;
                        if (!list.Contains(s)) list.Add(s);
                    }
            return list;
        }

        /// <summary>Fits and scores every candidate on <paramref name="z"/> → <paramref name="u"/> (periodic records of the
        /// same length): training rows = the leading <paramref name="trainFraction"/>, validation = the rest.</summary>
        public static List<DpdSweepRow> Run(Complex[] z, Complex[] u, IEnumerable<DpdModelSpec> candidates, double trainFraction = 0.5,
                                            DpdSolveOptions? solver = null, int[]? ompTerms = null, DpdModelSpec? ompFrom = null)
        {
            if (z.Length != u.Length) throw new ArgumentException("the sweep needs records of the same length");
            int n = z.Length, te = (int)Math.Round(n * Math.Clamp(trainFraction, 0.05, 0.95));
            var rows = new List<DpdSweepRow>();
            foreach (var spec in candidates) rows.Add(Score(spec, z, u, te, solver, null));
            if (ompFrom is not null && ompTerms is { Length: > 0 })
            {
                var full = new DpdBasis(ompFrom with { Keep = null });
                var cols = full.Columns(z, 0, te, true);
                var sel = DpdSolve.Omp(cols, u.AsSpan(0, te), ompTerms.Max(), full.IdentityIndex);
                foreach (int t in ompTerms.Where(t => t <= sel.Order.Length).Distinct())
                {
                    var keep = sel.Order.Take(t).OrderBy(j => j).ToArray();
                    rows.Add(Score(ompFrom with { Keep = keep }, z, u, te, solver, "OMP"));
                }
            }
            MarkPareto(rows);
            return rows;
        }

        private static DpdSweepRow Score(DpdModelSpec spec, Complex[] z, Complex[] u, int te, DpdSolveOptions? solver, string? prune)
        {
            var sw = Stopwatch.StartNew();
            var m = new DpdModel(spec);
            var fit = m.Fit(z, u, solver, 0, te, periodic: true);
            var uh = m.Apply(z, periodic: true);
            double err = 0, den = 0;
            for (int i = te; i < z.Length; i++)
            {
                var e = u[i] - uh[i];
                err += e.Real * e.Real + e.Imaginary * e.Imaginary;
                den += u[i].Real * u[i].Real + u[i].Imaginary * u[i].Imaginary;
            }
            double val = 10 * Math.Log10(Math.Max(err, 1e-300) / Math.Max(den, 1e-300));
            return new DpdSweepRow(Label(spec, prune), spec, m.CoeffCount, m.FlopsPerSample, fit.FitNmseDb, val, sw.Elapsed.TotalSeconds);
        }

        /// <summary>Marks the rows on the (coefficient count, validation NMSE) Pareto front.</summary>
        public static void MarkPareto(List<DpdSweepRow> rows)
        {
            foreach (var a in rows)
                a.Pareto = !rows.Any(b => !ReferenceEquals(a, b) && b.Coeffs <= a.Coeffs && b.NmseValDb <= a.NmseValDb
                                          && (b.Coeffs < a.Coeffs || b.NmseValDb < a.NmseValDb));
        }
    }
}
