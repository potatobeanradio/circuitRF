using System.Globalization;
using System.Text.Json;
using CircuitRF.Render.DataDisplay;
using RfCore;
using RfCore.Data;
using SkiaSharp;

namespace CircuitRF.Cli;

/// <summary>
/// <c>circuitrf plot &lt;result&gt; -o out.{svg,pdf,png} --trace cube=…</c> — one picture out of one
/// result file, with no <c>.cdd</c> to hand-author first (brief-automation-11-missing-verbs.md
/// R-aut11-2).
///
/// <para><b>Why it exists.</b> Hand-authoring a data display to draw a single trace was the largest
/// piece of incidental work in an otherwise short task: a document with a tab, a plot container, a
/// placement, a source reference and a slice, every field of which has to be right before anything
/// appears. This verb takes the four things a caller actually has — a result, a cube, a matrix entry
/// and a format — and writes the picture.</para>
///
/// <para><b>It is the convenience over `.cdd` authoring, not a replacement for it.</b> Everything a
/// display can express stays reachable by writing one and calling <c>render</c>; what is here is one
/// plot with one axis pair.</para>
///
/// <para><b>There is ONE plotting path.</b> This file builds a <see cref="DataDisplayConfig"/> — the
/// document a `.cdd` deserializes to — and hands it to <see cref="RenderDataDisplay.Draw(string,
/// DataDisplayConfig, Request, string?)"/>, which is the same function <c>render</c>'s `.cdd` half
/// calls. So a plot drawn here is byte-identical to the same plot drawn from the equivalent
/// hand-authored display, and <c>--write-cdd</c> hands over that document so a caller can check it,
/// edit it, and go on with the full surface. A second composer here would have drifted invisibly: a
/// picture that is PLAUSIBLE is indistinguishable from one that is RIGHT.</para>
///
/// <para><b>The cube spec is the trace card's own.</b> <c>cube=</c> is parsed by
/// <see cref="CubeTraceSpecParser"/>, which is what the spec box on a trace card parses — so
/// <c>S[:,1,0]</c>, <c>Pout</c> and <c>mag(V[:,"X1.drain"])</c> mean here exactly what they mean
/// there, and an unparseable one is refused in the parser's own words. <c>i=</c>/<c>j=</c> are the
/// convenience over it: they pin the cube's axes NAMED <c>i</c> and <c>j</c> by PORT NUMBER, which is
/// what a caller holding an S-matrix has, and they are refused with a spec that already carries
/// brackets rather than silently losing to it.</para>
/// </summary>
internal static class PlotVerb
{
    /// <summary>One <c>--trace</c>, after parsing.</summary>
    private sealed class TraceSpec
    {
        public string  Text  = "";     // the cube spec as typed, before i/j and y are folded in
        public int?    I;
        public int?    J;
        public string? YText;
        public AxisSlot Slot;
        public string  Raw = "";       // the whole --trace argument, for refusals
        public string? Label;          // label="As built": the trace's own name (DFR27-3)
        public string? Source;         // brief-icf-1 R-icf1-9 — file=<path>: the result this trace reads, a full path once resolved

        // WSProbe (WSP-4 R-wsp4-12). `probe=` is what turns a `cube=wsp` trace into a probe metric;
        // everything else here is the option some metrics read.
        // ANT-7 §3 — the two pattern spellings, both shorthand over the general slice mechanism.
        public string? Cut;      // a phi in degrees, or "all" for the whole pattern as a family
        public int?    Port;     // a 1-based PORT NUMBER on a `port` axis, never an index
        public double? FreqHz;   // pins the freq axis to its nearest sample
        // brief-cosim-pattern-5 R-cp5-5 — any other axis by its own name: L1=3n pins the sample nearest it, L1=all keeps every value as a family.
        // Whether the cube has that axis is known only once the file is read, so an unknown key is refused then.
        public List<(string Axis, string Value)> AxisPins = [];
        public bool OverSweep;   // set when this cut came out as one curve per sweep value: what a legend is needed for

        public string? Probe;
        public string? With;

        /// <summary>`ref=<dBm>` — read a dBm LEVEL against this reference instead of the one the run
        /// published. Per TRACE rather than per plot: two traces on one plot can be two runs at two
        /// references, which is exactly the comparison the flag is for.</summary>
        public double? RefPowerDbm;

        /// <summary>
        /// The azimuth of this cut's OTHER half, or null when this spec does not name one cut —
        /// no <c>cut=</c>, <c>cut=all</c> (a family already carries every azimuth), or a
        /// <c>cut=</c> that does not parse (which <see cref="BuildTrace"/> refuses by name; this
        /// must not pre-empt that refusal with a silently missing branch).
        /// </summary>
        public string? BackBranchCut()
        {
            if (Cut is null || Cut.Equals("all", StringComparison.OrdinalIgnoreCase)) return null;
            if (!double.TryParse(Cut, NumberStyles.Float, CultureInfo.InvariantCulture, out double phi))
                return null;
            double back = (((phi + 180.0) % 360.0) + 360.0) % 360.0;
            return back.ToString("0.######", CultureInfo.InvariantCulture);
        }

        /// <summary>This spec with its cut moved — everything else, including the pinned port and
        /// frequency, is the same question asked at the opposite azimuth.</summary>
        public TraceSpec WithCut(string cut) => new()
        {
            RefPowerDbm = RefPowerDbm,
            Text = Text, I = I, J = J, YText = YText, Slot = Slot, Raw = Raw,
            Cut = cut, Port = Port, FreqHz = FreqHz, AxisPins = AxisPins,
            Probe = Probe, With = With,
        };
        // brief-yield-8 R-ya8-6 — the statistical pictures, rewritten through the trace card's own function.
        public TraceDrawStyle? Style;
        // brief S2L-4: how the line is drawn, so a file and a model of it are told apart where one lies on the other.
        public LineType? Line;
        public int?    Color;    // an index of TraceProperties.ColorLUT
        public double? Width;
        public double? Opacity;
        public bool    NoLegend;
        public MarkerType? Glyph;      // a glyph at every point
        public double? GlyphSize;
        public int? GlyphColor;    // the line's own where none is stated
        public TraceStatistic? Stat;
        public int?    Bins;
        public bool    Percent;
        public string? Over;     // the axis a statistic is taken over (default trial)
        public string? Param;    // a yield sensitivity's statistical variable
        public bool    NormalFit;
        public string? StatOptionGiven;   // the first statistics option typed, for the no-stat refusal
        public List<string> StatOptions = new();   // every statistics option typed, for the not-taken refusal
        public string? Corner;   // corner=<name>: the corner of a run at each corner (brief-yield-16 R-ya16-3)

        // brief-yield-9 R-ya9-7 — the trial views, as the trace card sets them.
        public string?        ColorBy;
        public TrialEnvelope? Envelope;
        public bool?          Curves;
        public bool?          Nominal;
        public bool           FitLine;

        public string? Set;
        public string? Metric;
        public string? Z0;
        public string? Side;
        public int?    Gi;

        // The Envelope sub-card (R-wsp4-9). Its four quantities are metrics like any other; what
        // they need beyond a metric name is the GRID — which probe each side is pulled at, the two
        // |Gamma| ladders and the angular step.
        public string? SrcProbe;
        public string? LoadProbe;
        public string? GammaS;
        public string? GammaL;
        public double? Theta;
        public string? Passive;
    }

    /// <summary>One <c>--axis</c>: what the Axes section and an axis's own popup set.</summary>
    private sealed class AxisSpec
    {
        public string  Raw = "";
        public (double Lo, double Hi)? Range;
        public double  Step;
        public int?    Minor;
        public SKColor? Color;
        public AxisColorFrom ColorFrom;
        public string? Label;
        public AxisScale? Scale;
        public bool    AtBottom;
        public double? Width, Offset;    // of the box, as fractions
    }

    private sealed class Options
    {
        public string?         Result;
        public string?         Output;
        public string?         Format;
        public List<TraceSpec> Traces = new();
        public PlotType        Type = PlotType.Rect;
        public FreqUnit        FreqUnit = FreqUnit.GHz;
        public string?         Title;
        public string?         XLabel, YLabel, Y2Label;
        public double?         TitleSize;
        public (double Lo, double Hi)? X, Y, Y2;
        /// <summary><c>--axis</c>, by axis. <see cref="X"/>, <see cref="Y"/> and <see cref="Y2"/> hold a range typed there
        /// too, so the two spellings of one window meet in one place.</summary>
        public Dictionary<AxisId, AxisSpec> Axes = [];
        public int?            Width, Height;
        public double          Scale = 1.0;
        public string?         ScaleOption;
        public bool?           Transparent;
        public bool            Dark;
        /// <summary><c>--outline-text</c>, as <c>render</c> spells it: svg text as glyph outlines.</summary>
        public bool            OutlineText;
        public string?         WriteCdd;
        public bool?           SpecLines;   // null = the default, on where the result records goals

        // ANT-7 §2 — the dB radial mode, which the Data Display and this verb gain together.
        public PolarRadialMode      Radial     = PolarRadialMode.Linear;
        public double               DbFloor    = -40.0;
        public double               DbRingStep = 10.0;
        public PolarDbReferenceMode DbRef      = PolarDbReferenceMode.Peak;
        public double               DbRefValue;
        public string               DbUnit     = "";

        // Bearings around the rim (owner request, 2026-09-11). Not a dB option — a LOCUS plot has a
        // bearing too — so it is not in DbOptions and is not refused on a non-polar type alongside
        // them; it is refused on its own terms below.
        public bool                 AngleLabels;

        /// <summary><c>--fill</c>: the plot takes the picture's own shape and all of it, its lettering at the size it has on screen.</summary>
        public bool                 Fill;
        /// <summary><c>--text-scale</c>: the lettering against its usual size, for a small plot among others.</summary>
        public double               TextScale = 1;

        // The legend (R-dfr26-6-2): off, in the plot box's corner, or in a band under the plot.
        public LegendPlacement      Legend;
        public bool                 LegendStated;

        // One trace per cut instead of two (owner request, 2026-09-11). Plot-level rather than
        // per-trace because it is a statement about how every cut on this plot is DRAWN, and a plot
        // with one cut drawn each way would be a picture nobody asked for.
        public bool                 WholePlane;

        // ANT-10 — the 3D pattern surface. Null means "the default view", which is the isometric
        // one; --view and --rotate are the two spellings of the same state and the last one wins.
        public PatternCamera?       Camera;
        public ContourColorMap?     ColorMap;
        public List<string>         ViewOptions = new();
        public List<string>         DbOptions  = new();   // what was typed, for the refusals
    }

    /// <summary>
    /// The plot box, in the canvas's logical units. Not a page size — <c>PlotComposer</c> normalizes
    /// by the bounding box of the placed plots, so what these decide is the drawn ASPECT. They are the
    /// application's own defaults (<c>DataDisplayViewModel.DefaultSquareSize</c> /
    /// <c>DefaultPlotWidth</c>, and <c>AppSettings.RectAspectRatio</c>'s golden ratio), so a plot this
    /// verb writes has the shape one added in the window has.
    /// </summary>
    private const double SquareSize = 420;
    private const double RectWidth  = 520;

