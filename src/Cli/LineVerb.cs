using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Engine.Mom.LineSolver;
using CircuitRF.Render;
using CircuitRF.Render.DataDisplay;
using SkiaSharp;

namespace CircuitRF.Cli;

/// <summary>
/// <c>circuitrf line &lt;type&gt;</c> — Tools ▸ Line Calculator with no window: a transmission line's impedance, phase, εeff and loss
/// from its dimensions, or its dimensions from an impedance, with the drawings and curves the window shows.
///
/// <para><b>It owns no calculation and no drawing.</b> The numbers are <see cref="LineCalcElement"/>'s and <see cref="LineCalcSweep"/>'s, the
/// cross-section and its fields <see cref="LineCrossSectionRenderer"/>'s and the curves <see cref="LineCalcPlot"/>'s, which are what the
/// window calls. This file is arguments, refusals and reporting.</para>
///
/// <para><b>One <c>--set</c> for every number that is given</b>, by the key <c>line &lt;type&gt; --list</c> names, so a new box in the calculator is a
/// new key here and no new flag. A length or a frequency carries its unit; a bare one is refused.</para>
///
/// <para><b>Exit codes.</b> 0 with an answer, warnings included; 1 when an argument or the line itself is refused; 130 when cancelled, with
/// nothing written.</para>
/// </summary>
internal static class LineVerb
{
    private sealed class Options
    {
        public string? Type, Tech, Layer, Vary, Output, Drawing, EField, HField, Sweep, Next, Tolerance, Air, Unit;
        public bool List, FormulaFirst, Arrows, Db, Dark, Transparent;
        public readonly List<(string Key, string Value)> Sets = [], Targets = [], Plots = [];
        public float Width = 720, Height = 420, Scale = 2;
    }

    /// <summary>What <c>--plot</c> calls each curve of the window.</summary>
    internal static readonly IReadOnlyList<(string Word, string Curve)> CurveWords =
    [
        ("impedance", "Impedance"), ("loss", "Loss"), ("eeff", "Effective εr"), ("sparam", "S-parameters"), ("resistance", "Resistance"),
        ("inductance", "Inductance"), ("conductance", "Conductance"), ("capacitance", "Capacitance"), ("crosstalk", LineCalcPlot.Crosstalk),
        ("next", LineCalcPlot.NextLine),
    ];

    private static readonly IReadOnlyDictionary<string, LineCover> Covers = new Dictionary<string, LineCover>(StringComparer.OrdinalIgnoreCase)
        { ["air"] = LineCover.Air, ["mask"] = LineCover.SolderMask, ["dielectric"] = LineCover.Dielectric };
    private static readonly IReadOnlyDictionary<string, LineFinish> Finishes = new Dictionary<string, LineFinish>(StringComparer.OrdinalIgnoreCase)
    {
        ["none"] = LineFinish.None, ["enig"] = LineFinish.Enig, ["enepig"] = LineFinish.Enepig, ["silver"] = LineFinish.ImmersionSilver,
        ["tin"] = LineFinish.ImmersionTin, ["gold"] = LineFinish.ImmersionGold, ["hasl"] = LineFinish.Hasl,
    };
    private static readonly IReadOnlyDictionary<string, RoughnessModelKind> RoughnessModels = new Dictionary<string, RoughnessModelKind>(StringComparer.OrdinalIgnoreCase)
    {
        ["hammerstad"] = RoughnessModelKind.HammerstadBekkadal, ["snowball"] = RoughnessModelKind.CannonballHuray,
        ["gradient"] = RoughnessModelKind.Gradient, ["groisse"] = RoughnessModelKind.Groisse,
    };

    /// <summary>What a board has beyond its substrate. <paramref name="Quantity"/> null for a word.</summary>
    private sealed record DetailKey(string Key, string Label, LineCalcQuantity? Quantity, LineDetailUse AnyOf, string? Words = null);

    private static readonly IReadOnlyList<DetailKey> DetailKeys =
    [
        new("Cover", "What lies over the metal", null, LineDetailUse.Cover | LineDetailUse.OtherAbove, "air, mask (a solder mask, which follows the metal) or dielectric; under a plane, dielectric is another one above the line"),
        new("CoverH", "Its thickness", LineCalcQuantity.Length, LineDetailUse.Cover),
        new("CoverEr", "Its εr", LineCalcQuantity.Number, LineDetailUse.Cover | LineDetailUse.OtherAbove),
        new("CoverTanD", "Its tan δ", LineCalcQuantity.Number, LineDetailUse.Cover | LineDetailUse.OtherAbove),
        new("Finish", "Plating on open metal", null, LineDetailUse.Cover, "none, enig, enepig, silver, tin, gold or hasl"),
        new("FinishT", "Thickness of its main metal", LineCalcQuantity.Length, LineDetailUse.Cover),
        new("Shield", "A flat grounded lid, this high over the substrate", LineCalcQuantity.Length, LineDetailUse.Cover),
        new("LowerH", "A second dielectric under the first", LineCalcQuantity.Length, LineDetailUse.LowerLayer),
        new("LowerEr", "Its εr", LineCalcQuantity.Number, LineDetailUse.LowerLayer),
        new("LowerTanD", "Its tan δ", LineCalcQuantity.Number, LineDetailUse.LowerLayer),
        new("Cutout", "Width of an opening in the plane under the line", LineCalcQuantity.Length, LineDetailUse.Cutout),
        new("Etch", "How much narrower the metal is at its top", LineCalcQuantity.Length, LineDetailUse.None),
        new("Roughness", "RMS height, or Rz for snowball", LineCalcQuantity.Length, LineDetailUse.None),
        new("RoughnessModel", "What the roughness is taken by", null, LineDetailUse.None, "hammerstad, snowball, gradient or groisse"),
    ];

