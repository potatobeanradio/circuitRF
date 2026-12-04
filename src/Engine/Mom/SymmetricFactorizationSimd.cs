// The SIMD kernel of SymmetricFactorization (P7), behind PlanarFillSettings.FactorKernel.
//
// ── WHAT CHANGES AGAINST THE SCALAR KERNEL ──────────────────────────────────────────────────────
//
// The algorithm is P7's: right-looking, blocked, unpivoted LDLᵀ on CAP-2's BlockLowerMatrix, the
// trailing update parallel over DESTINATION columns, every column written by one task alone, under
// the one shared core budget (PlanarFill.ForRowsOf). Three things differ, all of them about where
// the arithmetic runs, none about what it computes:
//
//   1. THE PANEL IS SPLIT. The diagonal jb×jb block is factored serially by P7's own FactorPanel;
//      the rows below it are independent once that block is known, so they are finished in
//      parallel row chunks, each chunk resident in a core's L2 while all jb columns pass over it.
//      In P7 the whole panel is serial, which is a few percent of the flops and, once the trailing
//      update is fast, a large share of the wall clock.
//   2. THE PANEL IS PACKED as it is finished: rows below the panel in groups of four, the jb entries
//      of a group's rows stored together ([group][p][4 rows], re/im interleaved). The trailing
//      kernel then reads one contiguous stream instead of jb strided columns.
//   3. THE TRAILING UPDATE IS REGISTER-BLOCKED, 4 rows × 4 destination columns: eight vector
//      accumulators stay in registers for the whole panel (jb source columns), so each destination
//      entry is loaded and stored once per panel instead of jb times, and each loaded source vector
//      is reused for four columns. Complex arithmetic on interleaved doubles: a·c = a·Re c + swap(a)·
//      (−Im c, +Im c), two fused multiply-adds per complex multiply-add, no shuffle of the result.
//      Destination tasks cover four column groups (16 columns) and walk the packed panel in row
//      blocks, so a block read from L3 serves all four.
//
// Two vector widths: 256-bit with FMA (x86 with AVX2), and 128-bit for everything else (Arm NEON,
// or an x86 without AVX2). The 128-bit path is the same kernel one complex per vector; tests force
// it on x86 (SymmetricFactorization.Factor(…, vector128: true)).
//
// ── WHAT IT COSTS ───────────────────────────────────────────────────────────────────────────────
//
// Bit-identity with the scalar kernel: an FMA rounds once where the scalar loop rounds twice, and
// the per-element sum over a panel is accumulated in registers rather than written back after every
// column. The answers agree to round-off (SimdFactorTests bounds how closely). The scalar kernel's skip of
// an exactly-zero coefficient is not reproduced (adding 0·x changes nothing finite). Memory: one
// packed copy of the first (largest) panel, 16·N·nb bytes — 15 MB at N = 15,000 — beside a matrix
// of 1.8 GB.

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace CircuitRF.Engine.Mom;

/// <summary>Which trailing-update kernel <see cref="SymmetricFactorization"/> runs
/// (<see cref="PlanarFillSettings.FactorKernel"/>).</summary>
public enum PlanarFactorKernel
{
    /// <summary>P7's scalar loop — the default, and bit-identical to every published number.</summary>
    Scalar,

    /// <summary>The register-blocked vector kernel: the same factorisation to round-off, not bit for bit.</summary>
    Simd,
}

internal static class SymmetricFactorizationSimd
{
    /// <summary>True where the 256-bit FMA kernel runs; otherwise the 128-bit one does.</summary>
    internal static bool WideAvailable => Vector256.IsHardwareAccelerated && Fma.IsSupported;

    private const int RowChunkGroups = 64;    // panel rows finished per task: 256 rows × jb, ~256 KB at jb 64
    private const int ColumnGroups   = 4;     // destination column groups (of 4) per trailing task
    private const int RowBlockGroups = 64;    // packed rows walked per pass over a task's column groups

