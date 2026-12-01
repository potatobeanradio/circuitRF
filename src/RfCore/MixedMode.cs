// ================================================================
//  MixedMode.cs  —  single-ended ⇄ mixed-mode network parameters
//
//  One port of the mixed-mode matrix per descriptor, in the order given:
//    D p,n  differential between ports p and n (n is the reference),
//    C p,n  common mode of the same pair,
//    S p    port p left single-ended.
//  The spelling is Touchstone 2's [Mixed-Mode Order]: "D1,3 D2,4 C1,3 C2,4".
//
//  F_mm = A·F·Aᵀ, A one row per descriptor (Bockelman & Eisenstadt 1995):
//    S (waves)     D: (e_p − e_n)/√2   C: (e_p + e_n)/√2
//    Z (voltages)  D:  e_p − e_n       C: (e_p + e_n)/2
//    Y (currents)  D: (e_p − e_n)/2    C:  e_p + e_n
//  S-parameters: the pair's ports share one reference R, the differential
//  mode is referenced to 2R and the common mode to R/2.
//  The inverse is F = Bᵀ·F_mm·B with B the dual type's A (Z ⇄ Y, S itself),
//  because A_Z⁻¹ = A_Yᵀ and A_S⁻¹ = A_Sᵀ.
// ================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using CircuitRF.Diagnostics;
using NumFlat;

namespace RfCore
{
    /// <summary>One port of a mixed-mode matrix: <c>'D'</c>, <c>'C'</c> or <c>'S'</c>, its 1-based single-ended
    /// port, and for D and C the 1-based reference port of the pair (0 for S).</summary>
    public readonly record struct MixedModePort(char Mode, int Plus, int Minus)
    {
        public override string ToString() => Mode == 'S' ? $"S{Plus}" : $"{Mode}{Plus},{Minus}";
    }

    /// <summary>Single-ended to mixed-mode conversion of S, Z or Y matrices, and back.</summary>
    public static class MixedMode
    {
        /// <summary>
        /// The descriptors for differential pairs <paramref name="pairs"/> (plus port, reference port):
        /// every pair's D, then every pair's C, then each port in no pair as S, ascending — so the
        /// matrix reads [[Sdd, Sdc, …], [Scd, Scc, …], …].
        /// </summary>
        public static IReadOnlyList<MixedModePort> FromPairs(int ports, IReadOnlyList<(int Plus, int Minus)> pairs)
        {
            var order = new List<MixedModePort>();
            order.AddRange(pairs.Select(p => new MixedModePort('D', p.Plus, p.Minus)));
            order.AddRange(pairs.Select(p => new MixedModePort('C', p.Plus, p.Minus)));
            var paired = pairs.SelectMany(p => new[] { p.Plus, p.Minus }).ToHashSet();
            for (int p = 1; p <= ports; p++)
                if (!paired.Contains(p)) order.Add(new MixedModePort('S', p, 0));
            Validate(order, ports);
            return order;
        }

        /// <summary>Reads a [Mixed-Mode Order] list — <c>D1,2 S3 C1,2</c> — for a network of
        /// <paramref name="ports"/> single-ended ports.</summary>
        public static IReadOnlyList<MixedModePort> Parse(IEnumerable<string> descriptors, int ports)
        {
            var order = new List<MixedModePort>();
            foreach (var raw in descriptors)
            {
                string d = raw.Trim();
                char mode = d.Length > 1 ? char.ToUpperInvariant(d[0]) : '?';
                var nums = d.Length > 1 ? d[1..].Split(',') : [];
                bool ok = mode is 'S' or 'D' or 'C' && nums.Length == (mode == 'S' ? 1 : 2);
                var p = new int[nums.Length];
                for (int k = 0; ok && k < nums.Length; k++)
                    ok = int.TryParse(nums[k], NumberStyles.None, CultureInfo.InvariantCulture, out p[k]);
                if (!ok)
                    throw Refusal("mixed-mode.descriptor",
                        "'{descriptor}' is not a mixed-mode port: write S<port>, D<port>,<port> or C<port>,<port>",
                        ("descriptor", raw));
                order.Add(new MixedModePort(mode, p[0], mode == 'S' ? 0 : p[1]));
            }
            Validate(order, ports);
            return order;
        }

