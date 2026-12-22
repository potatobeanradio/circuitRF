using System.Globalization;
using System.Text.RegularExpressions;
using CircuitRF.Core.Design;
using CircuitRF.Design.Schematic;
using CoreUnits = CircuitRF.Core.Expressions.Units;

namespace CircuitRF.Design.Interchange.Abl;

/// <summary>How one value is carried.</summary>
internal enum AblValueForm
{
    Plain,
    /// <summary>A peak amplitude, or <c>polar(amplitude, degrees)</c>: the second goes to <c>Phase</c>.</summary>
    Phasor,
    /// <summary><c>dbmtow(dBm)</c>, or <c>polar(dbmtow(dBm), degrees)</c>: dBm here, and the second to <c>Phase</c>.</summary>
    PowerPhasor,
    /// <summary>A transmission coefficient, as a gain in dB.</summary>
    Gain,
    /// <summary>A coefficient, as a loss in dB: 200, which is none here, when it is zero.</summary>
    Loss,
    /// <summary>A standing-wave ratio, as a return loss in dB.</summary>
    Vswr,
    /// <summary>A file name or a word, kept as it is written without its quotes.</summary>
    Text,
}

/// <param name="Optional">When the file states none, the part keeps circuitRF's own default, which means the same.</param>
internal sealed record AblMappedParameter(string Theirs, string Ours, AblValueForm Form = AblValueForm.Plain, bool Optional = false);

/// <summary>One part circuitRF has a counterpart for (R-abl-15).</summary>
internal sealed record AblPartRow(string Cell, SymbolKind Kind, IReadOnlyList<AblMappedParameter> Parameters)
{
    /// <summary>The source terminal each drawn pin is, in circuitRF's pin order; <see cref="Open"/> for an end the part
    /// leaves open, <see cref="Ground"/> for one it grounds.</summary>
    public IReadOnlyList<int> Terminals { get; init; } = [1, 2];
    public const int Open = -1, Ground = 0;

    /// <summary>Source terminals the part here has no pin for, because it takes them as ground. The row is for a part that
    /// has every one of them on ground.</summary>
    public IReadOnlyList<int> Grounded { get; init; } = [];

    /// <summary>Other parameters and the value that changes nothing. Any other value is reported as not carried.</summary>
    public IReadOnlyDictionary<string, string> Neutral { get; init; } = new Dictionary<string, string>();

    /// <summary>Parameters of circuitRF's part that the file's part fixes.</summary>
    public IReadOnlyList<ParameterAssignment> Fixed { get; init; } = [];

    /// <summary>Values worked out from several of the file's.</summary>
    public Func<AblValues, IEnumerable<ParameterAssignment>>? Derived { get; init; }

    /// <summary>The file's parameters <see cref="Derived"/> reads.</summary>
    public IReadOnlyList<string> Reads { get; init; } = [];

    /// <summary>What the file's part does and circuitRF's does not.</summary>
    public string Note { get; init; } = "";

    /// <summary>The library the part is written as a cell of under its own name; null writes circuitRF's name instead.</summary>
    public string? ExportLibrary { get; init; }
}

/// <summary>An instance's values in base SI units, as expressions.</summary>
internal sealed class AblValues(AblInstance part)
{
    public string Text(string name) => part.Parameters.FirstOrDefault(p => p.Name == name)?.Value.Trim() ?? "";

    public double? Number(string name) => AblValue.Number(Text(name));

    /// <summary>Null when the file states none, or states one circuitRF cannot read.</summary>
    public string? Si(string name)
    {
        if (Number(name) is { } n) return Say(n);
        if (AblValue.Parse(Text(name)) is not { } v) return null;
        double scale = CoreUnits.Scale(v.Unit) ?? 1;
        return scale == 1 ? $"({v.Expression})" : $"(({v.Expression})*{Say(scale)})";
    }

    /// <summary>Arithmetic on values, worked out when they are numbers.</summary>
    public static string? Combine(Func<double[], double> number, Func<string[], string> text, params string?[] values)
    {
        if (values.Any(v => v is null)) return null;
        double[] n = [.. values.Select(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : double.NaN)];
        return n.Any(double.IsNaN) ? text(values!) : Say(number(n));
    }