    private static IEnumerable<DetailKey> DetailsOf(LineCalcElement e) => !e.HasField ? [] : DetailKeys.Where(k =>
        k.Key == "Etch" ? !e.Details.HasFlag(LineDetailUse.Round) : k.AnyOf == LineDetailUse.None || (e.Details & k.AnyOf) != 0);

    /// <summary>An argument that cannot be read, or that asks for what the line does not have.</summary>
    private sealed class Refused(string why) : Exception(why);

    private const string UsageText = """
        Usage: circuitrf line [<type>] [options]
          circuitrf line                 the types; circuitrf line <type> --list its keys
          --set KEY=VALUE                a dimension, material or detail: W=0.5mm, Er=3.66, F=10GHz, Shield=1mm
          --target KEY=VALUE             find the dimensions for this: Z0=50, Phase=90, Zd=100
          --vary W | G | W,S             which dimension --target may change
          --solver field | formula       which one --target and --tolerance go by (field). Both are reported.
                                         The formula leaves out the shield and the other details.
          --tech <t> [--layer <name>]    the substrate of a .ctech, a workspace or a shipped technology
          --tolerance H=10%,Er=5%,W=25um the impedance's spread
          --sweep start:stop[:points]    over frequency
          --next <distance> | auto       crosstalk to a second line, centre to centre
          -o out.{s2p,s4p,csv}           the sweep as a file
          --drawing, --e-field, --h-field <file.{svg,pdf,png}>
          --plot <curve>=<file>          impedance, loss, eeff, sparam, resistance, inductance, conductance,
                                         capacitance, crosstalk or next, from the sweep
          --arrows  --db  --air <height>  --unit mm|um|cm|mil|in
          --size WxH  --scale N  --dark  --background opaque|transparent
        """;

