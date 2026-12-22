using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using RfCore.Data;

namespace CircuitRF.Engine.Dpd;

/// <summary>
/// A parametric sweep around a dpd analysis: its points made stackable. Each point sets its own drive, rate, model and number of
/// learning iterations, so the same cube can come back on a different axis. One axis is taken for all of them:
/// <list type="bullet">
/// <item><c>freq</c> and <c>Pin_inst</c>: every point read onto one common grid (linear between its own samples, NaN outside them);</item>
/// <item>an index axis (iteration, term, tap, candidate): the longest, the shorter points NaN beyond their end;</item>
/// <item>a cube only some points have (a network has no coefficient list): NaN where it is missing.</item>
/// </list>
/// The stack keeps one copy of each <c>__Dpd…</c> scalar, as metadata, so each is also given as a swept cube without the
/// underscores (<c>DpdPcomp_dBm</c>, <c>DpdCoeffs</c>, …).
/// </summary>
internal static class DpdStack
{
    /// <summary><paramref name="points"/> with every cube on axes all points share; a null (failed) point stays null.</summary>
    public static List<DataSet> Align(IReadOnlyList<DataSet?> points)
    {
        var live = points.Where(p => p is not null).Select(p => WithScalars(p!)).ToList();
        if (live.Count == 0) return [.. points.Select(p => p!)];
        var names = new List<string>();
        foreach (var p in live) foreach (var k in p.Cubes.Keys) if (!names.Contains(k)) names.Add(k);

        var outs = live.Select(_ => new DataSet()).ToList();
        foreach (string name in names)
        {
            if (name.StartsWith("__", StringComparison.Ordinal))
            {
                var first = live.First(p => p.Contains(name))[name];
                for (int i = 0; i < live.Count; i++) outs[i].Add(name, live[i].Contains(name) ? live[i][name] : first);
                continue;
            }
            var have = live.Where(p => p.Contains(name)).Select(p => p[name]).ToList();
            var model = have[0];
            if (have.Any(c => c.Rank != model.Rank || c.DataKind != model.DataKind)) continue;      // not one quantity: left out
            var axes = new Axis[model.Rank];
            for (int d = 0; d < model.Rank; d++) axes[d] = Common([.. have.Select(c => c.Axes[d])]);
            for (int i = 0; i < live.Count; i++)
                outs[i].Add(name, live[i].Contains(name) ? Onto(live[i][name], axes) : Empty(model, axes));
        }
        int next = 0;
        return [.. points.Select(p => p is null ? null! : outs[next++])];
    }

    private static DataSet WithScalars(DataSet p)
    {
        var ds = new DataSet();
        foreach (var (k, c) in p.Cubes)
        {
            ds.Add(k, c);
            if (k.StartsWith("__Dpd", StringComparison.Ordinal) && c.BufferLength == 1 && c.DataKind == DataKind.Real) ds.Add(k[2..], c);
        }
        return ds;
    }

    private static bool OnGrid(Axis a) => a.Name is "freq" or "Pin_inst";

    private static Axis Common(Axis[] all)
    {
        var f = all[0];
        if (all.All(a => a.Length == f.Length && a.Values.SequenceEqual(f.Values))) return f;
        if (OnGrid(f))
        {
            // the finest spacing over the whole span the points cover
            double lo = all.Min(a => a.Values[0]), hi = all.Max(a => a.Values[^1]);
            double step = all.Min(a => (a.Values[^1] - a.Values[0]) / Math.Max(1, a.Length - 1));
            int n = (int)Math.Min(1 << 16, Math.Ceiling((hi - lo) / step - 1e-6) + 1);
            return new Axis(f.Name, [.. Enumerable.Range(0, n).Select(i => lo + (hi - lo) * i / Math.Max(1, n - 1))], f.Unit);
        }
        var longest = all.MaxBy(a => a.Length)!;
        return longest;
    }

    private static DataCube Empty(DataCube like, Axis[] axes)
    {
        int n = axes.Aggregate(1, (p, a) => p * a.Length);
        return like.DataKind == DataKind.Complex
            ? new DataCube(axes, Enumerable.Repeat(new Complex(double.NaN, double.NaN), n).ToArray()) { Unit = like.Unit }
            : new DataCube(axes, Enumerable.Repeat(double.NaN, n).ToArray()) { Unit = like.Unit };
    }

    private static DataCube Onto(DataCube c, Axis[] axes)
    {
        if (Enumerable.Range(0, c.Rank).All(d => ReferenceEquals(c.Axes[d], axes[d]) ||
                                                 (c.Axes[d].Length == axes[d].Length && c.Axes[d].Values.SequenceEqual(axes[d].Values)))) return c;
        // per axis: the two source samples a target element reads and the weight of the second (-1 = outside)
        var map = new (int A, int B, double W)[c.Rank][];
        for (int d = 0; d < c.Rank; d++)
        {
            var src = c.Axes[d].Values; var dst = axes[d].Values;
            map[d] = new (int, int, double)[dst.Length];
            bool grid = OnGrid(axes[d]);
            for (int i = 0; i < dst.Length; i++)
            {
                if (!grid) { map[d][i] = i < src.Length ? (i, i, 0) : (-1, -1, 0); continue; }
                double tol = src.Length > 1 ? 1e-6 * (src[1] - src[0]) : 1e-12;
                if (dst[i] < src[0] - tol || dst[i] > src[^1] + tol) { map[d][i] = (-1, -1, 0); continue; }
                int k = Array.BinarySearch(src, dst[i]);
                if (k >= 0) { map[d][i] = (k, k, 0); continue; }
                int b = Math.Clamp(~k, 1, Math.Max(1, src.Length - 1)), a = b - 1;
                map[d][i] = src.Length < 2 ? (0, 0, 0) : (a, b, Math.Clamp((dst[i] - src[a]) / (src[b] - src[a]), 0, 1));
            }
        }
        var outCube = Empty(c, axes);
        var stride = new int[c.Rank];
        for (int d = c.Rank - 1, s = 1; d >= 0; d--) { stride[d] = s; s *= c.Axes[d].Length; }
        bool cx = c.DataKind == DataKind.Complex;
        var re = cx ? null : c.RealValues; var im = cx ? c.ComplexValues : null;
        int total = axes.Aggregate(1, (p, a) => p * a.Length);
        var rOut = cx ? null : new double[total]; var cOut = cx ? new Complex[total] : null;
        var idx = new int[c.Rank];
        for (int t = 0; t < total; t++)
        {
            for (int d = c.Rank - 1, rem = t; d >= 0; d--) { idx[d] = rem % axes[d].Length; rem /= axes[d].Length; }
            Complex v = Read(0, 0);
            if (cx) cOut![t] = v; else rOut![t] = v.Real;
        }
        return cx ? new DataCube(axes, cOut!) { Unit = outCube.Unit } : new DataCube(axes, rOut!) { Unit = outCube.Unit };

        Complex Read(int d, int at)
        {
            if (d == c.Rank) return cx ? im![at] : new Complex(re![at], 0);
            var (a, b, w) = map[d][idx[d]];
            if (a < 0) return new Complex(double.NaN, double.NaN);
            var va = Read(d + 1, at + a * stride[d]);
            return w == 0 ? va : va * (1 - w) + Read(d + 1, at + b * stride[d]) * w;
        }
    }
}
