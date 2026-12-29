using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using RfCore;
using RfCore.Data;
using RfCore.Export;

namespace CircuitRF.Render.DataDisplay;

/// <summary>Display-only eye(waveform, ui, phase). Each full two-UI window is its own polyline.</summary>
internal sealed record EyeDiagram(IReadOnlyList<EyeWindows.Window> Windows, string? Unit)
{
    internal static bool IsCall(string expression) =>
        expression.TrimStart().StartsWith("eye(", StringComparison.OrdinalIgnoreCase);

    internal static EyeDiagram? Resolve(DataSet? ds, string expression, out string error)
    {
        if (ds is null) { error = "eye(): no data source."; return null; }

        // The two trailing arguments are literal durations. Leave all commas in the cube
        // slice (including quoted node labels) for the existing trace parser.
        error = "Use eye(waveform, ui, phase), e.g. eye(V[:, 0], 31.25ps, 0).";
        string text = expression.Trim();
        if (!text.EndsWith(')') || text.Length < 6) return null;
        string body = text[4..^1];
        int last = body.LastIndexOf(',');
        if (last < 1) return null;
        int prev = body.LastIndexOf(',', last - 1);
        if (prev < 1 || !Seconds(body[(prev + 1)..last], out double ui)
                     || !Seconds(body[(last + 1)..], out double phase)) return null;
        string source = body[..prev].Trim();
        if (source.Contains('[') && !source.EndsWith(']')) return null;
        if (!CubeTraceSpecParser.TryParse(source, ds, out var name, out var slice, out var transform, out error))
            return null;

        error = "eye(): select one real waveform on a time axis in seconds and pin all other axes.";
        var cube = ds[name];
        if (transform != CubeTransform.None || cube.DataKind != DataKind.Real ||
            slice is null || slice.Length != cube.Rank) return null;
        var args = new object[slice.Length];
        int kept = 0;
        for (int i = 0; i < args.Length; i++)
        {
            var s = slice[i];
            if (s.IsLinked || s.Role == AxisRole.FamilyIterate) return null;
            if (s.Role == AxisRole.PinToIndex) { args[i] = s.Index; continue; }
            if (cube.Axes[i].Name != "time" || cube.Axes[i].Unit != "s") return null;
            args[i] = s.IsNarrowedRange ? new Range(s.RangeStart, s.RangeEndExclusive) : Range.All;
            kept++;
        }
        if (kept != 1) return null;
        var data = cube[args];
        if (!data.IsCube || data.Cube is not { Rank: 1 } wave) return null;
        if (Array.Exists(wave.RealValues, v => Math.Abs(v) > float.MaxValue)) return null;
        if (!EyeWindows.TryFold(wave.Axes[0].Values, wave.RealValues, ui, phase, out var windows, out error))
            return null;

        // Older transient files can omit the cube unit. Use the same vocabulary as readback.
        string quantity = ResultUnits.For(name, cube);
        string? valueUnit = string.IsNullOrWhiteSpace(quantity) || quantity == ResultUnits.Unknown ? null : quantity;
        return new EyeDiagram(windows, valueUnit);
    }

    internal void Bind(Trace trace, FreqUnit unit)
    {
        var xs = new List<double[]>(Windows.Count);
        var ys = new List<(double, string?, Complex[]?, double[]?)>(Windows.Count);
        foreach (var w in Windows)
        {
            xs.Add(w.X);
            ys.Add((w.Index, null, null, w.Y));
        }
        trace.CubeValueUnit = Unit;
        trace.SetFamilyData(xs[0], "Eye phase", "UI", "Window", ys, PlotType.Rect, unit, perCurveX: xs);
    }

    private static bool Seconds(string token, out double value)
    {
        string s = token.Trim();
        double scale = 1;
        if (s.EndsWith('s'))
        {
            s = s[..^1].TrimEnd();
            scale = s.Length == 0 ? 1 : s[^1] switch
            {
                'm' => 1e-3, 'u' or 'µ' => 1e-6, 'n' => 1e-9, 'p' => 1e-12, 'f' => 1e-15, _ => 1,
            };
            if (scale != 1) s = s[..^1];
        }
        if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return false;
        value *= scale;
        return double.IsFinite(value);
    }
}