    public static string Say(double v) => Math.Round(v, 15) is var r && Math.Abs(r - v) <= 1e-12 * Math.Abs(v) ? r.ToString("R", CultureInfo.InvariantCulture) : v.ToString("R", CultureInfo.InvariantCulture);
}

/// <summary>What an instance becomes.</summary>
/// <param name="Part">The component, its parameters set and not yet named or placed; null for a symbol cell.</param>
/// <param name="Terminals">The source terminal of each drawn pin, in port order.</param>
/// <param name="Unread">Values circuitRF cannot read, by its own parameter name: the text, kept for the report.</param>
/// <param name="Lost">What the source states and the component does not, each as a short phrase.</param>
/// <param name="Reason">Why it is a symbol cell, or how the component was chosen when no row says.</param>
internal sealed record AblDecision(
    EditableComponent? Part, IReadOnlyList<int> Terminals, IReadOnlyDictionary<string, string> Unread, IReadOnlyList<string> Lost, string Reason)
{
    public bool Guessed { get; init; }

    /// <summary>The substrate a microstrip part names, or null.</summary>
    public string? Substrate { get; init; }

    public static AblDecision Symbol(string why) => new(null, [], new Dictionary<string, string>(), [], why);
}

/// <summary>The parts table (R-abl-15). Every row's names, defaults and terminal order are recorded with their evidence in
/// docs/design/abl-interchange.md.</summary>
internal static partial class AblPartMap
{
    public const string GroundCell = "GROUND", SweepCell = "S_Param", SubstrateCell = "MSUB";

    private static Dictionary<string, string> Means(params string[] pairs) =>
        Enumerable.Range(0, pairs.Length / 2).ToDictionary(i => pairs[2 * i], i => pairs[2 * i + 1]);

    private static readonly Dictionary<string, string> Passive = Means("Noise", "yes", "_M", "1", "TC1", "0", "TC2", "0");
    private static readonly Dictionary<string, string> Source = Means("SaveCurrent", "yes");
    private static readonly Dictionary<string, string> Walls = Means("Wall1", "1e30 mil", "Wall2", "1e30 mil", "Mod", "Kirschning");
    private static readonly Dictionary<string, string> Block = Means("CheckPassivity", "yes", "ReturnPhase", "0", "PhaseSlope", "0", "RTConj", "no",
        "Delay", "0", "GainBal", "0", "PhaseBal", "0", "Isolation", "100", "NFmin", "0", "Qu", "1e308", "StopType", "open");

    private static AblMappedParameter P(string name, string? ours = null, AblValueForm form = AblValueForm.Plain, bool optional = false) => new(name, ours ?? name, form, optional);

    private static AblMappedParameter Opt(string name, string? ours = null, AblValueForm form = AblValueForm.Plain) => P(name, ours, form, true);

    private static ParameterAssignment Set(string name, string value, string? unit = null) => new(name, value, unit);

    /// <summary>A length worked out in metres, shown in mm when it is a number.</summary>
    private static ParameterAssignment Meters(string name, string? value) =>
        value is not null && AblValue.Number(value) is { } n ? new(name, AblValues.Say(Math.Round(n * 1e3, 9)), "mm") : new(name, value ?? "");

    private static string? Half(string? a) => AblValues.Combine(n => n[0] / 2, t => $"({t[0]}/2)", a);

    /// <summary>An arm as long as half the line it crosses, so its reference plane is at that line's edge, as the source's
    /// is. The last nanometres keep the arm from reading as no arm at all, which is a straight line here.</summary>
    private static string? Arm(string? a, string? b) =>
        AblValues.Combine(n => n.Max() / 2 + 2e-9, t => $"(if({t[0]} > {t[1]}, {t[0]}, {t[1]})/2+2e-9)", a, b);

    private static IEnumerable<ParameterAssignment> Band(AblValues v)
    {
        string? f = v.Si("Fcenter"), bw = v.Si("BWpass");
        yield return Set("F1", AblValues.Combine(n => n[0] - n[1] / 2, t => $"{t[0]}-{t[1]}/2", f, bw) ?? "");
        yield return Set("F2", AblValues.Combine(n => n[0] + n[1] / 2, t => $"{t[0]}+{t[1]}/2", f, bw) ?? "");
    }