    public static int Run(string[] args)
    {
        if (args.Any(a => a is "--help" or "-h"))
        {
            Console.Error.WriteLine(UsageText);
            return 1;
        }
        try
        {
            var o = Parse(args);
            if (o.Type is null)
            {
                if (args.Any(a => a != "--list")) throw new Refused("the line's type comes first. 'circuitrf line' with nothing after it lists them.");
                return ListTypes();
            }
            var element = ElementOf(o.Type);
            return o.List ? ListKeys(element) : Go(o, element);
        }
        catch (Refused e) { return JsonRun.Fail(CliDiagnostics.LineArgument(e.Message)); }
        catch (TransmissionLineException e) { return JsonRun.Fail(CliDiagnostics.LineRefused(e.Message)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return JsonRun.Fail(CliDiagnostics.LineWriteFailed(e.Message)); }
        catch (OperationCanceledException)
        {
            JsonRun.Report(CliDiagnostics.LineCancelled());
            return 130;
        }
    }

    // ── the run ─────────────────────────────────────────────────────────────────────────────────

    private static int Go(Options o, LineCalcElement e)
    {
        var ct = RunHost.Cancellation;
        var values = e.Physical.Concat(e.Substrate).Concat(e.Electrical).ToDictionary(b => b.Key, b => b.Default);
        var details = LineBoardDetails.Bare;
        string? technology = null, layer = null;
        var unit = (Name: "mm", Metres: 1e-3);

        // The technology first, so that --set changes what it says
        if (o.Tech is not null)
        {
            if (Impedance.ResolveTechnology(o.Tech, "line", out string label) is not { } tech) return 1;   // the refusal is reported
            if (LineInstance.OnTechnology(tech, e.Part, o.Layer) is not { } board)
            {
                var layers = LineInstance.LayersFor(tech, e.Part);
                throw new Refused(layers.Count == 0 ? $"{label} has no layer for a {Word(e)} line." : $"--layer '{o.Layer}' cannot hold a {Word(e)} line. The layers of {label} that can: {string.Join(", ", layers)}.");
            }
            foreach (var (key, value) in board.Board) values[key] = value;
            (details, technology, layer) = (board.Details, label, board.Layer);
            unit = tech.DefaultDisplayUnit switch { LayoutUnit.Mil => ("mil", 25.4e-6), LayoutUnit.Um => ("µm", 1e-6), _ => unit };
        }
        else if (o.Layer is not null) throw new Refused("--layer needs --tech, whose layer it is.");
        if (o.Unit is not null)
            unit = (o.Unit == "um" ? "µm" : o.Unit, ThreeDUnit(o.Unit) ?? throw new Refused($"--unit takes mm, um, cm, m, mil or in, not '{o.Unit}'."));

        details = Set(e, values, details, o.Sets);
        double? centres = o.Next is null ? null : Neighbour(e, o.Next);
        double[]? f = null;
        bool fromDc = false;
        if (o.Sweep is not null) (f, fromDc) = SweepOf(e, o.Sweep);
        var tolerance = o.Tolerance is null ? ((double, double, double)?)null : ToleranceOf(e, o.Tolerance);
        CheckOutputs(o, e, f, centres);

        // ── dimensions from an impedance ──
        bool usesField = e.HasField && !o.FormulaFirst;
        var synthesized = new JsonObject();
        if (o.Targets.Count > 0)
        {
            RunHost.Control?.BeginStage("synthesize");
            var asked = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (key, text) in o.Targets)
            {
                var box = e.Electrical.FirstOrDefault(b => Same(b.Key, key))
                    ?? throw new Refused($"--target {key}: a {Word(e)} line is synthesized from {string.Join(", ", e.Electrical.Select(b => b.Key))}.");
                values[box.Key] = Number(box.Key, box.Quantity, text);
                asked.Add(box.Key);
                foreach (var (other, restated) in e.Restate(new(values), box.Key)) if (restated is { } v) values[other] = v;
            }
            string? vary = VaryOf(e, o.Vary, asked);
            if (asked.FirstOrDefault(k => !e.Targets(vary).Contains(k)) is { } unread)
                throw new Refused($"--vary {vary} alone meets {string.Join(" and ", e.Targets(vary))}, not {unread}. Leave --vary out to meet {unread}.");
            var given = new LineCalcValues(values);
            var found = usesField ? e.SynthesizeField(given, details, vary, ct) : e.Synthesize(given, vary);
            foreach (var (key, value) in found)
            {
                // With no phase asked for, the length given stands
                if (key is "L" or "R" && !asked.Contains("Phase") && e.Electrical.Any(b => b.Key == "Phase")) continue;
                values[key] = double.Parse(value.ToString("G6", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
                synthesized[key] = values[key];
            }
        }
        else if (o.Vary is not null) throw new Refused("--vary says what --target may change, and no --target is given.");

        // ── what the dimensions give ──
        RunHost.Control?.BeginStage("solve");
        var line = new LineCalcValues(e.Physical.Concat(e.Substrate).ToDictionary(b => b.Key, b => values[b.Key]));
        LineCalcAnswer? field = e.HasField ? e.AnalyzeField(line, details, ct) : null, formula = null;
        try { formula = e.Analyze(line); }
        catch (TransmissionLineException) when (usesField) { }   // the field solve has the last word on these dimensions
        if (field is not null && details.Shield > 0) field = field with { Readings = [.. field.Readings, .. e.ShieldRows(line, details, ct)] };
        var answer = usesField ? field! : formula!;

        if (o.Next is not null) centres ??= e.UsualCentres(line, details);
        LineCalcSweep? sweep = null;
        LineNeighbour? next = null;
        if (f is not null) next = (sweep = LineCalcSweep.Run(e, line, details, f, fromDc, centres, ct)).Next;
        else if (centres is { } apart)
        {
            var (near, far) = e.NeighbourCrosstalk(line, details, apart, [line["F"]], 50, ct);
            next = new(apart, near, far);
        }
        IReadOnlyList<LineToleranceRow>? spread = null;
        if (tolerance is var (dh, der, dw))
            spread = e.Tolerance(line, e.IsPair ? "Zd" : "Z0", dh, der, dw, v => usesField ? e.AnalyzeField(v, details, ct) : e.Analyze(v));

        // ── the files: every one built before the first is written ──
        RunHost.Control?.BeginStage("draw");
        var files = Files(o, e, line, details, centres, sweep, unit, ct);
        ct.ThrowIfCancellationRequested();
        foreach (var (path, kind, bytes) in files)
        {
            if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            File.WriteAllBytes(path, bytes);
            JsonRun.AddOutput(kind, path);
        }

        foreach (string warning in answer.Warnings) JsonRun.Report(CliDiagnostics.LineWarning(warning));
        if (!usesField && details.Shield > 0) JsonRun.Report(CliDiagnostics.LineWarning(LineBoardDetails.FormulaHasNoShield));
        Report(e, line, details, technology, layer, field, formula, synthesized, spread, next, sweep, unit);
        foreach (var (path, _, _) in files) Console.WriteLine($"Wrote {path}");
        JsonRun.Line = Json(e, line, details, technology, layer, usesField, field, formula, synthesized, spread, next, sweep);
        return 0;
    }

    private static List<(string Path, string Kind, byte[] Bytes)> Files(Options o, LineCalcElement e, LineCalcValues line, LineBoardDetails details,
        double? centres, LineCalcSweep? sweep, (string Name, double Metres) unit, CancellationToken ct)
    {
        var files = new List<(string, string, byte[])>();
        if (o.Output is { } output)
            files.Add((output, output.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? "csv" : "touchstone",
                new UTF8Encoding(false).GetBytes(output.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? LineCalcSweep.Csv(sweep!.Field) : LineCalcSweep.Touchstone(sweep!.Field))));

        var page = new PagePlacement(o.Width, o.Height, 0);
        double? air = o.Air is null ? null : Number("--air", LineCalcQuantity.Length, o.Air);
        var section = o.Drawing is null && o.EField is null && o.HField is null ? null : e.Section(line, details with { Neighbour = centres ?? 0 });
        void Section(string? path, bool isField, bool magnetic)
        {
            if (path is null) return;
            var drawn = LineCrossSectionRenderer.WithAir(section!, air, isField);
            // With a second line, the first driven and the other quiet
            double[]? drive = centres is null ? null : e.IsPair ? [1, -1, 0, 0] : [1, 0];
            var map = isField ? LineCrossSectionRenderer.FieldMap(drawn, line["F"], magnetic, drive, ct,
                grid: FormatOf(path) == "png" ? LineCrossSectionRenderer.FieldGrid(drawn, o.Width * o.Scale, o.Height * o.Scale) : null) : null;
            var options = new LineCrossSectionRenderOptions(o.Dark, unit.Name, unit.Metres, map, FormatOf(path) == "png" ? null : Em3dFieldBands.Count, isField && o.Db, isField && o.Arrows);
            files.Add((path, FormatOf(path)!, Encode(path, page, o.Scale, canvas =>
            {
                if (!o.Transparent) canvas.Clear(LineCrossSectionRenderer.Paper(o.Dark));
                LineCrossSectionRenderer.Draw(canvas, new SKRect(0, 0, o.Width, o.Height), drawn, options);
            })));
        }
        Section(o.Drawing, false, false);
        Section(o.EField, true, false);
        Section(o.HField, true, true);

        foreach (var (word, path) in o.Plots)
        {
            var plot = new Plot(PlotType.Rect, FreqUnit.GHz);
            LineCalcPlot.Fill(plot, sweep!, CurveOf(e, word), unit.Name, unit.Metres);
            var placed = PlotPlacement.Place(plot, 0, 0, o.Width, o.Height, FreqUnit.GHz, hasMultipleSources: false, aliasFor: null);
            var settings = new AppSettings
            {
                ExportTheme = AppSettings.Current.ExportTheme, ExportTransparentBackground = o.Transparent,
                MarkerBoxTransparentBackground = AppSettings.Current.MarkerBoxTransparentBackground,
            };
            files.Add((path, FormatOf(path)!, Encode(path, page with { Margin = 12 }, o.Scale,
                canvas => PlotComposer.Render(canvas, [placed], o.Dark ? RenderTheme.Dark : RenderTheme.Light, settings, page with { Margin = 12 }))));
        }
        return files;
    }

    private static byte[] Encode(string path, PagePlacement page, float scale, Action<SKCanvas> draw) => FormatOf(path) switch
    {
        "pdf" => PlotDocumentWriter.BuildPdfBytes(draw, page, PlotDocumentWriter.PdfTitleFor(path)),
        "png" => PlotDocumentWriter.BuildPngBytes(draw, page, scale) ?? throw new IOException($"{path}: the picture has no size."),
        _ => new UTF8Encoding(false).GetBytes(PlotDocumentWriter.BuildSvgString(draw, page)),
    };

    private static string? FormatOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch { ".svg" => "svg", ".pdf" => "pdf", ".png" => "png", _ => null };

    // ── arguments ───────────────────────────────────────────────────────────────────────────────

    private static Options Parse(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string Next() => ++i < args.Length ? args[i] : throw new Refused($"{a} needs a value.");
            (string, string) Pair(string example)
            {
                string text = Next();
                int at = text.IndexOf('=');
                return at > 0 && at < text.Length - 1 ? (text[..at].Trim(), text[(at + 1)..].Trim()) : throw new Refused($"{a} '{text}' is not KEY=VALUE, as {example}.");
            }
            switch (a)
            {
                case "--list":        o.List = true; break;
                case "--tech":        o.Tech = Next(); break;
                case "--layer":       o.Layer = Next(); break;
                case "--set":         o.Sets.Add(Pair("W=3mm")); break;
                case "--target":      o.Targets.Add(Pair("Z0=50")); break;
                case "--vary":        o.Vary = Next(); break;
                case "--solver":
                    o.FormulaFirst = Next() switch { "field" => false, "formula" => true, var s => throw new Refused($"--solver is field or formula, not '{s}'.") };
                    break;
                case "--sweep":       o.Sweep = Next(); break;
                case "--next":        o.Next = Next(); break;
                case "--tolerance":   o.Tolerance = Next(); break;
                case "-o":
                case "--output":      o.Output = Next(); break;
                case "--drawing":     o.Drawing = Next(); break;
                case "--e-field":     o.EField = Next(); break;
                case "--h-field":     o.HField = Next(); break;
                case "--plot":        o.Plots.Add(Pair("impedance=z.svg")); break;
                case "--arrows":      o.Arrows = true; break;
                case "--db":          o.Db = true; break;
                case "--air":         o.Air = Next(); break;
                case "--unit":        o.Unit = Next(); break;
                case "--dark":        o.Dark = true; break;
                case "--background":
                    o.Transparent = Next() switch { "opaque" => false, "transparent" => true, var s => throw new Refused($"--background is opaque or transparent, not '{s}'.") };
                    break;
                case "--size":
                    var wh = Next().Split('x', 'X');
                    if (wh.Length != 2 || !Positive(wh[0], 4000, out o.Width) || !Positive(wh[1], 4000, out o.Height)) throw new Refused("--size is WIDTHxHEIGHT in points, as 720x420.");
                    break;
                case "--scale":
                    if (!Positive(Next(), 10, out o.Scale)) throw new Refused("--scale is a png's pixels per point, above 0 and up to 10.");
                    break;
                default:
                    if (a.StartsWith('-') || o.Type is not null) throw new Refused($"unrecognised argument '{a}'.");
                    o.Type = a;
                    break;
            }
        }
        return o;

        static bool Positive(string text, float most, out float value) =>
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value > 0 && value <= most;
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static string Word(LineCalcElement e) => e.Part.ToString();

    /// <summary>The component in the label's brackets: MLIN.</summary>
    private static IEnumerable<string> Components(LineCalcElement e) =>
        e.Label.LastIndexOf('(') is >= 0 and var at ? e.Label[(at + 1)..^1].Split(", ") : [];

    private static LineCalcElement ElementOf(string type)
    {
        if (LineCalcElements.All.FirstOrDefault(e => Same(Word(e), type.Replace("-", ""))) is { } named) return named;
        var parts = LineCalcElements.All.Where(e => Components(e).Any(c => Same(c, type))).ToList();
        return parts.Count == 1 ? parts[0] : throw new Refused(parts.Count > 1
            ? $"{type} is more than one: {string.Join(" or ", parts.Select(Word))}."
            : $"'{type}' is no type of line. The types: {string.Join(", ", LineCalcElements.All.Select(Word))}.");
    }

    private static string? VaryOf(LineCalcElement e, string? typed, HashSet<string> asked)
    {
        if (e.Adjustable.Count == 0) return typed is null ? null : throw new Refused($"synthesis has no choice of what to change in a {Word(e)} line: {string.Join(", ", e.Solved(null))}.");
        if (typed is not null)
            return e.Adjustable.FirstOrDefault(k => Same(k, typed.Replace(" ", ""))) ?? throw new Refused($"--vary for a {Word(e)} line is {string.Join(" or ", e.Adjustable)}.");
        // The differential impedance alone is one number, for one dimension to meet
        return asked.Contains("Zd") && !asked.Any(k => k is "Ze" or "Zo" or "Z0" or "C") ? e.Adjustable.First(k => !k.Contains(',')) : e.Adjustable[0];
    }

    private static LineBoardDetails Set(LineCalcElement e, Dictionary<string, double> values, LineBoardDetails d, List<(string Key, string Value)> sets)
    {
        var boxes = e.Physical.Concat(e.Substrate).ToList();
        var known = DetailsOf(e).ToList();
        var given = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (typed, text) in sets)
        {
            if (boxes.FirstOrDefault(b => Same(b.Key, typed)) is { } box) { values[box.Key] = Number(box.Key, box.Quantity, text); continue; }
            if (known.FirstOrDefault(k => Same(k.Key, typed)) is not { } key)
                throw new Refused(e.Electrical.Any(b => Same(b.Key, typed)) ? $"{typed} is what a {Word(e)} line is synthesized to: --target {typed}={text}."
                    : $"a {Word(e)} line has no {typed}. It has {string.Join(", ", boxes.Select(b => b.Key).Concat(known.Select(k => k.Key)))}.");
            given.Add(key.Key);
            T Of<T>(IReadOnlyDictionary<string, T> words) => words.TryGetValue(text, out var v) ? v : throw new Refused($"{key.Key} is {string.Join(", ", words.Keys)}, not '{text}'.");
            double n = key.Quantity is { } q ? Number(key.Key, q, text) : 0;
            if (n < 0) throw new Refused($"{key.Key} cannot be negative.");
            d = key.Key switch
            {
                "Cover" => d with { Cover = Of(Covers) }, "CoverH" => d with { CoverH = n }, "CoverEr" => d with { CoverEr = n }, "CoverTanD" => d with { CoverTanD = n },
                "Finish" => d with { Finish = Of(Finishes) }, "FinishT" => d with { FinishT = n }, "Shield" => d with { Shield = n },
                "LowerH" => d with { LowerH = n }, "LowerEr" => d with { LowerEr = n }, "LowerTanD" => d with { LowerTanD = n },
                "Cutout" => d with { Cutout = n }, "Etch" => d with { Etch = n }, "Roughness" => d with { Roughness = n },
                _ => d with { RoughnessModel = Of(RoughnessModels) },
            };
        }
        // What would be read by nothing is refused, not dropped
        void Needs(bool there, string needed, params string[] keys)
        {
            if (!there && keys.FirstOrDefault(given.Contains) is { } alone) throw new Refused($"{alone} needs {needed}.");
        }
        Needs(d.Cover != LineCover.Air, "Cover=mask or Cover=dielectric", "CoverH", "CoverEr", "CoverTanD");
        Needs(d.Finish != LineFinish.None, "Finish=enig, or another finish", "FinishT");
        Needs(d.LowerH > 0, "LowerH", "LowerEr", "LowerTanD");
        Needs(d.Roughness > 0, "Roughness", "RoughnessModel");
        if (d.Cover == LineCover.SolderMask && !e.Details.HasFlag(LineDetailUse.Cover)) throw new Refused($"a {Word(e)} line is under a plane: Cover is air or dielectric.");
        if (d.Finish != LineFinish.None && d.Cover != LineCover.Air) throw new Refused("a finish goes on open metal, and this line is covered: Cover=air for none.");
        return d.Finish != LineFinish.None && !given.Contains("FinishT") ? d with { FinishT = LineFinishes.UsualThickness(d.Finish) } : d;
    }

    private static double? Neighbour(LineCalcElement e, string text)
    {
        if (!e.HasField || e.Part == LineCalcPart.Coaxial) throw new Refused($"--next: there is no crosstalk between two {Word(e)} lines here.");
        if (Same(text, "auto")) return null;
        double d = Number("--next", LineCalcQuantity.Length, text);
        return d > 0 ? d : throw new Refused("--next is the distance between the two lines' centres, above zero, or auto.");
    }

    private static (double[] F, bool FromDc) SweepOf(LineCalcElement e, string text)
    {
        if (!e.HasField) throw new Refused($"--sweep: a {Word(e)} has no cross-section to sweep.");
        var parts = text.Split(':');
        int points = LineCalcSweep.UsualPoints;
        if (parts.Length is not (2 or 3) || parts.Length == 3 && !(int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out points) && points is >= 2 and <= 2001))
            throw new Refused("--sweep is START:STOP or START:STOP:POINTS, as 0:10GHz:101, with 2 to 2001 points.");
        double from = Number("--sweep", LineCalcQuantity.Frequency, parts[0]), to = Number("--sweep", LineCalcQuantity.Frequency, parts[1]);
        return (LineCalcSweep.Frequencies(from, to, points), from == 0);
    }

