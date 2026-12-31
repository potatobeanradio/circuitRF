// The plots a drive-up bench opens with: a Data Display on the bench's own result, placed beside it.
using System.Text.Json.Nodes;

namespace CircuitRF.PaDesign;

/// <summary>A drive-up's Data Display: gain and AM/PM against output power, efficiency against output power, and output
/// against input power, one curve per frequency.</summary>
public static class BenchDisplay
{
    public static string DriveUp(string bench)
    {
        var plots = new JsonArray(
            Plot(0, 0, "Gain and AM/PM", "Pout (dBm)", "Gain (dB)", "AM/PM (deg)",
                Trace(bench, "Gain_dB", "Pout_dBm", 12, false, "Gain"), Trace(bench, "AMPM_deg", "Pout_dBm", 1, true, "AM/PM")),
            Plot(540, 0, "Drain efficiency", "Pout (dBm)", "Efficiency (%)", "", Trace(bench, "Eff_pct", "Pout_dBm", 12, false, "Efficiency")),
            Plot(0, 380, "Output power", "Pin (dBm)", "Pout (dBm)", "", Trace(bench, "Pout_dBm", "Pin_dBm", 12, false, "Pout")));
        return new JsonObject
        {
            ["FormatVersion"] = 2, ["SelectedDataSource"] = bench + ".npy", ["SourceAliases"] = new JsonObject(),
            ["Tabs"] = new JsonArray(new JsonObject { ["Name"] = "Drive-up", ["ZoomLevel"] = 1, ["ViewOffsetX"] = 0, ["ViewOffsetY"] = 0, ["Plots"] = plots }),
            ["ActiveTabIndex"] = 0,
        }.ToJsonString();
    }

    /// <summary>The bias sweep: the gain against the output power, a curve for each quiescent current; and the third-order products of two tones, beside it.</summary>
    public static string Bias(string bench, bool tones, string gate)
    {
        var plots = tones
            ? new JsonArray(Plot(0, 0, "Two tones", "Average Pout (dBm)", "IM3 (dBc)", "", Trace(bench, "IM3L_dBc", "Pout_dBm", 12, false, "IM3, lower", gate), Trace(bench, "IM3U_dBc", "Pout_dBm", 1, false, "IM3, upper", gate)))
            : new JsonArray(Plot(0, 0, "Gain", "Pout (dBm)", "Gain (dB)", "", Trace(bench, "Gain_dB", "Pout_dBm", 12, false, "Gain", gate)),
                Plot(540, 0, "Drain efficiency", "Pout (dBm)", "Efficiency (%)", "", Trace(bench, "Eff_pct", "Pout_dBm", 12, false, "Efficiency", gate)));
        return new JsonObject
        {
            ["FormatVersion"] = 2, ["SelectedDataSource"] = bench + ".npy", ["SourceAliases"] = new JsonObject(),
            ["Tabs"] = new JsonArray(new JsonObject { ["Name"] = "Bias", ["ZoomLevel"] = 1, ["ViewOffsetX"] = 0, ["ViewOffsetY"] = 0, ["Plots"] = plots }),
            ["ActiveTabIndex"] = 0,
        }.ToJsonString();
    }

    private static JsonObject Plot(double left, double top, string title, string x, string y, string y2, params JsonObject[] traces) => new()
    {
        ["Left"] = left, ["Top"] = top, ["Width"] = 520, ["Height"] = 360, ["PlotType"] = "Rect", ["FreqUnit"] = "GHz",
        ["CustomTitle"] = title, ["CustomTitleOn"] = true, ["CustomXLabel"] = x, ["CustomXLabelOn"] = true,
        ["CustomYLabel"] = y, ["CustomYLabelOn"] = true, ["CustomY2Label"] = y2, ["CustomY2LabelOn"] = y2.Length > 0,
        ["FontSize"] = 12, ["Traces"] = new JsonArray([.. traces.Select(t => (JsonNode)t)]),
    };

    private static JsonObject Trace(string bench, string cube, string against, int color, bool right, string label, string family = "RFfreq") => new()
    {
        ["SourcePath"] = bench + ".npy", ["MatrixType"] = "S", ["Derived"] = "None", ["YAxis"] = "Db", ["UseSecondaryAxis"] = right,
        ["Z0"] = "50", ["CubeName"] = cube, ["CubeSlice"] = new JsonArray(Axis(family, "FamilyIterate"), Axis("vn", "KeepAsX")),
        ["CubeTransform"] = "None", ["XSpec"] = against, ["Label"] = label,
        ["Properties"] = new JsonObject
        {
            ["LineEnabled"] = true, ["LineWidth"] = 1, ["LineColorIndex"] = color, ["LineType"] = "Solid",
            ["MarkerEnabled"] = false, ["MarkerSize"] = 1.5, ["MarkerColorIndex"] = color, ["MarkerType"] = "Circle",
        },
        ["Markers"] = new JsonArray(),
    };

    private static JsonObject Axis(string name, string role) => new()
    { ["AxisName"] = name, ["Role"] = role, ["Index"] = 0, ["RangeStart"] = 0, ["RangeEndExclusive"] = -1, ["Label"] = "" };
}