    private static IEnumerable<AblPartRow> Filters()
    {
        foreach (var (prefix, form) in new[] { ("LPF", "Lowpass"), ("HPF", "Highpass"), ("BPF", "Bandpass"), ("BSF", "Bandstop") })
            foreach (string response in new[] { "Butterworth", "Chebyshev", "Elliptic" })
            {
                bool band = prefix[0] == 'B';
                List<AblMappedParameter> p = [P("N", "Order"), Opt("IL"), Opt("Z1", "Zin"), Opt("Z2", "Zout")];
                if (!band) p.Add(P("Fpass", "Fc"));
                if (response != "Butterworth") p.Add(P("Ripple"));
                if (response == "Elliptic") p.Add(P("Astop"));
                yield return new($"{prefix}_{response}", SymbolKind.Filter, p)
                {
                    Fixed = [Set("Response", response), Set("Form", form)], Neutral = new Dictionary<string, string>(Block) { ["Apass"] = "3" },
                    Derived = band ? Band : null,
                    Reads = band ? ["Fcenter", "BWpass"] : [],
                };
            }
    }

    private static IEnumerable<AblPartRow> DataFiles()
    {
        for (int n = 1; n <= 9; n++)
        {
            List<AblMappedParameter> p = [P("File", "File", AblValueForm.Text)];
            var neutral = Means("Type", "Touchstone", "InterpMode", "Cubic Spline", "InterpDom", "Data Based", "ExtrapMode", "Constant Extrapolation");
            var numbered = Enumerable.Range(1, n).ToArray();
            yield return new($"S{n}P", SymbolKind.Snp, p) { Terminals = numbered, Grounded = [n + 1], Fixed = [Set("NumPorts", $"{n}")], Neutral = neutral };
            yield return new($"S{n}P", SymbolKind.Snp, p) { Terminals = [.. numbered, n + 1], Fixed = [Set("NumPorts", $"{n}"), Set("RefNode", "true")], Neutral = neutral };
        }
    }

    private static AblPartRow Lumped(string cell, SymbolKind kind) => new(cell, kind, [.. new[] { "R", "L", "C" }.Where(cell.Contains).Select(p => P(p))]) { Neutral = Passive };

