// ================================================================
//  VersusResolver.cs  —  Resolves the X side of a "Y vs X" trace to
//  the real-valued array the plot uses as its X coordinates.
//
//  The X side is an ORDINARY trace spec, resolved with the ordinary
//  parsers:
//    • single-cube shorthand  → CubeTraceSpecParser + the cube slicer
//    • anything else          → TraceExpression (element-wise)
//
//  Role inheritance: an X side written BARE (no brackets) adopts the Y
//  side's axis roles BY AXIS NAME — X, family, and pinned index alike —
//  so "Gain[:, ~] vs Pout" means what it reads as. A bracketed X side is
//  taken exactly as typed and must be congruent with the Y side.
//
//  Samples are paired by the VALUE on a shared axis, never by its index alone: two cubes of one run
//  can carry the same axis on different grids (an envelope's full time record and the memory cloud
//  that starts after settling and keeps every m-th sample).
//
//  X must be REAL: a complex slice needs a transform that lands on the
//  real line (dB20/dB10/dB/mag/phase/real/imag). Cube VALUES carry no
//  unit anywhere in the data model (only axes do), so a versus X axis
//  has no unit — its label is the X spec text itself.
// ================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using RfCore.Data;

namespace CircuitRF.Render.DataDisplay;

internal static class VersusResolver
{
    /// <summary>Resolves a single (non-family) X side to a rank-1 real array.</summary>
    internal static bool TryResolveX(
        string       xSpec,
        DataSet      ds,
        AxisSlice[]? ySlice,
        IReadOnlyList<Axis>? yAxes,
        out double[] xValues,
        out Axis?    xSweep,
        out string   error)
    {
        xValues = Array.Empty<double>();
        xSweep  = null;
        error   = "";
        if (UnresolvedAlias(xSpec, out error)) return false;

        if (TryParseSingleCube(xSpec, ds, ySlice, yAxes, out var cube, out var slice, out var transform, out error))
        {
            var args = BuildArgs(cube!, slice!, familyIndex: -1, out int xDim, out _);
            if (xDim < 0)
            {
                error = $"X side '{xSpec}' has no swept axis — one axis must be ':'.";
                return false;
            }
            var res = cube![args];
            if (!res.IsCube || res.Cube!.Rank != 1)
            {
                error = $"X side '{xSpec}' did not yield a single swept curve.";
                return false;
            }
            xSweep = res.Cube!.Axes[0];
            return TryToReal(res.Cube!, transform, xSpec, out xValues, out error);
        }
        if (!string.IsNullOrEmpty(error)) return false;

        // Multi-cube expression X side.
        if (!TraceExpression.TryEvaluate(xSpec, ds, PlotType.Rect,
                out var xv, out var cz, out var rv, out _, out _, out _, out var exprErr))
        {
            error = exprErr;
            return false;
        }
        _ = xv;
        if (rv is null)
        {
            if (cz is null) { error = $"X side '{xSpec}' produced no values."; return false; }
            error = ComplexXMessage(xSpec);
            return false;
        }
        xValues = rv;
        return true;
    }