    private static (double Height, double Er, double Width) ToleranceOf(LineCalcElement e, string text)
    {
        if (!e.HasField) throw new Refused($"--tolerance: a {Word(e)} has no cross-section.");
        double h = 0, er = 0, w = 0;
        foreach (string part in text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            double Percent(string t) => t.EndsWith('%') && double.TryParse(t[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double p) && p is >= 0 and < 100
                ? p / 100 : throw new Refused($"--tolerance '{part}' needs a percentage, as H=10%.");
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && Same(kv[0], "H")) h = Percent(kv[1]);
            else if (kv.Length == 2 && Same(kv[0], "Er")) er = Percent(kv[1]);
            else if (kv.Length == 2 && Same(kv[0], "W")) w = Number("--tolerance W", LineCalcQuantity.Length, kv[1]);
            else throw new Refused($"--tolerance '{part}' is not H=10%, Er=5% or W=25um.");
        }
        return h > 0 || er > 0 || w > 0 ? (h, er, w) : throw new Refused("--tolerance has nothing above zero in it.");
    }

    private static string CurveOf(LineCalcElement e, string word)
    {
        string? curve = CurveWords.FirstOrDefault(c => Same(c.Word, word)).Curve;
        if (curve == LineCalcPlot.NextLine && e.IsPair) curve = LineCalcPlot.NextPair;
        return curve is not null && LineCalcPlot.Curves(e).Contains(curve) ? curve : throw new Refused(
            $"--plot {word}: a {Word(e)} line has {string.Join(", ", CurveWords.Where(c => LineCalcPlot.Curves(e).Contains(c.Curve) || c.Word == "next" && e.IsPair).Select(c => c.Word))}.");
    }

