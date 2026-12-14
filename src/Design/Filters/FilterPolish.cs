using System.Globalization;
using System.Text.RegularExpressions;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Synthesis.Filters;
using CircuitRF.Diagnostics;
using RfCore;

namespace CircuitRF.Design.Filters;

/// <summary>What <see cref="CoupledResonatorDesign.FromCouplings"/> was solved for to give a pass's part: each k, the
/// Qe, and each resonator's length factor. A later polish starts from it, so its corrections add to this one's.</summary>
public sealed record PolishAim(double[,] K, double Qe, double[] Length);

/// <summary>One pass of <see cref="FilterPolish.Run"/>: the part's stored values, what its response extracts to, and the
/// aim its values were solved from.</summary>
public sealed record PolishStep(IReadOnlyDictionary<string, string> Parameters, ExtractedFilter Extraction, PolishAim Aim,
    IReadOnlyList<SiteValue>? Sites = null);

/// <summary>
/// Polish (docs/design/filter-synthesis.md §6c): a realised MCRC of hairpins or open loops in a row, corrected until the
/// matrix its response extracts to is the synthesised one. Each pass runs the bench the Filter Designer runs
/// (<see cref="FilterSynthesisService.Cnl"/> through the engine), or the response the caller gives (a Planar EM run),
/// extracts it (<see cref="FilterExtraction"/>), and moves the targets the realiser's own curves are solved for
/// (<see cref="CoupledResonatorDesign.FromCouplings"/>): each k and the Qe by the ratio the extraction missed them by,
/// then each resonator's length by its own frequency's ratio to f0. The curves stand in for the bench, corrected at its
/// output: output space mapping (J. W. Bandler et al., IEEE Trans. MTT 52(1), 2004,
/// <see href="https://doi.org/10.1109/TMTT.2003.820904">10.1109/TMTT.2003.820904</see>).
/// </summary>
public static class FilterPolish
{
    /// <summary>The bench's points, as the Filter Designer sweeps.</summary>
    public const int Points = 401;

    /// <summary>Why <paramref name="realisation"/> cannot be polished on the bench (<c>synthesis.polish.form</c>), or null
    /// when it can: any part with dimensions to tune (<see cref="Knobs"/>).</summary>
    public static ParameterRefusalException? Refusal(FilterRealisation realisation)
        => Knobs(realisation).Count > 0 ? null : new ParameterRefusalException(Diagnostic.Create("synthesis.polish.form",
            DiagnosticSeverity.Error, "Filter polish: a {type} has no gaps, lengths or loading to tune.", ("type", realisation.PartType)));

    /// <summary>Why <paramref name="realisation"/> cannot be calibrated from an EM response, or null when it can: hairpins
    /// or open loops in a row, whose gaps and feed are re-solved from k and Qe, one EM run a pass.</summary>
    public static ParameterRefusalException? CalibrationRefusal(FilterRealisation realisation) => Form(realisation).Refusal;