    /// <summary>
    /// Resolves the X side of a FAMILY trace: one X array per curve, because a versus family's X
    /// data genuinely differs per curve (Pout at 2.0 GHz is not Pout at 2.4 GHz). A curve is drawn for each family value
    /// both sides hold, at most <paramref name="maxCurves"/>; <paramref name="yIndices"/> says which of the Y side's they are.
    /// </summary>
    internal static bool TryResolveXFamily(
        string          xSpec,
        DataSet         ds,
        AxisSlice[]?    ySlice,
        IReadOnlyList<Axis> yAxes,
        Axis            familyAxis,
        int             maxCurves,
        out List<int>   yIndices,
        out List<double[]> perCurveX,
        out Axis?       xSweep,
        out string      error)
    {
        yIndices  = new List<int>();
        perCurveX = new List<double[]>();
        xSweep    = null;
        error     = "";
        string familyAxisName = familyAxis.Name;
        if (UnresolvedAlias(xSpec, out error)) return false;

        if (!TryParseSingleCube(xSpec, ds, ySlice, yAxes, out var cube, out var slice, out var transform, out error))
        {
            if (string.IsNullOrEmpty(error))
                error = $"X side '{xSpec}' must be a single-cube spec to follow a family "
                      + $"(a multi-cube expression cannot iterate '{familyAxisName}').";
            return false;
        }

        // The X side must iterate the SAME family axis, by name.
        var famSlice = Array.Find(slice!, s => s.Role == AxisRole.FamilyIterate);
        if (famSlice.AxisName is null || !string.Equals(famSlice.AxisName, familyAxisName, StringComparison.Ordinal))
        {
            error = $"'{xSpec}': both sides must iterate the same family axis ('{familyAxisName}').";
            return false;
        }

        var xFamily = cube!.Axes.First(a => string.Equals(a.Name, familyAxisName, StringComparison.Ordinal));
        var match = MatchByValue(familyAxis, xFamily);
        for (int k = 0; k < familyAxis.Length && yIndices.Count < maxCurves; k++)
        {
            int xk = match is null ? k : match[k];
            if (xk < 0) continue;
            var args = BuildArgs(cube!, slice!, familyIndex: xk, out int xDim, out int fDim);
            if (xDim < 0 || fDim < 0)
            {
                error = $"X side '{xSpec}' needs one swept axis (':') alongside the family ('~').";
                return false;
            }
            var res = cube![args];
            if (!res.IsCube || res.Cube!.Rank != 1)
            {
                error = $"X side '{xSpec}' did not yield a single swept curve.";
                return false;
            }
            if (!TryToReal(res.Cube!, transform, xSpec, out var xs, out error)) return false;
            xSweep ??= res.Cube!.Axes[0];
            yIndices.Add(k);
            perCurveX.Add(xs);
        }
        if (yIndices.Count == 0)
        {
            error = $"'{xSpec}' and the Y side have no value of '{familyAxisName}' in common.";
            return false;
        }
        return true;
    }

    /// <summary>
    /// For each entry of <paramref name="y"/>, the entry of <paramref name="x"/> with the same value (the same label, when
    /// both are labelled), or −1. Null when the two axes are the same, entry for entry.
    /// </summary>
    internal static int[]? MatchByValue(Axis y, Axis x)
    {
        if (y.Labels is { } yl && x.Labels is { } xl)
        {
            if (yl.AsSpan().SequenceEqual(xl)) return null;
            return [.. yl.Select(l => Array.IndexOf(xl, l))];
        }
        if (y.Length == x.Length && !Enumerable.Range(0, y.Length).Any(i => !Same(y.Values[i], x.Values[i]))) return null;

        // Sorted copies, since a swept list need not be in order
        int[] order = [.. Enumerable.Range(0, x.Length).OrderBy(i => x.Values[i])];
        double[] sorted = [.. order.Select(i => x.Values[i])];
        var match = new int[y.Length];
        for (int i = 0; i < y.Length; i++)
        {
            int at = Array.BinarySearch(sorted, y.Values[i]);
            if (at < 0) at = ~at;
            match[i] = at < sorted.Length && Same(sorted[at], y.Values[i]) ? order[at]
                     : at > 0 && Same(sorted[at - 1], y.Values[i]) ? order[at - 1] : -1;
        }
        return match;

        static bool Same(double a, double b) => a == b || Math.Abs(a - b) <= 1e-9 * Math.Max(Math.Abs(a), Math.Abs(b));
    }

    /// <summary>
    /// The samples two sweeps of one axis share, when they hold different counts and one is a part of the other: a record
    /// and its thinned copy. False when they are not that, which the count gate then reports.
    /// </summary>
    internal static bool TryAlignSweeps(Axis? y, Axis? x, out int[] yKeep, out int[] xKeep)
    {
        yKeep = xKeep = [];
        if (y is null || x is null || y.Length == x.Length || !string.Equals(y.Name, x.Name, StringComparison.Ordinal)
            || MatchByValue(y, x) is not { } match) return false;
        yKeep = [.. Enumerable.Range(0, match.Length).Where(i => match[i] >= 0)];
        if (yKeep.Length != Math.Min(y.Length, x.Length)) return false;
        xKeep = [.. yKeep.Select(i => match[i])];
        return xKeep.Distinct().Count() == xKeep.Length;
    }

    /// <summary><paramref name="values"/> at <paramref name="keep"/>.</summary>
    internal static T[]? Pick<T>(T[]? values, int[] keep) => values is null ? null : [.. keep.Select(i => values[i])];

