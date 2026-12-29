using System;
using System.Numerics;
using NumFlat;

namespace RfCore;

/// <summary>
/// Port-pairing convention for a 4-port differential network when converting between single-ended
/// and mixed-mode S-parameters.
/// </summary>
public enum DifferentialPortPairing
{
    /// <summary>
    /// circuitRF D3 multiconductor convention: conductor 1 near = port 1 (idx 0), far = port 2 (idx 1);
    /// conductor 2 near = port 3 (idx 2), far = port 4 (idx 3). Differential port 1 is (1, 3) and
    /// differential port 2 is (2, 4).
    /// </summary>
    NearFarPairs,

    /// <summary>
    /// Sequential convention: differential port 1 is (1, 2) (indices 0, 1) and differential port 2
    /// is (3, 4) (indices 2, 3).
    /// </summary>
    SequentialPairs,
}

/// <summary>
/// 4-port mixed-mode S-parameter matrix partitioned into its four 2×2 blocks:
/// <c>[[Sdd, Sdc], [Scd, Scc]]</c>, ordered <c>[d1, d2, c1, c2]</c>.
/// </summary>
public sealed record MixedMode4Port(
    Mat<Complex> Full,
    Mat<Complex> Sdd,
    Mat<Complex> Sdc,
    Mat<Complex> Scd,
    Mat<Complex> Scc);

public static partial class RFNetwork
{
    private static readonly double InvSqrt2 = 1.0 / Math.Sqrt(2.0);

    /// <summary>
    /// Converts a 4×4 single-ended S-parameter matrix (equal real reference impedance across all
    /// four ports) into mixed-mode S-parameters <c>S_mm = M · S_se · Mᵀ</c> ordered
    /// <c>[d1, d2, c1, c2]</c>, where <c>M</c> is the real orthogonal transformation matrix
    /// (Bockelman &amp; Eisenstadt, IEEE Trans. MTT, 1995).
    /// </summary>
    public static MixedMode4Port SingleEndedToMixedMode(
        Mat<Complex> s4,
        DifferentialPortPairing pairing = DifferentialPortPairing.NearFarPairs)
    {
        if (s4.RowCount != 4 || s4.ColCount != 4)
            throw new ArgumentException("4x4", nameof(s4));

        var m = BuildMixedModeTransform(pairing);
        var tmp = new Mat<Complex>(4, 4);
        var full = new Mat<Complex>(4, 4);

        // tmp = M * s4
        for (int i = 0; i < 4; i++)
        for (int j = 0; j < 4; j++)
        {
            Complex sum = Complex.Zero;
            for (int k = 0; k < 4; k++)
                sum += m[i, k] * s4[k, j];
            tmp[i, j] = sum;
        }

        // full = tmp * M^T
        for (int i = 0; i < 4; i++)
        for (int j = 0; j < 4; j++)
        {
            Complex sum = Complex.Zero;
            for (int k = 0; k < 4; k++)
                sum += tmp[i, k] * m[j, k];
            full[i, j] = sum;
        }

        return new MixedMode4Port(
            full,
            Extract2x2(full, 0, 0),
            Extract2x2(full, 0, 2),
            Extract2x2(full, 2, 0),
            Extract2x2(full, 2, 2));
    }

    /// <summary>
    /// Exact inverse of <see cref="SingleEndedToMixedMode"/>: <c>S_se = Mᵀ · S_mm · M</c>.
    /// </summary>
    public static Mat<Complex> MixedModeToSingleEnded(
        Mat<Complex> sMixed,
        DifferentialPortPairing pairing = DifferentialPortPairing.NearFarPairs)
    {
        if (sMixed.RowCount != 4 || sMixed.ColCount != 4)
            throw new ArgumentException("4x4", nameof(sMixed));

        var m = BuildMixedModeTransform(pairing);
        var tmp = new Mat<Complex>(4, 4);
        var s4 = new Mat<Complex>(4, 4);

        // tmp = M^T * sMixed
        for (int i = 0; i < 4; i++)
        for (int j = 0; j < 4; j++)
        {
            Complex sum = Complex.Zero;
            for (int k = 0; k < 4; k++)
                sum += m[k, i] * sMixed[k, j];
            tmp[i, j] = sum;
        }

        // s4 = tmp * M
        for (int i = 0; i < 4; i++)
        for (int j = 0; j < 4; j++)
        {
            Complex sum = Complex.Zero;
            for (int k = 0; k < 4; k++)
                sum += tmp[i, k] * m[k, j];
            s4[i, j] = sum;
        }

        return s4;
    }

    /// <summary>
    /// Converts a 4-port single-ended <see cref="SNP"/> into a 4-port mixed-mode <see cref="SNP"/>
    /// ordered <c>[d1, d2, c1, c2]</c>.
    /// </summary>
    public static SNP SingleEndedToMixedMode(
        SNP snp,
        DifferentialPortPairing pairing = DifferentialPortPairing.NearFarPairs)
    {
        ArgumentNullException.ThrowIfNull(snp);
        if (snp.Matrices.Length == 0 || snp.Matrices[0].RowCount != 4 || snp.Matrices[0].ColCount != 4)
            throw new ArgumentException("4-port", nameof(snp));

        snp = ToOneReference(snp);
        var mats = new Mat<Complex>[snp.Matrices.Length];
        for (int i = 0; i < snp.Matrices.Length; i++)
            mats[i] = SingleEndedToMixedMode(snp.Matrices[i], pairing).Full;

        return new SNP((double[])snp.Frequencies.Clone(), mats, MatrixType.S, snp.Format, snp.Z0);
    }

    private static double[,] BuildMixedModeTransform(DifferentialPortPairing pairing)
    {
        var m = new double[4, 4];
        double s = InvSqrt2;
        if (pairing == DifferentialPortPairing.NearFarPairs)
        {
            // d1 = (p0 - p2)/sqrt(2), d2 = (p1 - p3)/sqrt(2)
            // c1 = (p0 + p2)/sqrt(2), c2 = (p1 + p3)/sqrt(2)
            m[0, 0] = +s; m[0, 2] = -s;
            m[1, 1] = +s; m[1, 3] = -s;
            m[2, 0] = +s; m[2, 2] = +s;
            m[3, 1] = +s; m[3, 3] = +s;
        }
        else
        {
            // d1 = (p0 - p1)/sqrt(2), d2 = (p2 - p3)/sqrt(2)
            // c1 = (p0 + p1)/sqrt(2), c2 = (p2 + p3)/sqrt(2)
            m[0, 0] = +s; m[0, 1] = -s;
            m[1, 2] = +s; m[1, 3] = -s;
            m[2, 0] = +s; m[2, 1] = +s;
            m[3, 2] = +s; m[3, 3] = +s;
        }
        return m;
    }

    private static Mat<Complex> Extract2x2(Mat<Complex> m, int r0, int c0)
    {
        var b = new Mat<Complex>(2, 2);
        b[0, 0] = m[r0,     c0];
        b[0, 1] = m[r0,     c0 + 1];
        b[1, 0] = m[r0 + 1, c0];
        b[1, 1] = m[r0 + 1, c0 + 1];
        return b;
    }
}