    /// <summary>
    /// <paramref name="realisation"/> (an MCRC from a hairpin or open-loop realiser for <paramref name="spec"/>, on
    /// <paramref name="substrate"/>) after up to <paramref name="passes"/> corrections: the pass whose worst return loss
    /// across the band is best, and every pass, the first being the realisation as given. Each pass's response is
    /// <paramref name="response"/>'s, or the bench's when null; <paramref name="aim"/> is what the given part was solved
    /// for (a previous polish's), the synthesis's own when null. <paramref name="cancel"/> stops it between solves.
    /// </summary>
    public static (FilterRealisation Realisation, IReadOnlyList<PolishStep> History) Run(FilterSpec spec,
        FilterRealisation realisation, MicrostripSubstrate substrate, int passes = 3, Func<FilterRealisation, SNP>? response = null,
        PolishAim? aim = null, CancellationToken cancel = default)
    {
        var (form, refusal) = Form(realisation);
        if (refusal is not null && (response is not null || Refusal(realisation) is not null)) throw refusal;
        var history = refusal is null ? Map(spec, realisation, substrate, form, passes, response, aim, cancel) : [];
        // On the bench, the dimensions are then tuned on the bench itself until every check passes.
        if (response is null && Settled(history) is not { } done)
        {
            var from = history.Count > 0 ? Best(history, realisation, substrate) : null;
            var start = from is null ? realisation : realisation with { Parameters = from.Parameters, Sites = from.Sites ?? realisation.Sites };
            var defaultAim = from?.Aim ?? Aim0(spec, aim);
            history.AddRange(Tune(spec, start, substrate, defaultAim, history.Count == 0, cancel));
        }
        var best = Best(history, realisation, substrate);
        double was = history[0].Extraction.ReturnLossDb, kept = best.Extraction.ReturnLossDb;
        string note = string.Create(CultureInfo.InvariantCulture, $"Polished in {history.Count - 1} step{(history.Count == 2 ? "" : "s")}: "
            + $"worst return loss across the band {was:F1} dB before, {kept:F1} dB kept.");
        return (realisation with { Parameters = best.Parameters, Sites = best.Sites ?? realisation.Sites,
            Notes = [.. realisation.Notes, note] }, history);
    }

    /// <summary>The step a polish keeps: one the board can make (<see cref="FilterSynthesisService.FabRefusal"/>) before one
    /// it cannot, then the fewest checks failed, then the best worst return loss across the band.</summary>
    private static PolishStep Best(IReadOnlyList<PolishStep> history, FilterRealisation realisation, MicrostripSubstrate substrate)
        => history.OrderBy(h => FilterSynthesisService.FabRefusal(realisation with { Parameters = h.Parameters }, substrate) is null ? 0 : 1)
            .ThenBy(h => h.Extraction.Checks.Count(c => !c.Pass)).ThenByDescending(h => h.Extraction.ReturnLossDb).First();

    /// <summary>The step that already passes every check, or null.</summary>
    private static PolishStep? Settled(IReadOnlyList<PolishStep> history)
        => history.FirstOrDefault(h => h.Extraction.Checks.All(c => c.Pass));

    private static PolishAim Aim0(FilterSpec spec, PolishAim? aim)
    {
        double[] g = LowpassPrototype.GValues(spec.Response, spec.Order, spec.RippleDb);
        return aim ?? new PolishAim(CoupledResonatorDesign.Couplings(g, spec.FractionalBandwidth),
            CoupledResonatorDesign.ExternalQ(g, spec.FractionalBandwidth), [.. Enumerable.Repeat(1.0, spec.Order)]);
    }