    /// <summary>In the order they are tried: a part may have a row for each way it is connected.</summary>
    public static readonly IReadOnlyList<AblPartRow> Rows =
    [
        // ── lumped ──
        new("R", SymbolKind.Resistor, [P("R")]) { Neutral = Passive, ExportLibrary = AblFixedStrings.LumpedLibrary },
        new("L", SymbolKind.Srl, [P("L"), P("R")]) { Neutral = Passive },
        new("L", SymbolKind.Inductor, [P("L")]) { Neutral = Passive, ExportLibrary = AblFixedStrings.LumpedLibrary },
        new("C", SymbolKind.Capacitor, [P("C")]) { Neutral = Passive, ExportLibrary = AblFixedStrings.LumpedLibrary },
        new("SRLC", SymbolKind.Srlc, [P("R"), P("L"), P("C")]) { Neutral = Passive }, new("PRLC", SymbolKind.Prlc, [P("R"), P("L"), P("C")]) { Neutral = Passive },
        Lumped("SRC", SymbolKind.Src), Lumped("SRL", SymbolKind.Srl), new("SLC", SymbolKind.Slc, [P("L"), P("C")]) { Neutral = Passive },
        new("PRL", SymbolKind.Prl, [P("R"), P("L")]) { Neutral = Passive }, new("PRC", SymbolKind.Prc, [P("R"), P("C")]) { Neutral = Passive },
        new("PLC", SymbolKind.Plc, [P("L"), P("C")]) { Neutral = Passive },
        new("CAPQ", SymbolKind.Capacitor, [P("C")]) { Neutral = Passive, Note = "without its loss" },
        new("INDQ", SymbolKind.Inductor, [P("L")]) { Neutral = Passive, Note = "without its loss" },
        new("DC_Block", SymbolKind.Capacitor, []) { Fixed = [Set("C", "1", "uF")], Note = "an ideal block, here 1 uF" },
        new("DC_Feed", SymbolKind.Inductor, []) { Fixed = [Set("L", "1", "mH")], Note = "an ideal feed, here 1 mH" },
        new("TF", SymbolKind.Transformer, [P("T", "N")]) { Terminals = [1, 3, 2, 4] },
        new("Mutual", SymbolKind.Mutual, [P("Inductor1", "Inductor1", AblValueForm.Text), P("Inductor2", "Inductor2", AblValueForm.Text), Opt("M")]) { Terminals = [], Reads = ["K"] },

        // ── terminations, sources and probes ──
        new("Term", SymbolKind.Term, [P("Num"), P("Z")]) { Neutral = Means("Noise", "yes"), ExportLibrary = AblFixedStrings.SimulationLibrary },
        new("V_DC", SymbolKind.Vdc, [P("Vdc")]) { Neutral = Source },
        // Current flows INTO these sources at terminal 1; circuitRF's drive current out of their first pin.
        new("I_DC", SymbolKind.Idc, [P("Idc")]) { Terminals = [2, 1] },
        new("V_1Tone", SymbolKind.ToneSource, [P("V", "V", AblValueForm.Phasor), P("Freq"), Opt("Vdc")]) { Neutral = new Dictionary<string, string>(Source) { ["Vac"] = "polar(1,0) V" } },
        new("I_1Tone", SymbolKind.CurrentToneSource, [P("I", "I", AblValueForm.Phasor), P("Freq"), Opt("Idc")]) { Terminals = [2, 1], Neutral = Means("Iac", "polar(1,0) mA") },
        new("P_1Tone", SymbolKind.P1Tone, [P("Num"), P("Z"), P("P", "Pavl", AblValueForm.PowerPhasor), P("Freq")]) { Neutral = Means("Noise", "yes", "Pac", "polar(dbmtow(0),0)") },
        new("I_Probe", SymbolKind.IProbe, []) { Neutral = Means("Mode", "0", "SaveCurrent", "yes") },
        new("VCCS", SymbolKind.Vccs, [P("G"), Opt("T")]) { Terminals = [3, 4, 1, 2], Neutral = Means("R1", "1e100", "R2", "1e100", "F", "0") },
        new("VCVS", SymbolKind.Vcvs, [P("G", "E"), Opt("T")]) { Terminals = [3, 4, 1, 2], Neutral = Means("R1", "1e100", "R2", "0", "F", "0") },

        // ── ideal lines ──
        new("TLIN", SymbolKind.Tline, [P("Z"), P("E"), P("F")]),
        new("TLIN4", SymbolKind.Tline, [P("Z"), P("E"), P("F")]) { Terminals = [1, 3], Grounded = [2, 4] },
        new("TLOC", SymbolKind.Tline, [P("Z"), P("E"), P("F")]) { Terminals = [1, AblPartRow.Open], Grounded = [2] },
        new("TLSC", SymbolKind.Tline, [P("Z"), P("E"), P("F")]) { Terminals = [1, AblPartRow.Ground], Grounded = [2] },
        new("CLIN", SymbolKind.CLine, [P("Ze"), P("Zo"), P("E"), P("F")]) { Terminals = [1, 4, 2, 3] },

        // ── microstrip ──
        new("MLIN", SymbolKind.Mlin, [P("W"), P("L")]) { Neutral = Walls },
        new("MLOC", SymbolKind.Mlin, [P("W"), P("L")]) { Terminals = [1, AblPartRow.Open], Neutral = Walls },
        new("MLEF", SymbolKind.Mlin, [P("W"), P("L")]) { Terminals = [1, AblPartRow.Open], Neutral = Walls, Note = "without the extra length of its open end" },
        new("MLSC", SymbolKind.Mlin, [P("W"), P("L")]) { Terminals = [1, AblPartRow.Ground], Neutral = Walls },
        new("MCLIN", SymbolKind.MCLine, [P("W"), P("S"), P("L")]) { Terminals = [1, 4, 2, 3] },
        new("MCFIL", SymbolKind.MCLine, [P("W"), P("S"), P("L")]) { Terminals = [1, AblPartRow.Open, AblPartRow.Open, 2], Note = "without the extra length of its open ends" },
        .. new[] { "MTEE", "MTEE_ADS" }.Select(tee => new AblPartRow(tee, SymbolKind.MTee, [P("W1"), P("W2"), P("W3")])
        {
            Terminals = [1, 2, 3],
            Derived = v => [Meters("L1", Arm(v.Si("W3"), v.Si("W3"))), Meters("L2", Arm(v.Si("W3"), v.Si("W3"))), Meters("L3", Arm(v.Si("W1"), v.Si("W2")))],
        }),
        // Their terminals run 1 left, 2 up, 3 right, 4 down; ours 1 left, 2 right, 3 down, 4 up.
        .. new[] { "MCROS", "MCROSO" }.Select(cross => new AblPartRow(cross, SymbolKind.MCross, [P("W1"), P("W3", "W2"), P("W4", "W3"), P("W2", "W4")])
        {
            Terminals = [1, 3, 4, 2],
            Derived = v => [Meters("L1", Arm(v.Si("W2"), v.Si("W4"))), Meters("L2", Arm(v.Si("W2"), v.Si("W4"))),
                            Meters("L3", Arm(v.Si("W1"), v.Si("W3"))), Meters("L4", Arm(v.Si("W1"), v.Si("W3")))],
        }),
        new("MCORN", SymbolKind.MBend, [P("W")]) { Fixed = [Set("Angle", "90", "deg"), Set("Miter", "0")] },
        new("MBEND2", SymbolKind.MBend, [P("W")]) { Fixed = [Set("Angle", "90", "deg"), Set("Miter", "1")] },
        new("MBEND3", SymbolKind.MBend, [P("W")]) { Fixed = [Set("Angle", "90", "deg"), Set("Miter", "2")] },
        new("MBEND", SymbolKind.MMiter, [P("W"), P("Angle"), P("M")]),
        new("MSABND_MDS", SymbolKind.MMiter, [P("W"), P("Angle"), P("M")]),
        new("MCURVE", SymbolKind.MCurve, [P("W"), P("Angle"), P("Radius")]),
        new("MGAP", SymbolKind.MGap, [P("W"), P("S")]),
        new("MTAPER", SymbolKind.Mtaper, [P("W1"), P("W2"), P("L")]),
        new("MSTEP", SymbolKind.Mtaper, [P("W1"), P("W2")]) { Fixed = [Set("L", "1", "um")], Note = "a 1 um taper, without the step's own reactance" },
        new("MRSTUB", SymbolKind.MRadial, [P("Wi", "W"), P("Angle")])
        {
            Terminals = [1], Reads = ["L"],
            // L is along the sector's side, from the narrow end; Ro is from the apex.
            Derived = v => [Meters("Ro", v.Number("Angle") is { } a ? AblValues.Combine(
                n => n[0] + n[1] / (2 * Math.Sin(a * Math.PI / 360)), t => $"{t[0]}+{t[1]}/{AblValues.Say(2 * Math.Sin(a * Math.PI / 360))}", v.Si("L"), v.Si("Wi")) : null)],
        },
        new("VIAGND", SymbolKind.ViaGnd, [P("D", "Drill"), Opt("W", "Pad"), Opt("T", "Plating")]) { Terminals = [1], Neutral = Means("Rho", "1") },

        // ── data files and system blocks ──
        .. DataFiles(),
        .. Filters(),
        new("Attenuator", SymbolKind.Atten, [P("Loss"), Opt("VSWR", "RL", AblValueForm.Vswr), Opt("Rref", "Z0")]) { Neutral = Block },
        new("PhaseShiftSML", SymbolKind.PhaseShifter, [P("Phase"), Opt("ZRef", "Z0")]) { Neutral = Block },
        new("TimeDelay", SymbolKind.Delay, [P("Delay", "T"), Opt("ZRef", "Z0")]) { Neutral = Means("RTConj", "no") },
        new("Circulator", SymbolKind.Circulator, [Opt("Loss1", "IL"), Opt("Isolat", "Isolation"), Opt("VSWR1", "RL", AblValueForm.Vswr), Opt("Z1", "Z0")])
            { Terminals = [1, 2, 3], Neutral = new Dictionary<string, string>(Block) { ["Z2"] = "50", ["Z3"] = "50" } },
        new("PwrSplit2", SymbolKind.Combiner, [Opt("ZRef", "Z0")])
        {
            Terminals = [1, 2, 3], Neutral = new Dictionary<string, string>(Block) { ["S11"] = "0", ["S22"] = "0" }, Fixed = [Set("N", "2")], Reads = ["S21"],
            // Its loss is beyond the ideal split; 0.707 is the ideal split written to three figures.
            Derived = v => [Set("IL", v.Text("S21").Length == 0 ? "0" : Coefficient(v.Text("S21")) is { } c ? AblValues.Say(Math.Round(Math.Max(0, -c.Db - 10 * Math.Log10(2)), 2)) : "", "dB")],
            Note = "both paths at its S21",
        },
        new("Hybrid90", SymbolKind.Hybrid90, [Opt("Loss", "IL"), Opt("Rref", "Z0")]) { Terminals = [1, 3, 4, 2], Neutral = new Dictionary<string, string>(Block) { ["Delay"] = "1e-16" } },
        .. new[] { "Amplifier", "Amplifier2" }.Select(amp => new AblPartRow(amp, SymbolKind.Amp,
            [P("S21", "Gain", AblValueForm.Gain), Opt("S11", "RLin", AblValueForm.Loss), Opt("S22", "RLout", AblValueForm.Loss), Opt("S12", "S12", AblValueForm.Loss),
             Opt("NF"), Opt("Z1", "Zin"), Opt("Z2", "Zout"), Opt("TOI", "IP3")])
        {
            Neutral = Block,
            // With no intercept stated the part is linear, which an IP3 of 200 dBm is here.
            Derived = v => v.Text("TOI").Length > 0 ? [] : [Set("IP3", "200", "dBm")],
        }),
    ];