    /// <summary>Every panel of <paramref name="a"/>: the factorisation loop of
    /// <see cref="SymmetricFactorization.Factor(BlockLowerMatrix, PlanarFillSettings?)"/>.</summary>
    internal static void FactorBlocks(BlockLowerMatrix a, Complex[] d, PlanarFillSettings st, bool wide)
    {
        int n = a.Size, nb = a.BlockSize;
        double[]? pack = null;

        for (int pk = 0, k = 0; k < n; pk++, k += nb)
        {
            int jb  = a.PanelWidth(pk);
            int lda = a.PanelLeading(pk);
            int end = k + jb;
            SymmetricFactorization.FactorPanel(a.Panel(pk), n, lda, d, k, jb, rows: end);

            int count = n - end;
            if (count <= 0) break;
            int groups = (count + 3) >> 2;
            pack ??= new double[(long)groups * jb * 8];          // the first panel is the largest

            var inv = new Complex[jb];
            for (int p = 0; p < jb; p++) inv[p] = Complex.One / d[k + p];

            int panel = pk;
            int chunks = (groups + RowChunkGroups - 1) / RowChunkGroups;
            PlanarFill.ForRowsOf(st, chunks, c =>
            {
                int r0 = end + c * RowChunkGroups * 4;
                int r1 = Math.Min(n, r0 + RowChunkGroups * 4);
                FinishPanelRows(a.Panel(panel), lda, d, inv, k, jb, r0, r1, wide);
                Pack(a.Panel(panel), lda, k, jb, end, r0, r1, pack);
            });

            int tasks = (groups + ColumnGroups - 1) / ColumnGroups;
            PlanarFill.ForRowsOf(st, tasks, t =>
                Trailing(a, panel, d, k, jb, n, pack, t * ColumnGroups,
                         Math.Min(groups, (t + 1) * ColumnGroups), wide));
        }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // The panel below its diagonal block
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Rows <paramref name="r0"/> … <paramref name="r1"/>−1 of the panel, all below its diagonal
    /// block: the same per-element sequence as P7's FactorPanel (for each column j in order: scale by
    /// 1/D_j, then subtract its contribution from every later panel column), restricted to these rows.
    /// </summary>
    private static void FinishPanelRows(Span<Complex> s, int lda, Complex[] d, Complex[] inv,
                                        int k, int jb, int r0, int r1, bool wide)
    {
        int len = r1 - r0;
        for (int j = 0; j < jb; j++)
        {
            int cj = j * lda - k;                                 // s[i + cj] is element (i, k + j)
            var colJ = s.Slice(r0 + cj, len);
            Scale(colJ, inv[j], wide);
            for (int q = j + 1; q < jb; q++)
            {
                Complex c = d[k + j] * s[k + q + cj];            // D_j · L(k+q, k+j), the diagonal block's
                int cq = q * lda - k;
                SubtractScaled(s.Slice(r0 + cq, len), colJ, c, wide);
            }
        }
    }

    /// <summary>Panel rows r0 … r1−1 into the packed buffer: [group][p][4 rows], re/im
    /// interleaved; group g holds rows end + 4g … end + 4g + 3, zeros past the last row.</summary>
    private static void Pack(Span<Complex> s, int lda, int k, int jb, int end, int r0, int r1, double[] pack)
    {
        int g1 = (r1 - end + 3) >> 2;
        for (int g = (r0 - end) >> 2; g < g1; g++)
        {
            int baseG = g * jb * 8;
            for (int p = 0; p < jb; p++)
            {
                int o = baseG + p * 8, cp = p * lda - k;
                for (int lane = 0; lane < 4; lane++)
                {
                    int i = end + 4 * g + lane;
                    Complex v = i < r1 ? s[i + cp] : Complex.Zero;
                    pack[o + 2 * lane]     = v.Real;
                    pack[o + 2 * lane + 1] = v.Imaginary;
                }
            }
        }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // The trailing update
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Destination column groups <paramref name="cg0"/> … <paramref name="cg1"/>−1 (group cg is
    /// columns end + 4cg … end + 4cg + 3): A(i, col) −= Σ_p L(i, p)·D_p·L(col, p) over the panel's p.
    /// Full groups run the register kernel on whole row groups below their own diagonal group; the
    /// 4×4 triangle on the diagonal, a ragged last row group and a ragged last column group run the
    /// plain loop.
    /// </summary>
    private static void Trailing(BlockLowerMatrix a, int panel, Complex[] d, int k, int jb, int n,
                                 double[] pack, int cg0, int cg1, bool wide)
    {
        int end = k + jb;
        int fullRows = (n - end) >> 2;                           // row groups with four real rows
        var s = a.Panel(panel);
        int lda = a.PanelLeading(panel);

        // −D_p·L(col, p), per group: [cg − cg0][p][q] real and imaginary
        int per = jb * 4;
        double[] ncr = ArrayPool<double>.Shared.Rent(per * (cg1 - cg0));
        double[] nci = ArrayPool<double>.Shared.Rent(per * (cg1 - cg0));
        try
        {
            for (int cg = cg0; cg < cg1; cg++)
                for (int q = 0; q < 4; q++)
                {
                    int col = end + 4 * cg + q;
                    for (int p = 0; p < jb; p++)
                    {
                        Complex c = col < n ? d[k + p] * s[col - k + p * lda] : Complex.Zero;
                        int o = (cg - cg0) * per + p * 4 + q;
                        ncr[o] = -c.Real;
                        nci[o] = -c.Imaginary;
                    }
                }

            // The plain loop's share: the diagonal triangle, a ragged last row group, a ragged last
            // column group. O(N·jb) per panel against the kernel's O(N²·jb).
            for (int cg = cg0; cg < cg1; cg++)
            {
                bool full = cg < fullRows;
                for (int q = 0; q < 4; q++)
                {
                    int col = end + 4 * cg + q;
                    if (col >= n) break;
                    var dst = a.Column(col);
                    int o = (cg - cg0) * per + q;
                    if (full)
                    {
                        PlainRows(dst, col, s, lda, k, jb, ncr, nci, o, col, end + 4 * cg + 4);
                        PlainRows(dst, col, s, lda, k, jb, ncr, nci, o, end + 4 * fullRows, n);
                    }
                    else PlainRows(dst, col, s, lda, k, jb, ncr, nci, o, col, n);
                }
            }

            // The kernel: row blocks outer, so a block of the packed panel serves every group here.
            int last = Math.Min(cg1, fullRows);
            for (int gb = cg0 + 1; gb < fullRows; gb += RowBlockGroups)
            {
                int ge = Math.Min(fullRows, gb + RowBlockGroups);
                for (int cg = cg0; cg < last; cg++)
                {
                    int g0 = Math.Max(gb, cg + 1);
                    if (g0 >= ge) continue;
                    int col0 = end + 4 * cg;
                    var cr = new ReadOnlySpan<double>(ncr, (cg - cg0) * per, per);
                    var ci = new ReadOnlySpan<double>(nci, (cg - cg0) * per, per);
                    if (wide) Kernel256(a, col0, end, jb, pack, cr, ci, g0, ge);
                    else      Kernel128(a, col0, end, jb, pack, cr, ci, g0, ge);
                }
            }
        }
        finally
        {
            ArrayPool<double>.Shared.Return(ncr);
            ArrayPool<double>.Shared.Return(nci);
        }
    }

    /// <summary>Rows <paramref name="i0"/> … <paramref name="i1"/>−1 of destination column
    /// <paramref name="col"/>, one complex multiply-add at a time from the unpacked panel.</summary>
    private static void PlainRows(Span<Complex> dst, int col, Span<Complex> s, int lda, int k, int jb,
                                  double[] ncr, double[] nci, int o, int i0, int i1)
    {
        for (int p = 0; p < jb; p++)
        {
            var c = new Complex(ncr[o + p * 4], nci[o + p * 4]);
            int cp = p * lda - k;
            for (int i = i0; i < i1; i++) dst[i - col] += s[i + cp] * c;
        }
    }

    private static readonly Vector256<double> Sign256 = Vector256.Create(-0.0, 0.0, -0.0, 0.0);
    private static readonly Vector128<double> Sign128 = Vector128.Create(-0.0, 0.0);

    /// <summary>(re, im) pairs → (−im, re): the vector that multiplies Im c.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<double> Rot(Vector256<double> v)
        => (Avx.IsSupported ? Avx.Permute(v, 0b0101) : Vector256.Shuffle(v, Vector256.Create(1L, 0L, 3L, 2L))) ^ Sign256;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<double> Rot(Vector128<double> v)
        => Vector128.Shuffle(v, Vector128.Create(1L, 0L)) ^ Sign128;

    /// <summary>
    /// The 256-bit register kernel: columns col0 … col0+3, row groups g0 … g1−1 (rows end + 4g …),
    /// all strictly below the columns' diagonal group. Eight accumulators — two vectors of two rows
    /// for each of four columns — live across the whole panel.
    /// </summary>
    private static void Kernel256(BlockLowerMatrix a, int col0, int end, int jb, double[] pack,
                                  ReadOnlySpan<double> ncr, ReadOnlySpan<double> nci, int g0, int g1)
    {
        ref double d0 = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Complex, double>(a.Column(col0)));
        ref double d1 = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Complex, double>(a.Column(col0 + 1)));
        ref double d2 = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Complex, double>(a.Column(col0 + 2)));
        ref double d3 = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Complex, double>(a.Column(col0 + 3)));
        ref double cr = ref MemoryMarshal.GetReference(ncr);
        ref double ci = ref MemoryMarshal.GetReference(nci);
        ref double pk = ref MemoryMarshal.GetArrayDataReference(pack);