    /// <summary>Refused before anything is solved.</summary>
    private static void CheckOutputs(Options o, LineCalcElement e, double[]? f, double? centres)
    {
        var pictures = new[] { ("--drawing", o.Drawing), ("--e-field", o.EField), ("--h-field", o.HField) }.Where(p => p.Item2 is not null)
            .Concat(o.Plots.Select(p => ("--plot", (string?)p.Value))).ToList();
        foreach (var (flag, path) in pictures)
        {
            if (!e.HasField) throw new Refused($"{flag}: a {Word(e)} has no cross-section to draw.");
            if (FormatOf(path!) is null) throw new Refused($"{flag} '{path}' must end in .svg, .pdf or .png.");
        }
        foreach (var (word, _) in o.Plots)
            if (CurveOf(e, word) is LineCalcPlot.NextLine or LineCalcPlot.NextPair && o.Next is null) throw new Refused("--plot next needs --next, the distance to the next line, or --next auto.");
        if (f is null && (o.Plots.Count > 0 || o.Output is not null)) throw new Refused($"{(o.Output is not null ? "-o" : "--plot")} needs --sweep, as --sweep 0:10GHz.");
        if ((o.Arrows || o.Db) && o.EField is null && o.HField is null) throw new Refused($"{(o.Arrows ? "--arrows" : "--db")} is of a field: --e-field or --h-field.");
        if (o.Output is { } output && !output.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) && !output.EndsWith(e.IsPair ? ".s4p" : ".s2p", StringComparison.OrdinalIgnoreCase))
            throw new Refused($"-o '{output}': a {Word(e)} line is written as {(e.IsPair ? ".s4p" : ".s2p")} or .csv.");
        if (pictures.Select(p => p.Item2!).Append(o.Output).Where(p => p is not null).GroupBy(p => Path.GetFullPath(p!)).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new Refused($"'{twice.First()}' is named for two files.");
    }