    public static bool IsStandardLibrary(string library) => library.StartsWith(AblFixedStrings.StandardLibraryPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>The row for an instance as it is connected, or null with the reason.</summary>
    public static AblPartRow? RowFor(AblInstance part, Func<AblPin, bool> onGround, out string why, SymbolKind? only = null)
    {
        why = "a part of another library";
        if (!IsStandardLibrary(part.Library)) return null;
        var rows = Rows.Where(r => r.Cell == part.Cell && (only is null || r.Kind == only)).ToList();
        why = "no matching component";
        if (rows.Count == 0) return null;
        var have = part.PinsInOrder.Select(p => p.Number).ToList();
        var pins = rows.Where(r => r.Terminals.Where(t => t > 0).Concat(r.Grounded).Order().SequenceEqual(have)).ToList();
        why = $"it has terminals {string.Join(", ", have)}, not {string.Join(", ", rows[0].Terminals.Where(t => t > 0).Concat(rows[0].Grounded).Order())}";
        if (pins.Count == 0) return null;
        why = $"terminal {string.Join(" and ", pins[0].Grounded)} is not on ground";
        bool Stated(string name) => part.Parameters.Any(p => p.Name == name && p.Value.Trim().Length > 0);
        return pins.FirstOrDefault(r => r.Grounded.All(t => onGround(part.Pins.First(p => p.Number == t)))
                                        && (only is not null || r.Cell != "L" || r.Kind != SymbolKind.Srl || Stated("R")));
    }

    /// <param name="ours">circuitRF wrote the part, so a parameter the row does not name is one of circuitRF's.</param>
    public static AblDecision Decide(AblPartRow row, AblInstance part, bool ours = false)
    {
        var component = AblParts.New(row.Kind);
        var unread = new Dictionary<string, string>(StringComparer.Ordinal);
        var lost = new List<string>();
        var values = new AblValues(part);
        if (row.Note.Length > 0) lost.Add(row.Note);

        foreach (var f in row.Fixed) AblParts.Put(component, f.Name, f.Expression, f.Unit ?? "");
        foreach (var m in row.Parameters)
        {
            string text = values.Text(m.Theirs);
            if (text.Length == 0)
            {
                if (!m.Optional) unread[m.Ours] = "";
                continue;
            }
            if (Read(text, m.Form) is not { } v) { unread[m.Ours] = text; continue; }
            AblParts.Put(component, m.Ours, v.Expression, v.Unit);
            if (v.Degrees is { } deg) AblParts.Put(component, "Phase", deg, "deg");
            if (v.Lost) lost.Add($"the phase of {m.Theirs}={text}");
        }
        foreach (var d in row.Derived?.Invoke(values) ?? [])
            if (d.Expression.Length > 0) AblParts.Put(component, d.Name, d.Expression, d.Unit ?? "");
            else unread[d.Name] = string.Join(", ", row.Reads.Concat(row.Parameters.Select(p => p.Theirs)).Distinct().Where(n => values.Text(n).Length > 0).Select(n => $"{n}={values.Text(n)}"));
        if (row.Kind == SymbolKind.Mutual) Couple(component, values, lost);

        // So many of the part in parallel.
        if (values.Text("_M") is { Length: > 0 } many && AblValue.Number(many) is not 1)
        {
            var value = row.Kind is SymbolKind.Resistor or SymbolKind.Inductor or SymbolKind.Capacitor ? component.Parameters.FirstOrDefault(p => p.Name == row.Cell) : null;
            if (value is null || unread.ContainsKey(value.Name) || AblValue.Parse(many) is not { } times) lost.Add($"_M={many}");
            else value.Expression = $"({value.Expression}){(row.Kind == SymbolKind.Capacitor ? "*" : "/")}({times.Expression})";
        }

        foreach (var p in part.Parameters.Where(p => p.Value.Trim().Length > 0 && p.Name is not ("_M" or "Subst" or "Temp")))
            if (row.Parameters.All(m => m.Theirs != p.Name) && !row.Reads.Contains(p.Name) && !(row.Neutral.TryGetValue(p.Name, out var neutral) && Same(p.Value, neutral)))
            {
                if (ours && AblParts.Verbatim(p.Value) is var own) AblParts.Put(component, p.Name, own.Expression, own.Unit);
                else lost.Add($"{p.Name}={p.Value}");
            }
        return new AblDecision(component, row.Terminals, unread, lost, "")
        {
            Substrate = MicrostripSubstrateInjection.IsMicrostripKind(row.Kind) || row.Kind == SymbolKind.ViaGnd ? values.Text("Subst").Trim('"') : null,
        };
    }

    /// <summary>A mutual inductance from a coupling coefficient: the build finishes it, where both inductors are known.</summary>
    private static void Couple(EditableComponent component, AblValues values, List<string> lost)
    {
        foreach (string n in new[] { "Inductor1", "Inductor2" })
            if (component.Parameters.FirstOrDefault(p => p.Name == n) is { } p) p.Expression = $"\"{SchematicIdentifier(p.Expression.Trim('"'))}\"";
        if (values.Text("M").Length > 0) return;
        string k = values.Text("K").Length > 0 ? values.Text("K") : "0.5";
        AblParts.Put(component, "M", AblValue.Parse(k) is { } v ? v.Expression : "", CouplingUnit);
        if (AblValue.Parse(k) is null) lost.Add($"K={k}");
    }

    /// <summary>Marks a Mutual's M as holding a coupling coefficient until the two inductances are known.</summary>
    public const string CouplingUnit = "\u0001k";

    private static string SchematicIdentifier(string name) => CircuitRF.Design.Schematic.Import.SchematicImportMap.Identifier(name);

    private readonly record struct ReadValue(string Expression, string Unit, string? Degrees = null, bool Lost = false);

    private static ReadValue? Read(string text, AblValueForm form)
    {
        switch (form)
        {
            case AblValueForm.Plain: return AblValue.Parse(text) is { } v ? new(v.Expression, v.Unit) : null;
            case AblValueForm.Text: return new(text.Trim('"'), "");
            case AblValueForm.Vswr:
                if (AblValue.Number(text) is not { } s || s < 1) return null;
                return new(s == 1 ? "200" : AblValues.Say(Math.Round(-20 * Math.Log10((s - 1) / (s + 1)), 9)), "dB");
            case AblValueForm.Gain or AblValueForm.Loss:
                if (Coefficient(text) is not { } c) return null;
                if (double.IsNegativeInfinity(c.Db)) return form == AblValueForm.Loss ? new("200", "dB") : null;
                return new(AblValues.Say(Math.Round(form == AblValueForm.Loss ? -c.Db : c.Db, 9)), "dB", null, c.Degrees % 360 != 0);
            default: return Phasor(text, form) is { } ph ? new(ph.Magnitude.Expression, ph.Magnitude.Unit, ph.Degrees) : null;
        }
    }

    private static bool Same(string a, string b)
    {
        static string Plain(string s) => s.Replace(" ", "").Trim('"').ToLowerInvariant();
        return Plain(a) == Plain(b) || AblValue.Number(a) is { } x && AblValue.Number(b) is { } y && Math.Abs(x - y) <= 1e-12 * Math.Abs(y);
    }

    [GeneratedRegex(@"^(?<f>polar|dbpolar|vswrpolar)\((?<m>[^,()]+),(?<a>[^,()]+)\)$", RegexOptions.CultureInvariant)]
    private static partial Regex CoefficientForm();

    /// <summary>A coefficient stated as numbers: its magnitude in dB and its angle.</summary>
    private static (double Db, double Degrees)? Coefficient(string text)
    {
        string t = text.Replace(" ", "");
        if (CoefficientForm().Match(t) is { Success: true } f)
        {
            if (AblValue.Number(f.Groups["m"].Value) is not { } m || AblValue.Number(f.Groups["a"].Value) is not { } a) return null;
            return f.Groups["f"].Value switch
            {
                "dbpolar" => (m, a),
                "polar" => (20 * Math.Log10(Math.Abs(m)), a + (m < 0 ? 180 : 0)),
                _ => m < 1 ? null : (20 * Math.Log10((m - 1) / (m + 1)), a),
            };
        }
        return AblValue.Number(t) is { } x ? (20 * Math.Log10(Math.Abs(x)), x < 0 ? 180 : 0) : null;
    }

    [GeneratedRegex(@"^polar\((?<m>.+),(?<a>[^,()]+)\)\s*(?<u>[A-Za-z]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Polar();

    [GeneratedRegex(@"^dbmtow\((?<p>[^()]+)\)$", RegexOptions.CultureInvariant)]
    private static partial Regex Dbm();

    private static ((string Expression, string Unit) Magnitude, string? Degrees)? Phasor(string text, AblValueForm form)
    {
        string t = text.Trim(), unit = "";
        string? degrees = null;
        if (Polar().Match(t) is { Success: true } polar)
        {
            t = polar.Groups["m"].Value.Trim();
            unit = polar.Groups["u"].Value;
            if (AblValue.Parse(polar.Groups["a"].Value) is not { Unit: "" } a) return null;
            if (a.Expression is not ("0" or "0.0")) degrees = a.Expression;
        }
        if (form == AblValueForm.PowerPhasor)
        {
            if (unit.Length > 0 || Dbm().Match(t) is not { Success: true } dbm || AblValue.Parse(dbm.Groups["p"].Value) is not { Unit: "" } p) return null;
            return ((p.Expression, "dBm"), degrees);
        }
        if (AblValue.Parse(unit.Length > 0 ? $"{t} {unit}" : t) is not { } m) return null;
        return (m, degrees);
    }

    /// <summary>A sweep block's frequencies, or null with the reason.</summary>
    public static FrequencySpec? Sweep(AblInstance block, out string why)
    {
        why = "";
        string Text(string name) => block.Parameters.FirstOrDefault(p => p.Name == name)?.Value ?? "";
        (string Expression, string Unit)? Hz(string name) =>
            AblValue.Parse(Text(name)) is { } v ? (v.Expression, v.Unit.Length > 0 ? v.Unit : "Hz") : null;

        if (Text("SweepPlan").Trim('"').Length > 0) { why = "its frequencies are in a sweep plan"; return null; }
        if (Hz("Start") is { } start && Hz("Stop") is { } stop)
        {
            if (Hz("Step") is { } step) return new FrequencySpec(start.Expression, stop.Expression, step.Expression, SweepKind.Linear, start.Unit, stop.Unit, step.Unit);
            if (AblValue.Number(Text("Lin")) is { } points and >= 1) return new FrequencySpec(start.Expression, stop.Expression, (int)points, SweepKind.Linear, start.Unit, stop.Unit);
            if (AblValue.Number(Text("Dec")) is { } perDecade and > 0 && AblValue.Number(Text("Start")) is { } f1 and > 0
                && AblValue.Number(Text("Stop")) is { } f2 && f2 > f1)
                return new FrequencySpec(start.Expression, stop.Expression, (int)Math.Round(perDecade * Math.Log10(f2 / f1)) + 1, SweepKind.Log, start.Unit, stop.Unit);
        }
        why = "it states no start, stop and step that circuitRF reads";
        return null;
    }
}