    public static int Run(string[] args)
    {
        var o = new Options();
        if (Parse(args, o) is { } bad) return bad;

        if (o.Result is null) { JsonRun.Report(CliDiagnostics.PlotResultRequired()); return Usage(); }
        if (o.Output is null) { JsonRun.Report(CliDiagnostics.PlotOutputRequired()); return Usage(); }
        JsonRun.InputPath = o.Result;

        if (!File.Exists(o.Result)) return JsonRun.Fail(CliDiagnostics.PlotResultNotFound(o.Result));

        string format = o.Format ?? Path.GetExtension(o.Output).ToLowerInvariant() switch
        {
            ".svg" => "svg", ".pdf" => "pdf", ".png" => "png", _ => "",
        };
        if (format.Length == 0)
            return JsonRun.Fail(CliDiagnostics.PlotUnknownOutputFormat(
                o.Output, Path.GetExtension(o.Output) is { Length: > 0 } e ? e : "(none)"));

        if (o.ScaleOption is not null && format != "png")
            return JsonRun.Fail(CliDiagnostics.PlotScaleOnVector(o.ScaleOption, format));

        if (o.OutlineText && format != "svg")
            return JsonRun.Fail(CliDiagnostics.OutlineTextNotSvg("plot", format));

        if (o.Traces.Count == 0)
        {
            // R-rnd4-4's rule, at the one place this verb can break it: an empty plot is a valid
            // picture that exports cleanly and looks exactly like a measurement that came back
            // empty. A plot with no trace is that picture, and it is refused rather than drawn.
            JsonRun.Report(CliDiagnostics.PlotTraceRequired());
            return Usage();
        }

        // A Smith or a Polar chart's window is the complex plane and is framed on the unit circle;
        // there is no X and no Y for a range to be a range of. Refused rather than dropped, for
        // `render`'s reason: a flag that did nothing leaves a caller with a picture it cannot tell
        // from the one it asked for.
        // A 3D surface joins them: its framing is the CAMERA's (--view/--rotate/--zoom), and it has
        // no x and no y for a range to be a range of either.
        if (o.Type is PlotType.Smith or PlotType.Polar or PlotType.Surface3D
            && (o.X is not null || o.Y is not null || o.Y2 is not null))
            return JsonRun.Fail(CliDiagnostics.PlotWindowOnComplex(o.Type.ToString().ToLowerInvariant()));
        if (CheckAxes(o) is { } badAxis) return badAxis;

        // The dB radial mode is a property of the POLAR plot's radius (ANT-7 §2). On any other plot
        // type there is no radius for it to be, and a flag that did nothing would leave a caller with
        // a picture it cannot tell from the one it asked for — `render`'s own rule, applied here.
        if (o.Radial == PolarRadialMode.Db && o.Type != PlotType.Polar)
            return JsonRun.Fail(CliDiagnostics.PlotRadialNeedsPolar(o.Type.ToString().ToLowerInvariant()));
        // --whole-plane is the pattern CUT's, so it needs what a cut needs: a polar plot in dB.
        if (o.WholePlane && !(o.Type == PlotType.Polar && o.Radial == PolarRadialMode.Db))
            return JsonRun.Fail(CliDiagnostics.PlotWholePlaneNeedsPattern(o.Type.ToString().ToLowerInvariant()));

        // The bearings are a POLAR disc's, either radial mode — unlike the dB options, which are the
        // pattern SCALE's and are live on a surface too.
        if (o.AngleLabels && o.Type != PlotType.Polar)
            return JsonRun.Fail(CliDiagnostics.PlotAngleLabelsNeedPolar(o.Type.ToString().ToLowerInvariant()));

        // The same rule for the surface's own view flags: on any other plot type there is no camera
        // for them to be, and a flag that did nothing leaves a caller with a picture it cannot tell
        // from the one it asked for.
        if (o.Type != PlotType.Surface3D && o.ViewOptions.Count > 0)
            return JsonRun.Fail(CliDiagnostics.PlotViewNeedsSurface(o.Type.ToString().ToLowerInvariant()));

        // ANT-10: the dB options are properties of the pattern SCALE — the floor, the reference, the
        // ring step, the unit — and a SURFACE has one by construction (its radius is dB above a
        // floor and there is no linear reading of it to switch to). So they are live there with no
        // --radial, and it is only a plot with no pattern scale at all that they would do nothing on.
        bool hasPatternScale = o.Radial == PolarRadialMode.Db || o.Type == PlotType.Surface3D;
        if (!hasPatternScale && o.DbOptions.Count > 0
            && o.DbOptions.Exists(f => f != "--radial"))
            return JsonRun.Fail(CliDiagnostics.PlotDbOptionWithoutRadial(
                string.Join(", ", o.DbOptions.FindAll(f => f != "--radial"))));

        // ── the data, read once, before anything is authored ─────────────────
        //
        // A spec has to be checked against the cubes that are actually in the file: "no cube 'Pout'"
        // is an answer a caller can act on, where a picture with no curve in it is not.
        var (data, _, error) = CddSources.LoadResult(o.Result);
        if (error is not null) return JsonRun.Fail(CliDiagnostics.PlotResultUnreadable(o.Result, error));
        if (data is null || data.Groups.Count == 0)
            return JsonRun.Fail(CliDiagnostics.PlotResultUnreadable(o.Result, "it holds no cubes"));

        // brief-icf-1 R-icf1-9 — every file= a trace names, resolved against the working directory as the result is, and read once.
        var sources = new Dictionary<string, DataSet>(StringComparer.Ordinal);
        foreach (var t in o.Traces.Where(t => t.Source is not null))
        {
            string full = Path.GetFullPath(t.Source!);
            t.Source = full;
            if (sources.ContainsKey(full)) continue;
            if (!File.Exists(full)) return JsonRun.Fail(CliDiagnostics.PlotResultNotFound(full));
            var (own, _, ownError) = CddSources.LoadResult(full);
            if (ownError is not null || own is null || own.Groups.Count == 0)
                return JsonRun.Fail(CliDiagnostics.PlotResultUnreadable(full, ownError ?? "it holds no cubes"));
            sources[full] = own;
        }

        var (composed, composeRefusal) = Compose(o, data, Path.GetFileName(o.Result), sources);
        if (composeRefusal is { } cr0) return cr0;
        var config = composed!;

        // --spec-lines draws the goals the RESULT records (brief-yield-8 R-ya8-3); a result recording none would leave
        // a picture with nothing the flag asked for in it.
        if (o.SpecLines == true && SpecLineResolve.GoalsOf(data).Count == 0)
            return JsonRun.Fail(CliDiagnostics.PlotSpecLinesNoGoals(o.Result));

        if (o.WriteCdd is { } cddPath)
        {
            // The document, as a document. It is exactly what was rendered — serialized from the
            // same object — so a caller can open it, edit it and carry on with the full surface.
            try
            {
                string? dir = Path.GetDirectoryName(Path.GetFullPath(cddPath));
                if (dir is { Length: > 0 }) Directory.CreateDirectory(dir);
                File.WriteAllText(cddPath,
                    JsonSerializer.Serialize(Relocated(config, o.Result, dir ?? ".", sources.Keys), DataDisplayJson.Options),
                    new System.Text.UTF8Encoding(false));
            }
            catch (Exception ex) { return JsonRun.Fail(CliDiagnostics.PlotWriteFailed(cddPath, ex.Message)); }

            JsonRun.AddOutput("cdd", cddPath);
            Console.Error.WriteLine($"[circuitRF] wrote {cddPath}");
        }

        // The result file is BOTH the document's directory (so its own bare-name reference resolves
        // beside it) and the bound --data, which is how `render --data` binds the same file.
        var request = new RenderDataDisplay.Request(
            o.Output, format, [o.Result, .. sources.Keys], Tab: null, PlotIndex: null, AllTabs: false,
            o.Width, o.Height, o.Scale, o.Transparent, o.Dark, o.OutlineText, Verb: "plot", Margin: o.Fill ? 4 : null, TextScale: o.TextScale);

        return RenderDataDisplay.Draw(o.Result, config, request, reportKind: "result");
    }

    private static int Usage()
    {
        Console.Error.WriteLine(
            "Usage: circuitrf plot <result.npy|.sNp> -o <out.svg|.pdf|.png> --trace <spec> [--trace <spec>]...\n" +
            "                     [--type rect|smith|polar] [--freq-unit Hz|kHz|MHz|GHz]\n" +
            "                     [--title T] [--title-size %] [--xlabel T] [--ylabel T] [--y2label T]\n" +
            "                     [--x lo:hi] [--y lo:hi] [--y2 lo:hi]\n" +
            "                     [--axis x|x2|y|y2|y3|y4:range=lo:hi,step=n,minor=0-20,color=#rrggbb|plot|trace,label=T]\n" +
            "                               x and y also take scale=log; x2 takes at=top|bottom, width=% and offset=%\n" +
            "                     [--size WxH [--fill]] [--text-scale n] [--scale n | --dpi n] [--variant light|dark]\n" +
            "                     [--background opaque|transparent] [--write-cdd out.cdd]\n" +
            "                     [--outline-text] (svg: text as glyph outlines, so no viewer substitutes a font)\n" +
            "                     [--radial linear|db] [--db-floor -40] [--db-ring 10]\n" +
            "                     [--db-ref peak|<dB>] [--db-unit dBi]\n" +
            "  a trace spec is comma-separated key=value: cube=S i=2 j=1 y=db20 axis=left|right|y3|y4 xaxis=x|x2\n" +
            "  file=<result> on a trace reads that result instead of the command's, so two runs share one plot\n" +
            "                      label=\"As built\" names the trace in the legend, axis and marker box\n" +
            "                      color=blue line=solid|dashed|dotted width=1.5 opacity=0.4 legend=off\n" +
            "                      glyph=circle|square|diamond|triangle|plus|cross at every point, glyphsize=5 glyphcolor=red\n" +
            "  an antenna pattern: cube=farfield.U (F1.farfield.U from a fields analysis) cut=<phi deg>|all [port=<n>] [freq=2.45G]; decibels unless y= says\n" +
            "                      cut=<deg> is the PLANE at that phi — theta swept, and the phi+180\n" +
            "                      branch drawn at -theta, on a --radial db polar plot\n" +
            "                      cut=all keeps every phi as a family\n" +
            "                      a parametric sweep's axis: one curve per value; L1=3n pins a value, L1=all keeps the family\n" +
            "  cube= takes the trace card's own shorthand — S[:,1,0], Pout, mag(V[:,\"X1.drain\"])\n" +
            "  a statistic of a Monte Carlo result, rewritten as the trace card's Statistics menu does:\n" +
            "                      stat=histogram|cdf|quantile|yieldsens [over=<axis>] [bins=n] [percent=1]\n" +
            "                      [fit=normal] [param=<stat key>] (yieldsens), and style=line|bars|step\n" +
            "                      on a run at each corner, corner=<name>; without it one trace per corner\n" +
            "  every trial of a Monte Carlo result, as a family (cube=SP1.S,i=2,j=1,y=db20):\n" +
            "                      colorby=pass|corner|<cube> envelope=minmax|p:1|sigma:3 curves=0|1\n" +
            "                      nominal=0|1, and fitline=1 on a scatter (cube=a vs b over trial)\n" +
            "  --spec-lines | --no-spec-lines   the limits of the goals the result records (default: on)\n" +
            "  a WSProbe quantity: cube=<analysis>.wsp probe=<label> metric=<name> [with=<label>]\n" +
            "                      [set=A;B] [z0=50] [side=G|L] [gi=1]\n" +
            "  its stability envelope: add src=<label> and/or load=<label> with gammaS=/gammaL=\n" +
            "                      a |Gamma| ladder (0.9;0.875;0.874), [theta=15] [passive=SP2.wsp]");
        return 1;
    }

    // ── arguments ────────────────────────────────────────────────────────────