    // ── numbers ─────────────────────────────────────────────────────────────────────────────────

    private static double? ThreeDUnit(string unit) => CircuitRF.Design.ThreeD.C3dMeshes.UnitMetres(unit);

    /// <summary><paramref name="text"/> in base SI, degrees for an angle.</summary>
    private static double Number(string name, LineCalcQuantity quantity, string text)
    {
        text = text.Trim();
        // The longest start that is a number, so that 1e3 is one and 1mm is 1 and a unit
        int at = text.Length;
        double n = 0;
        while (at > 0 && !double.TryParse(text[..at], NumberStyles.Float, CultureInfo.InvariantCulture, out n)) at--;
        string unit = text[at..].Trim();
        double? scale = quantity switch
        {
            _ when at == 0 || !double.IsFinite(n) => null,
            LineCalcQuantity.Length => n == 0 && unit.Length == 0 ? 1 : ThreeDUnit(unit),
            LineCalcQuantity.Frequency => unit.ToLowerInvariant() switch { "hz" => 1, "khz" => 1e3, "mhz" => 1e6, "ghz" => 1e9, "" when n == 0 => 1, _ => null },
            LineCalcQuantity.Capacitance => unit switch { "F" => 1, "nF" => 1e-9, "pF" => 1e-12, "fF" => 1e-15, _ => null },
            LineCalcQuantity.Angle => unit is "" or "deg" or "°" ? 1 : null,
            LineCalcQuantity.Impedance => unit is "" or "Ω" || Same(unit, "ohm") ? 1 : null,
            LineCalcQuantity.Decibel => unit.Length == 0 || Same(unit, "dB") ? 1 : null,
            LineCalcQuantity.Conductivity => unit is "" or "S/m" ? 1 : null,
            _ => unit.Length == 0 ? 1 : null,
        };
        return scale is { } k ? n * k : throw new Refused($"{name} '{text}' is not {Wants(quantity)}.");
    }

    private static string Wants(LineCalcQuantity q) => q switch
    {
        LineCalcQuantity.Length => "a length with its unit, as 0.5mm, 25um or 10mil", LineCalcQuantity.Frequency => "a frequency with its unit, as 10GHz",
        LineCalcQuantity.Capacitance => "a capacitance with its unit, as 0.05pF", LineCalcQuantity.Angle => "an angle in degrees",
        LineCalcQuantity.Impedance => "a number of ohms", LineCalcQuantity.Decibel => "a number of dB", LineCalcQuantity.Conductivity => "a conductivity in S/m, as 5.8e7",
        _ => "a number",
    };

    private static string SiUnit(LineCalcQuantity q) => q switch
    {
        LineCalcQuantity.Length => "m", LineCalcQuantity.Frequency => "Hz", LineCalcQuantity.Angle => "deg", LineCalcQuantity.Impedance => "ohm",
        LineCalcQuantity.Decibel => "dB", LineCalcQuantity.Conductivity => "S/m", LineCalcQuantity.Capacitance => "F", LineCalcQuantity.Percent => "fraction", _ => "",
    };

    private static string Shown(LineCalcQuantity q, double v, (string Name, double Metres) unit)
    {
        string G(double x) => x.ToString("G6", CultureInfo.InvariantCulture);
        return q switch
        {
            LineCalcQuantity.Length => $"{G(v / unit.Metres)} {unit.Name}", LineCalcQuantity.Frequency => $"{G(v / 1e9)} GHz",
            LineCalcQuantity.Capacitance => $"{G(v * 1e12)} pF", _ => $"{G(v)} {SiUnit(q)}".TrimEnd(),
        };
    }

