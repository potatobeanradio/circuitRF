// ================================================================
//  AcPreset.cs  —  an AC run's response, in one action (brief VCK-4 R-vck4-4)
//
//  Two plots of an AC result: the magnitude in dB and the phase in degrees of the first labelled net's V[freq, node], against frequency
//  on a logarithmic axis. The first labelled net is the one the run lists first among the nets the bench names (every net when none is
//  named). Every trace is an ordinary trace the user can re-point afterwards; nothing here computes a number. A parametric sweep's axes
//  are read at their first point.
// ================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using RfCore.Data;

namespace CircuitRF.Render.DataDisplay;

public static class AcPreset
{
    /// <summary>The preset's name, as the toolbar and the menu say it.</summary>
    public const string Title = "AC";

    /// <summary>The gap the preset leaves between its plots, logical px.</summary>
    public const double Gap = 24;

    /// <summary>The analysis group of <paramref name="ds"/> holding an AC run: a complex <c>V</c> over a frequency and a node axis, with the
    /// operating point <c>OP.V</c> beside it, and no S-parameter cube. Null when there is none.</summary>
    public static string? GroupOf(DataSet? ds)
    {
        if (ds is null) return null;
        foreach (var g in ds.Groups)
        {
            var cubes = ds.CubesIn(g);
            if (!cubes.TryGetValue("V", out var v) || v.DataKind != DataKind.Complex || !cubes.ContainsKey("OP.V") || cubes.ContainsKey("S")) continue;
            if (IndexOf(v, "freq") >= 0 && IndexOf(v, "node") >= 0) return g;
        }
        return null;
    }

    /// <summary>True when <paramref name="ds"/> holds an AC run.</summary>
    public static bool Available(DataSet? ds) => GroupOf(ds) is not null;

    /// <summary>The net the plots read: the first labelled one, else the first recorded.</summary>
    public static int OutputIndex(DataSet ds, string group)
    {
        var cubes = ds.CubesIn(group);
        var names = cubes["V"].Axes[IndexOf(cubes["V"], "node")].Labels ?? [];
        if (cubes.TryGetValue("__LabeledNodes", out var lab) && lab.Axes is [var a] && a.Labels is { Length: > 0 } labels)
        {
            int k = Array.IndexOf(names, labels[0]);
            if (k >= 0) return k;
        }
        return 0;
    }

    /// <summary>The magnitude and the phase of the first labelled net of <paramref name="ds"/>'s AC result, each trace reading
    /// <paramref name="sourceRef"/>, side by side from (0, 0). Empty when there is no AC result.</summary>
    public static IReadOnlyList<PlotContainerConfig> Build(DataSet ds, string sourceRef)
    {
        if (GroupOf(ds) is not { } g) return [];
        var v = ds.CubesIn(g)["V"];
        int fDim = IndexOf(v, "freq"), nDim = IndexOf(v, "node");
        int n = OutputIndex(ds, g);
        string net = v.Axes[nDim].Labels is { } l && n < l.Length ? l[n] : n.ToString();
        string q = string.IsNullOrEmpty(g) ? "" : g + ".";

        var slice = new List<AxisSliceConfig>();
        for (int d = 0; d < v.Rank; d++)
            slice.Add(d == fDim ? new AxisSliceConfig { AxisName = "freq", Role = AxisRole.KeepAsX }
                    : d == nDim ? new AxisSliceConfig { AxisName = "node", Index = n, Label = net }
                    : new AxisSliceConfig { AxisName = v.Axes[d].Name, Index = 0 });
        int color = TraceProperties.LineColorOrder[0];

        PlotContainerConfig Plot(string title, string yLabel, DependentVarFormat format, double left) => new()
        {
            PlotType = PlotType.Rect, Width = 480, Height = 360, Left = left, Top = 0,
            Axes = new AxesConfig { XScale = AxisScale.Log },
            CustomTitle = title, CustomTitleOn = true,
            CustomXLabel = "Frequency (Hz)", CustomXLabelOn = true,
            CustomYLabel = yLabel, CustomYLabelOn = true,
            Traces =
            [
                new TraceConfig
                {
                    SourcePath = sourceRef, CubeName = q + "V", CubeSlice = [.. slice.Select(s => s)], Label = $"V({net})", YAxis = format,
                    Properties = new TracePropertiesConfig { LineColorIndex = color, MarkerColorIndex = color },
                },
            ],
        };
        return [Plot($"|V({net})|", "Magnitude (dB)", DependentVarFormat.Db, 0),
                Plot($"Phase of V({net})", "Phase (deg)", DependentVarFormat.Phase, 480 + Gap)];
    }

    private static int IndexOf(DataCube c, string axis)
    {
        for (int d = 0; d < c.Rank; d++) if (c.Axes[d].Name == axis) return d;
        return -1;
    }
}