    internal static Axis Pick(Axis axis, int[] keep) => new(axis.Name, Pick(axis.Values, keep)!, axis.Unit, Pick(axis.Labels, keep));

    /// <summary>Point-count gate — the rule that keeps a versus trace honest (and is what makes a
    /// cross-source X safe). Returns false with the message the card shows under the spec box.</summary>
    internal static bool CountsAgree(string xSpec, string ySpec, int xN, int yN, out string error)
    {
        if (xN == yN) { error = ""; return true; }
        error = $"'{ySpec} vs {xSpec}': X has {xN} point(s), Y has {yN} — "
              + "both sides must slice the same swept axis.";
        return false;
    }

    // ---------------------------------------------------------------
    //  Internals
    // ---------------------------------------------------------------

    /// <summary>
    /// Parses the X side as a single-cube spec, inheriting the Y side's roles when it is written
    /// bare. Returns false with an EMPTY error when the text is not a single-cube spec at all
    /// (the caller then tries the expression path), and false with a message on a real failure.
    /// </summary>
    private static bool TryParseSingleCube(
        string           xSpec,
        DataSet          ds,
        AxisSlice[]?     ySlice,
        IReadOnlyList<Axis>? yAxes,
        out DataCube?    cube,
        out AxisSlice[]? slice,
        out CubeTransform transform,
        out string       error)
    {
        cube = null; slice = null; transform = CubeTransform.None; error = "";

        // Bare X side (no brackets) → the cube by name, with the Y side's roles inherited by axis
        // name. Its own whole-cube reading is never used, so it is not asked for: on three or more
        // axes that reading is not one X, and asking for it sent "Pout" down the expression path,
        // which refused it as "more than one X axis".
        if (!xSpec.Contains('[') && ySlice is { Length: > 0 }
            && CubeTraceSpecParser.TryParseBareName(xSpec, ds, out var bareName, out var bareTransform))
        {
            cube      = ds[bareName];
            transform = bareTransform;
            slice     = InheritRoles(cube, ySlice, yAxes, xSpec, out error);
            return error.Length == 0;
        }

        if (!CubeTraceSpecParser.TryParse(xSpec, ds, out var cubeName, out var parsed, out transform, out var parseErr))
        {
            // A bracketed spec that failed to parse is a genuine error; a bare name that is simply
            // not a cube may still be a valid expression, so leave the error empty for the caller.
            if (xSpec.Contains('[')) error = parseErr;
            return false;
        }
        cube = ds[cubeName];
        slice = parsed ?? Array.Empty<AxisSlice>();

        if (slice.Length != cube.Rank)
        {
            error = $"X side '{xSpec}': expected {cube.Rank} axis token(s), got {slice.Length}.";
            return false;
        }
        return true;
    }

    /// <summary>Copies the Y side's role (and pinned VALUE) onto every X axis of the same NAME;
    /// an axis the Y side does not have is pinned at its first entry.</summary>
    private static AxisSlice[] InheritRoles(DataCube cube, AxisSlice[] ySlice, IReadOnlyList<Axis>? yAxes, string xSpec, out string error)
    {
        error = "";
        var slice = new AxisSlice[cube.Rank];
        for (int d = 0; d < cube.Rank; d++)
        {
            var ax = cube.Axes[d];
            AxisSlice? match = null;
            foreach (var s in ySlice)
                if (string.Equals(s.AxisName, ax.Name, StringComparison.Ordinal)) { match = s; break; }

            if (match is { } m && m.Role != AxisRole.PinToIndex)
                slice[d] = new AxisSlice(ax.Name, m.Role, 0);
            else
            {
                int idx = match?.Index ?? 0;
                if (match is not null && yAxes?.FirstOrDefault(a => string.Equals(a.Name, ax.Name, StringComparison.Ordinal)) is { Length: > 0 } yAxis)
                {
                    int yIdx = Math.Clamp(idx, 0, yAxis.Length - 1);
                    idx = MatchByValue(yAxis, ax) is { } byValue ? byValue[yIdx] : yIdx;
                    if (idx < 0)
                        error = $"'{xSpec}' has no value at {ax.Name} = "
                              + $"{yAxis.Labels?[yIdx] ?? yAxis.Values[yIdx].ToString("G6", System.Globalization.CultureInfo.InvariantCulture)}.";
                }
                idx = Math.Clamp(idx, 0, Math.Max(0, ax.Length - 1));
                string lbl = ax.Labels is { Length: > 0 } L && idx < L.Length ? L[idx] : "";
                slice[d] = new AxisSlice(ax.Name, AxisRole.PinToIndex, idx, Label: lbl);
            }
        }
        return slice;
    }

