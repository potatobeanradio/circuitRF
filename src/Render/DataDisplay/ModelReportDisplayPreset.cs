// ================================================================
//  ModelReportDisplayPreset.cs  —  the Model Validation Report as a
//  Data Display document, and its PDF (brief-modelcomposer-15
//  R-mc15-7a, R-mc15-9)
//
//  One tab per report section that holds data, over the report's own
//  `report.npy` (one group per section, ModelValidationReport.Write):
//
//    Coverage  every data set's bias points, Vgs against Vds, and the PA
//              bias — where the model was fitted and checked;
//    DC        each set's drain current, measured (symbols) against the
//              model, versus its drain voltage;
//    Thermal   the junction-temperature rise against dissipated power,
//              the data's (symbols) against the model's Rth;
//    Charge    each charge's difference from the line integral of the
//              data, % of its range, a family over the shorter axis;
//    C-V       Cgs Cgd Cds Cm against vgs and against vds: the model's
//              curves with the fixed voltage as the legend, the
//              measured points as symbols;
//    S         at each picked bias, S21 in dB (rectangular) and S11/S22
//              (Smith), measured against the model;
//    a class   its loadpull contours (Pout, PAE), the performance
//              summary table (Preset, MXP, MXE are the report's lines;
//              the table is the Data Display's own at the report's
//              compression) and the region of convergence on the Smith
//              chart.
//
//  THIS COMPOSES, IT COMPUTES NOTHING — the DoeDisplayPreset pattern.
//  The window and `model report --pdf` both call WriteDocument and
//  Pdf, so the two PDFs are the same bytes; the PDF is written through
//  PlotComposer and PlotDocumentWriter, the functions `render` uses, as
//  a multi-page document (one page per tab) whose metadata carries no
//  title — so it does not depend on the name it is written under.
//  The PDF opens with the report's card (report.json, beside report.npy:
//  the scorecard, where the model is backed by data, how it was fitted,
//  the data) and heads each tab's page with the conditions that
//  reproduce it — ModelReportPages lays that text out.
//
//  The window's "Open in Data Display" is WritePlotDocument: a plot's
//  DataSet as an `.npy` beside a display that selects it.
// ================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CircuitRF.Design.Modeling;
using RfCore;
using RfCore.Data;
using RfCore.Export;
using RfCore.Loadpull;

namespace CircuitRF.Render.DataDisplay;

public static class ModelReportDisplayPreset
{
    private const double W = 400, H = 290, Gap = 24;

    /// <summary>Where a report folder's display is written: <c>&lt;folder&gt;.cdd</c> beside it.</summary>
    public static string DocumentPath(string reportFolder) => Path.GetFullPath(reportFolder).TrimEnd('/', '\\') + ".cdd";

    /// <summary>The report's sections that hold data — one tab each, in the report's order.</summary>
    public static IReadOnlyList<string> Tabs(ModelReport report) =>
        [.. report.Sections.Where(s => s.Data.Cubes.Count > 0).Select(s => s.Name)];

    /// <summary>
    /// The display of a report whose <c>report.npy</c> is <paramref name="sourceRef"/> (relative to the display), one tab per
    /// section that holds data.
    /// </summary>
    public static DataDisplayConfig Build(ModelReport report, string sourceRef)
    {
        var tabs = new List<TabConfig>();
        foreach (var section in report.Sections.Where(s => s.Data.Cubes.Count > 0))
        {
            string g = Group(section.Name);
            // A model comparison's sections (ModelComparison): S of two models, and a class's differences over the loads.
            var plots = section.Data.Contains("VSWR_S11") ? CompareS(g, sourceRef)
                      : section.Data.Contains("IdT.A") ? CompareDciv(g, sourceRef)
                      : section.Groups.Count > 0 && section.Data.Contains("GammaLoad") ? CompareClass(section.Name, g, sourceRef)
                      : section.Name switch
            {
                "Coverage" => Coverage(section.Data, g, sourceRef),
                "DC" => Dc(section.Data, g, sourceRef),
                "Thermal" => Thermal(g, sourceRef),
                "Charge" => Charge(section.Data, g, sourceRef),
                "C-V" => CapacitanceVoltage(section.Data, g, sourceRef),
                "S" => SParams(section.Data, g, sourceRef),
                "Large signal" => LargeSignal(section.Data, g, sourceRef),
                ModelValidationReport.NoiseSection => Noise(section.Data, g, sourceRef),
                _ when section.Data.Contains("GammaLoad") => Mode(section.Name, g, sourceRef),
                _ => [],
            };
            Layout(plots);
            tabs.Add(new TabConfig { Name = section.Name, Plots = plots });
        }
        return new DataDisplayConfig
        {
            FormatVersion = DataDisplayConfig.CurrentFormatVersion,
            SelectedDataSource = sourceRef,
            Tabs = tabs,
        };
    }

    /// <summary>
    /// Writes the display of <paramref name="report"/>, already written to <paramref name="reportFolder"/>, beside that
    /// folder (<see cref="DocumentPath"/>). Returns its path.
    /// </summary>
    public static string WriteDocument(ModelReport report, string reportFolder)
    {
        string path = DocumentPath(reportFolder);
        string sourceRef = Path.GetFileName(Path.GetFullPath(reportFolder).TrimEnd('/', '\\')) + "/report.npy";
        File.WriteAllText(path, JsonSerializer.Serialize(Build(report, sourceRef), DataDisplayJson.Options));
        return path;
    }