        /// <summary>The single-ended matrix <paramref name="f"/> of type <paramref name="type"/> as mixed-mode,
        /// row and column k being descriptor k of <paramref name="order"/>.</summary>
        public static Mat<Complex> ToMixedMode(Mat<Complex> f, IReadOnlyList<MixedModePort> order,
                                               MatrixType type = MatrixType.S)
        {
            var a = Transform(order, f.RowCount, type);
            return a * f * Transpose(a);
        }

        /// <summary>The inverse of <see cref="ToMixedMode"/>: a mixed-mode matrix back to single-ended.</summary>
        public static Mat<Complex> FromMixedMode(Mat<Complex> fmm, IReadOnlyList<MixedModePort> order,
                                                 MatrixType type = MatrixType.S)
        {
            var dual = type switch { MatrixType.Z => MatrixType.Y, MatrixType.Y => MatrixType.Z, _ => MatrixType.S };
            var b = Transform(order, fmm.RowCount, dual);
            return Transpose(b) * fmm * b;
        }

        /// <summary>A, one row per descriptor, for waves (S), voltages (Z) or currents (Y).</summary>
        private static Mat<Complex> Transform(IReadOnlyList<MixedModePort> order, int ports, MatrixType type)
        {
            if (order.Count != ports)
                throw Refusal("mixed-mode.size",
                    "the mixed-mode order names {count} ports and the matrix has {ports}",
                    ("count", order.Count), ("ports", ports));
            double r2 = Math.Sqrt(0.5);
            var (d, c) = type switch
            {
                MatrixType.Z => (1.0, 0.5),
                MatrixType.Y => (0.5, 1.0),
                _            => (r2, r2),
            };
            var a = new Mat<Complex>(ports, ports);
            for (int k = 0; k < order.Count; k++)
            {
                var m = order[k];
                switch (m.Mode)
                {
                    case 'S': a[k, m.Plus - 1] = 1; break;
                    case 'D': a[k, m.Plus - 1] = d; a[k, m.Minus - 1] = -d; break;
                    default:  a[k, m.Plus - 1] = c; a[k, m.Minus - 1] = c;  break;
                }
            }
            return a;
        }

        private static Mat<Complex> Transpose(Mat<Complex> a)
        {
            var t = new Mat<Complex>(a.ColCount, a.RowCount);
            for (int r = 0; r < a.RowCount; r++)
                for (int c = 0; c < a.ColCount; c++)
                    t[c, r] = a[r, c];
            return t;
        }

        /// <summary>The Touchstone 2 rules: every port 1…N is in exactly one S descriptor, or in the D and the C of
        /// one pair and nothing else.</summary>
        private static void Validate(IReadOnlyList<MixedModePort> order, int ports)
        {
            var uses = new Dictionary<int, List<MixedModePort>>();
            foreach (var m in order)
                foreach (int p in m.Mode == 'S' ? new[] { m.Plus } : new[] { m.Plus, m.Minus })
                {
                    if (p < 1 || p > ports)
                        throw Refusal("mixed-mode.port", "port {port} in '{descriptor}' is outside 1…{ports}",
                            ("port", p), ("descriptor", m.ToString()), ("ports", ports));
                    if (!uses.TryGetValue(p, out var list)) uses[p] = list = [];
                    list.Add(m);
                }
            for (int p = 1; p <= ports; p++)
            {
                var l = uses.GetValueOrDefault(p) ?? [];
                bool ok = l.Count == 1 ? l[0].Mode == 'S'
                        : l.Count == 2 && l[0].Mode != 'S' && l[1].Mode != 'S' && l[0].Mode != l[1].Mode
                          && l[0] with { Mode = 'D' } == l[1] with { Mode = 'D' };
                if (!ok)
                    throw Refusal("mixed-mode.port-use",
                        "port {port} must be in one S descriptor, or in the D and the C of one pair; it is in [{uses}]",
                        ("port", p), ("uses", string.Join(" ", l)));
            }
        }

        private static FormatException Refusal(string id, string template, params (string Name, object? Value)[] args)
            => new(Diagnostic.Create(id, DiagnosticSeverity.Error, template, args).Render());
    }
}