    private static int? Parse(string[] args, Options o)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            switch (a)
            {
                case "-o" or "--output" when i + 1 < args.Length: o.Output = args[++i]; continue;
                case "--format" when i + 1 < args.Length:
                    switch (args[++i].ToLowerInvariant())
                    {
                        case "svg": o.Format = "svg"; break;
                        case "pdf": o.Format = "pdf"; break;
                        case "png": o.Format = "png"; break;
                        default: return JsonRun.Fail(CliDiagnostics.PlotUnknownFormatName(args[i]));
                    }
                    continue;

                case "--trace" when i + 1 < args.Length:
                {
                    var (spec, refusal) = ParseTrace(args[++i]);
                    if (refusal is { } r) return r;
                    o.Traces.Add(spec!);
                    continue;
                }

                case "--type" when i + 1 < args.Length:
                    switch (args[++i].ToLowerInvariant())
                    {
                        case "rect":  o.Type = PlotType.Rect;  break;
                        case "smith": o.Type = PlotType.Smith; break;
                        case "polar": o.Type = PlotType.Polar; break;
                        case "table": o.Type = PlotType.Table; break;
                        case "surface": o.Type = PlotType.Surface3D; break;
                        default: return JsonRun.Fail(CliDiagnostics.PlotUnknownType(args[i]));
                    }
                    continue;

                case "--freq-unit" when i + 1 < args.Length:
                    switch (args[++i].ToLowerInvariant())
                    {
                        case "hz":  o.FreqUnit = FreqUnit.Hz;  break;
                        case "khz": o.FreqUnit = FreqUnit.kHz; break;
                        case "mhz": o.FreqUnit = FreqUnit.MHz; break;
                        case "ghz": o.FreqUnit = FreqUnit.GHz; break;
                        default: return JsonRun.Fail(CliDiagnostics.PlotUnknownFreqUnit(args[i]));
                    }
                    continue;

                case "--title"   when i + 1 < args.Length: o.Title   = args[++i]; continue;
                case "--title-size" when i + 1 < args.Length:
                    if (!double.TryParse(args[++i].TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out double ts) || !(ts is >= 30 and <= 200))
                        return JsonRun.Fail(CliDiagnostics.PlotTitleSizeMalformed(args[i]));
                    o.TitleSize = ts;
                    continue;
                case "--xlabel"  when i + 1 < args.Length: o.XLabel  = args[++i]; continue;
                case "--ylabel"  when i + 1 < args.Length: o.YLabel  = args[++i]; continue;
                case "--y2label" when i + 1 < args.Length: o.Y2Label = args[++i]; continue;

                case "--x"  when i + 1 < args.Length:
                    if (ParseRange("--x", args[++i]) is not { } xr) return 1;
                    o.X = xr; continue;
                case "--y"  when i + 1 < args.Length:
                    if (ParseRange("--y", args[++i]) is not { } yr) return 1;
                    o.Y = yr; continue;
                case "--y2" when i + 1 < args.Length:
                    if (ParseRange("--y2", args[++i]) is not { } y2r) return 1;
                    o.Y2 = y2r; continue;

                case "--axis" when i + 1 < args.Length:
                    if (ParseAxis(args[++i], o) is { } bad) return bad;
                    continue;

                case "--fill": o.Fill = true; continue;
                case "--text-scale" when i + 1 < args.Length:
                    if (!double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out o.TextScale) || o.TextScale is not (>= 0.5 and <= 3))
                        return JsonRun.Fail(CliDiagnostics.PlotBadTextScale(args[i]));
                    continue;
                case "--size" when i + 1 < args.Length:
                {
                    var parts = args[++i].Split('x', 'X');
                    if (parts.Length != 2
                        || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int w)
                        || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h)
                        || w < 8 || h < 8 || w > 20000 || h > 20000)
                        return JsonRun.Fail(CliDiagnostics.PlotSizeMalformed(args[i]));
                    o.Width = w; o.Height = h;
                    continue;
                }

                case "--scale" when i + 1 < args.Length:
                {
                    if (o.ScaleOption is not null) return JsonRun.Fail(CliDiagnostics.PlotScaleAndDpi());
                    if (!double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out double s)
                        || !(s > 0) || s > 16)
                        return JsonRun.Fail(CliDiagnostics.PlotScaleMalformed("--scale", args[i]));
                    o.Scale = s; o.ScaleOption = "--scale";
                    continue;
                }
                case "--dpi" when i + 1 < args.Length:
                {
                    if (o.ScaleOption is not null) return JsonRun.Fail(CliDiagnostics.PlotScaleAndDpi());
                    if (!double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out double d)
                        || !(d > 0) || d > 1536)
                        return JsonRun.Fail(CliDiagnostics.PlotScaleMalformed("--dpi", args[i]));
                    o.Scale = d / 96.0; o.ScaleOption = "--dpi";
                    continue;
                }

                case "--variant" when i + 1 < args.Length:
                    switch (args[++i].ToLowerInvariant())
                    {
                        case "light": o.Dark = false; break;
                        case "dark":  o.Dark = true;  break;
                        default: return JsonRun.Fail(CliDiagnostics.PlotUnknownVariant(args[i]));
                    }
                    continue;
                case "--background" when i + 1 < args.Length:
                    switch (args[++i].ToLowerInvariant())
                    {
                        case "opaque":      o.Transparent = false; break;
                        case "transparent": o.Transparent = true;  break;
                        default: return JsonRun.Fail(CliDiagnostics.PlotUnknownBackground(args[i]));
                    }
                    continue;
                case "--outline-text": o.OutlineText = true; continue;

                case "--radial" when i + 1 < args.Length:
                    o.DbOptions.Add(a);
                    switch (args[++i].ToLowerInvariant())
                    {
                        case "linear": o.Radial = PolarRadialMode.Linear; break;
                        case "db":     o.Radial = PolarRadialMode.Db;     break;
                        default: return JsonRun.Fail(CliDiagnostics.PlotUnknownRadial(args[i]));
                    }
                    continue;

                case "--db-floor" when i + 1 < args.Length:
                {
                    o.DbOptions.Add(a);
                    if (!double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out double f)
                        || !(f < 0) || f < -200)
                        return JsonRun.Fail(CliDiagnostics.PlotDbFloorMalformed(args[i]));
                    o.DbFloor = f;
                    continue;
                }
                case "--db-ring" when i + 1 < args.Length:
                {
                    o.DbOptions.Add(a);
                    if (!double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out double r)
                        || !(r > 0) || r > 100)
                        return JsonRun.Fail(CliDiagnostics.PlotDbRingMalformed(args[i]));
                    o.DbRingStep = r;
                    continue;
                }
                case "--db-ref" when i + 1 < args.Length:
                {
                    o.DbOptions.Add(a);
                    string v = args[++i];
                    if (v.Equals("peak", StringComparison.OrdinalIgnoreCase))
                    { o.DbRef = PolarDbReferenceMode.Peak; continue; }
                    if (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double rv))
                        return JsonRun.Fail(CliDiagnostics.PlotDbRefMalformed(v));
                    o.DbRef = PolarDbReferenceMode.Absolute; o.DbRefValue = rv;
                    continue;
                }
                case "--db-unit" when i + 1 < args.Length:
                    o.DbOptions.Add(a); o.DbUnit = args[++i]; continue;

                case "--angle-labels":
                    o.AngleLabels = true; continue;

                case "--legend" when i + 1 < args.Length:
                    o.LegendStated = true;
                    if (!Enum.TryParse(args[++i], ignoreCase: true, out o.Legend) || !Enum.IsDefined(o.Legend)
                        || int.TryParse(args[i], out _))
                        return JsonRun.Fail(CliDiagnostics.PlotLegendMalformed(args[i]));
                    continue;

                case "--whole-plane":
                    o.WholePlane = true; continue;

                case "--view" when i + 1 < args.Length:
                {
                    o.ViewOptions.Add("--view");
                    double keepZoom = o.Camera?.Zoom ?? 1.0;
                    switch (args[++i].ToLowerInvariant())
                    {
                        case "iso" or "isometric": o.Camera = PatternCamera.For(SurfaceStandardView.Isometric, keepZoom); break;
                        case "broadside":          o.Camera = PatternCamera.For(SurfaceStandardView.Broadside, keepZoom); break;
                        case "phi0":               o.Camera = PatternCamera.For(SurfaceStandardView.PhiZeroPlane, keepZoom); break;
                        case "phi90":              o.Camera = PatternCamera.For(SurfaceStandardView.PhiNinetyPlane, keepZoom); break;
                        default: return JsonRun.Fail(CliDiagnostics.PlotUnknownView(args[i]));
                    }
                    continue;
                }

                case "--rotate" when i + 1 < args.Length:
                {
                    o.ViewOptions.Add("--rotate");
                    var parts = args[++i].Split(',');
                    if (parts.Length != 2
                        || !double.TryParse(parts[0].Trim(), System.Globalization.NumberStyles.Float,
                                            System.Globalization.CultureInfo.InvariantCulture, out double az)
                        || !double.TryParse(parts[1].Trim(), System.Globalization.NumberStyles.Float,
                                            System.Globalization.CultureInfo.InvariantCulture, out double el))
                        return JsonRun.Fail(CliDiagnostics.PlotRotateMalformed(args[i]));
                    o.Camera = PatternCamera.New(az, el, o.Camera?.Zoom ?? 1.0);
                    continue;
                }

                case "--zoom" when i + 1 < args.Length:
                {
                    o.ViewOptions.Add("--zoom");
                    if (!double.TryParse(args[++i], System.Globalization.NumberStyles.Float,
                                         System.Globalization.CultureInfo.InvariantCulture, out double z) || z <= 0)
                        return JsonRun.Fail(CliDiagnostics.PlotZoomMalformed(args[i]));
                    o.Camera = (o.Camera ?? PatternCamera.Default).WithZoom(z);
                    continue;
                }

                case "--color-map" when i + 1 < args.Length:
                {
                    o.ViewOptions.Add("--color-map");
                    if (!Enum.TryParse<ContourColorMap>(args[++i], ignoreCase: true, out var cm))
                        return JsonRun.Fail(CliDiagnostics.PlotUnknownColorMap(
                            args[i], string.Join(", ", Enum.GetNames<ContourColorMap>()).ToLowerInvariant()));
                    o.ColorMap = cm;
                    continue;
                }

                case "--write-cdd" when i + 1 < args.Length: o.WriteCdd = args[++i]; continue;

                case "--spec-lines":    o.SpecLines = true;  continue;
                case "--no-spec-lines": o.SpecLines = false; continue;

                default:
                    if (a.StartsWith('-'))
                    { JsonRun.Report(CliDiagnostics.PlotUnknownOption(a)); return Usage(); }
                    if (o.Result is not null)
                    { JsonRun.Report(CliDiagnostics.PlotMultipleResults()); return Usage(); }
                    o.Result = a;
                    continue;
            }
        }
        return null;
    }

    private static (double Lo, double Hi)? ParseRange(string option, string text)
    {
        int colon = text.LastIndexOf(':');
        if (colon > 0
            && double.TryParse(text[..colon], NumberStyles.Float, CultureInfo.InvariantCulture, out double lo)
            && double.TryParse(text[(colon + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out double hi)
            && hi > lo)
            return (lo, hi);

        JsonRun.Fail(CliDiagnostics.PlotRangeMalformed(option, text));
        return null;
    }

    /// <summary>One <c>--axis</c>: the axis's name, a colon, and comma-separated <c>key=value</c>.</summary>
    private static int? ParseAxis(string raw, Options o)
    {
        int Refuse(string why) => JsonRun.Fail(CliDiagnostics.PlotAxisMalformed(raw, why));

        int colon = raw.IndexOf(':');
        string name = (colon < 0 ? raw : raw[..colon]).Trim();
        if (!Enum.TryParse(name, ignoreCase: true, out AxisId id) || !Enum.IsDefined(id) || char.IsDigit(name[0]))
            return Refuse("it does not start with x, x2, y, y2, y3 or y4");
        if (colon < 0 || raw[(colon + 1)..].Trim().Length == 0)
            return Refuse("it sets nothing");

        // Given twice, one axis takes both.
        var axis = o.Axes.GetValueOrDefault(id) ?? new AxisSpec();
        axis.Raw = raw;
        foreach (string field in SplitFields(raw[(colon + 1)..]))
        {
            int eq = field.IndexOf('=');
            if (eq <= 0) return Refuse($"'{field}' is not key=value");
            string key = field[..eq].Trim().ToLowerInvariant(), value = field[(eq + 1)..].Trim();
            switch (key)
            {
                case "range":
                    if (ParseRange($"--axis {name} range", value) is not { } r) return 1;
                    axis.Range = r;
                    break;
                case "step":
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out axis.Step)
                        || !(axis.Step > 0) || !double.IsFinite(axis.Step))
                        return Refuse($"step='{value}' is not a number above 0");
                    break;
                case "minor":
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n > AxisLook.MaxMinorTicks)
                        return Refuse($"minor='{value}' is not a whole number from 0 to {AxisLook.MaxMinorTicks}");
                    axis.Minor = n;
                    break;
                case "color":
                    axis.Color     = null;
                    axis.ColorFrom = value.ToLowerInvariant() switch { "plot" => AxisColorFrom.Plot, "trace" => AxisColorFrom.Trace, _ => AxisColorFrom.Auto };
                    if (axis.ColorFrom != AxisColorFrom.Auto) break;
                    if (TraceColors.TryGetValue(value.ToLowerInvariant(), out int index))  axis.Color = TraceProperties.ColorLUT[index];
                    else if (value.Length == 7 && value[0] == '#' && SKColor.TryParse(value, out var c)) axis.Color = c;
                    else return Refuse($"color='{value}' is not plot, trace, #rrggbb or one of {string.Join(", ", TraceColors.Keys)}");
                    break;
                case "label":
                    axis.Label = value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1] : value;
                    break;
                case "scale" when id is AxisId.X or AxisId.Y:
                    if (value is not ("log" or "linear")) return Refuse($"scale='{value}' is not linear or log");
                    axis.Scale = value == "log" ? AxisScale.Log : AxisScale.Linear;
                    break;
                case "at" when id is AxisId.X2:
                    if (value is not ("top" or "bottom")) return Refuse($"at='{value}' is not top or bottom");
                    axis.AtBottom = value == "bottom";
                    break;
                case "width" or "offset" when id is AxisId.X2:
                    double least = key == "width" ? Axes.MinX2Width * 100 : 0, most = key == "width" ? 100 : 100 - Axes.MinX2Width * 100;
                    if (!double.TryParse(value.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out double pc) || !(pc >= least && pc <= most))
                        return Refuse($"{key}='{value}' is not a percentage from {least} to {most}");
                    if (key == "width") axis.Width = pc / 100; else axis.Offset = pc / 100;
                    break;
                default:
                    return Refuse($"{name} takes no '{key}'; the keys are range, step, minor, color, label"
                                + (id is AxisId.X or AxisId.Y ? ", scale" : id is AxisId.X2 ? ", at, width, offset" : ""));
            }
        }
        o.Axes[id] = axis;
        switch (id)
        {
            case AxisId.X:  o.X  = axis.Range ?? o.X;  o.XLabel  = axis.Label ?? o.XLabel;  break;
            case AxisId.Y:  o.Y  = axis.Range ?? o.Y;  o.YLabel  = axis.Label ?? o.YLabel;  break;
            case AxisId.Y2: o.Y2 = axis.Range ?? o.Y2; o.Y2Label = axis.Label ?? o.Y2Label; break;
        }
        return null;
    }

    /// <summary>The axes beyond X, Y and Y2 are a rectangular plot's, and one with no trace is not drawn: naming either is
    /// refused, since a flag that did nothing leaves a picture that looks like the one asked for. So is what a log axis
    /// cannot take, checked here because X2 is log as X is, and X's own range may have come from <c>--x</c>.</summary>
    private static int? CheckAxes(Options o)
    {
        if (o.Type != PlotType.Rect)
        {
            string? named = o.Axes.Count > 0 ? "--axis"
                          : o.Traces.FirstOrDefault(t => t.Slot.X2 || t.Slot.Y is YAxisId.Y3 or YAxisId.Y4) is { } t ? $"--trace '{t.Raw}'" : null;
            return named is null ? null : JsonRun.Fail(CliDiagnostics.PlotAxisNeedsRect(named, o.Type.ToString().ToLowerInvariant()));
        }
        foreach (var (id, axis) in o.Axes)
        {
            bool used = id switch
            {
                AxisId.X or AxisId.Y => true,
                AxisId.X2 => o.Traces.Any(t => t.Slot.X2),
                // A yield sensitivity draws its trials per bin on Y2.
                AxisId.Y2 when o.Traces.Any(t => t.Stat == TraceStatistic.YieldSensitivity) => true,
                _         => o.Traces.Any(t => t.Slot.Y.ToString() == id.ToString()),
            };
            if (!used) return JsonRun.Fail(CliDiagnostics.PlotAxisUnused(axis.Raw, id.ToString().ToLowerInvariant()));

            var follows = id switch { AxisId.X or AxisId.X2 => AxisId.X, AxisId.Y => AxisId.Y, _ => (AxisId?)null };
            if (follows is not { } scaled || o.Axes.GetValueOrDefault(scaled)?.Scale != AxisScale.Log) continue;
            if (axis.Step > 0 || axis.Minor is not null)
                return JsonRun.Fail(CliDiagnostics.PlotAxisMalformed(axis.Raw, "a log axis is numbered by decades, so it takes no step or minor"));
            if ((id switch { AxisId.X => o.X, AxisId.Y => o.Y, _ => axis.Range }) is { Lo: <= 0 })
                return JsonRun.Fail(CliDiagnostics.PlotAxisMalformed(axis.Raw, "a log axis's range starts above 0"));
        }
        return null;
    }

    /// <summary>
    /// One <c>--trace</c>: comma-separated <c>key=value</c>, split on TOP-LEVEL commas only. The
    /// separator has to be bracket- and quote-aware because the cube shorthand it carries is full of
    /// commas — <c>cube=S[:,1,0],y=db20</c> is two fields, not four.
    /// </summary>
    private static (TraceSpec? Spec, int? Refusal) ParseTrace(string raw)
    {
        var spec = new TraceSpec { Raw = raw };

        foreach (string field in SplitFields(raw))
        {
            int eq = field.IndexOf('=');
            if (eq <= 0) return (null, JsonRun.Fail(CliDiagnostics.PlotTraceFieldMalformed(raw, field)));

            string key   = field[..eq].Trim().ToLowerInvariant();
            string value = field[(eq + 1)..].Trim();

            switch (key)
            {
                case "cube": spec.Text  = value; break;
                case "file":
                    // brief-icf-1 R-icf1-9 — `file=`, not `src=`: a WSProbe trace's `src=` names its source probe.
                    if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
                    spec.Source = value.Length == 0 ? null : value;
                    break;
                case "label":
                    // Quoted so a label may hold a comma; the quotes are the spelling, not the name.
                    if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
                    spec.Label = value.Length == 0 ? null : value;
                    break;
                case "y":
                    // A bare `db` is refused rather than read: here it would be 10·log10, while
                    // `dB()` in a measurement is 20·log10, and the wrong one on an S-parameter
                    // draws a believable curve at half depth (PlotTraceDbAmbiguous says more).
                    if (value.Equals("db", StringComparison.OrdinalIgnoreCase))
                        return (null, JsonRun.Fail(CliDiagnostics.PlotTraceDbAmbiguous(raw)));
                    spec.YText = value;
                    break;
                case "i" or "j":
                {
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 1)
                        return (null, JsonRun.Fail(CliDiagnostics.PlotTracePortMalformed(raw, key, value)));
                    if (key == "i") spec.I = n; else spec.J = n;
                    break;
                }
                case "axis":
                    switch (value.ToLowerInvariant())
                    {
                        case "left"  or "y":  spec.Slot = spec.Slot with { Y = YAxisId.Y };  break;
                        case "right" or "y2": spec.Slot = spec.Slot with { Y = YAxisId.Y2 }; break;
                        case "y3":            spec.Slot = spec.Slot with { Y = YAxisId.Y3 }; break;
                        case "y4":            spec.Slot = spec.Slot with { Y = YAxisId.Y4 }; break;
                        default: return (null, JsonRun.Fail(CliDiagnostics.PlotTraceAxisUnknown(raw, value)));
                    }
                    break;
                case "xaxis":
                    switch (value.ToLowerInvariant())
                    {
                        case "x":  spec.Slot = spec.Slot with { X2 = false }; break;
                        case "x2": spec.Slot = spec.Slot with { X2 = true };  break;
                        default: return (null, JsonRun.Fail(CliDiagnostics.PlotTraceXAxisUnknown(raw, value)));
                    }
                    break;
                case "cut":    spec.Cut    = value; break;
                case "ref":
                {
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture,
                                         out double rp))
                        return (null, JsonRun.Fail(CliDiagnostics.PlotTraceRefMalformed(raw, value)));
                    spec.RefPowerDbm = rp;
                    break;
                }
                case "port":
                {
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pn))
                        return (null, JsonRun.Fail(CliDiagnostics.PlotTracePortMalformed(raw, key, value)));
                    spec.Port = pn;
                    break;
                }
                case "freq":
                {
                    if (!CircuitRF.Core.Netlist.Spice.SpiceNumber.TryParse(value, out double fhz) || !(fhz > 0))
                        return (null, JsonRun.Fail(CliDiagnostics.PlotTraceFreqMalformed(raw, value)));
                    spec.FreqHz = fhz;
                    break;
                }
                case "style":
                    switch (value.ToLowerInvariant())
                    {
                        case "line": spec.Style = TraceDrawStyle.Line; break;
                        case "bars": spec.Style = TraceDrawStyle.Bars; break;
                        case "step": spec.Style = TraceDrawStyle.Step; break;
                        default: return (null, JsonRun.Fail(CliDiagnostics.PlotTraceStyleUnknown(raw, value)));
                    }
                    break;
                case "line":
                    switch (value.ToLowerInvariant())
                    {
                        case "solid":  spec.Line = LineType.Solid; break;
                        case "dashed": spec.Line = LineType.Dashed; break;
                        case "dotted": spec.Line = LineType.Dotted; break;
                        default: return (null, JsonRun.Fail(CliDiagnostics.PlotTraceLineUnknown(raw, "line", value, "solid, dashed or dotted")));
                    }
                    break;
                case "legend":
                    if (value.ToLowerInvariant() is not ("on" or "off")) return (null, JsonRun.Fail(CliDiagnostics.PlotTraceLineUnknown(raw, "legend", value, "on or off")));
                    spec.NoLegend = value.Equals("off", StringComparison.OrdinalIgnoreCase);
                    break;
                case "color":
                    if (!TraceColors.TryGetValue(value.ToLowerInvariant(), out int colour))
                        return (null, JsonRun.Fail(CliDiagnostics.PlotTraceLineUnknown(raw, "color", value, string.Join(", ", TraceColors.Keys))));
                    spec.Color = colour;
                    break;
                case "width":
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double lw) || !(lw is > 0 and <= 10))
                        return (null, JsonRun.Fail(CliDiagnostics.PlotTraceLineUnknown(raw, "width", value, "a line width above 0 and up to 10")));
                    spec.Width = lw;
                    break;
                case "glyph":
                    spec.Glyph = value.ToLowerInvariant() switch
                    {
                        "circle" => MarkerType.Circle, "square" => MarkerType.Square, "diamond" => MarkerType.Diamond, "triangle" => MarkerType.TriangleUp,
                        "plus" => MarkerType.Plus, "cross" => MarkerType.Cross, _ => null,
                    };
                    if (spec.Glyph is null) return (null, JsonRun.Fail(CliDiagnostics.PlotTraceLineUnknown(raw, "glyph", value, "circle, square, diamond, triangle, plus or cross")));
                    break;
                case "glyphsize":
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double gs) || !(gs is > 0 and <= 20))
                        return (null, JsonRun.Fail(CliDiagnostics.PlotTraceLineUnknown(raw, "glyphsize", value, "a size above 0 and up to 20")));
                    spec.GlyphSize = gs;
                    break;
                case "glyphcolor":
                    if (!TraceColors.TryGetValue(value.ToLowerInvariant(), out int glyphColour))
                        return (null, JsonRun.Fail(CliDiagnostics.PlotTraceLineUnknown(raw, "glyphcolor", value, string.Join(", ", TraceColors.Keys))));
                    spec.GlyphColor = glyphColour;
                    break;
                case "opacity":
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double op) || !(op is > 0 and <= 1))
                        return (null, JsonRun.Fail(CliDiagnostics.PlotTraceLineUnknown(raw, "opacity", value, "above 0 and up to 1")));
                    spec.Opacity = op;
                    break;
                case "stat":
                    switch (value.ToLowerInvariant())
                    {
                        case "histogram": spec.Stat = TraceStatistic.Histogram; break;
                        case "cdf":       spec.Stat = TraceStatistic.Cdf; break;
                        case "quantile":  spec.Stat = TraceStatistic.Quantile; break;
                        case "yieldsens": spec.Stat = TraceStatistic.YieldSensitivity; break;
                        default: return (null, JsonRun.Fail(CliDiagnostics.PlotTraceStatUnknown(raw, value)));
                    }
                    break;
                case "bins":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int nb) || nb < 1)
                        return (null, JsonRun.Fail(CliDiagnostics.PlotTraceStatOptionMalformed(raw, key, value)));
                    spec.Bins = nb; spec.StatOptionGiven ??= key; spec.StatOptions.Add(key);
                    break;
                case "percent":
                    if (value is not ("0" or "1"))
                        return (null, JsonRun.Fail(CliDiagnostics.PlotTraceStatOptionMalformed(raw, key, value)));
                    spec.Percent = value == "1"; spec.StatOptionGiven ??= key; spec.StatOptions.Add(key);
                    break;
                case "fit":
                    if (!value.Equals("normal", StringComparison.OrdinalIgnoreCase))
                        return (null, JsonRun.Fail(CliDiagnostics.PlotTraceStatOptionMalformed(raw, key, value)));
                    spec.NormalFit = true; spec.StatOptionGiven ??= key; spec.StatOptions.Add(key);
                    break;
                case "colorby":
                    if (value.Length == 0 || value.Any(char.IsWhiteSpace))
                        return (null, JsonRun.Fail(CliDiagnostics.PlotTraceTrialOptionMalformed(raw, key, value,
                            "pass, corner, or a per-trial cube such as trials.goal:S21:pass")));
                    spec.ColorBy = value;
                    break;
                case "envelope":
                {
                    if (!TrialEnvelope.TryParse(value, out var env, out _))
                        return (null, JsonRun.Fail(CliDiagnostics.PlotTraceTrialOptionMalformed(raw, key, value,
                            "minmax, p:<p> (0 ≤ p < 50), sigma:<k> or off")));
                    spec.Envelope = env;
                    break;
                }
                case "curves" or "nominal" or "fitline":
                    if (value is not ("0" or "1"))
                        return (null, JsonRun.Fail(CliDiagnostics.PlotTraceTrialOptionMalformed(raw, key, value, "0 or 1")));
                    if (key == "curves") spec.Curves = value == "1";
                    else if (key == "nominal") spec.Nominal = value == "1";
                    else spec.FitLine = value == "1";
                    break;
                case "over":  spec.Over  = value; spec.StatOptionGiven ??= key; spec.StatOptions.Add(key); break;
                case "param": spec.Param = value; spec.StatOptionGiven ??= key; spec.StatOptions.Add(key); break;
                case "corner": spec.Corner = value; break;
                case "probe":  spec.Probe  = value; break;
                case "with":   spec.With   = value; break;
                case "set":    spec.Set    = value; break;
                case "metric": spec.Metric = value; break;
                case "z0":     spec.Z0     = value; break;
                case "side":
                    if (!value.Equals("G", StringComparison.OrdinalIgnoreCase)
                     && !value.Equals("L", StringComparison.OrdinalIgnoreCase))
                        return (null, JsonRun.Fail(CliDiagnostics.PlotWspSideUnknown(raw, value)));
                    spec.Side = value.ToUpperInvariant();
                    break;
                case "src":     spec.SrcProbe  = value; break;
                case "load":    spec.LoadProbe = value; break;
                case "gammas":  spec.GammaS    = value; break;
                case "gammal":  spec.GammaL    = value; break;
                case "passive": spec.Passive   = value; break;
                case "theta":
                {
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double th)
                        || !(th > 0.0) || th > 360.0)
                        return (null, JsonRun.Fail(CliDiagnostics.PlotTracePortMalformed(raw, key, value)));
                    spec.Theta = th;
                    break;
                }
                case "gi":
                {
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int gi) || gi < 1)
                        return (null, JsonRun.Fail(CliDiagnostics.PlotTracePortMalformed(raw, key, value)));
                    spec.Gi = gi;
                    break;
                }
                default:
                    spec.AxisPins.Add((field[..eq].Trim(), value));
                    break;
            }
        }

        if (spec.Text.Length == 0)
            return (null, JsonRun.Fail(CliDiagnostics.PlotTraceCubeRequired(raw)));
        // A fit is a histogram's; the other options shape a statistic. Without stat= they would do nothing.
        if (spec.Stat is null && spec.StatOptionGiven is { } opt && !(opt == "fit" && CircuitRF.Core.Expressions.Evaluator.CallsAxisFunction(spec.Text)))
            return (null, JsonRun.Fail(CliDiagnostics.PlotTraceStatOptionWithoutStat(raw, opt)));
        // …and each statistic reads only its own (brief-yield-16 R-ya16-8): the fit is a histogram's, percent= scales a
        // histogram's counts, and a yield sensitivity bins its own variable — the rest would be taken and dropped.
        if (spec.Stat is { } stat)
        {
            var (statName, takes) = StatOptionsOf(stat);
            if (spec.StatOptions.FirstOrDefault(k => !takes.Contains(k)) is { } notTaken)
                return (null, JsonRun.Fail(CliDiagnostics.PlotTraceStatRefused(raw,
                    $"{notTaken}= does nothing with stat={statName}, which takes {(takes.Length == 0 ? "none" : string.Join("=, ", takes) + "=")}.")));
        }

        return (spec, null);
    }

    /// <summary>The spelling of <paramref name="stat"/> and the statistics options it reads.</summary>
    private static (string Name, string[] Takes) StatOptionsOf(TraceStatistic stat) => stat switch
    {
        TraceStatistic.Histogram        => ("histogram", ["bins", "percent", "over", "fit"]),
        TraceStatistic.Cdf              => ("cdf", ["over"]),
        TraceStatistic.Quantile         => ("quantile", ["over"]),
        _                               => ("yieldsens", ["bins", "param"]),
    };

    /// <summary>
    /// One side's <c>|\u0393|</c> ladder, semicolon separated as <c>set=</c> is (a comma is the field
    /// separator). An unparsable rung is DROPPED rather than refusing the trace: the ladder as a
    /// whole still has to leave the side pulled, and an empty result is that side's off state, which
    /// the resolve then names.
    /// </summary>
    private static List<double> Ladder(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var outp = new List<double>();
        foreach (string tok in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (double.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                outp.Add(v);
        return outp;
    }

    /// <summary>Top-level commas only — a comma inside <c>[…]</c> or <c>"…"</c> is part of a cube
    /// shorthand, not a field separator.</summary>
    private static List<string> SplitFields(string text)
    {
        var fields  = new List<string>();
        int start   = 0, depth = 0;
        bool quoted = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"') quoted = !quoted;
            else if (!quoted && c is '[' or '(') depth++;
            else if (!quoted && c is ']' or ')') depth--;
            else if (!quoted && depth == 0 && c == ',')
            {
                if (i > start) fields.Add(text[start..i].Trim());
                start = i + 1;
            }
        }
        if (start < text.Length) fields.Add(text[start..].Trim());
        return fields;
    }

    // ── the document ─────────────────────────────────────────────────────────

    /// <summary>
    /// One <c>--trace</c> as a <see cref="TraceConfig"/>, with its slice resolved against the cubes
    /// the result actually holds. A <c>Y vs X</c> spec is split here, exactly as the trace card's spec
    /// box splits it: everything below builds the Y side, and the X side is carried as the trace's
    /// <see cref="TraceConfig.XSpec"/>. Handing the whole text to the cube parser instead drew Y
    /// against its swept axis, because the parser stops at the closing bracket of <c>Gain[~, :]</c>
    /// and never saw the <c>vs</c> after it.
    /// </summary>
    private static (TraceConfig? Trace, int? Refusal) BuildTrace(
        TraceSpec spec, DataSet data, string sourceRef, int index, PlotType plotType)
    {
        string yText = spec.Text;
        string? xText = null;
        if (VersusSpec.TrySplit(spec.Text, out var ySide, out var xSide, out var versusError))
        {
            yText = ySide;
            xText = xSide;
        }
        else if (versusError.Length > 0)
            return (null, JsonRun.Fail(CliDiagnostics.PlotTraceUnresolved(spec.Raw, spec.Text, versusError)));

        // DUT_1(2,1), as a measure line reads a port matrix, is DUT_1[:, 2, 1] here: the trace card's spelling, so
        // every branch below — and the .cdd it writes — sees the form it already reads.
        yText = PortPairSpelling.Rewrite(yText, data);
        var (tc, refusal) = BuildYTrace(spec, yText, data, sourceRef, index, plotType);
        if (tc is not null && xText is not null) tc.XSpec = xText;
        return (tc, refusal);
    }

    private static (TraceConfig? Trace, int? Refusal) BuildYTrace(
        TraceSpec spec, string text, DataSet data, string sourceRef, int index, PlotType plotType)
    {
        // A key no trace option claims has to name an axis of this trace's own cube. Nothing else takes one.
        foreach (var (axis, _) in spec.AxisPins)
            if (spec.Probe is not null || spec.Metric is not null || BareCubeName(text) is not { Length: > 0 } pinned || !data.Contains(pinned)
                || AxisNamed(data[pinned], axis) is null)
                return (null, JsonRun.Fail(CliDiagnostics.PlotTraceUnknownKey(spec.Raw, axis.ToLowerInvariant())));

        // An axis function (mean_over, histogram, cdf, … — YA-5 R-ya5-6) reads whole cubes, so the trace is an
        // EXPRESSION, evaluated once by the trace card's own evaluator; its one remaining axis is the X. Checked
        // here so a refusal names the problem instead of a picture with no curve in it. One axis function is also a
        // card transform — unwrap(S[:, 2, 1]) is the card's "Unwrap°" — so text the card's own spec parser
        // reads stays a card trace, with its transform on the combo (GitHub discussion 27).
        if (CircuitRF.Core.Expressions.Evaluator.CallsAxisFunction(text)
            && !CubeTraceSpecParser.TryParse(text, data, out _, out _, out _, out _))
        {
            if (spec.I is not null || spec.J is not null || spec.Cut is not null || spec.Port is not null || spec.FreqHz is not null)
                return (null, JsonRun.Fail(CliDiagnostics.PlotTracePortsWithSlice(spec.Raw)));
            if (spec.YText is { } fy)
                text = fy.ToLowerInvariant() switch
                {
                    "imaginary" => $"imag({text})",
                    "db20"      => $"dB20({text})",
                    "db10"      => $"dB10({text})",
                    var f       => $"{f}({text})",
                };
            if (!TraceExpression.TryEvaluate(text, data, plotType, out _, out _, out _, out _, out _, out _, out string exprError))
                return (null, JsonRun.Fail(CliDiagnostics.PlotTraceUnresolved(spec.Raw, text, exprError)));
            return (new TraceConfig
            {
                SourcePath       = sourceRef,
                Expression       = text,
                Slot             = spec.Slot,
                Properties       = new TracePropertiesConfig
                {
                    LineColorIndex   = WheelColor(index),
                    MarkerColorIndex = WheelColor(index),
                },
            }, null);
        }

        // The cube NAME, checked first and in every branch. The parser's own answer for a bare name
        // it does not recognise is "Missing '['" — correct from where it stands, and useless to a
        // caller who simply mistyped a cube or is looking at the wrong run. What that caller needs
        // is the list of what the file holds, so this refusal is made here rather than forwarded.
        if (BareCubeName(text) is { Length: > 0 } bare && !data.Contains(bare))
            return (null, JsonRun.Fail(CliDiagnostics.PlotNoSuchCube(bare, CubeNames(data))));

        // ── a WSProbe metric (WSP-4 R-wsp4-12) ──────────────────────────────
        //
        //  `cube=` names the run's own wsp MATRIX and the metric is taken of it, which is exactly
        //  what the trace card authors — the document this verb writes is the same `.cdd` the GUI
        //  writes, so there is no second probe path here any more than there is a second plotting
        //  one. The refusals are the library's own sentences, which name the run's probes.
        if (spec.Probe is not null || spec.Metric is not null || spec.With is not null
            || spec.Set is not null || spec.Side is not null || spec.Gi is not null
            || spec.SrcProbe is not null || spec.LoadProbe is not null
            || spec.GammaS is not null || spec.GammaL is not null
            || spec.Theta is not null || spec.Passive is not null)
        {
            if (text.Contains('['))
                return (null, JsonRun.Fail(CliDiagnostics.PlotTracePortsWithSlice(spec.Raw)));
            if (spec.Metric is null)
                return (null, JsonRun.Fail(CliDiagnostics.PlotWspMetricRequired(spec.Raw)));
            if (!WspMetrics.TryParse(spec.Metric, out var metric))
                return (null, JsonRun.Fail(CliDiagnostics.PlotWspMetricUnknown(
                    spec.Raw, spec.Metric, string.Join(", ", WspMetrics.All.Select(m => m.Name)))));

            if (WspSource.LeadingAxes(data, text) is not { Length: > 0 } leading)
                return (null, JsonRun.Fail(CliDiagnostics.PlotWspNotAWspCube(spec.Raw, text)));

            var wspSpec = new WspTraceSpec
            {
                Probe  = spec.Probe ?? "",
                With   = spec.With  ?? "",
                Set    = spec.Set is { Length: > 0 } set
                    ? [.. set.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]
                    : [],
                Metric = metric,
                Z0     = spec.Z0 is { Length: > 0 } z0 && double.TryParse(
                             z0, NumberStyles.Float, CultureInfo.InvariantCulture, out double z0v)
                         ? new System.Numerics.Complex(z0v, 0)
                         : System.Numerics.Complex.Zero,
                ActiveSide = spec.Side == "L" ? RfCore.Stability.WspSide.L : RfCore.Stability.WspSide.G,
                SetIndex   = spec.Gi ?? 1,
                SourceProbe   = spec.SrcProbe  ?? "",
                LoadProbe     = spec.LoadProbe ?? "",
                GammaSMags    = Ladder(spec.GammaS),
                GammaLMags    = Ladder(spec.GammaL),
                ThetaStepDeg  = spec.Theta ?? 15.0,
                PassiveSource = spec.Passive ?? "",
            };

            // Resolved HERE rather than at draw time, for the reason every other refusal in this
            // verb is made here: "this run has no probe named GATE, it has DRAIN and SOURCE" is an
            // answer a caller can act on, and a picture with no curve in it is not.
            if (!WspSource.TryEvaluate(data, text, wspSpec, out var wspCube, out string wspErr))
                return (null, JsonRun.Fail(CliDiagnostics.PlotWspUnresolved(spec.Raw, wspErr)));

            // `y=` on a probe trace is the ordinary transform over the metric's own values — the
            // same table the trace card's combo uses, resolved through the spec parser so there is
            // one list of transform names. Absent, the metric's own default applies.
            var wspTransform = WspMetrics.DefaultTransform(metric, plotType);
            if (spec.YText is { } wy)
            {
                string t = wy.Equals("imaginary", StringComparison.OrdinalIgnoreCase) ? "imag" : wy;
                // The parser's OWN table, by name — not by handing it `db(wsp)`, which is not a spec
                // it can read: the cube here is the 2N x 2N matrix and the values are a METRIC of it.
                if (!CubeTraceSpecParser.TryParseTransformName(t, out wspTransform))
                    return (null, JsonRun.Fail(CliDiagnostics.PlotTraceUnresolved(
                        spec.Raw, $"{t}(…)", $"'{wy}' is not a transform. "
                      + "They are: db20, db10, mag, phase, real, imag, conj, none.")));
            }

            // The slice is authored against the METRIC cube's own axes, not the wsp matrix's leading
            // ones: an envelope metric carries the four grid axes (rhoS, thetaS, rhoL, thetaL) and
            // SMenv has no freq axis at all, so slicing against `leading` would pin axes the cube
            // does not have and leave its own unpinned. `wspCube` is what the resolve above produced,
            // which is exactly what the display will read.
            var wspAxes = wspCube!.Axes;
            int wspRank = wspAxes.Count;
            int xIdx = WspMetrics.NeedsEnvelope(metric) ? -1 : 0;
            for (int d = 0; d < wspRank; d++)
                if (wspAxes[d].Name == "freq") { xIdx = d; break; }
            if (xIdx < 0)
                // An envelope quantity with no frequency axis is read AGAINST PHASE ([E] Fig. 6-9);
                // the pulled side's theta is the x axis, and a length-1 axis is not one.
                for (int d = 0; d < wspRank; d++)
                    if (wspAxes[d].Name is "thetaS" or "thetaL" && wspAxes[d].Length > 1) { xIdx = d; break; }
            if (xIdx < 0) xIdx = 0;

            var wspSlice = new AxisSlice[wspRank];
            for (int d = 0; d < wspRank; d++)
                wspSlice[d] = d == xIdx
                    ? new AxisSlice(wspAxes[d].Name, AxisRole.KeepAsX, 0)
                    : new AxisSlice(wspAxes[d].Name, AxisRole.PinToIndex, 0);

            return (new TraceConfig
            {
                SourcePath       = sourceRef,
                CubeName         = text,
                CubeSlice        = [.. wspSlice.Select(AxisSliceConfig.From)],
                CubeTransform    = wspTransform,
                Slot             = spec.Slot,
                WsProbe          = new WspTraceConfig
                {
                    Probe      = wspSpec.Probe,
                    With       = wspSpec.With,
                    Set        = [.. wspSpec.Set],
                    Metric     = wspSpec.Metric,
                    Z0         = wspSpec.Z0.Real.ToString("G6", CultureInfo.InvariantCulture),
                    ActiveSide = wspSpec.ActiveSide,
                    SetIndex   = wspSpec.SetIndex,
                    SourceProbe   = wspSpec.SourceProbe,
                    LoadProbe     = wspSpec.LoadProbe,
                    GammaSMags    = [.. wspSpec.GammaSMags],
                    GammaLMags    = [.. wspSpec.GammaLMags],
                    ThetaStepDeg  = wspSpec.ThetaStepDeg,
                    PassiveSource = wspSpec.PassiveSource,
                },
                Properties       = new TracePropertiesConfig
                {
                    LineColorIndex   = WheelColor(index),
                    MarkerColorIndex = WheelColor(index),
                },
            }, null);
        }

        // ── the two pattern spellings (ANT-7 §3) ─────────────────────────────
        //
        //  Both are shorthand over the SAME general slice mechanism everything else uses — they
        //  build the bracket text and hand it to the trace card's own parser, so what is authored
        //  here is a `.cdd` the window would have written and there is no second resolve path.
        //
        //    cut=<deg>  pin freq and phi, sweep theta   — the E-plane / H-plane plot
        //    cut=all    pin freq,         sweep theta, iterate phi as a family — the whole pattern
        //
        //  A cut with no y= reads in decibels, by the trace card's own rule: U in W/sr on a dB radial axis is a flat circle at 0 dB.
        string? patternY = null;
        if (spec.Cut is not null)
        {
            if (text.Contains('['))
                return (null, JsonRun.Fail(CliDiagnostics.PlotTracePortsWithSlice(spec.Raw)));

            var pcube = data[text];
            if (!HasAxis(pcube, "theta") || !HasAxis(pcube, "phi"))
                return (null, JsonRun.Fail(CliDiagnostics.PlotCutNeedsPatternAxes(
                    spec.Raw, text, AxisNames(pcube))));

            bool wholePattern = spec.Cut.Equals("all", StringComparison.OrdinalIgnoreCase);
            int  phiIndex     = 0;
            if (!wholePattern)
            {
                if (!double.TryParse(spec.Cut, NumberStyles.Float, CultureInfo.InvariantCulture, out double phiDeg))
                    return (null, JsonRun.Fail(CliDiagnostics.PlotCutMalformed(spec.Raw, spec.Cut)));
                phiIndex = NearestIndex(AxisOf(pcube, "phi")!.Values, phiDeg, out double gotPhi);
                Console.Error.WriteLine(
                    $"[circuitRF] cut at phi = {gotPhi.ToString("0.###", CultureInfo.InvariantCulture)}°"
                  + (Math.Abs(gotPhi - phiDeg) > 1e-9
                        ? $" (nearest sample to the {phiDeg.ToString("0.###", CultureInfo.InvariantCulture)}° asked for)"
                        : ""));
            }

            // R-cp5-5 — a cut over a sweep is one curve per value, over the innermost sweep axis no key pinned. There is one family
            // to a trace, so any other axis has to be pinned, and a pin nobody asked for is said rather than drawn as if it were the plot.
            int familyDim = -1;
            for (int d = pcube.Rank - 1; d >= 0 && familyDim < 0 && !wholePattern; d--)
                if (IsSweepAxis(pcube.Axes[d]) && !spec.AxisPins.Any(p => Same(p.Axis, pcube.Axes[d].Name))) familyDim = d;
            spec.OverSweep = familyDim >= 0 || spec.AxisPins.Exists(p => Same(p.Value, "all"));

            var ptok = new string[pcube.Rank];
            for (int d = 0; d < pcube.Rank; d++)
            {
                var ax = pcube.Axes[d];
                if (AxisPinToken(spec, ax, out string? pin) is { } badPin) return (null, badPin);
                ptok[d] = ax.Name switch
                {
                    "theta" => ":",
                    "phi"   => wholePattern ? "~" : phiIndex.ToString(CultureInfo.InvariantCulture),
                    "port"  => PortToken(ax, spec.Port),
                    "freq"  => FreqToken(ax, spec.FreqHz),
                    _ when pin is not null => pin,
                    _ when d == familyDim => "~",
                    _ => FirstOfSweepAxis(ax),
                };
            }
            if (spec.Port is { } wantPort && !HasAxis(pcube, "port"))
                return (null, JsonRun.Fail(CliDiagnostics.PlotNoPortAxis(text, "port", AxisNames(pcube))));

            patternY = Trace.DefaultPatternTransform(pcube.Unit, pcube.DataKind == DataKind.Complex, text) switch
            {
                CubeTransform.dB20 => "db20",
                CubeTransform.dB10 => "db10",
                _ => null,
            };
            text = $"{text}[{string.Join(", ", ptok)}]";
        }
        // `port=`/`freq=` alone are the same convenience without a cut — they pin one named axis on
        // a cube whose other axes are already one sample deep, which every metric cube is.
        else if (spec.Port is not null || spec.FreqHz is not null || spec.AxisPins.Count > 0)
        {
            if (text.Contains('['))
                return (null, JsonRun.Fail(CliDiagnostics.PlotTracePortsWithSlice(spec.Raw)));

            var qcube = data[text];
            if (spec.Port is not null && !HasAxis(qcube, "port"))
                return (null, JsonRun.Fail(CliDiagnostics.PlotNoPortAxis(text, "port", AxisNames(qcube))));
            if (spec.FreqHz is not null && !HasAxis(qcube, "freq"))
                return (null, JsonRun.Fail(CliDiagnostics.PlotNoPortAxis(text, "freq", AxisNames(qcube))));

            var qtok = new string[qcube.Rank];
            bool xTaken = false;
            for (int d = 0; d < qcube.Rank; d++)
            {
                var ax = qcube.Axes[d];
                if (ax.Name == "port" && spec.Port is not null) { qtok[d] = PortToken(ax, spec.Port); continue; }
                if (ax.Name == "freq" && spec.FreqHz is not null) { qtok[d] = FreqToken(ax, spec.FreqHz); continue; }
                if (AxisPinToken(spec, ax, out string? pin) is { } badPin) return (null, badPin);
                if (pin is not null) { qtok[d] = pin; continue; }
                // The first axis nobody pinned is the sweep. Anything after it is pinned, exactly as
                // the parser's own positional convention would have resolved a bare name. A port pinned here is
                // a port number as everywhere else; "0" is not one.
                if (xTaken && ax.Name == "port") { qtok[d] = PortToken(ax, null); continue; }
                qtok[d] = xTaken ? "0" : ":";
                xTaken  = true;
            }
            text = $"{text}[{string.Join(", ", qtok)}]";
        }

        // i/j pin the axes NAMED i and j, by port number. They are the convenience over the
        // shorthand, so a spec that already carries a slice is a caller saying both things at once,
        // and it is refused rather than one of them being dropped.
        if (spec.I is not null || spec.J is not null)
        {
            if (text.Contains('['))
                return (null, JsonRun.Fail(CliDiagnostics.PlotTracePortsWithSlice(spec.Raw)));

            var cube = data[text];

            if (spec.I is not null && !cube.Axes.Any(a => a.Name.Equals("i", StringComparison.OrdinalIgnoreCase)))
                return (null, JsonRun.Fail(CliDiagnostics.PlotNoPortAxis(text, "i", AxisNames(cube))));
            if (spec.J is not null && !cube.Axes.Any(a => a.Name.Equals("j", StringComparison.OrdinalIgnoreCase)))
                return (null, JsonRun.Fail(CliDiagnostics.PlotNoPortAxis(text, "j", AxisNames(cube))));

            var tokens = new string[cube.Rank];
            for (int d = 0; d < cube.Rank; d++)
            {
                var  axis = cube.Axes[d];
                int? want = axis.Name.Equals("i", StringComparison.OrdinalIgnoreCase) ? spec.I
                            : axis.Name.Equals("j", StringComparison.OrdinalIgnoreCase) ? spec.J
                            : null;
                // The PORT NUMBER, verbatim: the shorthand's own integer token on an `i`/`j` axis is
                // 1-based (S[:,2,1] is S21, which is what makes that spelling readable), and the
                // range check that goes with it is the parser's. Emitting a 0-based index here would
                // have been the same number shifted by one — the quietest possible wrong answer,
                // since S12 and S21 are both legal.
                tokens[d] = want is null ? ":" : want.Value.ToString(CultureInfo.InvariantCulture);
            }

            text = $"{text}[{string.Join(", ", tokens)}]";
        }

        // `y=` becomes the transform PREFIX on the spec, in the function-call form the trace card's
        // own picker emits — so there is one table of transform names and it is the parser's.
        if ((spec.YText ?? patternY) is { } y)
        {
            string t = y.Equals("imaginary", StringComparison.OrdinalIgnoreCase) ? "imag" : y.ToLowerInvariant();
            text = $"{t}({text})";
        }

        if (!CubeTraceSpecParser.TryParse(text, data, out string cubeName, out var slice,
                                          out var transform, out string parseError))
            return (null, JsonRun.Fail(CliDiagnostics.PlotTraceUnresolved(spec.Raw, text, parseError)));

        // A rank-0 cube is one number. It is a legal thing to put on a Table and not a curve, and a
        // plot of it would be an empty picture — R-rnd4-4's most dangerous output.
        if (slice is null || slice.Length == 0)
            return (null, JsonRun.Fail(CliDiagnostics.PlotCubeIsScalar(cubeName)));

        return (new TraceConfig
        {
            SourcePath       = sourceRef,
            CubeName         = cubeName,
            CubeSlice        = [.. slice.Select(AxisSliceConfig.From)],
            CubeTransform    = transform,
            Slot             = spec.Slot,
            // `ref=` is carried WITHOUT checking that the cube is a referenced level: the resolve
            // decides that from the DataSet (unit dBm + a published reference) and an override on
            // anything else is inert, exactly as it is in the window. Refusing here would mean a
            // second copy of that rule in the one place it could disagree with the first.
            ReferenceInputPowerDbmOverride = spec.RefPowerDbm,
            // The colour wheel the window walks, in its own order — TraceProperties.LineColorOrder,
            // whose first entry is 12 (red) rather than 0. Using the trace's ordinal directly would
            // have given the first trace colour 0, which is black: invisible on a dark variant, and
            // nothing would have said so.
            Properties       = new TracePropertiesConfig
            {
                LineColorIndex   = WheelColor(index),
                MarkerColorIndex = WheelColor(index),
            },
        }, null);
    }

    /// <summary>
    /// A trace over a run at each corner (brief-yield-16 R-ya16-3), whose cubes carry a <c>corner</c> axis outside
    /// <c>trial</c>: <c>corner=&lt;name&gt;</c> pins that corner; a statistic with no corner named is one trace per corner,
    /// each pinned — never the first corner alone, which is what leaving the axis free reads. Any other trace is returned
    /// as it stands.
    /// </summary>
    private static (List<TraceConfig>? Traces, int? Refusal) PinCorners(TraceSpec spec, TraceConfig tc, DataSet data, int index)
    {
        int at = tc.CubeSlice.FindIndex(x => x.AxisName == TraceStatistics.CornerAxis);
        var axis = at < 0 || tc.CubeName is null ? null
                 : data[tc.CubeName].Axes.FirstOrDefault(a => a.Name == TraceStatistics.CornerAxis);
        string[] names = axis is null ? []
                       : axis.Labels is { Length: > 0 } l ? l : [.. axis.Values.Select(v => v.ToString(CultureInfo.InvariantCulture))];
        if (spec.Corner is { } want)
        {
            if (axis is null)
                return (null, JsonRun.Fail(CliDiagnostics.PlotNoPortAxis(tc.CubeName ?? spec.Text, "corner",
                    tc.CubeName is null ? "none" : AxisNames(data[tc.CubeName]))));
            int k = Array.IndexOf(names, want);
            if (k < 0)
                return (null, JsonRun.Fail(CliDiagnostics.PlotTraceStatRefused(spec.Raw,
                    $"there is no corner '{want}'. The corners are: {string.Join(", ", names)}.")));
            return ([Pinned(tc, at, k, names[k], index)], null);
        }
        if (spec.Stat is null || axis is null || tc.CubeSlice[at].Role == AxisRole.PinToIndex) return ([tc], null);
        return ([.. names.Select((n, k) => Pinned(tc, at, k, n, index + k))], null);
    }

    /// <summary>A copy of <paramref name="tc"/> with slice entry <paramref name="at"/> pinned to corner <paramref name="k"/>,
    /// in the wheel colour of <paramref name="colour"/>.</summary>
    private static TraceConfig Pinned(TraceConfig tc, int at, int k, string label, int colour)
    {
        var copy = JsonSerializer.Deserialize<TraceConfig>(JsonSerializer.Serialize(tc, DataDisplayJson.Options), DataDisplayJson.Options)!;
        copy.CubeSlice[at] = new AxisSliceConfig { AxisName = TraceStatistics.CornerAxis, Role = AxisRole.PinToIndex, Index = k, Label = label };
        copy.Properties.LineColorIndex = copy.Properties.MarkerColorIndex = WheelColor(colour);
        return copy;
    }

    /// <summary>
    /// <c>colorby=</c> and <c>envelope=</c> where they would change nothing (brief-yield-16 R-ya16-8): on a statistic,
    /// which replaces the trials it would colour; an envelope on a trace that is not a family, or not on a rect plot
    /// (<see cref="TrialViews.EnvelopeRefusal"/>); a colour that cannot reach the trace's members
    /// (<see cref="TrialViews.ColourByRefusal"/>).
    /// </summary>
    private static int? TrialOptionRefusal(TraceSpec spec, TraceConfig tc, DataSet data, PlotType plotType)
    {
        bool envelope = spec.Envelope is { } env && env.IsOn;
        if (spec.ColorBy is null && !envelope) return null;
        string key = spec.ColorBy is not null ? "colorby" : "envelope";
        if (spec.Stat is not null)
            return JsonRun.Fail(CliDiagnostics.PlotTraceStatRefused(spec.Raw,
                $"{key}= draws on a trace's trials, and stat= replaces them with a statistic of them."));
        var trace = new Trace(new SNP([1e9], 2), MatrixType.S, 0, 0, DependentVarFormat.Db, false)
        {
            CubeName = tc.CubeName,
            Slice    = tc.CubeSlice.Count > 0 ? [.. tc.CubeSlice.Select(x => x.ToSlice())] : null,
        };
        if (envelope && TrialViews.EnvelopeRefusal(trace, plotType) is { } noBand)
            return JsonRun.Fail(CliDiagnostics.PlotTraceStatRefused(spec.Raw, noBand));
        if (spec.ColorBy is { } by && TrialViews.ColourByRefusal(trace, data, by) is { } noColour)
            return JsonRun.Fail(CliDiagnostics.PlotTraceStatRefused(spec.Raw, noColour));
        return null;
    }

    /// <summary>
    /// <c>style=</c>, <c>stat=</c> and <c>fit=</c> on one built trace (brief-yield-8 R-ya8-6). A statistic is
    /// <see cref="TraceStatistics.Build"/> — the trace card's Statistics menu, as a function — applied to the trace the
    /// spec built, so the document written here is the one the menu would have written, origin and all. A yield
    /// sensitivity also returns its companion series (the trials per bin).
    /// </summary>
    private static (TraceConfig? Companion, int? Refusal) ApplyStatistics(
        TraceSpec spec, TraceConfig tc, DataSet data, PlotType plotType)
    {
        TraceConfig? companion = null;
        if (spec.Stat is { } kind)
        {
            var trace = new Trace(new SNP([1e9], 2), MatrixType.S, 0, 0, DependentVarFormat.Db)
            {
                Slot       = tc.Slot,
                Expression = tc.Expression,
                CubeName   = tc.CubeName,
                Slice      = tc.CubeSlice.Count > 0 ? [.. tc.CubeSlice.Select(x => x.ToSlice())] : null,
                Transform  = tc.CubeTransform,
            };
            string? statSpec = spec.Param is null ? null
                : TraceStatistics.StatSpecs(data).FirstOrDefault(x => x == spec.Param || x == "trials.stat:" + spec.Param
                                                                    || x == "trials." + spec.Param) ?? spec.Param;
            var (rewrite, why) = TraceStatistics.Build(trace, data, kind, spec.Over, spec.Bins, spec.Percent, statSpec);
            if (rewrite is null) return (null, JsonRun.Fail(CliDiagnostics.PlotTraceStatRefused(spec.Raw, why!)));
            TraceStatistics.Apply(trace, rewrite);

            // Checked here, in the evaluator's own words, rather than drawn as an empty plot.
            if (!TraceExpression.TryEvaluate(rewrite.Expression, data, plotType, out _, out _, out _, out _, out _, out _, out string err))
                return (null, JsonRun.Fail(CliDiagnostics.PlotTraceUnresolved(spec.Raw, rewrite.Expression, err)));

            tc.Expression       = trace.Expression;
            tc.CubeName         = null;
            tc.CubeSlice        = [];
            tc.CubeTransform    = CubeTransform.None;
            tc.StatisticsOrigin = StatisticsOriginConfig.From(trace.StatisticsOrigin);
            tc.Properties.DrawStyle = rewrite.Style;

            if (rewrite.Companion is { } ce)
            {
                var c = TraceStatistics.CompanionOf(trace, ce);
                companion = new TraceConfig
                {
                    SourcePath       = tc.SourcePath,
                    Expression       = c.Expression,
                    Slot             = c.Slot,
                    StatisticsOrigin = StatisticsOriginConfig.From(c.StatisticsOrigin),
                    Properties       = new TracePropertiesConfig
                    {
                        LineColorIndex   = tc.Properties.LineColorIndex,
                        MarkerColorIndex = tc.Properties.MarkerColorIndex,
                        DrawStyle        = c.Properties.DrawStyle,
                    },
                };
            }
        }
        if (spec.Style is { } style) tc.Properties.DrawStyle = style;
        if (spec.NormalFit) tc.NormalFit = true;
        // The trial views (R-ya9-7), in the fields the window writes — absent ones keep the defaults.
        if (spec.ColorBy is { } by) tc.ColorBy = by;
        if (spec.Envelope is { } env) tc.Envelope = env.Spelling;
        if (spec.Curves is { } curves) tc.Curves = curves ? null : false;
        if (spec.Nominal is { } nominal) tc.Nominal = nominal ? null : false;
        if (spec.FitLine) tc.FitLine = true;
        return (companion, null);
    }

    /// <summary>
    /// The cube a spec names, before any slice or transform — the whole of <c>S</c>, <c>S[:,2,1]</c>,
    /// <c>mag(Pout)</c> and <c>db S[:,2,1]</c>. Deliberately loose: it exists only to make a
    /// mistyped NAME a refusal that lists the real ones, and anything it gets wrong falls through to
    /// the parser, which is the authority on the rest of the syntax.
    /// </summary>
    private static string BareCubeName(string spec)
    {
        string t = spec.Trim();

        int bracket = t.IndexOf('[');
        if (bracket >= 0) t = t[..bracket];

        // `mag(Pout)` and the half-open `mag(S` left behind by dropping the slice.
        int paren = t.LastIndexOf('(');
        if (paren >= 0) t = t[(paren + 1)..];

        // `db S` — the space-separated transform form.
        int space = t.LastIndexOfAny([' ', '\t']);
        if (space >= 0) t = t[(space + 1)..];

        return t.Trim().TrimEnd(')');
    }

    /// <summary>The nth trace's colour, from the order the window rotates through.</summary>
    /// <summary><c>color=</c>'s names: the trace card's own colours, less the ones a light plot hides.</summary>
    private static readonly Dictionary<string, int> TraceColors = new(StringComparer.Ordinal)
    {
        ["black"] = 0, ["blue"] = 1, ["brown"] = 2, ["cyan"] = 4, ["gray"] = 5, ["green"] = 6, ["indigo"] = 7, ["mint"] = 8, ["orange"] = 9,
        ["pink"] = 10, ["purple"] = 11, ["red"] = 12, ["teal"] = 13, ["cornflower"] = 16,
    };

    private static int WheelColor(int index)
        => TraceProperties.LineColorOrder[index % TraceProperties.LineColorOrder.Length];

    private static string AxisNames(DataCube cube) => string.Join(", ", cube.Axes.Select(a => a.Name));

    private static Axis? AxisOf(DataCube cube, string name) =>
        cube.Axes.FirstOrDefault(a => a.Name.Equals(name, StringComparison.Ordinal));

    private static bool HasAxis(DataCube cube, string name) => AxisOf(cube, name) is not null;

    /// <summary>The index of the sample nearest <paramref name="want"/>, and the value it actually
    /// landed on — which the caller REPORTS, because a pin that silently moved is a plot of a
    /// different cut.</summary>
    private static int NearestIndex(double[] values, double want, out double got)
    {
        int best = 0;
        double bestD = double.PositiveInfinity;
        for (int k = 0; k < values.Length; k++)
        {
            double d = Math.Abs(values[k] - want);
            if (d < bestD) { bestD = d; best = k; }
        }
        got = values.Length > 0 ? values[best] : double.NaN;
        return best;
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static Axis? AxisNamed(DataCube cube, string name) => cube.Axes.FirstOrDefault(a => Same(a.Name, name));

    /// <summary>An axis a sweep put on a pattern: more than one numeric sample, and none of the axes a pattern, a corner run or a trial run has of its own.</summary>
    private static bool IsSweepAxis(Axis axis)
        => axis.Length > 1 && axis.Labels is null
           && axis.Name is not ("theta" or "phi" or "port" or "freq" or "corner" or CircuitRF.Core.Expressions.Evaluator.TrialAxis);

    /// <summary>A sweep axis nothing pinned and no family is iterating: its first value, and it says so.</summary>
    private static string FirstOfSweepAxis(Axis axis)
    {
        if (IsSweepAxis(axis))
            Console.Error.WriteLine($"[circuitRF] {axis.Name} pinned to its first value, {axis.Values[0].ToString("G6", CultureInfo.InvariantCulture)}{(axis.Unit is { Length: > 0 } u ? " " + u : "")}; " +
                                    $"name another with {axis.Name}=<value> in the trace");
        return "0";
    }

    /// <summary>The token for an axis the trace pins by name (R-cp5-5): <c>all</c> a family, otherwise the nearest sample's index, reported as <see cref="FreqToken"/> reports one.
    /// Returns the refusal when the value is not a number.</summary>
    private static int? AxisPinToken(TraceSpec spec, Axis axis, out string? token)
    {
        token = null;
        foreach (var (name, value) in spec.AxisPins)
        {
            if (!Same(name, axis.Name)) continue;
            if (Same(value, "all")) { token = "~"; return null; }
            if (!CircuitRF.Core.Netlist.Spice.SpiceNumber.TryParse(value, out double want))
                return JsonRun.Fail(CliDiagnostics.PlotTraceAxisValueMalformed(spec.Raw, axis.Name, value));
            int at = NearestIndex(axis.Values, want, out double got);
            Console.Error.WriteLine($"[circuitRF] {axis.Name} pinned to {got.ToString("G6", CultureInfo.InvariantCulture)}{(axis.Unit is { Length: > 0 } u ? " " + u : "")}"
                                    + (Math.Abs(got - want) > 1e-9 * Math.Abs(got) ? " (nearest sample)" : ""));
            token = at.ToString(CultureInfo.InvariantCulture);
            return null;
        }
        return null;
    }

    /// <summary>
    /// The token for a <c>port</c> axis. <b>A 1-based PORT NUMBER, verbatim</b> — the same trap
    /// <c>i</c>/<c>j</c> already record, and the reason the parser resolves it against the axis's own
    /// VALUES rather than by subtracting one: a far-field cube's port axis carries the numbers of the
    /// ports that were driven, which need not start at 1. With no <c>port=</c> given, the FIRST port
    /// the run holds, written as its number so the authored `.cdd` reads the same way.
    /// </summary>
    private static string PortToken(Axis axis, int? port)
    {
        double n = port ?? (axis.Values.Length > 0 ? axis.Values[0] : 1.0);
        return n.ToString("0.###", CultureInfo.InvariantCulture);
    }

    /// <summary>The token for a <c>freq</c> axis: the nearest sample's INDEX (a frequency axis is
    /// indexed, not numbered), or 0 when the caller named none.</summary>
    private static string FreqToken(Axis axis, double? fHz)
    {
        if (fHz is not double f) return "0";
        int idx = NearestIndex(axis.Values, f, out double got);
        Console.Error.WriteLine(
            $"[circuitRF] freq pinned to {got.ToString("G6", CultureInfo.InvariantCulture)} Hz"
          + (Math.Abs(got - f) > 1e-6 ? " (nearest sample)" : ""));
        return idx.ToString(CultureInfo.InvariantCulture);
    }

    private static string CubeNames(DataSet ds)
        => string.Join(", ", ds.Groups.SelectMany(g => ds.CubesIn(g).Keys
            .Select(c => g == DataSet.DefaultGroup ? c : $"{g}.{c}")));

    /// <summary>
    /// The whole document: one tab, one plot, the traces given. Written as the CURRENT format
    /// version with a tab, rather than as the legacy top-level plot list, so <c>--write-cdd</c>
    /// produces a file the application opens as itself.
    /// </summary>
    private static DataDisplayConfig BuildConfig(Options o, List<TraceConfig> traces)
    {
        bool   square = o.Type is PlotType.Smith or PlotType.Polar;
        double w      = square ? SquareSize : RectWidth;
        double ratio  = AppSettings.Current.RectAspectRatio;
        double h      = square ? SquareSize
                      : o.Type == PlotType.Rect && ratio > 0 ? w / ratio
                      : 360;
        if (o is { Fill: true, Width: { } fillW, Height: { } fillH }) (w, h) = square ? (Math.Min(fillW, fillH), Math.Min(fillW, fillH)) : (fillW, fillH);

        var container = new PlotContainerConfig
        {
            Left     = 0,
            Top      = 0,
            Width    = w,
            Height   = h,
            PlotType = o.Type,
            FreqUnit = o.FreqUnit,
            Traces   = traces,
            Axes     = BuildAxes(o),
        };

        container.PolarRadial           = o.Radial;
        container.PolarDbFloor          = o.DbFloor;
        container.PolarDbRingStep       = o.DbRingStep;
        container.PolarDbReference      = o.DbRef;
        container.PolarDbReferenceValue = o.DbRefValue;
        container.PolarDbUnit           = o.DbUnit;
        container.PolarAngleLabels      = o.AngleLabels;
        container.Legend                = o.Legend;
        container.SpecLines             = o.SpecLines;

        var cam = o.Camera ?? PatternCamera.Default;
        container.SurfaceAzimuthDeg   = cam.AzimuthDeg;
        container.SurfaceElevationDeg = cam.ElevationDeg;
        container.SurfaceZoom         = cam.Zoom;
        if (o.ColorMap is { } cmap) container.SurfaceColorMap = cmap;

        if (o.Title   is { } title)  { container.CustomTitle   = title;  container.CustomTitleOn   = true; }
        if (o.TitleSize is { } size and not 100) container.TitleSize = size;
        if (o.XLabel  is { } xl)     { container.CustomXLabel  = xl;     container.CustomXLabelOn  = true; }
        if (o.YLabel  is { } yl)     { container.CustomYLabel  = yl;     container.CustomYLabelOn  = true; }
        if (o.Y2Label is { } y2l)    { container.CustomY2Label = y2l;    container.CustomY2LabelOn = true; }

        return new DataDisplayConfig
        {
            FormatVersion      = DataDisplayConfig.CurrentFormatVersion,
            SelectedDataSource = Path.GetFileName(o.Result!),
            Tabs               = [new TabConfig { Name = "Tab 1", Plots = [container] }],
        };
    }

    /// <summary>
    /// The verb's middle: the parsed options and the result's data as the document it draws — every trace built,
    /// pinned, given its statistics and its back branch, then <see cref="BuildConfig"/>. Its own method so a plugin's
    /// <c>plot</c> view is composed by this same code (<see cref="PluginPlots"/>, brief-plg-3 §1) rather than a copy.
    /// </summary>
    private static (DataDisplayConfig? Config, int? Refusal) Compose(Options o, DataSet result, string resultName,
                                                                     IReadOnlyDictionary<string, DataSet>? sources = null)
    {
        var traces = new List<TraceConfig>(o.Traces.Count);
        for (int i = 0; i < o.Traces.Count; i++)
        {
            // brief-icf-1 R-icf1-9 — a trace naming file= reads that result, bound by its full path; the rest read the command's.
            DataSet data = result;
            string sourceName = resultName;
            if (o.Traces[i].Source is { } src)
            {
                if (sources?.GetValueOrDefault(src) is not { } own) return (null, JsonRun.Fail(CliDiagnostics.PlotResultNotFound(src)));
                (data, sourceName) = (own, src);
            }
            var (tc, refusal) = BuildTrace(o.Traces[i], data, sourceName, i, o.Type);
            if (refusal is { } r) return (null, r);
            tc!.Label = o.Traces[i].Label;
            tc.NoLegend = o.Traces[i].NoLegend;
            if (o.Traces[i].Line is { } lineType) tc.Properties.LineType = lineType;
            if (o.Traces[i].Color is { } chosen) tc.Properties.LineColorIndex = tc.Properties.MarkerColorIndex = chosen;
            if (o.Traces[i].Width is { } width) tc.Properties.LineWidth = width;
            if (o.Traces[i].Opacity is { } opacity and not 1) tc.Properties.LineOpacity = opacity;
            if (o.Traces[i].Glyph is { } glyph) (tc.Properties.MarkerEnabled, tc.Properties.MarkerType) = (true, glyph);
            if (o.Traces[i].GlyphSize is { } glyphSize) tc.Properties.MarkerSize = glyphSize;
            if (o.Traces[i].GlyphColor is { } glyphColor) tc.Properties.MarkerColorIndex = glyphColor;
            var (perCorner, cornerRefusal) = PinCorners(o.Traces[i], tc!, data, i);
            if (cornerRefusal is { } cr) return (null, cr);
            foreach (var one in perCorner!)
            {
                if (TrialOptionRefusal(o.Traces[i], one, data, o.Type) is { } tr) return (null, tr);
                var (companion, statRefusal) = ApplyStatistics(o.Traces[i], one, data, o.Type);
                if (statRefusal is { } sr) return (null, sr);
                traces.Add(one);
                if (companion is not null) traces.Add(companion);
            }
            tc = perCorner![0];

            // ── A CUT IS A PLANE, SO IT IS TWO TRACES (2026-09-10) ───────────────────────────
            //
            //  PlanarBeamwidth has said since ANT-5 that a cut runs from -theta_max through
            //  broadside to +theta_max with the negative half on the phi + 180 branch — it samples
            //  BOTH azimuths, and refuses when the grid has only one of them. The plot drew one
            //  branch, so a polar cut was a QUARTER of the disc and a beamwidth read off the
            //  picture was half the one the metric published. Measured on an imported 1.74 GHz
            //  patch; ANT-7 §4 had already anticipated "a polar plot occupying a half-disc".
            //
            //  The back branch is an ORDINARY cube trace through the ordinary resolve — the same
            //  spec with its cut moved 180 — carrying MirrorPatternAngle so it draws at -angle.
            //  It keeps the front branch's colour, because the two halves are one curve; it keeps
            //  its OWN label, because `phi=180 deg` is what says where the negative half came from.
            //
            //  Gated to a dB-radial POLAR plot, and that is not caution: on a linear polar plot
            //  nothing reads MirrorPatternAngle, so the second trace would draw a duplicate curve
            //  on top of the first, and on a rect plot the negative half is an x-axis question
            //  rather than an angle one. `cut=all` is excluded because a family already carries
            //  every azimuth, the back branch among them.
            //  --whole-plane asks for the SAME picture out of ONE trace: the resolve fetches the
            //  phi + 180 slice itself and draws the plane as one curve. Two cuts are then two
            //  traces rather than four, with one colour, one label and one marker set each.
            if (o.Type == PlotType.Polar && o.Radial == PolarRadialMode.Db
                && o.Traces[i].BackBranchCut() is { } backCut)
            {
                if (o.WholePlane)
                {
                    tc!.PatternWholePlane = true;
                }
                else
                {
                    var (btc, brefusal) = BuildTrace(o.Traces[i].WithCut(backCut), data,
                                                     sourceName, i, o.Type);
                    if (brefusal is { } br) return (null, br);
                    btc!.MirrorPatternAngle = true;
                    traces.Add(btc);
                }
            }
        }

        // R-cp5-5 — a cut's curves over a sweep are told apart by the legend, so one opens unless --legend said otherwise.
        if (!o.LegendStated && o.Traces.Exists(t => t.OverSweep)) o.Legend = LegendPlacement.Inside;


        return (BuildConfig(o, traces), null);
    }

    /// <summary>
    /// <c>plot</c>'s own argument parse and composition, for an argument list that did not come from a command line
    /// — a plugin's plot spec spelled as the flags it means (brief-plg-3 §1). No file is read and nothing is drawn;
    /// a refusal is the sentence the verb would have printed, captured rather than written to the run's diagnostics.
    /// </summary>
    internal static (DataDisplayConfig? Config, string? Refusal) ComposeArguments(IReadOnlyList<string> args, DataSet data, string sourceName)
    {
        using var isolated = JsonRun.Isolate();
        var o = new Options { Result = sourceName };
        string? First() => JsonRun.CapturedDiagnostics.FirstOrDefault()?.Message;
        if (Parse([.. args], o) is not null) return (null, First() ?? "the plot spec could not be read.");
        if (o.Traces.Count == 0) return (null, "the plot names no traces.");
        var (config, refusal) = Compose(o, data, sourceName);
        if (refusal is not null) return (null, First() ?? "the plot could not be composed.");
        return (config, null);
    }

    /// <summary>
    /// The document as <c>--write-cdd</c> writes it (EMB-5 R-emb5-14): a copy whose every reference to the result —
    /// each trace's <c>SourcePath</c> and <c>XSourcePath</c>, the selection, an alias key — is the result's path
    /// RELATIVE TO THE <c>.cdd</c>'s OWN FOLDER. The drawn config names the bare file name, which the render resolves
    /// beside the result; written as that, a <c>.cdd</c> put anywhere but beside its result named a file that is not
    /// there. Both readers — <c>render</c> and the application — look beside the document first.
    /// </summary>
    internal static DataDisplayConfig Relocated(DataDisplayConfig config, string result, string cddDir,
                                                IEnumerable<string>? sources = null)
    {
        string bare = Path.GetFileName(result);
        string rel  = Path.GetRelativePath(cddDir, Path.GetFullPath(result)).Replace('\\', '/');
        var copy = JsonSerializer.Deserialize<DataDisplayConfig>(JsonSerializer.Serialize(config, DataDisplayJson.Options),
                                                                 DataDisplayJson.Options)!;
        // brief-icf-1 R-icf1-9 — a trace's own file= is a full path in the drawn config, written relative to the .cdd as the result is.
        var own = (sources ?? []).ToDictionary(p => p, p => Path.GetRelativePath(cddDir, p).Replace('\\', '/'), StringComparer.Ordinal);
        string? Map(string? s) => s == bare ? rel : s is not null && own.TryGetValue(s, out var r) ? r : s;
        copy.SelectedDataSource = Map(copy.SelectedDataSource);
        foreach (var tab in copy.Tabs)
        foreach (var plot in tab.Plots)
        foreach (var trace in plot.Traces)
        {
            trace.SourcePath  = Map(trace.SourcePath);
            trace.XSourcePath = Map(trace.XSourcePath);
        }
        if (copy.SourceAliases.Remove(bare, out var alias)) copy.SourceAliases[rel] = alias;
        return copy;
    }

    /// <summary>
    /// The axis window, or null for full autoscale.
    ///
    /// <para><b>A HALF window is deliberate and it works.</b> <c>Plot.RestoreAxesFromConfig</c> tests
    /// the window's validity as width AND height, and re-autoscales only the axes whose own flag is
    /// still set — and <c>AutoscaleCore("x")</c> preserves Y while <c>("y")</c> preserves X. So
    /// <c>--x</c> alone pins X and autoscales Y, which is what a caller asking for one of them
    /// means.</para>
    /// </summary>
    private static AxesConfig? BuildAxes(Options o)
    {
        if (o.X is null && o.Y is null && o.Y2 is null && o.Axes.Count == 0) return null;
        AxisSpec? Of(AxisId id) => o.Axes.GetValueOrDefault(id);
        ExtraAxisConfig? Extra(AxisId id) => Of(id) is not { } a ? null : new()
        {
            Min = a.Range?.Lo ?? 0, Max = a.Range?.Hi ?? 0, Autoscale = a.Range is null, Step = a.Step,
            LabelOn = a.Label is not null, Label = a.Label,
        };

        var axes = new AxesConfig
        {
            AutoscaleX      = o.X is null,
            AutoscaleY      = o.Y is null,
            AutoscaleRightY = o.Y2 is null,
            AutoscaleMag    = true,
            WindowX      = o.X?.Lo ?? 0, WindowWidth  = o.X is { } x ? x.Hi - x.Lo : 0,
            WindowY      = o.Y?.Lo ?? 0, WindowHeight = o.Y is { } y ? y.Hi - y.Lo : 0,
            WindowSecondaryX      = o.X?.Lo ?? 0,
            WindowSecondaryWidth  = o.X is { } sx ? sx.Hi - sx.Lo : 0,
            WindowSecondaryY      = o.Y2?.Lo ?? 0,
            WindowSecondaryHeight = o.Y2 is { } y2 ? y2.Hi - y2.Lo : 0,
            XScale = Of(AxisId.X)?.Scale ?? AxisScale.Linear,
            YScale = Of(AxisId.Y)?.Scale ?? AxisScale.Linear,
            XStep  = Of(AxisId.X)?.Step ?? 0,
            YStep  = Of(AxisId.Y)?.Step ?? 0,
            Y2Step = Of(AxisId.Y2)?.Step ?? 0,
            Y3     = Extra(AxisId.Y3),
            Y4     = Extra(AxisId.Y4),
            X2     = Extra(AxisId.X2),
            X2AtBottom = Of(AxisId.X2)?.AtBottom ?? false,
            X2Width    = Of(AxisId.X2)?.Width,
            X2Offset   = Of(AxisId.X2)?.Offset,
        };
        var looks = o.Axes.Where(a => a.Value.Color is not null || a.Value.Minor is not null || a.Value.ColorFrom != AxisColorFrom.Auto)
                          .ToDictionary(a => a.Key, a => AxisLookConfig.From(new AxisLook(a.Value.Color, a.Value.Minor, a.Value.ColorFrom)));
        if (looks.Count > 0) axes.Looks = looks;
        return axes;
    }
}