    /// <summary>
    /// Every tab of the display at <paramref name="cddPath"/> as one PDF page each, drawn by <see cref="PlotComposer"/> over the
    /// data its source names — the bytes the window's Export PDF and <c>model report --pdf</c> both write.
    /// </summary>
    public static byte[] Pdf(string cddPath)
    {
        var config = JsonSerializer.Deserialize<DataDisplayConfig>(File.ReadAllText(cddPath), DataDisplayJson.Options)
                     ?? throw new InvalidDataException($"{Path.GetFileName(cddPath)} is not a data display.");
        string source = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(cddPath))!, config.SelectedDataSource ?? ""));
        var sources = new OneSource(source, DataSetImporter.Import(source).DataSet);
        var page = PagePlacement.Letter;
        var current = AppSettings.Current;
        var settings = new AppSettings
        {
            ExportTheme = current.ExportTheme,
            ExportTransparentBackground = current.ExportTransparentBackground,
            MarkerBoxTransparentBackground = current.MarkerBoxTransparentBackground,
            AlwaysDisplayDataSourcePrefix = current.AlwaysDisplayDataSourcePrefix,
        };
        var tabs = new List<(string Name, IReadOnlyList<PlacedPlot> Plots)>();
        foreach (var tab in config.Tabs.Where(t => t.Plots.Count > 0))
        {
            var placed = new List<PlacedPlot>();
            foreach (var pc in tab.Plots)
            {
                var plot = PlotConfigLoader.LoadPlot(pc, sources);
                PlotConfigLoader.ResolveDerived(plot, sources);
                var p = PlotPlacement.Place(plot, pc.Left, pc.Top, pc.Width, pc.Height, pc.FreqUnit, false, _ => null);
                // A Smith chart whose legend names its traces needs no label strip per trace beside it as well.
                if (pc.Legend == LegendPlacement.Below && p.LeftLabelStrips.Count + p.RightLabelStrips.Count > 0)
                    p = new PlacedPlot
                    {
                        Plot = p.Plot, ViewLeft = p.ViewLeft, ViewTop = p.ViewTop, ViewWidth = p.ViewWidth, ViewHeight = p.ViewHeight,
                        LogicalWidth = p.LogicalWidth, MarkerBoxes = p.MarkerBoxes, MarkerTable = p.MarkerTable, ShowFilePrefix = p.ShowFilePrefix,
                        AlwaysShowSource = p.AlwaysShowSource, AliasFor = p.AliasFor, Overlay = p.Overlay,
                    };
                placed.Add(p);
            }
            tabs.Add((tab.Name, placed));
        }
        // The card, when the report wrote one: a folder written before it existed still draws its plots. With a card, a report
        // whose every section is a note (nothing could be compared) is still a document: the scorecard says why.
        string card = Path.Combine(Path.GetDirectoryName(source)!, ReportCard.FileName);
        if (tabs.Count == 0 && !File.Exists(card)) throw new InvalidDataException($"{Path.GetFileName(cddPath)} has no plot to draw.");
        var pages = File.Exists(card)
            ? ModelReportPages.Build(ReportCard.Read(card), tabs, (canvas, plots, p) => PlotComposer.Render(canvas, plots, RenderTheme.Light, settings, p), page)
            : [.. tabs.Select(t => (Action<SkiaSharp.SKCanvas>)(canvas => PlotComposer.Render(canvas, t.Plots, RenderTheme.Light, settings, page)))];
        return PlotDocumentWriter.BuildPdfBytes(pages, page);
    }

    /// <summary>Writes <see cref="Pdf"/> of the display at <paramref name="cddPath"/> to <paramref name="pdfPath"/>, whole or not
    /// at all. Returns the path written.</summary>
    public static string WritePdf(string cddPath, string pdfPath)
    {
        byte[] bytes = Pdf(cddPath);
        pdfPath = Path.GetFullPath(pdfPath);
        Directory.CreateDirectory(Path.GetDirectoryName(pdfPath)!);
        string tmp = pdfPath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, pdfPath, overwrite: true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
        return pdfPath;
    }

    /// <summary>
    /// The window's Open in Data Display (R-mc15-9): <paramref name="data"/> written as <c>&lt;name&gt;.npy</c> in
    /// <paramref name="folder"/>, beside a display <c>&lt;name&gt;.cdd</c> that selects it with one empty plot. Returns the display's path.
    /// </summary>
    public static string WritePlotDocument(DataSet data, string folder, string name)
    {
        Directory.CreateDirectory(folder);
        string stem = string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        string npy = Path.Combine(folder, stem + ".npy");
        using (var fs = File.Create(npy)) DataSetExporter.ExportNpy(data, fs);
        var config = new DataDisplayConfig
        {
            FormatVersion = DataDisplayConfig.CurrentFormatVersion,
            SelectedDataSource = Path.GetFileName(npy),
            Tabs = [new TabConfig { Name = name, Plots = [new PlotContainerConfig { PlotType = PlotType.Rect, Left = Gap, Top = Gap, Width = W, Height = H }] }],
        };
        string cdd = Path.Combine(folder, stem + ".cdd");
        File.WriteAllText(cdd, JsonSerializer.Serialize(config, DataDisplayJson.Options));
        return cdd;
    }

    /// <summary>A section's group in <c>report.npy</c> — ModelValidationReport.Write's own rule.</summary>
    private static string Group(string section) => string.Concat(section.Select(c => char.IsLetterOrDigit(c) ? c : '_'));

    // ── Sections ───────────────────────────────────────────────────────────────────────

    private static List<PlotContainerConfig> Coverage(DataSet ds, string g, string src)
    {
        var point = new[] { new AxisSlice("point", AxisRole.KeepAsX, 0) };
        // One trace per group, its marker the one the page's text names (ReportMarkers).
        var traces = ModelValidationReport.CoverageGroups.Select((x, i) => (x.Group, Colour: i)).Where(x => ds.Contains($"{x.Group}.Vgs"))
            .Select(x => Trace(src, $"{g}.{x.Group}.Vgs", point, x: $"{g}.{x.Group}.Vds", colour: x.Colour, marker: x.Group switch
            {
                "IV fit" => MarkerType.Circle, "CV fit" => MarkerType.Square, "Checked" => MarkerType.Diamond,
                "Large signal" => MarkerType.TriangleUp, _ => MarkerType.Star,
            })).ToArray();
        // Bias grids are dense: the default symbol would merge a column of points into a bar.
        foreach (var t in traces) t.Properties!.MarkerSize = t.CubeName!.EndsWith("PA bias.Vgs", StringComparison.Ordinal) ? 3 : 1.2;
        foreach (var t in traces)
            t.Label = ModelValidationReport.CoverageGroups.First(x => t.CubeName == $"{g}.{x.Group}.Vgs").Group switch
            {
                "IV fit" => "I–V fit", "CV fit" => "C–V fit", "Checked" => "checked only", "Large signal" => "large signal", _ => "PA bias",
            };
        var plot = Rect("Bias points: fitted and checked (device plane)", "Vds (V)", "Vgs (V)", traces);
        plot.Legend = LegendPlacement.Below;
        plot.Width = 2 * W + Gap;
        plot.Height = 1.4 * H;
        return [plot];
    }

    private static List<PlotContainerConfig> Dc(DataSet ds, string g, string src)
    {
        var plots = new List<PlotContainerConfig>();
        foreach (string set in Prefixes(ds, ".Id.meas"))
        {
            string x = ds.Contains($"{set}.Vds") ? "Vds" : "Vdsi";
            var point = new[] { new AxisSlice("point", AxisRole.KeepAsX, 0) };
            // Small symbols, the model's crosses over the measured circles and smaller than them, so both show where they
            // agree (owner, review 5: at the default size the model's symbols hid every measured point).
            var plot = Rect($"DC {set}: Id", $"{x} (V)", "Id (A)",
                Trace(src, $"{g}.{set}.Id.meas", point, x: $"{g}.{set}.{x}", colour: 0, marker: MarkerType.Circle, size: 1.6, label: "measured"),
                Trace(src, $"{g}.{set}.Id.model", point, x: $"{g}.{set}.{x}", colour: 1, marker: MarkerType.Cross, size: 0.9, label: "model"));
            plot.Legend = LegendPlacement.Below;
            plots.Add(plot);
            if (ds.Contains($"{set}.gm.meas")) plots.Add(Gm(ds, g, src, set));
        }
        return plots;
    }

    /// <summary>gm against Vgs at the nominal drain voltage, beside its set's I–V plot.</summary>
    private static PlotContainerConfig Gm(DataSet ds, string g, string src, string set)
    {
        {
            var gp = new[] { new AxisSlice("gmpoint", AxisRole.KeepAsX, 0) };
            double vds = ds[$"{set}.gm.Vds"].RealValues[0];
            var plot = Rect(FormattableString.Invariant($"gm {set} · Vds {vds:G3} V"), "Vgs (V)", "gm (S)",
                Trace(src, $"{g}.{set}.gm.meas", gp, x: $"{g}.{set}.gm.Vgs", colour: 0, marker: MarkerType.Circle, size: 1.6, label: "measured"),
                Trace(src, $"{g}.{set}.gm.model", gp, x: $"{g}.{set}.gm.Vgs", colour: 1, line: true, label: "model"));
            plot.Traces = LinesOnTop(plot.Traces);
            plot.Legend = LegendPlacement.Below;
            return plot;
        }
    }

    private static List<PlotContainerConfig> Thermal(string g, string src)
    {
        var point = new[] { new AxisSlice("point", AxisRole.KeepAsX, 0) };
        return
        [
            Legended(Rect("Junction rise against dissipated power", "P (W)", "Tj − Ta (°C)",
                Trace(src, $"{g}.Rise.data", point, x: $"{g}.P", colour: 0, marker: MarkerType.Circle, size: 2, label: "data"),
                Trace(src, $"{g}.Rise.model", point, x: $"{g}.P", colour: 1, marker: MarkerType.Cross, size: 1.6, label: "model (Rth)"))),
        ];
    }

    private static List<PlotContainerConfig> Charge(DataSet ds, string g, string src)
    {
        var plots = new List<PlotContainerConfig>();
        foreach (string q in new[] { "Qg", "Qd" })
        {
            if (!ds.Contains($"d{q}")) continue;
            var axes = ds[$"d{q}"].Axes;
            bool byVds = axes[1].Length <= axes[0].Length;   // the family runs over the shorter axis
            var slice = byVds
                ? new[] { new AxisSlice("vgs", AxisRole.KeepAsX, 0), new AxisSlice("vds", AxisRole.FamilyIterate, 0) }
                : [new AxisSlice("vgs", AxisRole.FamilyIterate, 0), new AxisSlice("vds", AxisRole.KeepAsX, 0)];
            plots.Add(Rect($"Δ{q}: model against the data's line integral", byVds ? "vgs (V)" : "vds (V)", "% of range",
                Trace(src, $"{g}.d{q}", slice, colour: 0, line: true)));
        }
        return plots;
    }

    private static List<PlotContainerConfig> CapacitanceVoltage(DataSet ds, string g, string src)
    {
        var plots = new List<PlotContainerConfig>();
        foreach (var (tag, swept) in new[] { ("vsVgs", "vgs"), ("vsVds", "vds") })
        {
            string family = swept == "vgs" ? "vds" : "vgs";
            foreach (string c in new[] { "Cgs", "Cgd", "Cds", "Cm" })
            {
                if (!ds.Contains($"{tag}.{c}.model")) continue;
                var traces = new List<TraceConfig>
                {
                    Trace(src, $"{g}.{tag}.{c}.model", [new AxisSlice(family, AxisRole.FamilyIterate, 0), new AxisSlice(swept, AxisRole.KeepAsX, 0)],
                          colour: 0, line: true),
                };
                if (ds.Contains($"{tag}.{c}.meas"))
                    traces.Add(Trace(src, $"{g}.{tag}.{c}.meas", [new AxisSlice("point", AxisRole.KeepAsX, 0)], x: $"{g}.{tag}.{swept}",
                                     colour: 1, marker: MarkerType.Circle));
                plots.Add(Rect($"{c} against {swept}", $"{swept} (V)", $"{c} (F)", [.. traces]));
            }
        }
        return plots;
    }

    private static List<PlotContainerConfig> SParams(DataSet ds, string g, string src)
    {
        var plots = new List<PlotContainerConfig>();
        foreach (string set in Prefixes(ds, ".S.meas"))
        {
            int[] picked = ds.Contains($"{set}.Picked") ? [.. ds[$"{set}.Picked"].RealValues.Select(v => (int)v)] : [0];
            double[] vgs = ds[$"{set}.Vgs"].RealValues, vds = ds[$"{set}.Vds"].RealValues;
            double[] vgsModel = ds.Contains($"{set}.Vgs.model") ? ds[$"{set}.Vgs.model"].RealValues : vgs;
            foreach (int k in picked)
            {
                // Where the model was biased to the measured drain current, its own gate voltage beside the data's.
                string bias = Math.Abs(vgsModel[k] - vgs[k]) >= 5e-4
                    ? FormattableString.Invariant($"Vgs {vgs[k]:G3} V (model {vgsModel[k]:G3} V, same Id), Vds {vds[k]:G3} V")
                    : FormattableString.Invariant($"Vgs {vgs[k]:G3} V, Vds {vds[k]:G3} V");
                AxisSlice[] At(int i, int j) =>
                [
                    new AxisSlice("point", AxisRole.PinToIndex, k), new AxisSlice("freq", AxisRole.KeepAsX, 0),
                    new AxisSlice("i", AxisRole.PinToIndex, i), new AxisSlice("j", AxisRole.PinToIndex, j),
                ];
                // The measured points small and the model's line drawn over them, so the line shows through a dense sweep
                // (owner, review 5); each chart names its traces in a legend, and a Smith chart its frequency span.
                var s21 = Rect($"S21 {set} · {bias}", "freq (GHz)", "dB",
                    Trace(src, $"{g}.{set}.S.meas", At(1, 0), transform: CubeTransform.dB20, colour: 0, marker: MarkerType.Circle, size: 1.5, label: "S21 measured"),
                    Trace(src, $"{g}.{set}.S.model", At(1, 0), transform: CubeTransform.dB20, colour: 1, line: true, label: "S21 model"));
                s21.Traces = LinesOnTop(s21.Traces);
                s21.Legend = LegendPlacement.Below;
                plots.Add(s21);
                var smith = Smith($"S11, S22 {set} · {bias}",
                    Trace(src, $"{g}.{set}.S.meas", At(0, 0), colour: 0, marker: MarkerType.Circle, size: 1.5, label: "S11 measured"),
                    Trace(src, $"{g}.{set}.S.model", At(0, 0), colour: 1, line: true, label: "S11 model"),
                    Trace(src, $"{g}.{set}.S.meas", At(1, 1), colour: 2, marker: MarkerType.Circle, size: 1.5, label: "S22 measured"),
                    Trace(src, $"{g}.{set}.S.model", At(1, 1), colour: 3, line: true, label: "S22 model"));
                smith.Traces = LinesOnTop(smith.Traces);
                smith.Legend = LegendPlacement.Below;
                if (FreqSpan(ds[$"{set}.S.meas"]) is { } span) { smith.CustomXLabel = span; smith.CustomXLabelOn = true; }
                plots.Add(smith);
            }
        }
        return plots;
    }

    /// <summary>KN-3: per measured bias, NFmin and Rn against frequency and Γopt on a Smith chart — measured symbols,
    /// model lines.</summary>
    private static List<PlotContainerConfig> Noise(DataSet ds, string g, string src)
    {
        var plots = new List<PlotContainerConfig>();
        if (!ds.Contains("Vgs")) return plots;
        double[] vgs = ds["Vgs"].RealValues, vds = ds["Vds"].RealValues, n = ds["Fingers"].RealValues, w = ds["UnitWidth"].RealValues;
        double[] id = ds.Contains("Id") ? ds["Id"].RealValues : [.. vgs.Select(_ => double.NaN)];
        AxisSlice[] Freq = [new AxisSlice("freq", AxisRole.KeepAsX, 0)];
        for (int k = 0; k < vgs.Length; k++)
        {
            string bias = (double.IsFinite(id[k]) ? FormattableString.Invariant($"Id {1e3 * id[k]:G3} mA (Vgs {vgs[k]:G3} V), Vds {vds[k]:G3} V")
                                                  : FormattableString.Invariant($"Vgs {vgs[k]:G3} V, Vds {vds[k]:G3} V")) +
                          (n[k] > 0 ? FormattableString.Invariant($", {n[k]:G}x{w[k] * 1e6:G4} µm") : "");
            PlotContainerConfig Pair(PlotContainerConfig p)
            {
                p.Traces = LinesOnTop(p.Traces);
                p.Legend = LegendPlacement.Below;
                return p;
            }
            // The measurement as symbols, then each model present as a line: the report's "model", or a comparison's A and B
            // (a side with no channel noise has no cubes, and so no trace).
            var sides = new[] { ("model", "model", 1), ("A", "A", 1), ("B", "B", 2) }.Where(x => ds.Contains($"b{k}.NFmin.{x.Item1}")).ToList();
            TraceConfig[] Of(string q, string label) =>
            [
                Trace(src, $"{g}.b{k}.{q}.meas", Freq, colour: 0, marker: MarkerType.Circle, size: 1.5, label: $"{label} measured"),
                .. sides.Select(x => Trace(src, $"{g}.b{k}.{q}.{x.Item1}", Freq, colour: x.Item3, line: true, label: $"{label} {x.Item2}")),
            ];
            plots.Add(Pair(Rect($"NFmin · {bias}", "freq (GHz)", "dB", Of("NFmin", "NFmin"))));
            var smith = Pair(Smith($"Γopt · {bias}", Of("Gopt", "Γopt")));
            if (FreqSpan(ds[$"b{k}.Gopt.meas"]) is { } span) { smith.CustomXLabel = span; smith.CustomXLabelOn = true; }
            plots.Add(smith);
            plots.Add(Pair(Rect($"Rn · {bias}", "freq (GHz)", "Ω", Of("Rn", "Rn"))));
        }
        return plots;
    }

    /// <summary>Each power sweep: Pout and Gt, then drain efficiency, against available input power; then Gt, and drain
    /// efficiency and PAE, against output power — each side against its own Pout, as a drive-up is read at a given output
    /// level. Measured symbols, model lines.</summary>
    private static List<PlotContainerConfig> LargeSignal(DataSet ds, string g, string src)
    {
        var plots = new List<PlotContainerConfig>();
        var pin = new[] { new AxisSlice("Pin", AxisRole.KeepAsX, 0) };
        foreach (string set in Prefixes(ds, ".Pout.model"))
        {
            var traces = new List<TraceConfig>();
            void Pair(string q, string name, int colour, bool againstPout = false)
            {
                // Against Pout, each side's quantity is plotted over its own output power, so the measured trace needs it.
                if (ds.Contains($"{set}.{q}.meas") && (!againstPout || ds.Contains($"{set}.Pout.meas")))
                    traces.Add(Trace(src, $"{g}.{set}.{q}.meas", pin, x: againstPout ? $"{g}.{set}.Pout.meas" : null,
                                     colour: colour, marker: MarkerType.Circle, size: 2, label: $"{name} measured"));
                if (ds.Contains($"{set}.{q}.model"))
                    traces.Add(Trace(src, $"{g}.{set}.{q}.model", pin, x: againstPout ? $"{g}.{set}.Pout.model" : null,
                                     colour: colour + 1, line: true, label: $"{name} model"));
            }
            Pair("Pout", "Pout", 0); Pair("Gain", "Gt", 2);
            plots.Add(Legended(Rect($"{set}: Pout and Gt", "Pavl (dBm)", "dBm, dB", [.. traces])));
            traces.Clear();
            Pair("DE", "DE", 0); Pair("PAE", "PAE", 2);
            plots.Add(Legended(Rect($"{set}: drain efficiency and PAE", "Pavl (dBm)", "%", [.. traces])));
            traces.Clear();
            Pair("Gain", "Gt", 2, againstPout: true);
            plots.Add(Legended(Rect($"{set}: Gt against Pout", "Pout (dBm)", "dB", [.. traces])));
            traces.Clear();
            Pair("DE", "DE", 0, againstPout: true); Pair("PAE", "PAE", 2, againstPout: true);
            plots.Add(Legended(Rect($"{set}: drain efficiency and PAE against Pout", "Pout (dBm)", "%", [.. traces])));
        }
        return plots;
    }

    private static List<PlotContainerConfig> Mode(string label, string g, string src)
    {
        // Drain efficiency, not PAE, beside Pout, each with its optimum marked — P on the Pout contours at MXP, E on the
        // efficiency contours at MXE — as the Data Display marks them on any loadpull's contours (owner, review 5). The
        // performance tables are the section's own (its text, above the plots).
        TraceConfig Contour(string metric, uint colour, bool mxp, bool mxe) => new()
        {
            SourcePath = src,
            ContourTrace = new ContourTraceConfig
            {
                MetricName = metric, LoadpullGroup = g, ConstraintKind = ConstraintKind.Compression, LevelMode = ContourLevelMode.Count,
                ShowIsoLines = true, DrawLabels = true, DisplayMxp = mxp, DisplayMxe = mxe, LineColor = colour, LineColorOverridden = true,
            },
            Properties = Colour(0, line: true, marker: null),
        };
        var grid = new[] { new AxisSlice("gridPoint", AxisRole.KeepAsX, 0) };
        var contours = Smith($"{label}: Pout and drain efficiency",
            Contour("Pout_dBm", 0xFFC0392Bu, mxp: true, mxe: false), Contour("Efficiency", 0xFF1F5FBFu, mxp: false, mxe: true));
        // The failed loads drawn last, over the converged ones, and the converged a size smaller so a failure among them shows.
        var roc = Smith($"{label}: region of convergence",
            Trace(src, $"{g}.GammaLoad.converged", grid, colour: 2, marker: MarkerType.Circle, size: 2.8, label: "converged"),
            Trace(src, $"{g}.GammaLoad.failed", grid, colour: 9, marker: MarkerType.Cross, size: 4, label: "failed"));
        roc.Legend = LegendPlacement.Below;
        return [contours, roc];
    }

    // ── A comparison ───────────────────────────────────────────────────────────────────

    /// <summary>Two models' S at one bias: S21 in dB, S11 and S22 on the Smith chart, and the VSWR between the two models'
    /// S11 and S22 with |ΔS21| beside it.</summary>
    private static List<PlotContainerConfig> CompareS(string g, string src)
    {
        var f = new[] { new AxisSlice("freq", AxisRole.KeepAsX, 0) };
        var s21 = Legended(Rect("S21, A and B", "freq (GHz)", "dB",
            Trace(src, $"{g}.S21.A", f, transform: CubeTransform.dB20, colour: 0, line: true, label: "S21 A"),
            Trace(src, $"{g}.S21.B", f, transform: CubeTransform.dB20, colour: 1, line: true, label: "S21 B")));
        var smith = Legended(Smith("S11, S22, A and B",
            Trace(src, $"{g}.S11.A", f, colour: 0, line: true, label: "S11 A"), Trace(src, $"{g}.S11.B", f, colour: 1, line: true, label: "S11 B"),
            Trace(src, $"{g}.S22.A", f, colour: 2, line: true, label: "S22 A"), Trace(src, $"{g}.S22.B", f, colour: 3, line: true, label: "S22 B")));
        var vswr = Legended(Rect("VSWR between the models", "freq (GHz)", "VSWR",
            Trace(src, $"{g}.VSWR_S11", f, colour: 0, line: true, label: "S11"), Trace(src, $"{g}.VSWR_S22", f, colour: 2, line: true, label: "S22")));
        var d21 = Legended(Rect("|ΔS| between the models", "freq (GHz)", "|ΔS|",
            Trace(src, $"{g}.dS11", f, colour: 0, line: true, label: "|S11 A − S11 B|"),
            Trace(src, $"{g}.dS22", f, colour: 2, line: true, label: "|S22 A − S22 B|"),
            Trace(src, $"{g}.dS21", f, colour: 1, line: true, label: "|S21 A − S21 B|")));
        return [s21, smith, vswr, d21];
    }

    /// <summary>Two models' DC-IV at the same terminal voltages: the Id–Vds families, A − B, and the transfer curve with gm
    /// and the gate current at the bias drain voltage.</summary>
    private static List<PlotContainerConfig> CompareDciv(string g, string src)
    {
        var family = new[] { new AxisSlice("Vgs", AxisRole.FamilyIterate, 0), new AxisSlice("Vds", AxisRole.KeepAsX, 0) };
        var transfer = new[] { new AxisSlice("Vgs_transfer", AxisRole.KeepAsX, 0) };
        TraceConfig Pair(string cube, AxisSlice[] slice, bool a, int colour, string label) =>
            Trace(src, $"{g}.{cube}.{(a ? "A" : "B")}", slice, colour: colour + (a ? 0 : 1), line: a, marker: a ? null : MarkerType.Circle, size: 2,
                  label: $"{label} {(a ? "A" : "B")}");
        return
        [
            Legended(Rect("Id against Vds, A (lines) and B (points)", "Vds (V)", "Id (A)",
                Pair("Id", family, true, 0, "Id"), Pair("Id", family, false, 0, "Id"))),
            Rect("Id, A − B", "Vds (V)", "ΔId (A)", Trace(src, $"{g}.dId", family, colour: 4, line: true)),
            Legended(Rect("Id against Vgs at the bias Vds", "Vgs (V)", "Id (A)",
                Pair("IdT", transfer, true, 0, "Id"), Pair("IdT", transfer, false, 0, "Id"))),
            Legended(Rect("gm against Vgs at the bias Vds", "Vgs (V)", "gm (S)",
                Pair("gm", transfer, true, 2, "gm"), Pair("gm", transfer, false, 2, "gm"))),
            Legended(Rect("Ig against Vgs at the bias Vds", "Vgs (V)", "Ig (A)",
                Pair("IgT", transfer, true, 4, "Ig"), Pair("IgT", transfer, false, 4, "Ig"))),
            Legended(Rect("Ig against Vds, A (lines) and B (points)", "Vds (V)", "Ig (A)",
                Pair("Ig", family, true, 4, "Ig"), Pair("Ig", family, false, 4, "Ig"))),
        ];
    }

    /// <summary>
    /// One PA class of a comparison: the differences A − B as contours — Pout, drain efficiency, Gt and AM–PM, each at
    /// the compression both models were driven to — then each model's own Pout and efficiency contours with its optimum.
    /// The differences are a loadpull of two equal drive levels (ModelComparison), read at constant PavlDbm 0.5.
    /// </summary>
    private static List<PlotContainerConfig> CompareClass(string label, string g, string src)
    {
        TraceConfig Delta(string metric, uint colour) => new()
        {
            SourcePath = src,
            ContourTrace = new ContourTraceConfig
            {
                MetricName = metric, LoadpullGroup = g, ConstraintKind = ConstraintKind.ConstantMetric, ConstraintMetricName = "PavlDbm",
                ConstraintValue = 0.5, LevelMode = ContourLevelMode.Count, LevelCount = 10, ShowIsoLines = true, DrawLabels = true,
                DisplayGridPoints = true, LineColor = colour, LineColorOverridden = true,
            },
            Properties = Colour(0, line: true, marker: null),
        };
        TraceConfig Own(string group, string metric, uint colour, bool mxp, bool mxe) => new()
        {
            SourcePath = src,
            ContourTrace = new ContourTraceConfig
            {
                MetricName = metric, LoadpullGroup = group, ConstraintKind = ConstraintKind.Compression, LevelMode = ContourLevelMode.Count,
                ShowIsoLines = true, DrawLabels = true, DisplayMxp = mxp, DisplayMxe = mxe, LineColor = colour, LineColorOverridden = true,
            },
            Properties = Colour(0, line: true, marker: null),
        };
        var plots = new List<PlotContainerConfig>();
        // The power sweep at the class load, both models on the one impedance: against available input power, then
        // against each model's own output power.
        var pin = new[] { new AxisSlice("Pin", AxisRole.KeepAsX, 0) };
        PlotContainerConfig Sweep(string title, string xName, string yUnit, bool againstPout, params (string Q, string Name, int Colour)[] qs) =>
            Legended(Rect($"{label}: {title}", xName, yUnit, [.. qs.SelectMany(q => new[] { true, false }.Select(a =>
            {
                string tag = a ? "A" : "B";
                return Trace(src, $"{ModelComparison.SweepGroup(g)}.{q.Q}.{tag}", pin, x: againstPout ? $"{ModelComparison.SweepGroup(g)}.Pout.{tag}" : null,
                             colour: q.Colour + (a ? 0 : 1), line: true, marker: a ? null : MarkerType.Circle, size: 2, label: $"{q.Name} {tag}");
            }))]));
        plots.Add(Sweep("Pout and Gt at the class load", "Pavl (dBm)", "dBm, dB", false, ("Pout", "Pout", 0), ("Gt", "Gt", 2)));
        plots.Add(Sweep("drain efficiency at the class load", "Pavl (dBm)", "%", false, ("DE", "DE", 0), ("PAE", "PAE", 2)));
        plots.Add(Sweep("Gt against Pout at the class load", "Pout (dBm)", "dB", true, ("Gt", "Gt", 2)));
        plots.Add(Sweep("drain efficiency against Pout at the class load", "Pout (dBm)", "%", true, ("DE", "DE", 0), ("PAE", "PAE", 2)));
        plots.Add(Sweep("AM–PM at the class load", "Pavl (dBm)", "deg", false, ("AMPM", "AM–PM", 4)));
        plots.Add(Sweep("AM–PM against Pout at the class load", "Pout (dBm)", "deg", true, ("AMPM", "AM–PM", 4)));
        plots.Add(Sweep("Re(Zin) over the drive-up at the class load", "Pavl (dBm)", "Ω", false, ("ZinRe", "Re(Zin)", 0)));
        plots.Add(Sweep("Im(Zin) over the drive-up at the class load", "Pavl (dBm)", "Ω", false, ("ZinIm", "Im(Zin)", 2)));
        plots.Add(Legended(Rect($"{label}: VSWR between the models' Zin over the drive-up", "Pavl (dBm)", "VSWR",
            Trace(src, $"{ModelComparison.SweepGroup(g)}.ZinVSWR.AB", pin, colour: 4, line: true, marker: MarkerType.Circle, size: 2, label: "Zin A against B"))));
        foreach (var (metric, name, unit) in ModelComparison.DeltaMetrics)
            plots.Add(Smith($"{label}: Δ{name} (A − B, {unit})", Delta(metric, 0xFF6A1B9Au)));
        foreach (bool a in new[] { true, false })
        {
            string mg = ModelComparison.ModelGroup(g, a);
            plots.Add(Smith($"{label}: {(a ? "A" : "B")} — Pout and drain efficiency",
                Own(mg, "Pout_dBm", 0xFFC0392Bu, mxp: true, mxe: false), Own(mg, "Efficiency", 0xFF1F5FBFu, mxp: false, mxe: true)));
        }
        return plots;
    }

    // ── Shared ─────────────────────────────────────────────────────────────────────────

    /// <summary>The per-set prefixes of a section's cubes: <c>&lt;set&gt;</c> for every <c>&lt;set&gt;&lt;suffix&gt;</c>.</summary>
    private static IEnumerable<string> Prefixes(DataSet ds, string suffix) =>
        ds.Cubes.Keys.Where(k => k.EndsWith(suffix, StringComparison.Ordinal)).Select(k => k[..^suffix.Length]);

    private static void Layout(List<PlotContainerConfig> plots)
    {
        double x = Gap, y = Gap, rowH = 0;
        foreach (var p in plots)
        {
            if (x > Gap && x + p.Width > 2 * (W + Gap) + Gap) { x = Gap; y += rowH + Gap; rowH = 0; }
            p.Left = x;
            p.Top = y;
            x += p.Width + Gap;
            rowH = Math.Max(rowH, p.Height);
        }
    }

    private static TraceConfig Trace(string src, string cube, AxisSlice[] slice, string? x = null, CubeTransform transform = CubeTransform.None,
                                     int colour = 0, bool line = false, MarkerType? marker = null, double size = 4, string? label = null)
    {
        var t = new Trace(new SNP([1e9], 2), MatrixType.S, 0, 0, DependentVarFormat.Db, false)
        {
            CubeName = cube,
            Slice = slice,
            Transform = transform,
            XSpec = x,
        };
        t.Expression = t.BuildPickerExpression();
        return new TraceConfig
        {
            SourcePath = src,
            CubeName = cube,
            CubeSlice = [.. slice.Select(AxisSliceConfig.From)],
            CubeTransform = transform,
            Expression = t.Expression,
            XSpec = x,
            Label = label,
            Properties = Colour(colour, line || marker is null, marker, size),
        };
    }

    private static PlotContainerConfig Legended(PlotContainerConfig plot)
    {
        plot.Legend = LegendPlacement.Below;
        return plot;
    }

    /// <summary>The model's lines over the measured symbols — for a dense sweep, where the symbols would bury the line.</summary>
    private static List<TraceConfig> LinesOnTop(List<TraceConfig> traces) => [.. traces.OrderBy(t => t.Properties.MarkerEnabled ? 0 : 1)];

    /// <summary>A cube's frequency span as a Smith chart's caption, <c>freq (4 to 110 GHz)</c>; null without a freq axis.</summary>
    private static string? FreqSpan(DataCube cube)
    {
        var f = cube.Axes.FirstOrDefault(a => a.Name == "freq");
        if (f is null || f.Length == 0) return null;
        string G(double hz) => (hz / 1e9).ToString("G4", System.Globalization.CultureInfo.InvariantCulture);
        return Plot.FreqSpanLabel(G(f.Values.Min()), G(f.Values.Max()), "GHz");
    }

    /// <summary>The Data Display's default trace palette, by order: measured symbols, model lines.</summary>
    private static TracePropertiesConfig Colour(int order, bool line, MarkerType? marker, double size = 4)
    {
        int c = TraceProperties.LineColorOrder[order % TraceProperties.LineColorOrder.Length];
        return new TracePropertiesConfig
        {
            LineEnabled = line, LineColorIndex = c, MarkerColorIndex = c,
            MarkerEnabled = marker is not null, MarkerType = marker ?? MarkerType.Circle, MarkerSize = marker is null ? 1.5 : size,
        };
    }

    private static PlotContainerConfig Rect(string title, string? x, string y, params TraceConfig[] traces) => new()
    {
        PlotType = PlotType.Rect, Width = W, Height = H, CustomTitle = title, CustomTitleOn = true,
        CustomXLabel = x ?? "", CustomXLabelOn = x is not null, CustomYLabel = y, CustomYLabelOn = true,
        Traces = PointsOnTop(traces),
    };

    private static PlotContainerConfig Smith(string title, params TraceConfig[] traces) => new()
    {
        PlotType = PlotType.Smith, Width = H, Height = H, CustomTitle = title, CustomTitleOn = true, Traces = PointsOnTop(traces),
    };

    /// <summary>The model's lines first and the measured symbols over them: a plot paints its traces in order.</summary>
    private static List<TraceConfig> PointsOnTop(TraceConfig[] traces) => [.. traces.OrderBy(t => t.Properties.MarkerEnabled ? 1 : 0)];

    /// <summary>One data file as a display's only source.</summary>
    private sealed class OneSource(string path, DataSet data) : IPlotDataSources
    {
        public string? ResolveAbs(string? sourceRef) => path;
        public bool Contains(string absPath) => string.Equals(absPath, path, StringComparison.OrdinalIgnoreCase);
        public SNP? NetworkFor(string absPath) => null;
        public DataSet? DataFor(string absPath) => Contains(absPath) ? data : null;
        public string? AliasFor(string absPath) => null;
        public string? DisplayNameFor(string absPath) => Path.GetFileName(absPath);
        public bool HasMultipleSources => false;
        public DataSet? SelectedData => data;
    }
}