    /// <summary>Builds the cube indexer args for one slice, optionally pinning the family axis to
    /// <paramref name="familyIndex"/>. Reports which dims carried the X and family roles.</summary>
    private static object[] BuildArgs(DataCube cube, AxisSlice[] slice, int familyIndex,
                                      out int xDim, out int fDim)
    {
        xDim = -1; fDim = -1;
        var args = new object[cube.Rank];
        for (int d = 0; d < cube.Rank; d++)
        {
            var ax = cube.Axes[d];
            AxisSlice s = default;
            bool found = false;
            foreach (var sl in slice)
                if (string.Equals(sl.AxisName, ax.Name, StringComparison.Ordinal)) { s = sl; found = true; break; }

            if (found && s.Role == AxisRole.KeepAsX)
            {
                args[d] = s.IsNarrowedRange ? new Range(s.RangeStart, s.RangeEndExclusive) : Range.All;
                xDim = d;
            }
            else if (found && s.Role == AxisRole.FamilyIterate)
            {
                fDim = d;
                args[d] = familyIndex >= 0 ? Math.Clamp(familyIndex, 0, Math.Max(0, ax.Length - 1)) : 0;
            }
            else
            {
                args[d] = Math.Clamp(found ? s.Index : 0, 0, Math.Max(0, ax.Length - 1));
            }
        }
        return args;
    }

    /// <summary>Maps a rank-1 slice to real X values through the X side's own transform.</summary>
    private static bool TryToReal(DataCube sliced, CubeTransform transform, string xSpec,
                                  out double[] values, out string error)
    {
        error = "";
        if (sliced.DataKind == DataKind.Real)
        {
            var raw = sliced.RealValues;
            values = transform switch
            {
                CubeTransform.dB20 => raw.Select(v => DbFloor.Db20(Math.Abs(v))).ToArray(),
                CubeTransform.dB10 or CubeTransform.dB
                                   => raw.Select(v => DbFloor.Db10(Math.Abs(v))).ToArray(),
                CubeTransform.Mag  => raw.Select(Math.Abs).ToArray(),
                CubeTransform.Real => raw,
                CubeTransform.Imag => raw.Select(_ => 0.0).ToArray(),
                _                  => raw,
            };
            return true;
        }

        var cz = sliced.ComplexValues;
        switch (transform)
        {
            case CubeTransform.dB20:
                values = cz.Select(z => DbFloor.Db20(z.Magnitude)).ToArray(); return true;
            case CubeTransform.dB10:
            case CubeTransform.dB:
                values = cz.Select(z => DbFloor.Db10(z.Magnitude)).ToArray(); return true;
            case CubeTransform.Mag:
                values = cz.Select(z => z.Magnitude).ToArray(); return true;
            case CubeTransform.Phase:
                values = cz.Select(z => z.Phase * 180.0 / Math.PI).ToArray(); return true;
            case CubeTransform.Real:
                values = cz.Select(z => z.Real).ToArray(); return true;
            case CubeTransform.Imag:
                values = cz.Select(z => z.Imaginary).ToArray(); return true;
            default:
                values = Array.Empty<double>();
                error  = ComplexXMessage(xSpec);
                return false;
        }
    }

    /// <summary>
    /// An <c>alias::Cube</c> prefix that survives to the resolver means the card could NOT match the
    /// alias to a loaded dataset (it strips the prefix when it can). Reporting it here — rather than
    /// at the point of typing — keeps ONE error path: the card's own message would otherwise be
    /// overwritten by the resolve that follows every edit.
    /// </summary>
    private static bool UnresolvedAlias(string xSpec, out string error)
    {
        int sep = xSpec.IndexOf("::", StringComparison.Ordinal);
        if (sep < 0) { error = ""; return false; }
        error = $"No loaded data source named '{xSpec[..sep].Trim()}'.";
        return true;
    }

    private static string ComplexXMessage(string xSpec) =>
        $"X side '{xSpec}' is complex — the X axis must be real. "
      + "Wrap it in mag(), real(), dB20(), …";
}