    // ── what is said ────────────────────────────────────────────────────────────────────────────

    private static int ListTypes()
    {
        var types = new JsonArray();
        Console.WriteLine("Types of line — circuitrf line <type> --list gives one's keys");
        foreach (var e in LineCalcElements.All)
        {
            Console.WriteLine($"  {Word(e),-26} {e.Label}");
            types.Add(new JsonObject
            {
                ["type"] = Word(e), ["label"] = e.Label, ["set"] = Names(e.Physical.Concat(e.Substrate).Select(b => b.Key)),
                ["target"] = Names(e.Electrical.Select(b => b.Key)), ["field"] = e.HasField,
            });
        }
        JsonRun.Line = new JsonObject { ["types"] = types };
        return 0;
    }

    private static JsonArray Names(IEnumerable<string> names) => new([.. names.Select(n => (JsonNode)n)]);

    private static int ListKeys(LineCalcElement e)
    {
        JsonArray Boxes(IEnumerable<LineCalcBox> boxes, string flag)
        {
            var list = new JsonArray();
            foreach (var b in boxes)
            {
                Console.WriteLine($"  {flag,-8} {b.Key,-15} {b.Label}   ({Shown(b.Quantity, b.Default, ("mm", 1e-3))})");
                list.Add(new JsonObject { ["key"] = b.Key, ["label"] = b.Label, ["default"] = b.Default, ["unit"] = SiUnit(b.Quantity) });
            }
            return list;
        }
        Console.WriteLine($"{Word(e)} — {e.Label}");
        var o = new JsonObject
        {
            ["type"] = Word(e), ["label"] = e.Label,
            ["set"] = Boxes(e.Physical.Concat(e.Substrate), "--set"), ["target"] = Boxes(e.Electrical, "--target"),
            ["vary"] = Names(e.Adjustable),
        };
        if (e.Adjustable.Count > 0) Console.WriteLine($"  --vary   {string.Join(" or ", e.Adjustable)}");
        Console.WriteLine($"  --solver {(e.HasField ? "field or formula   (field)" : "formula")}");
        o["solver"] = Names(e.HasField ? ["field", "formula"] : ["formula"]);
        var details = new JsonArray();
        foreach (var k in DetailsOf(e))
        {
            Console.WriteLine($"  --set    {k.Key,-15} {k.Label}{(k.Words is null ? "" : ": " + k.Words)}");
            var row = new JsonObject { ["key"] = k.Key, ["label"] = k.Label, ["unit"] = k.Quantity is { } q ? SiUnit(q) : null };
            if (k.Words is not null) row["values"] = k.Words;
            details.Add(row);
        }
        o["details"] = details;
        o["plot"] = Names(!e.HasField ? [] : CurveWords.Where(c => LineCalcPlot.Curves(e).Contains(c.Curve) || c.Word == "next" && e.IsPair).Select(c => c.Word));
        JsonRun.Line = o;
        return 0;
    }

    /// <summary>What is on the board beyond its substrate, by the keys that set it.</summary>
    private static IEnumerable<(string Key, LineCalcQuantity? Quantity, double Value, string? Word)> SetDetails(LineBoardDetails d)
    {
        string Name<T>(IReadOnlyDictionary<string, T> words, T value) => words.First(w => w.Value!.Equals(value)).Key;
        if (d.Cover != LineCover.Air)
        {
            yield return ("Cover", null, 0, Name(Covers, d.Cover));
            yield return ("CoverH", LineCalcQuantity.Length, d.CoverH, null);
            yield return ("CoverEr", LineCalcQuantity.Number, d.CoverEr, null);
            yield return ("CoverTanD", LineCalcQuantity.Number, d.CoverTanD, null);
        }
        if (d.Plating.Count > 0)
        {
            yield return ("Finish", null, 0, Name(Finishes, d.Finish));
            yield return ("FinishT", LineCalcQuantity.Length, d.FinishT, null);
        }
        if (d.Shield > 0) yield return ("Shield", LineCalcQuantity.Length, d.Shield, null);
        if (d.LowerH > 0)
        {
            yield return ("LowerH", LineCalcQuantity.Length, d.LowerH, null);
            yield return ("LowerEr", LineCalcQuantity.Number, d.LowerEr, null);
            yield return ("LowerTanD", LineCalcQuantity.Number, d.LowerTanD, null);
        }
        if (d.Cutout > 0) yield return ("Cutout", LineCalcQuantity.Length, d.Cutout, null);
        if (d.Etch > 0) yield return ("Etch", LineCalcQuantity.Length, d.Etch, null);
        if (d.Roughness > 0)
        {
            yield return ("Roughness", LineCalcQuantity.Length, d.Roughness, null);
            yield return ("RoughnessModel", null, 0, Name(RoughnessModels, d.RoughnessModel));
        }
    }