    /// <summary>The space-mapping passes on hairpins and open loops: the curves re-solved for corrected k and Qe.</summary>
    private static List<PolishStep> Map(FilterSpec spec, FilterRealisation realisation, MicrostripSubstrate substrate,
        Dictionary<string, object> form, int passes, Func<FilterRealisation, SNP>? response, PolishAim? aim, CancellationToken cancel)
    {
        int n = spec.Order;
        double f0 = spec.CentreHz, fbw = spec.FractionalBandwidth;
        double[] g = LowpassPrototype.GValues(spec.Response, n, spec.RippleDb);
        double[] f = FilterSynthesisService.Frequencies(spec, Points);
        double[,] k = CoupledResonatorDesign.Couplings(g, fbw), aimK = (double[,])(aim?.K ?? k).Clone();
        double qe = CoupledResonatorDesign.ExternalQ(g, fbw), qeAim = aim?.Qe ?? qe;
        double[] length = [.. aim?.Length ?? Enumerable.Repeat(1.0, n)];
        var history = new List<PolishStep>();
        var part = realisation;
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            var snp = response?.Invoke(part) ?? FilterSynthesisService.Response(
                FilterSynthesisService.Cnl(spec, part, "polish", substrate, null, Points, []), f, spec.Z0);
            history.Add(new PolishStep(part.Parameters, FilterSynthesisService.Extract(spec, snp),
                new PolishAim((double[,])aimK.Clone(), qeAim, [.. length])));
            if (history.Count > passes || (response is null && Settled(history) is not null)) break;

            var r = history[^1].Extraction.Resonators!;
            for (int i = 0; i + 1 < n; i++)
                aimK[i, i + 1] = aimK[i + 1, i] = aimK[i, i + 1] * k[i, i + 1] / Math.Abs(r.K[i, i + 1]);
            qeAim *= qe / Math.Sqrt(r.QeSource * r.QeLoad);
            for (int i = 0; i < n; i++) length[i] *= r.ResonantHz[i] / f0;
            var v = CoupledResonatorDesign.FromCouplings(form, aimK, qeAim, f0, substrate, cancel: cancel);
            for (int i = 1; i <= n; i++) v[$"L{i}"] = PassivePlan.OnGrid((double)v[$"L{i}"] * length[i - 1]);
            part = part with { Parameters = CoupledResonatorRealiser.Stored(v) };
        }
        return history;
    }

    /// <summary>The form <see cref="CoupledResonatorDesign.FromCouplings"/> solves on: the stored values less N and the
    /// lengths, gaps and tap it solves for; with the refusal when the part is not hairpins or open loops in a row.</summary>
    private static (Dictionary<string, object> Form, ParameterRefusalException? Refusal) Form(FilterRealisation realisation)
    {
        var form = new Dictionary<string, object>();
        foreach (var (key, text) in realisation.Parameters)
            if (!Regex.IsMatch(key, @"^(N|Tap|Sx|[LS]\d+)$"))
                form[key] = text.EndsWith("mm", StringComparison.Ordinal) && Number(text[..^2]) is { } mm ? mm * 1e-3
                          : Number(text) is { } x ? x : text;
        if (realisation.PartType != ComponentModelFactory.CoupledResonatorTypeName
            || form.GetValueOrDefault("Shape") is not ("Hairpin" or "OpenLoop")
            || form.GetValueOrDefault("Arrangement") is "Cross")
            return (form, new ParameterRefusalException(Diagnostic.Create("synthesis.polish.form", DiagnosticSeverity.Error,
                "Filter polish: a {type} {shape} is not hairpins or open loops in a row, whose gaps and feed are solved from "
                + "k and Qe.", ("type", realisation.PartType), ("shape", form.GetValueOrDefault("Shape")))));
        return (form, null);
    }

    /// <summary>
    /// One dimension the tuner moves: a stored parameter (<c>Key</c>, its unit "mm", "pF" or "nH"), or a number inside an
    /// MLAD's <c>Sections</c> (<c>Section</c> ≥ 0, its <c>Field</c>), and for a loading part the site that carries the same
    /// value to the bench. <c>Step</c> is its finite-difference step and <c>Cap</c> its largest move in one step, both in
    /// its logarithm; <c>Lo</c> and <c>Hi</c> bound it as factors of where it starts, and <c>Floor</c> (the board's minimum
    /// width or spacing) from below.
    /// </summary>
    private sealed record Knob(string Key, string Unit, int Site, double Step, double Cap, double Lo, double Hi, double Floor,
        int Section = -1, string Field = "")
    {
        /// <summary>The family and index a mirror pairs it by: "L" and 2 for L2, "S[]" and 3 for S[3], "§W" and 4 for the
        /// fifth section's width.</summary>
        public (string Family, int Index) Place => Section >= 0 ? ("§" + Field, Section)
            : Regex.Match(Key, @"^(\D+?)\[?(\d+)\]?$") is { Success: true } m
                ? (m.Groups[1].Value + (Key.Contains('[') ? "[]" : ""), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture))
                : (Key, 0);
    }

    // A polish corrects a design; it does not redesign one. Lengths move a few per cent, gaps and taps by up to twice,
    // widths by up to a third, and a part's value by up to twice: its pads and the board between parts weigh more against
    // a part than a junction does against a line.
    private static Knob Length(string key, string unit = "mm", int section = -1, string field = "")
        => new(key, unit, -1, 0.002, 0.03, 0.9, 1.1, 0, section, field);
    private static Knob Gap(string key, double floor, string unit = "mm", int section = -1, string field = "")
        => new(key, unit, -1, 0.02, 0.3, 0.5, 2.0, floor, section, field);
    private static Knob Width(string key, double floor, string unit = "mm", int section = -1, string field = "")
        => new(key, unit, -1, 0.02, 0.2, 0.75, 1.33, floor, section, field);
    private static Knob Value(string key, string unit, int site, int section = -1, string field = "")
        => new(key, unit, site, 0.003, 0.1, 0.5, 2.0, 0, section, field);

    /// <summary>
    /// What the tuner may move, by part: an MCRC's resonator lengths, gaps, tap and cross gap; an MCLA's gaps, length, tap
    /// and loading capacitors, and with no capacitors (interdigital) its strips' widths; an MLAD's line and stub lengths and
    /// widths, its gaps and its site parts' values. A coupled-resonator chain's widths stay: they are the lines' impedance,
    /// which the realiser chose.
    /// </summary>
    private static List<Knob> Knobs(FilterRealisation r, MicrostripSubstrate? board = null)
    {
        double minW = board?.MinWidthMeters ?? 0, minS = board?.MinSpacingMeters ?? 0;
        var knobs = new List<Knob>();
        var cSites = r.Sites.Select((x, i) => (x, i)).Where(t => t.x.Role.Equals("C", StringComparison.OrdinalIgnoreCase)).Select(t => t.i).ToList();
        bool mcla = r.PartType == ComponentModelFactory.CoupledArrayTypeName;
        bool loaded = mcla && r.Parameters.Keys.Any(k => k.StartsWith("C[", StringComparison.Ordinal));
        foreach (var (key, text) in r.Parameters.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            string unit = text.EndsWith("mm", StringComparison.Ordinal) ? "mm" : text.EndsWith("pF", StringComparison.Ordinal) ? "pF" : "";
            if (unit == "" || Number(text[..^2]) is not > 0) continue;
            if (r.PartType == ComponentModelFactory.CoupledResonatorTypeName)
            {
                if (Regex.IsMatch(key, @"^L\d+$")) knobs.Add(Length(key));
                else if (Regex.IsMatch(key, @"^(S\d+|Sx)$")) knobs.Add(Gap(key, minS));
                else if (key == "Tap") knobs.Add(Gap(key, 0));
            }
            else if (mcla)
            {
                if (key == "L") knobs.Add(Length(key));
                else if (Regex.IsMatch(key, @"^S\[\d+\]$")) knobs.Add(Gap(key, minS));
                else if (key == "Tap") knobs.Add(Gap(key, 0));
                else if (!loaded && Regex.IsMatch(key, @"^W\[\d+\]$")) knobs.Add(Width(key, minW));
                else if (Regex.Match(key, @"^C\[(\d+)\]$") is { Success: true } m && int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) - 1 is var c
                         && c >= 0 && c < cSites.Count)
                    knobs.Add(Value(key, unit, cSites[c]));
            }
        }
        if (r.PartType == ComponentModelFactory.LadderTypeName && r.Parameters.TryGetValue("Sections", out var sections))
        {
            var parts = Split(sections);
            int site = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                string kind = parts[i].Split('(')[0].Trim();
                if (kind == "site")
                {
                    // The ladder's site parts, in the order the sites list them.
                    if (Regex.Match(parts[i], @"value=([0-9.eE+-]+)(pF|nH)") is { Success: true } v && site < r.Sites.Count)
                        knobs.Add(Value("Sections", v.Groups[2].Value, site, i, "value"));
                    site++;
                    continue;
                }
                foreach (Match f in Regex.Matches(parts[i], @"\b(W|L|S)=([0-9.eE+-]+)(?=mm|[,)\s])"))
                    knobs.Add(f.Groups[1].Value switch
                    {
                        "L" => Length("Sections", "", i, "L"),
                        "W" => Width("Sections", minW, "", i, "W"),
                        _ => Gap("Sections", minS, "", i, "S"),
                    });
            }
        }
        return knobs;
    }

    private static List<string> Split(string sections) => [.. sections.Split(';', StringSplitOptions.TrimEntries)];

    /// <summary>A knob's value in SI.</summary>
    private static double Read(FilterRealisation r, Knob k)
    {
        if (k.Section < 0) return Number(r.Parameters[k.Key][..^2])!.Value * (k.Unit == "mm" ? 1e-3 : 1e-12);
        string part = Split(r.Parameters["Sections"])[k.Section];
        if (k.Field == "value")
        {
            var m = Regex.Match(part, @"value=([0-9.eE+-]+)(pF|nH)");
            return Number(m.Groups[1].Value)!.Value * (m.Groups[2].Value == "pF" ? 1e-12 : 1e-9);
        }
        return Number(Regex.Match(part, $@"\b{k.Field}=([0-9.eE+-]+)(?=mm|[,)\s])").Groups[1].Value)!.Value * 1e-3;
    }

    private static FilterRealisation Write(FilterRealisation r, IReadOnlyList<Knob> knobs, double[] u)
    {
        var p = new Dictionary<string, string>(r.Parameters);
        var sites = r.Sites.ToArray();
        var sections = p.TryGetValue("Sections", out var text) ? Split(text) : [];
        static string F(double x) => x.ToString("0.######", CultureInfo.InvariantCulture);
        for (int i = 0; i < knobs.Count; i++)
        {
            var k = knobs[i];
            double v = Math.Exp(u[i]);
            bool length = k.Unit is "mm" or "" && k.Field != "value";
            if (length) v = PassivePlan.OnGrid(v);
            if (k.Site >= 0) sites[k.Site] = sites[k.Site] with { Value = v };
            if (k.Section >= 0)
            {
                sections[k.Section] = k.Field == "value"
                    ? Regex.Replace(sections[k.Section], @"value=[0-9.eE+-]+(pF|nH)", m => "value=" + F(v / (m.Groups[1].Value == "pF" ? 1e-12 : 1e-9)) + m.Groups[1].Value)
                    : Regex.Replace(sections[k.Section], $@"\b{k.Field}=[0-9.eE+-]+(?=mm|[,)\s])", $"{k.Field}={F(v * 1e3)}");
                continue;
            }
            p[k.Key] = length ? F(v * 1e3) + "mm" : F(v * 1e12) + "pF";
        }
        if (sections.Count > 0) p["Sections"] = string.Join("; ", sections);
        return r with { Parameters = p, Sites = sites };
    }

    /// <summary>
    /// The part's own dimensions tuned on the bench until the matrix its response extracts to is the target
    /// (<see cref="FilterSynthesisService.Target"/>) within the checks: each resonator's frequency, each coupling and both
    /// external Qs against the lengths, gaps, tap and loading, by damped Gauss-Newton (Levenberg-Marquardt) in their
    /// logarithms, the sensitivities by finite differences (solved side by side) and kept up to date between them by
    /// Broyden's rank-one update. Mirror-image dimensions that start equal move together, so a symmetric design stays one;
    /// each moves only as far as <see cref="Knob"/> lets it and never under the board's minimum. Each accepted step is a
    /// step of the history; the first, when <paramref name="first"/>, is the part as given.
    /// </summary>
    private static List<PolishStep> Tune(FilterSpec spec, FilterRealisation start, MicrostripSubstrate substrate, PolishAim aim,
        bool first, CancellationToken cancel)
    {
        var knobs = Knobs(start, substrate);
        var steps = new List<PolishStep>();
        double[] f = FilterSynthesisService.Frequencies(spec, Points);
        double[,] target = FilterSynthesisService.Target(spec);
        (ExtractedFilter? X, double[]? R) Eval(FilterRealisation part)
        {
            try
            {
                var x = FilterSynthesisService.Extract(spec, FilterSynthesisService.Response(
                    FilterSynthesisService.Cnl(spec, part, "polish", substrate, null, Points, []), f, spec.Z0));
                return (x, Residual(x.Matrix, target));
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { return (null, null); }
        }
        var (x0, r) = Eval(start);
        if (x0 is null || r is null)
        {
            if (first) throw new ParameterRefusalException(Diagnostic.Create("synthesis.polish.bench", DiagnosticSeverity.Error,
                "Filter polish: the part as realised does not extract to a {n}-resonator filter on the bench, so there is nothing to tune from.",
                ("n", spec.Order)));
            return steps;
        }
        if (first) steps.Add(new PolishStep(start.Parameters, x0, aim, start.Sites));
        if (x0.Checks.All(c => c.Pass) || knobs.Count == 0) return steps;

        // The unknowns: one per group of mirror-image knobs that start equal; then, if that does not settle it, one per knob,
        // for the small asymmetry of a drawing that is not quite its own mirror image.
        double[] at = [.. knobs.Select(k => Read(start, k))];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var current = start;
        foreach (bool tied in new[] { true, false })
        {
            if (steps.Count > 0 && steps[^1].Extraction.Checks.All(c => c.Pass)) break;
            if (clock.Elapsed > Budget) break;
            current = Solve(tied, current);
        }
        return steps;

        FilterRealisation Solve(bool tied, FilterRealisation from)
        {
        double[] now = [.. knobs.Select(k => Read(from, k))];
        var groups = new List<int[]>();
        var taken = new bool[knobs.Count];
        var size = knobs.GroupBy(k => k.Place.Family).ToDictionary(g => g.Key, g => (Min: g.Min(k => k.Place.Index), Max: g.Max(k => k.Place.Index)));
        for (int i = 0; i < knobs.Count; i++)
        {
            if (taken[i]) continue;
            taken[i] = true;
            var (family, index) = knobs[i].Place;
            int mirror = size[family].Min + size[family].Max - index;
            int j = mirror == index ? -1 : knobs.FindIndex(k => k.Place == (family, mirror));
            if (tied && j > i && !taken[j] && Math.Abs(now[j] - now[i]) <= 1e-9 * Math.Abs(now[i])) { taken[j] = true; groups.Add([i, j]); }
            else groups.Add([i]);
        }
        int n = groups.Count;
        double[] lo = [.. groups.Select(g => g.Max(i => Math.Max(Math.Log(at[i] * knobs[i].Lo), knobs[i].Floor > 0 ? Math.Log(knobs[i].Floor) : double.NegativeInfinity)))];
        double[] hi = [.. groups.Select(g => g.Min(i => Math.Log(at[i] * knobs[i].Hi)))];
        double[] step = [.. groups.Select(g => knobs[g[0]].Step)], cap = [.. groups.Select(g => knobs[g[0]].Cap)];
        double[] Expand(double[] v)
        {
            var e = new double[knobs.Count];
            for (int g = 0; g < n; g++) foreach (int i in groups[g]) e[i] = v[g];
            return e;
        }
        double[] u = [.. groups.Select(g => Math.Log(now[g[0]]))];
        var best = from;

        double[,]? jac = null;
        double lambda = 1e-2;
        int solves = 0, rejected = 0;
        const int budget = 60;
        while (solves < budget && clock.Elapsed < Budget)
        {
            cancel.ThrowIfCancellationRequested();
            if (jac is null)
            {
                var cols = new double[n][];
                var uu = u;
                var rr = r;
                Parallel.For(0, n, new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, g =>
                {
                    double[] v = [.. uu];
                    // Step inward from a bound, so the probe stays legal.
                    double h = v[g] + step[g] <= hi[g] ? step[g] : -step[g];
                    v[g] += h;
                    var (_, rg) = Eval(Write(start, knobs, Expand(v)));
                    cols[g] = rg is null ? new double[rr.Length] : [.. rg.Select((x, i) => (x - rr[i]) / h)];
                });
                solves += n;
                jac = new double[r.Length, n];
                for (int g = 0; g < n; g++) for (int i = 0; i < r.Length; i++) jac[i, g] = cols[g][i];
            }
            double[] d = Step(jac, r, lambda);
            double scale = d.Select((x, g) => Math.Abs(x) / cap[g]).Prepend(1.0).Max();
            double[] u1 = [.. u.Select((x, g) => Math.Clamp(x + d[g] / scale, lo[g], Math.Max(lo[g], hi[g])))];
            d = [.. u1.Select((x, g) => x - u[g])];
            if (d.All(x => Math.Abs(x) < 1e-9)) break;
            var part = Write(start, knobs, Expand(u1));
            var (x1, r1) = Eval(part);
            solves++;
            if (x1 is not null && r1 is not null && Norm(r1) < Norm(r))
            {
                // Broyden: J += ((r1 − r) − J·d)·dᵀ/(dᵀd)
                double dd = d.Sum(x => x * x);
                for (int i = 0; i < r.Length; i++)
                {
                    double jd = 0;
                    for (int g = 0; g < n; g++) jd += jac[i, g] * d[g];
                    double e = (r1[i] - r[i] - jd) / dd;
                    for (int g = 0; g < n; g++) jac[i, g] += e * d[g];
                }
                (u, r) = (u1, r1);
                lambda = Math.Max(1e-6, lambda / 3.0);
                rejected = 0;
                steps.Add(new PolishStep(part.Parameters, x1, aim, part.Sites));
                best = part;
                if (x1.Checks.All(c => c.Pass)) break;
            }
            else
            {
                lambda *= 5.0;
                if (++rejected >= 2) { jac = null; rejected = 0; }
                if (lambda > 1e4) break;
            }
        }
        return best;
        }
    }

    /// <summary>How long a polish tunes before it keeps what it has.</summary>
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(20);

    /// <summary>What the tuner drives to zero: each resonator's self-coupling, then each coupling the target has (the
    /// source's and load's included), by magnitude, against the target's.</summary>
    private static double[]? Residual(double[,] m, double[,] t)
    {
        int n = t.GetLength(0);
        if (m.GetLength(0) != n) return null;
        var r = new List<double>();
        for (int i = 1; i < n - 1; i++) r.Add(m[i, i] - t[i, i]);
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
                if (t[i, j] != 0.0) r.Add(Math.Abs(m[i, j]) - Math.Abs(t[i, j]));
        return r.Any(x => !double.IsFinite(x)) ? null : [.. r];
    }

    private static double Norm(double[] r) => Math.Sqrt(r.Sum(x => x * x));

    /// <summary>The damped step: (JᵀJ + λ·diag(JᵀJ))·d = −Jᵀr, by Gaussian elimination with partial pivoting.</summary>
    private static double[] Step(double[,] jac, double[] r, double lambda)
    {
        int m = jac.GetLength(0), n = jac.GetLength(1);
        var a = new double[n, n + 1];
        for (int p = 0; p < n; p++)
        {
            for (int q = 0; q < n; q++)
            {
                double sum = 0;
                for (int i = 0; i < m; i++) sum += jac[i, p] * jac[i, q];
                a[p, q] = sum;
            }
            double g = 0;
            for (int i = 0; i < m; i++) g += jac[i, p] * r[i];
            a[p, n] = -g;
        }
        for (int p = 0; p < n; p++) a[p, p] += lambda * a[p, p] + 1e-12;
        for (int c = 0; c < n; c++)
        {
            int piv = c;
            for (int i = c + 1; i < n; i++) if (Math.Abs(a[i, c]) > Math.Abs(a[piv, c])) piv = i;
            if (piv != c) for (int q = 0; q <= n; q++) (a[c, q], a[piv, q]) = (a[piv, q], a[c, q]);
            if (a[c, c] == 0) continue;
            for (int i = c + 1; i < n; i++)
            {
                double f = a[i, c] / a[c, c];
                for (int q = c; q <= n; q++) a[i, q] -= f * a[c, q];
            }
        }
        var d = new double[n];
        for (int i = n - 1; i >= 0; i--)
        {
            double sum = a[i, n];
            for (int q = i + 1; q < n; q++) sum -= a[i, q] * d[q];
            d[i] = a[i, i] == 0 ? 0 : sum / a[i, i];
        }
        return d;
    }

    private static double? Number(string text)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;
}