        for (int g = g0; g < g1; g++)
        {
            int row = end + 4 * g;
            // element (row, col) sits at double offset 2·(row − col) in column col's span
            nuint o0 = (nuint)(2 * (row - col0)), o1 = o0 - 2, o2 = o0 - 4, o3 = o0 - 6;
            var a00 = Vector256.LoadUnsafe(ref d0, o0); var a10 = Vector256.LoadUnsafe(ref d0, o0 + 4);
            var a01 = Vector256.LoadUnsafe(ref d1, o1); var a11 = Vector256.LoadUnsafe(ref d1, o1 + 4);
            var a02 = Vector256.LoadUnsafe(ref d2, o2); var a12 = Vector256.LoadUnsafe(ref d2, o2 + 4);
            var a03 = Vector256.LoadUnsafe(ref d3, o3); var a13 = Vector256.LoadUnsafe(ref d3, o3 + 4);

            nuint pg = (nuint)g * (nuint)jb * 8;
            for (int p = 0; p < jb; p++)
            {
                nuint pp = pg + (nuint)p * 8, cp = (nuint)p * 4;
                var v0 = Vector256.LoadUnsafe(ref pk, pp);
                var v1 = Vector256.LoadUnsafe(ref pk, pp + 4);
                var w0 = Rot(v0);
                var w1 = Rot(v1);

                var r = Vector256.Create(Unsafe.Add(ref cr, cp));
                var i = Vector256.Create(Unsafe.Add(ref ci, cp));
                a00 = Vector256.FusedMultiplyAdd(w0, i, Vector256.FusedMultiplyAdd(v0, r, a00));
                a10 = Vector256.FusedMultiplyAdd(w1, i, Vector256.FusedMultiplyAdd(v1, r, a10));
                r = Vector256.Create(Unsafe.Add(ref cr, cp + 1));
                i = Vector256.Create(Unsafe.Add(ref ci, cp + 1));
                a01 = Vector256.FusedMultiplyAdd(w0, i, Vector256.FusedMultiplyAdd(v0, r, a01));
                a11 = Vector256.FusedMultiplyAdd(w1, i, Vector256.FusedMultiplyAdd(v1, r, a11));
                r = Vector256.Create(Unsafe.Add(ref cr, cp + 2));
                i = Vector256.Create(Unsafe.Add(ref ci, cp + 2));
                a02 = Vector256.FusedMultiplyAdd(w0, i, Vector256.FusedMultiplyAdd(v0, r, a02));
                a12 = Vector256.FusedMultiplyAdd(w1, i, Vector256.FusedMultiplyAdd(v1, r, a12));
                r = Vector256.Create(Unsafe.Add(ref cr, cp + 3));
                i = Vector256.Create(Unsafe.Add(ref ci, cp + 3));
                a03 = Vector256.FusedMultiplyAdd(w0, i, Vector256.FusedMultiplyAdd(v0, r, a03));
                a13 = Vector256.FusedMultiplyAdd(w1, i, Vector256.FusedMultiplyAdd(v1, r, a13));
            }

            a00.StoreUnsafe(ref d0, o0); a10.StoreUnsafe(ref d0, o0 + 4);
            a01.StoreUnsafe(ref d1, o1); a11.StoreUnsafe(ref d1, o1 + 4);
            a02.StoreUnsafe(ref d2, o2); a12.StoreUnsafe(ref d2, o2 + 4);
            a03.StoreUnsafe(ref d3, o3); a13.StoreUnsafe(ref d3, o3 + 4);
        }
    }

    /// <summary>The 128-bit register kernel: <see cref="Kernel256"/>'s tile, one complex per vector
    /// (sixteen accumulators — the Arm register file holds them; an x86 without AVX2 spills).</summary>
    private static void Kernel128(BlockLowerMatrix a, int col0, int end, int jb, double[] pack,
                                  ReadOnlySpan<double> ncr, ReadOnlySpan<double> nci, int g0, int g1)
    {
        ref double pk = ref MemoryMarshal.GetArrayDataReference(pack);
        Span<Vector128<double>> acc = stackalloc Vector128<double>[16];
        for (int g = g0; g < g1; g++)
        {
            int row = end + 4 * g;
            for (int q = 0; q < 4; q++)
            {
                ref double dq = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Complex, double>(a.Column(col0 + q)));
                for (int lane = 0; lane < 4; lane++)
                    acc[q * 4 + lane] = Vector128.LoadUnsafe(ref dq, (nuint)(2 * (row + lane - col0 - q)));
            }

            nuint pg = (nuint)g * (nuint)jb * 8;
            for (int p = 0; p < jb; p++)
            {
                nuint pp = pg + (nuint)p * 8;
                var v0 = Vector128.LoadUnsafe(ref pk, pp);
                var v1 = Vector128.LoadUnsafe(ref pk, pp + 2);
                var v2 = Vector128.LoadUnsafe(ref pk, pp + 4);
                var v3 = Vector128.LoadUnsafe(ref pk, pp + 6);
                var w0 = Rot(v0); var w1 = Rot(v1); var w2 = Rot(v2); var w3 = Rot(v3);
                for (int q = 0; q < 4; q++)
                {
                    var r = Vector128.Create(ncr[p * 4 + q]);
                    var i = Vector128.Create(nci[p * 4 + q]);
                    acc[q * 4]     = Vector128.FusedMultiplyAdd(w0, i, Vector128.FusedMultiplyAdd(v0, r, acc[q * 4]));
                    acc[q * 4 + 1] = Vector128.FusedMultiplyAdd(w1, i, Vector128.FusedMultiplyAdd(v1, r, acc[q * 4 + 1]));
                    acc[q * 4 + 2] = Vector128.FusedMultiplyAdd(w2, i, Vector128.FusedMultiplyAdd(v2, r, acc[q * 4 + 2]));
                    acc[q * 4 + 3] = Vector128.FusedMultiplyAdd(w3, i, Vector128.FusedMultiplyAdd(v3, r, acc[q * 4 + 3]));
                }
            }

            for (int q = 0; q < 4; q++)
            {
                ref double dq = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Complex, double>(a.Column(col0 + q)));
                for (int lane = 0; lane < 4; lane++)
                    acc[q * 4 + lane].StoreUnsafe(ref dq, (nuint)(2 * (row + lane - col0 - q)));
            }
        }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Column operations for the panel
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>x ← x·c.</summary>
    private static void Scale(Span<Complex> x, Complex c, bool wide)
    {
        var xs = MemoryMarshal.Cast<Complex, double>(x);
        ref double r = ref MemoryMarshal.GetReference(xs);
        int m = xs.Length, i = 0;
        if (wide)
        {
            var cr = Vector256.Create(c.Real); var ci = Vector256.Create(c.Imaginary);
            for (; i + 4 <= m; i += 4)
            {
                var v = Vector256.LoadUnsafe(ref r, (nuint)i);
                Vector256.FusedMultiplyAdd(Rot(v), ci, v * cr).StoreUnsafe(ref r, (nuint)i);
            }
        }
        {
            var cr = Vector128.Create(c.Real); var ci = Vector128.Create(c.Imaginary);
            for (; i < m; i += 2)
            {
                var v = Vector128.LoadUnsafe(ref r, (nuint)i);
                Vector128.FusedMultiplyAdd(Rot(v), ci, v * cr).StoreUnsafe(ref r, (nuint)i);
            }
        }
    }

    /// <summary>y ← y − x·c.</summary>
    private static void SubtractScaled(Span<Complex> y, ReadOnlySpan<Complex> x, Complex c, bool wide)
    {
        var ys = MemoryMarshal.Cast<Complex, double>(y);
        ref double ry = ref MemoryMarshal.GetReference(ys);
        ref double rx = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Complex, double>(x));
        int m = ys.Length, i = 0;
        if (wide)
        {
            var cr = Vector256.Create(-c.Real); var ci = Vector256.Create(-c.Imaginary);
            for (; i + 4 <= m; i += 4)
            {
                var v = Vector256.LoadUnsafe(ref rx, (nuint)i);
                var acc = Vector256.FusedMultiplyAdd(v, cr, Vector256.LoadUnsafe(ref ry, (nuint)i));
                Vector256.FusedMultiplyAdd(Rot(v), ci, acc).StoreUnsafe(ref ry, (nuint)i);
            }
        }
        {
            var cr = Vector128.Create(-c.Real); var ci = Vector128.Create(-c.Imaginary);
            for (; i < m; i += 2)
            {
                var v = Vector128.LoadUnsafe(ref rx, (nuint)i);
                var acc = Vector128.FusedMultiplyAdd(v, cr, Vector128.LoadUnsafe(ref ry, (nuint)i));
                Vector128.FusedMultiplyAdd(Rot(v), ci, acc).StoreUnsafe(ref ry, (nuint)i);
            }
        }
    }
}