    private static void Report(LineCalcElement e, LineCalcValues line, LineBoardDetails details, string? technology, string? layer, LineCalcAnswer? field,
        LineCalcAnswer? formula, JsonObject synthesized, IReadOnlyList<LineToleranceRow>? spread, LineNeighbour? next, LineCalcSweep? sweep, (string Name, double Metres) unit)
    {
        var c = CultureInfo.InvariantCulture;
        Console.WriteLine(technology is null ? e.Label : $"{e.Label} on {layer} of {technology}");
        foreach (var b in e.Physical.Concat(e.Substrate))
            Console.WriteLine($"  {b.Key,-15} {Shown(b.Quantity, line[b.Key], unit)}{(synthesized.ContainsKey(b.Key) ? "   (synthesized)" : "")}");
        foreach (var (key, quantity, value, word) in SetDetails(details)) Console.WriteLine($"  {key,-15} {word ?? Shown(quantity!.Value, value, unit)}");
        Console.WriteLine();
        string formulaHead = details.IsBare ? "Formula" : "Formula, bare line";
        Console.WriteLine(field is null ? $"  {"",-32} {formulaHead,18}" : $"  {"",-32} {"Field solver",18} {formulaHead,20}");
        var rows = field?.Readings.Count >= (formula?.Readings.Count ?? 0) ? field!.Readings : formula!.Readings;
        string At(LineCalcAnswer? a, string label) => a?.Readings.FirstOrDefault(r => r.Label == label)?.Text(unit.Name, unit.Metres) ?? "—";
        foreach (var r in rows) Console.WriteLine(field is null ? $"  {r.Label,-32} {At(formula, r.Label),18}" : $"  {r.Label,-32} {At(field, r.Label),18} {At(formula, r.Label),20}");
        if (next is not null)
        {
            int k = sweep is null ? 0 : Nearest(sweep.F, line["F"]);
            double at = sweep?.F[k] ?? line["F"];
            Console.WriteLine(string.Create(c, $"\n  Crosstalk to the next {(e.IsPair ? "pair" : "line")}, {next.Centres / unit.Metres:G4} {unit.Name} centre to centre, at {at / 1e9:G5} GHz: near end {Db(next.Near[k]):F1} dB, far end {Db(next.Far[k]):F1} dB"));
        }
        if (spread is not null)
        {
            Console.WriteLine($"\n  {(e.IsPair ? "Differential impedance" : "Z0")} with the tolerances");
            foreach (var r in spread) Console.WriteLine(string.Create(c, $"  {r.Label,-32} {r.Low,10:F2} to {r.High:F2} Ω"));
        }
    }

    private static int Nearest(double[] f, double at) => Enumerable.Range(0, f.Length).MinBy(i => Math.Abs(f[i] - at));
    private static double Db(double magnitude) => 20 * Math.Log10(Math.Max(magnitude, 1e-9));

    private static JsonNode? Finite(double v) => double.IsFinite(v) ? v : null;

    /// <summary>The sweep's rows carried in the document itself; a file asked for holds them all.</summary>
    private const int SweepRows = 11;

    private static JsonObject Json(LineCalcElement e, LineCalcValues line, LineBoardDetails details, string? technology, string? layer, bool usesField,
        LineCalcAnswer? field, LineCalcAnswer? formula, JsonObject synthesized, IReadOnlyList<LineToleranceRow>? spread, LineNeighbour? next, LineCalcSweep? sweep)
    {
        static JsonObject Answer(LineCalcAnswer a)
        {
            var electrical = new JsonObject();
            foreach (var (k, v) in a.Electrical) electrical[k] = Finite(v);
            return new()
            {
                ["electrical"] = electrical,
                ["readings"] = new JsonArray([.. a.Readings.Select(r => (JsonNode)new JsonObject { ["label"] = r.Label, ["value"] = Finite(r.Value), ["unit"] = SiUnit(r.Quantity) })]),
            };
        }
        var o = new JsonObject { ["type"] = Word(e), ["label"] = e.Label };
        if (technology is not null) (o["technology"], o["layer"]) = (technology, layer);
        var given = new JsonObject();
        foreach (var b in e.Physical.Concat(e.Substrate)) given[b.Key] = line[b.Key];
        foreach (var (key, _, value, word) in SetDetails(details)) given[key] = word is null ? value : (JsonNode)word;
        o["line"] = given;
        if (synthesized.Count > 0) o["synthesized"] = synthesized;
        o["solver"] = usesField ? "field" : "formula";
        if (field is not null) o["field"] = Answer(field);
        if (formula is not null) o["formula"] = Answer(formula);
        if (!details.IsBare && formula is not null) o["formulaIsBare"] = true;
        if (spread is not null)
            o["tolerance"] = new JsonArray([.. spread.Select(r => (JsonNode)new JsonObject { ["label"] = r.Label, ["lowOhm"] = Finite(r.Low), ["highOhm"] = Finite(r.High) })]);
        if (next is not null)
        {
            int k = sweep is null ? 0 : Nearest(sweep.F, line["F"]);
            o["next"] = new JsonObject { ["centresM"] = next.Centres, ["freqHz"] = sweep?.F[k] ?? line["F"], ["nearDb"] = Db(next.Near[k]), ["farDb"] = Db(next.Far[k]) };
        }
        if (sweep is not null)
        {
            int n = sweep.F.Length, shown = Math.Min(n, SweepRows);
            var columns = LineCalcSweep.Columns(sweep.Pair).Concat(sweep.Pair ? ["Sdd11_dB", "Sdd21_dB"] : ["S11_dB", "S21_dB"]).Concat(sweep.Next is null ? [] : ["Next_near_dB", "Next_far_dB"]);
            var rows = new JsonArray();
            for (int j = 0; j < shown; j++)
            {
                int i = shown == 1 ? 0 : (int)Math.Round((double)j * (n - 1) / (shown - 1));
                var p = sweep.Field.Points[i];
                double[] row = [.. LineCalcSweep.Row(p, sweep.Pair), Db((sweep.Pair ? p.Sdd11 : p.S11).Magnitude), Db((sweep.Pair ? p.Sdd21 : p.S21).Magnitude),
                    .. sweep.Next is { } x ? new[] { Db(x.Near[i]), Db(x.Far[i]) } : []];
                rows.Add(new JsonArray([.. row.Select(v => double.IsFinite(v) ? (JsonNode)double.Parse(v.ToString("G6", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) : null)]));
            }
            o["sweep"] = new JsonObject { ["points"] = n, ["pointsShown"] = shown, ["columns"] = Names(columns), ["rows"] = rows };
        }
        return o;
    }
}
