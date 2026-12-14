using System.Globalization;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Synthesis.Filters;
using CircuitRF.Core.Systems;
using CircuitRF.Design.Filters;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Matching;
using CircuitRF.Design.PCellDesigner;
using CircuitRF.Design.Workspace;
using CircuitRF.Diagnostics;
using CircuitRF.Design.Schematic;
using CircuitRF.Engine;
using RfCore;

namespace CircuitRF.Cli;

/// <summary>
/// <c>circuitrf filter --band B --order N --f1 F [--f2 F] [spec…] [--tech T] [--realiser R [-o f.cnl [--to-schematic] [--em]] [--pcell Name]]</c>
/// or <c>[--extract f.s2p]</c> —
/// the Filter Designer, headless (docs/design/filter-synthesis.md §6).
///
/// <para><b>It owns no synthesis.</b> The realisers are Core's (<see cref="FilterRealisers"/>), and the substrate, the
/// part and the bench are <see cref="FilterSynthesisService"/>'s, the calls the window makes. Without <c>--realiser</c> it
/// lists every realiser and whether it can build the specification; with one it writes the bench as a <c>.cnl</c>, and with
/// <c>--to-schematic</c> draws it through <c>netlist --to-schematic</c>'s own path, and with <c>--em</c> solves the part on Planar
/// MoM (<see cref="FilterEmService"/>, §6d) into <c>&lt;name&gt;.em.s2p</c> beside it. <c>--extract</c> reads any two-port
/// Touchstone file's filter metrics against the specification (<see cref="FilterExtraction"/>, §6c). <c>--pcell</c> makes the
/// realisation a designed cell in the workspace (<see cref="PCellFilter.Make"/>, brief-pcd-12).</para>
/// </summary>
internal static class FilterVerb
{
    public static int Run(string[] args) => Run(args, FilterRealisers.All);

    /// <summary>The verb over <paramref name="realisers"/>; a test hands its own.</summary>
    internal static int Run(string[] args, IReadOnlyList<IFilterRealiser> realisers)
    {
        string? tech = null, signal = null, ground = null, realiser = null, output = null, extract = null, pcell = null;
        string? response = null, band = null, order = null, f1 = null, f2 = null, ripple = null, stop = null, z0 = null, zeros = null, points = null;
        bool toSchematic = false, em = false;
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "--to-schematic") { toSchematic = true; continue; }
            if (a == "--em") { em = true; continue; }
            if (i + 1 >= args.Length || !a.StartsWith('-')) return JsonRun.Fail(CliDiagnostics.FilterUnknownOption(a));
            string v = args[++i];
            switch (a)
            {
                case "--response": response = v; break;
                case "--band": band = v; break;
                case "--order": order = v; break;
                case "--f1": f1 = v; break;
                case "--f2": f2 = v; break;
                case "--ripple": ripple = v; break;
                case "--stop": stop = v; break;
                case "--z0": z0 = v; break;
                case "--zeros": zeros = v; break;
                case "--tech": tech = v; break;
                case "--signal": signal = v; break;
                case "--ground": ground = v; break;
                case "--realiser": realiser = v; break;
                case "--points": points = v; break;
                case "--extract": extract = v; break;
                case "--pcell": pcell = v; break;
                case "-o" or "--output": output = v; break;
                default: return JsonRun.Fail(CliDiagnostics.FilterUnknownOption(a));
            }
        }

        // ── the specification ──
        if (band is null || order is null || f1 is null)
            return JsonRun.Fail(CliDiagnostics.FilterSpecRefused("--band, --order and --f1 are required."));
        if (!Enum.TryParse(band, true, out FilterBand fb) || !Enum.IsDefined(fb))
            return JsonRun.Fail(CliDiagnostics.FilterBadValue("--band", band, "lowpass, highpass, bandpass or bandstop"));
        var fr = FilterResponse.Chebyshev;
        if (response is not null && (!Enum.TryParse(response, true, out fr) || !Enum.IsDefined(fr)))
            return JsonRun.Fail(CliDiagnostics.FilterBadValue("--response", response, string.Join(", ", Enum.GetNames<FilterResponse>())));
        if (!int.TryParse(order, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 1)
            return JsonRun.Fail(CliDiagnostics.FilterBadValue("--order", order, "a whole number of at least 1"));
        if (Hz("--f1", f1) is not { } lo) return 1;
        bool isBand = fb is FilterBand.Bandpass or FilterBand.Bandstop;
        double hi = lo;
        if (isBand)
        {
            if (f2 is null) return JsonRun.Fail(CliDiagnostics.FilterSpecRefused($"a {band} needs --f2, its upper edge."));
            if (Hz("--f2", f2) is not { } h) return 1;
            if (!(h > lo)) return JsonRun.Fail(CliDiagnostics.FilterSpecRefused("--f2 must be above --f1."));
            hi = h;
        }
        if (Number("--ripple", ripple, 0.1) is not { } rippleDb || Number("--stop", stop, 40.0) is not { } stopDb) return 1;
        double zRef = 50.0;
        if (z0 is not null && (!MatchValueFormat.TryParseWithUnit(z0, MatchQuantity.Resistance, "Ω", out zRef, out _) || !(zRef > 0)))
            return JsonRun.Fail(CliDiagnostics.FilterBadValue("--z0", z0, "a resistance (50, 75 Ohm)"));
        var tz = new List<double>();
        foreach (string z in (zeros ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (Hz("--zeros", z) is { } zHz) tz.Add(zHz); else return 1;
        int np = 401;
        if (points is not null && (!int.TryParse(points, NumberStyles.Integer, CultureInfo.InvariantCulture, out np) || np < 2))
            return JsonRun.Fail(CliDiagnostics.FilterBadValue("--points", points, "a whole number of at least 2"));
        var spec = new FilterSpec(fr, fb, n, lo, hi, rippleDb, stopDb, zRef, tz.Count > 0 ? tz : null);
        if (extract is not null) return Extract(spec, extract);

        // ── the technology: --tech, else the workspace the CLI was given, else the one the output (or --pcell's cell) lands in ──
        // --pcell: a bare name goes into the --workspace root, else the current folder; a path into its own folder.
        string? cellParent = pcell is null ? null
            : Path.GetDirectoryName(pcell) is { Length: > 0 } folder ? Path.GetFullPath(folder)
            : CliEntry.HostWorkspace ?? Directory.GetCurrentDirectory();
        string? cellRoot = WorkspaceRootFinder.WorkspaceDirOf(cellParent);
        Technology? technology;
        if (tech is not null) { if ((technology = Technology(tech)) is null) return 1; }
        else technology = CliEntry.HostWorkspace is { } host ? MicrostripSubstrateInjection.ResolveWorkspaceTechnology(host)
            : output is not null ? MicrostripSubstrateInjection.ResolveWorkspaceTechnology(Path.GetDirectoryName(Path.GetFullPath(output)))
            : cellRoot is not null ? MicrostripSubstrateInjection.ResolveWorkspaceTechnology(cellRoot)
            : null;
        MicrostripSubstrate? substrate = null;
        if (technology is not null && (substrate = FilterSynthesisService.Substrate(technology, signal, ground, out string? why)) is null)
            JsonRun.Report(CliDiagnostics.FilterNoSubstrate(why ?? "the technology has none"));

        Console.WriteLine($"Filter: {FilterSynthesisService.Describe(spec)}"
                        + (technology is null ? "" : $", on {technology.Name}")
                        + (substrate is { } s ? $" (H {s.HMeters * 1e3:0.####} mm, Er {s.EpsR:0.###})" : ""));

        // ── list, or realise one ──
        if (realiser is null)
        {
            if (realisers.Count == 0) Console.WriteLine("  no realiser is installed");
            foreach (var r in realisers)
            {
                bool can = r.Supports(spec, out string? reason);
                Console.WriteLine($"  {(can ? "yes" : "no "),-4}{r.Name}" + (can ? "" : $": {reason}"));
                JsonRun.Note(CliDiagnostics.FilterRealiserListed(r.Name, can, reason ?? ""));
            }
            return 0;
        }

        var chosen = realisers.FirstOrDefault(r => string.Equals(r.Name, realiser, StringComparison.OrdinalIgnoreCase))
                     ?? (realisers.Where(r => r.Name.Contains(realiser, StringComparison.OrdinalIgnoreCase)).ToList() is [var only] ? only : null);
        if (chosen is null)
            return JsonRun.Fail(CliDiagnostics.FilterRealiserUnknown(realiser, string.Join("; ", realisers.Select(r => r.Name))));
        if (!chosen.Supports(spec, out string? refusal))
            return JsonRun.Fail(CliDiagnostics.FilterRealiserRefused(chosen.Name, refusal ?? "it does not say why"));
        if (output is null && (pcell is null || toSchematic || em)) return JsonRun.Fail(CliDiagnostics.FilterOutputRequired());

        FilterRealisation realisation;
        try { realisation = FilterSynthesisService.Realise(chosen, spec, substrate); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { return JsonRun.Fail(CliDiagnostics.FilterRealiserRefused(chosen.Name, ex.Message)); }

        if (output is null) return PCell(spec, realisation, chosen.Name, pcell!, cellParent!, cellRoot);
        var notes = new List<string>(realisation.Notes);
        string cnl = FilterSynthesisService.Cnl(spec, realisation, chosen.Name, substrate, technology, np, notes);
        string path = Path.GetFullPath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, cnl);
        foreach (string note in notes) { Console.WriteLine($"  note: {note}"); JsonRun.Note(CliDiagnostics.FilterNote(note)); }
        Console.WriteLine($"Wrote {path}: {realisation.PartType} and {realisation.Sites.Count} site part(s)");
        JsonRun.AddOutput("cnl", path);

        if (toSchematic && NetlistToSchematic.Run(path, DocumentKind.Netlist, Path.ChangeExtension(path, ".csch")) is var drawn and not 0)
            return drawn;
        if (pcell is not null && PCell(spec, realisation, chosen.Name, pcell, cellParent!, cellRoot) is var made and not 0) return made;
        return em ? Em(spec, realisation, substrate, cnl, path, points is null ? 8 * spec.Order + 4 * (spec.TransmissionZerosHz?.Count ?? 0) + 1 : np, np) : 0;
    }

    /// <summary><c>--em</c>: the realisation on Planar MoM at <paramref name="points"/> frequencies across the bench's sweep,
    /// written as <c>&lt;name&gt;.em.s2p</c> beside the bench, and one line against the bench's own response; for a bandpass,
    /// the extracted metrics of both, the circuit's on the bench's <paramref name="benchPoints"/>.</summary>
    private static int Em(FilterSpec spec, FilterRealisation realisation, MicrostripSubstrate? substrate, string cnl, string path,
        int points, int benchPoints)
    {
        if (substrate is null) return JsonRun.Fail(CliDiagnostics.FilterEmRefused("Planar EM needs the substrate a --tech gives."));
        var f = FilterSynthesisService.Frequencies(spec, points);
        string last = "";
        FilterEmService.Result run;
        try
        {
            run = FilterEmService.Run(spec, realisation, substrate, f, new Progress<RunProgress>(p =>
            {
                string line = $"[{p.Completed}/{p.Total}] {p.Stage}";
                if (line != last) Console.Error.WriteLine(last = line);
            }), RunHost.Cancellation);
        }
        catch (ParameterRefusalException ex) when (ex.Diagnostic is { } d) { return JsonRun.Fail(d); }
        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
        { return JsonRun.Fail(CliDiagnostics.FilterEmRefused(ex.Message)); }

        string snp = Path.ChangeExtension(path, ".em.s2p");
        TouchstoneIO.WriteFile(run.S, snp);
        JsonRun.AddOutput("em", snp);
        var circuit = FilterSynthesisService.Response(cnl, f, spec.Z0);
        string edge = spec.Band is FilterBand.Lowpass or FilterBand.Highpass ? "edge" : "centre";
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"EM: {edge} {Centre(spec, run.S) / 1e9:0.####} GHz (circuit {Centre(spec, circuit) / 1e9:0.####}), worst in-band |S11| "
          + $"{WorstS11(spec, run.S):0.##} dB (circuit {WorstS11(spec, circuit):0.##}); wrote {snp}"));
        if (spec.Band == FilterBand.Bandpass)
            Metrics(spec, ("EM", run.S), ("circuit", FilterSynthesisService.Response(cnl, FilterSynthesisService.Frequencies(spec, benchPoints), spec.Z0)));
        return 0;
    }

    /// <summary><c>--pcell</c>: the realisation as the designed cell <paramref name="pcell"/> (its name, or a path ending in
    /// it) in <paramref name="parent"/> (<see cref="PCellFilter.Make"/>, what the window's Make PCell… calls), the design
    /// check's findings forwarded; exit 1 on a refusal or a check error.</summary>
    private static int PCell(FilterSpec spec, FilterRealisation realisation, string realiser, string pcell, string parent, string? root)
    {
        if (root is null)
            return JsonRun.Fail(Diagnostic.Create("filter.pcell.no-workspace", DiagnosticSeverity.Error,
                "filter --pcell makes a designed cell in a workspace, and {parent} is in none: give --workspace, or a path in one.",
                ("parent", parent)));
        var made = PCellFilter.Make(parent, Path.GetFileName(pcell), spec, realisation, realiser);
        if (made.Refusal is { } why)
            return JsonRun.Fail(Diagnostic.Create("filter.pcell.refused", DiagnosticSeverity.Error, "filter --pcell: {why}", ("why", why)));
        foreach (var finding in made.Findings) JsonRun.Report(finding);
        Console.WriteLine($"Made {made.CellDir}: a designed cell with {made.Parameters.Count} parameters ("
                          + string.Join(", ", made.Parameters.Select(p => p.Name)) + ")");
        JsonRun.AddOutput("pcell", made.CellDir!);
        return made.Findings.Any(f => f.Severity == DiagnosticSeverity.Error) ? 1 : 0;
    }

    /// <summary><c>--extract</c>: a two-port Touchstone file's filter metrics against the specification.</summary>
    private static int Extract(FilterSpec spec, string file)
    {
        SNP snp;
        try { snp = TouchstoneIO.ReadFile(file, readComments: false); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { return JsonRun.Fail(CliDiagnostics.FilterExtractUnreadable(file, ex.Message)); }
        if (snp.Ports != 2 || snp.Type != MatrixType.S)
            return JsonRun.Fail(CliDiagnostics.FilterExtractUnreadable(file,
                $"it holds {snp.Ports}-port {snp.Type}-parameters, and the extraction reads a two-port's S-parameters"));
        Console.WriteLine($"Filter: {FilterSynthesisService.Describe(spec)}; {Path.GetFullPath(file)}");
        return Metrics(spec, (Path.GetFileName(file), snp)) ? 0 : 1;
    }

    /// <summary>
    /// <see cref="FilterExtraction"/>'s metrics of each column side by side: each checked row with pass or fail and the
    /// spec's value (for an all-pole spec the matrix's resonant frequencies, k and Qe against the prototype's too), then
    /// the insertion loss, the unloaded Q and any zeros. A column the extraction refuses (not a bandpass, too few samples
    /// near the band) reports its refusal and reads "-"; false when every column is refused.
    /// </summary>
    private static bool Metrics(FilterSpec spec, params (string Label, SNP S)[] columns)
    {
        // ponytail: a target only for an all-pole spec; one with zeros is checked on its sample rows alone.
        double[,]? target = spec.TransmissionZerosHz is { Count: > 0 } ? null
            : CouplingMatrix.AllPole(LowpassPrototype.GValues(spec.Response, spec.Order, spec.RippleDb));
        var x = columns.Select(c =>
        {
            try
            {
                return FilterExtraction.Extract(spec, c.S.Frequencies, [.. c.S.Matrices.Select(m => m[0, 0])],
                    [.. c.S.Matrices.Select(m => m[1, 0])], target);
            }
            catch (ParameterRefusalException ex) when (ex.Diagnostic is { } d) { JsonRun.Report(d); return null; }
        }).ToArray();
        if (x.All(e => e is null)) return false;

        void Row(string name, IEnumerable<string> cells, string goal) =>
            Console.WriteLine($"  {name,-15}" + string.Concat(cells.Select(c => $"{c,-22}")) + goal);
        Row("", columns.Select(c => c.Label), "spec");
        foreach (string name in x.OfType<ExtractedFilter>().SelectMany(e => e.Checks).Select(c => c.Name).Distinct())
        {
            var cells = x.Select(e => e?.Checks.FirstOrDefault(c => c.Name == name)).ToArray();
            for (int i = 0; i < cells.Length; i++)
                if (cells[i] is { } c)
                    JsonRun.Note(CliDiagnostics.FilterExtracted(columns[i].Label, name, c.Value, c.Target, c.Pass));
            Row(name, cells.Select(c => c is null ? "-" : $"{Value(name, c.Value)} {(c.Pass ? "pass" : "fail")}"),
                Value(name, cells.First(c => c is not null)!.Target));
        }
        Row("Insertion loss", x.Select(e => e is null ? "-" : Value("Insertion loss", e.InsertionLossDb)), "");
        Row("Unloaded Q", x.Select(e => e is null ? "-" : e.UnloadedQ > 1e6 ? "lossless" : FormattableString.Invariant($"{e.UnloadedQ:0.#}")), "");
        if (spec.TransmissionZerosHz is { Count: > 0 } tz)
            Row("Zeros", x.Select(e => e is null ? "-" : Ghz(e.TransmissionZerosHz)), Ghz(tz));
        return true;

        static string Ghz(IEnumerable<double> f) => string.Join(", ", f.Select(v => FormattableString.Invariant($"{v / 1e9:0.####}"))) + " GHz";
        static string Value(string name, double v) =>
            name is "Centre" or "Bandwidth" || name.StartsWith("f(", StringComparison.Ordinal) ? FormattableString.Invariant($"{v / 1e9:0.####} GHz")
            : name is "Ripple" or "Return loss" or "Insertion loss" ? FormattableString.Invariant($"{v:0.##} dB")
            : FormattableString.Invariant($"{v:0.####}");
    }

    /// <summary>Where |S21| crosses 3 dB under its peak, linearly between samples: a lowpass's or highpass's first crossing,
    /// a band's midway between its first and last; NaN when it never crosses.</summary>
    private static double Centre(FilterSpec spec, SNP s)
    {
        var db = s.Matrices.Select(m => 20.0 * Math.Log10(m[1, 0].Magnitude)).ToArray();
        double level = db.Max() - 3.0;
        var x = new List<double>();
        for (int i = 1; i < db.Length; i++)
            if ((db[i - 1] - level) * (db[i] - level) < 0)
                x.Add(s.Frequencies[i - 1] + (level - db[i - 1]) / (db[i] - db[i - 1]) * (s.Frequencies[i] - s.Frequencies[i - 1]));
        return x.Count == 0 ? double.NaN : spec.Band is FilterBand.Lowpass or FilterBand.Highpass ? x[0] : 0.5 * (x[0] + x[^1]);
    }

    /// <summary>The largest |S11| in dB at the samples inside the passband; NaN when none is.</summary>
    private static double WorstS11(FilterSpec spec, SNP s)
    {
        bool In(double f) => spec.Band switch
        {
            FilterBand.Lowpass => f <= spec.F1Hz,
            FilterBand.Highpass => f >= spec.F1Hz,
            FilterBand.Bandpass => f >= spec.F1Hz && f <= spec.F2Hz,
            _ => f <= spec.F1Hz || f >= spec.F2Hz,
        };
        var db = s.Frequencies.Select((f, i) => (f, i)).Where(x => In(x.f))
            .Select(x => 20.0 * Math.Log10(s.Matrices[x.i][0, 0].Magnitude)).ToList();
        return db.Count == 0 ? double.NaN : db.Max();
    }

    /// <summary>A frequency with its unit (<c>2.4GHz</c>, <c>2.4 GHz</c>, or Hz bare), above zero; null with the refusal
    /// reported.</summary>
    private static double? Hz(string option, string text)
    {
        if (MatchValueFormat.TryParseWithUnit(text, MatchQuantity.Frequency, "Hz", out double hz, out _) && hz > 0) return hz;
        JsonRun.Fail(CliDiagnostics.FilterBadValue(option, text, "a frequency above zero (2.4GHz)"));
        return null;
    }

    private static double? Number(string option, string? text, double absent)
    {
        if (text is null) return absent;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0 && double.IsFinite(v)) return v;
        JsonRun.Fail(CliDiagnostics.FilterBadValue(option, text, "a number of dB above zero"));
        return null;
    }

    /// <summary>The technology <c>--tech</c> names: a <c>.ctech</c>, a folder in a workspace (its technology), or a
    /// shipped id; null with the refusal reported.</summary>
    private static Technology? Technology(string text)
    {
        Technology? t = File.Exists(text) ? TechnologyResolver.LoadForPath(Path.GetFullPath(text))
            : Directory.Exists(text) ? MicrostripSubstrateInjection.ResolveWorkspaceTechnology(Path.GetFullPath(text))
            : ShippedTechnologies.All.FirstOrDefault(e => string.Equals(e.Id, text, StringComparison.OrdinalIgnoreCase)) is { } shipped
                ? ShippedTechnologies.Load(shipped) : null;
        if (t is null) JsonRun.Fail(CliDiagnostics.FilterTechNotFound(text, string.Join(", ", ShippedTechnologies.All.Select(e => e.Id))));
        return t;
    }
}
