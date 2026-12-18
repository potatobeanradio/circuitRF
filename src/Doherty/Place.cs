using System.Globalization;
using System.Numerics;
using System.Text;

namespace CircuitRF.Doherty;

/// <summary>What Place writes (§9.1): a level-1 design, the phase-4 output design whose device sides it expands into
/// parts, the dies of each device (D-9: one instance per die) and the band map the drive-up bench sweeps.</summary>
public sealed record PlaceSpec
{
    /// <summary>The amplifier's cell name; each block is named after it.</summary>
    public required string Name { get; init; }
    /// <summary>The design with level-1 devices (<see cref="InputDesign.FromOutput"/>, <see cref="InputDesign.Apply"/>).</summary>
    public required DohertyProblem Problem { get; init; }
    /// <summary>The phase-4 output design: a path element that is its device side is written as its parts. Null when the
    /// problem's paths are plain elements.</summary>
    public OutputDesign? Output { get; init; }
    /// <summary>Dies per device; missing entries are one.</summary>
    public IReadOnlyList<int> Dies { get; init; } = [];
    public required IReadOnlyList<double> Frequencies { get; init; }
    public required IReadOnlyList<double> Drives { get; init; }
    /// <summary>The rounding of the HB device's threshold, V (softplus width); the evaluator's has none.</summary>
    public double Soft { get; init; } = 0.02;
}

/// <summary>One placed cell: its netlist (a block is one <c>define</c> named as the cell and nothing at the top), its role
/// (block, amplifier or bench) and the values written into it by name — what Update Schematic compares (X7).</summary>
public sealed record PlacedCell(string Name, string Role, string Cnl, IReadOnlyDictionary<string, string> Values);

/// <summary>Place (§9.1): the cells of a level-1 design as circuitRF netlists, leaves first. Each block's values are named
/// variables of that block, so a value can be changed later without redrawing it. Level 1 is SDD current generators with
/// an ideal harmonic short at each drain (the evaluator shorts harmonics there); the inputs are each gate's source, as the
/// evaluator drives them.</summary>
public static class Placement
{
    private static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    public static IReadOnlyList<PlacedCell> Cells(PlaceSpec s)
    {
        var p = s.Problem;
        if (p.Network is not StarNetwork star) throw new ArgumentException("Place needs a network of element chains.");
        var devs = p.Devices.Select(d => d as Level1Device
            ?? throw new ArgumentException("Place writes level-1 devices; choose a level in phase 3 first.")).ToArray();
        int n = devs.Length;
        string[] tag = n == 2 ? ["main", "peak"] : [.. Enumerable.Range(1, n).Select(k => "d" + k)];
        var cells = new List<PlacedCell>();
        string nm = s.Name;

        for (int k = 0; k < n; k++)
        {
            var d = devs[k];
            int dies = Dies(s, k);
            var v = new Dictionary<string, string>
            {
                ["W"] = N(d.WidthMm / dies), ["Gm"] = N(d.PerMm.Gm), ["Cgs"] = N(d.PerMm.Cgs), ["Cgd"] = N(d.PerMm.Cgd),
                ["Cds"] = N(d.PerMm.Cds), ["Rin"] = N(d.PerMm.RinOhmMm), ["Roff"] = N(d.PerMm.RoffOhmMm),
                ["Kn"] = N(d.Knee > 0 ? Math.Min(d.Knee, 0.5) : 0.05), ["Ke"] = N(d.Knee > 0 ? d.Knee - Math.Min(d.Knee, 0.5) : 0),
                ["Ss"] = N(s.Soft),
            };
            var b = Block($"{nm}_dev_{tag[k]}", "G D VDD", v, "parameters F=" + N(p.Centre));
            b.AppendLine("  R:RIN G gi R=max(Rin/W,1e-6)");
            b.AppendLine("  C:CGS gi 0 C=Cgs*W");
            if (d.PerMm.Cgd > 0) b.AppendLine("  C:CGD gi D C=Cgd*W");
            b.AppendLine("  SDD:M1 gi 0 D 0 I[1,0]=_v1/1e6 I[2,0]=Gm*W*Ss*ln(1+exp(_v1/Ss))*tanh((_v2-Ke)/Kn)");
            if (d.PerMm.Cds > 0) b.AppendLine("  C:CDS D 0 C=Cds*W");
            if (d.PerMm.RoffOhmMm > 0) b.AppendLine("  R:ROFF D 0 R=Roff/W");
            // the harmonic short: a 30 mΩ tank resonant at F, its inductor to ground through a block; the supply through
            // a choke with a milliohm in it, so the dies' chokes in parallel are not a loop of shorts at DC
            b.AppendLine("  L:LT D dt L=0.03/(2*pi*F)");
            b.AppendLine("  C:CTB dt 0 C=1e6/(2*pi*F*0.03)");
            b.AppendLine("  C:CT D 0 C=1/(2*pi*F*0.03)");
            b.AppendLine("  L:LCH VDD dc L=1e-5");
            b.AppendLine("  R:RCH dc D R=1e-3");
            cells.Add(End(b, $"{nm}_dev_{tag[k]}", "block", v));

            var iv = new Dictionary<string, string>();
            var ib = new StringBuilder();
            Chain(ib, d.Input.Elements, "IN", "G", p.Centre, iv, "");
            cells.Add(End(Prefix(Block($"{nm}_in_{tag[k]}", "IN G", iv), ib), $"{nm}_in_{tag[k]}", "block", iv));

            var ov = new Dictionary<string, string>();
            var ob = new StringBuilder();
            var path = star.Paths[k];
            var outPath = s.Output is null ? null : k == 0 ? s.Output.Main : k == 1 ? s.Output.Peaking : null;
            string from = "D";
            var rest = path;
            if (path.Count > 0 && path[0].Kind == ElementKind.Custom)
            {
                if (outPath is null) throw new ArgumentException($"The {d.Name} path starts with {path[0].Label}, which Place cannot draw without its output design.");
                from = DeviceSide(ob, outPath, p.Centre, ov);
                rest = [.. path.Skip(1)];
            }
            Chain(ob, rest, from, "N", p.Centre, ov, "");
            cells.Add(End(Prefix(Block($"{nm}_out_{tag[k]}", "D N", ov), ob), $"{nm}_out_{tag[k]}", "block", ov));
        }

        var cv = new Dictionary<string, string>();
        var cb = new StringBuilder();
        // the drains share the supply through the lines; the termination is kept off it by a block (a thousandth of
        // the termination's resistance at the centre)
        Chain(cb, star.LoadChain, "N", "nb", p.Centre, cv, "");
        cv["Cout"] = N(1000 / (2 * Math.PI * p.Centre * star.Termination.R));
        cb.AppendLine("  C:COUT nb OUT C=Cout");
        cells.Add(End(Prefix(Block($"{nm}_comb", "N OUT", cv), cb), $"{nm}_comb", "block", cv));

        // the gate's DC block: a ten-thousandth of the smallest source resistance at the centre (a gate is under an ohm)
        double rmin = devs.Min(d => Math.Max(d.Input.SourceR, 1e-3));
        var bv = new Dictionary<string, string> { ["Lch"] = "1e-5", ["Cblk"] = N(1e4 / (2 * Math.PI * p.Centre * rmin)) };
        var bias = Block($"{nm}_bias", "RF G VG", bv);
        bias.AppendLine("  C:CB RF G C=Cblk");
        bias.AppendLine("  L:LCH VG G L=Lch");
        cells.Add(End(bias, $"{nm}_bias", "block", bv));

        // the amplifier: every block's definition, then the amplifier around them
        string pins = string.Join(" ", tag.Select(t => "RF" + t.ToUpperInvariant())) + " OUT VDD " + string.Join(" ", tag.Select(t => "VG" + t.ToUpperInvariant()));
        var amp = new StringBuilder();
        foreach (var c in cells) amp.Append(c.Cnl);
        amp.AppendLine($"define {nm} ({pins})");
        amp.AppendLine("  parameters F=" + N(p.Centre));
        for (int k = 0; k < n; k++)
        {
            string t = tag[k], T = t.ToUpperInvariant();
            amp.AppendLine($"  {nm}_in_{t}:XI{T} RF{T} a{t}");
            amp.AppendLine($"  {nm}_bias:XB{T} a{t} g{t} VG{T}");
            for (int j = 1; j <= Dies(s, k); j++) amp.AppendLine($"  {nm}_dev_{t}:XD{T}{j} g{t} d{t} VDD F=F");
            amp.AppendLine($"  {nm}_out_{t}:XO{T} d{t} node");
        }
        amp.AppendLine($"  {nm}_comb:XC node OUT");
        amp.AppendLine($"end {nm}");
        cells.Add(new PlacedCell(nm, "amplifier", amp.ToString(), new Dictionary<string, string>()));

        cells.Add(Bench(s, devs, tag, star.Termination, amp.ToString()));
        return cells;
    }

    private static int Dies(PlaceSpec s, int k) => k < s.Dies.Count && s.Dies[k] > 0 ? s.Dies[k] : 1;

    /// <summary>The drive-up bench of §9.1: each gate's source and source resistance as the design states them, the
    /// supplies, the termination, HB swept over drive and then frequency, and Pout, Pdc and drain efficiency.</summary>
    private static PlacedCell Bench(PlaceSpec s, Level1Device[] devs, string[] tag, Termination term, string amp)
    {
        var p = s.Problem;
        string nm = s.Name, bn = nm + "_driveup";
        var v = new Dictionary<string, string> { ["RFfreq"] = N(p.Centre), ["vn"] = N(s.Drives[^1]), ["Vdd"] = N(devs[0].Vdd), ["f0"] = N(p.Centre) };
        var b = new StringBuilder();
        b.AppendLine($"; {bn}: drive-up over the band, written by the Doherty Designer");
        b.Append(amp);
        foreach (var (k, val) in v) b.AppendLine($"{k}={val}");
        var inst = new List<string>();
        for (int k = 0; k < devs.Length; k++)
        {
            var d = devs[k];
            var law = p.Drives[k];
            string t = tag[k], T = t.ToUpperInvariant();
            if (d.Input.Feed is not null) throw new ArgumentException("A splitter's feed is not placed yet: place the design's two drives, without the splitter.");
            double ph = law.PhaseDeg;
            string lag = law.PhaseScales ? $"{N(ph)}*RFfreq/f0+{N(law.PhaseSlopeDeg)}*(RFfreq/f0-1)" : $"{N(ph)}+{N(law.PhaseSlopeDeg)}*(RFfreq/f0-1)";
            b.AppendLine($"V_1Tone:S{T} s{t} 0 Freq=RFfreq V={N(d.Input.Emf)}*vn Phase=-({lag}) deg Vdc=0");
            b.AppendLine($"R:RS{T} s{t} rf{t} R={N(d.Input.SourceR)}");
            b.AppendLine($"Vdc:VG{T} vg{t} 0 Vdc={N(d.GateBias)}");
            inst.Add("rf" + t);
        }
        b.AppendLine("Vdc:VD sup 0 Vdc=Vdd");
        b.AppendLine("IProbe:IDD sup vdd");
        b.AppendLine($"{nm}:X1 {string.Join(" ", inst)} out vdd {string.Join(" ", tag.Select(t => "vg" + t))} F=RFfreq");
        b.AppendLine("IProbe:IOUT out o2");
        b.AppendLine(term.X switch
        {
            > 0 => $"R:RL o2 o3 R={N(term.R)}\nL:XL o3 0 L={N(term.X)}/(2*pi*f0)",
            < 0 => $"R:RL o2 o3 R={N(term.R)}\nC:XL o3 0 C=1/(2*pi*f0*{N(-term.X)})",
            _ => $"R:RL o2 0 R={N(term.R)}",
        });
        double x0 = s.Drives[0], x1 = s.Drives[^1];
        double step = s.Drives.Count > 1 ? (x1 - x0) / (s.Drives.Count - 1) : 1;
        b.AppendLine("analysis HB1 type=hb Tone=RFfreq MaxHarm=6 FFTOverSample=8 Tol=1e-7 DriveStepping=IfNecessary");
        b.AppendLine($"analysis SWD type=parametric_sweep Var=vn Start={N(x0)} Stop={N(x1)} Step={N(step)} Inner=HB1");
        var fs = s.Frequencies;
        double fstep = fs.Count > 1 ? (fs[^1] - fs[0]) / (fs.Count - 1) : 1;
        b.AppendLine($"analysis SWF type=parametric_sweep Var=RFfreq Start={N(fs[0])} Stop={N(fs[^1])} Step={N(fstep)} Inner=SWD");
        b.AppendLine("measure Pout_W = real(0.5*HB1.V(\"out\",1)*conj(HB1.I(\"IOUT\",1)))");
        b.AppendLine("measure Pdc_W = Vdd*real(HB1.I(\"IDD\",0))");
        b.AppendLine("measure Eff = Pout_W/Pdc_W");
        return new PlacedCell(bn, "bench", b.ToString(), v);
    }

    private static StringBuilder Block(string name, string pins, IReadOnlyDictionary<string, string> v, string? parameters = null)
    {
        var b = new StringBuilder();
        b.AppendLine($"define {name} ({pins})");
        if (parameters is not null) b.AppendLine("  " + parameters);
        foreach (var (k, val) in v) b.AppendLine($"  {k}={val}");
        return b;
    }

    private static StringBuilder Prefix(StringBuilder head, StringBuilder body) => head.Append(body);

    private static PlacedCell End(StringBuilder b, string name, string role, IReadOnlyDictionary<string, string> v)
    {
        b.AppendLine($"end {name}");
        return new PlacedCell(name, role, b.ToString(), v);
    }

    /// <summary>A chain of elements from <paramref name="a"/> to <paramref name="z"/>, each value a named variable. An
    /// empty chain is a short (a 1 µΩ resistor, so the two pins stay two nets).</summary>
    private static void Chain(StringBuilder b, IReadOnlyList<Element> chain, string a, string z, double centre,
        Dictionary<string, string> v, string pre)
    {
        if (chain.Count == 0) { b.AppendLine($"  R:R0 {a} {z} R=1e-6"); return; }
        string at = a;
        for (int i = 0; i < chain.Count; i++)
        {
            var e = chain[i];
            string to = i == chain.Count - 1 ? z : $"{pre}n{i + 1}";
            int j = i + 1;
            switch (e.Kind)
            {
                case ElementKind.Line:
                    v[$"Z{j}"] = N(e.Z0); v[$"E{j}"] = N(e.Degrees); v[$"F{j}"] = N(e.AtFrequency > 0 ? e.AtFrequency : centre);
                    // a line's Q is its loss: θ/(2Q) nepers at its frequency
                    string loss = e.Q > 0 ? $" A={N(8.685889638065035 * e.Degrees * Math.PI / 180 / (2 * e.Q))}" : "";
                    b.AppendLine($"  TLIN:T{j} {at} {to} Z=Z{j} E=E{j} deg F=F{j}{loss}");
                    break;
                case ElementKind.Series:
                    Branch(b, e, j, at, to, v, centre);
                    break;
                case ElementKind.Shunt:
                    Branch(b, e, j, at, "0", v, centre);
                    to = at;
                    if (i == chain.Count - 1) b.AppendLine($"  R:R{j}J {at} {z} R=1e-6");
                    break;
                case ElementKind.Transformer:
                    v[$"N{j}"] = N(e.Ratio);
                    b.AppendLine($"  Transformer:X{j} {at} 0 {to} 0 N=N{j}");
                    break;
                default:
                    throw new ArgumentException($"Place cannot draw '{e.Label}' as parts.");
            }
            at = to;
        }
    }

    /// <summary>A series R, L, C branch between two nets; a missing part is left out, and a branch of none is a short.</summary>
    private static void Branch(StringBuilder b, Element e, int j, string a, string z, Dictionary<string, string> v, double centre)
    {
        var parts = new List<(string Kind, string Name, string Val)>();
        if (e.R > 0) { v[$"R{j}"] = N(e.R); parts.Add(("R", $"R{j}", $"R=R{j}")); }
        if (e.L > 0) { v[$"L{j}"] = N(e.L); parts.Add(("L", $"L{j}", $"L=L{j}")); }
        if (e.C > 0) { v[$"C{j}"] = N(e.C); parts.Add(("C", $"C{j}", $"C=C{j}")); }
        // a shunt inductor to ground would short the supply: it goes to ground through a block (a millionth of its
        // reactance at the centre: a drain tank's reactance is milliohms, so a thousandth already detunes it), as on a board
        else if (z == "0" && e.L > 0) { v[$"Cb{j}"] = N(1e6 / (Math.Pow(2 * Math.PI * centre, 2) * e.L)); parts.Add(("C", $"CB{j}", $"C=Cb{j}")); }
        if (parts.Count == 0) { b.AppendLine($"  R:R{j} {a} {z} R=1e-6"); return; }
        string at = a;
        for (int i = 0; i < parts.Count; i++)
        {
            string to = i == parts.Count - 1 ? z : $"b{j}_{i}";
            b.AppendLine($"  {parts[i].Kind}:{parts[i].Name} {at} {to} {parts[i].Val}");
            at = to;
        }
    }

    /// <summary>The device side of a phase-4 path as parts (<see cref="OutputPath.DeviceSide"/>): Cds, the shunt wires to
    /// Cshunt with the decoupling behind it, the series wires, Cmatch, the lead with its capacitance, a shunt capacitance
    /// at the lead and the bias lines. An inductor's loss is its resistance at the centre (Q). Returns the net it ends on.</summary>
    private static string DeviceSide(StringBuilder b, OutputPath o, double centre, Dictionary<string, string> v)
    {
        double w0 = 2 * Math.PI * centre;
        string Rq(string l) => o.QL > 0 ? $"2*pi*{N(centre)}*({l})/{N(o.QL)}" : "1e-6";
        v["Cds"] = N(o.Cds);
        b.AppendLine("  C:CDS D 0 C=Cds");
        if (o.HasShunt)
        {
            v["Lsh"] = N(o.ShuntL); v["Csh"] = N(o.Cshunt);
            b.AppendLine($"  L:LSH D s1 L=Lsh");
            b.AppendLine($"  R:RSH s1 s2 R={Rq("Lsh")}");
            b.AppendLine("  C:CSH s2 0 C=Csh");
            if (o.Decoupling.On)
            {
                v["Rdec"] = N(o.Decoupling.TotalR); v["Ldec"] = N(o.Decoupling.TotalL); v["Cdec"] = N(o.Decoupling.C);
                b.AppendLine("  R:RDEC s2 s3 R=max(Rdec,1e-6)");
                b.AppendLine("  L:LDEC s3 s4 L=Ldec");
                b.AppendLine("  C:CDEC s4 0 C=Cdec");
            }
        }
        string at = "D";
        void Series(string name, string l, string to)
        {
            b.AppendLine($"  L:{name} {at} {to}a L={l}");
            b.AppendLine($"  R:{name}R {to}a {to} R={Rq(l)}");
            at = to;
        }
        if (o.HasCmatch)
        {
            v["Lser"] = N(o.SeriesL); v["Cmatch"] = N(o.Cmatch); v["Lcm"] = N(o.CmatchL);
            Series("LSER", "Lser", "m1");
            b.AppendLine("  C:CMATCH m1 0 C=Cmatch");
            Series("LCM", "Lcm", "m2");
            v["Llead"] = N(o.LeadL);
        }
        else
        {
            v["Lser"] = N(o.SeriesL);
            v["Llead"] = N(o.LeadL);
            if (o.LeadC <= 0) { Series("LSER", "Lser+Llead", "m2"); goto lead; }
            Series("LSER", "Lser", "m1");
        }
        if (o.LeadC > 0)
        {
            v["Clead"] = N(o.LeadC);
            b.AppendLine($"  C:CL1 {at} 0 C=Clead/2");
            Series("LLEAD", "Llead", "m3");
            b.AppendLine($"  C:CL2 {at} 0 C=Clead/2");
        }
        else Series("LLEAD", "Llead", "m3");
        lead:
        if (o.LeadShuntC > 0) { v["Cpad"] = N(o.LeadShuntC); b.AppendLine($"  C:CPAD {at} 0 C=Cpad"); }
        if (o.Bias.On && o.Bias.Lines > 0)
        {
            var f = o.Bias;
            v["Zb"] = N(f.Z0 / f.Lines); v["Eb"] = N(f.Degrees); v["Crf"] = N(f.RfC * f.Lines); v["Lrf"] = N(f.RfLAt(centre) / f.Lines);
            b.AppendLine($"  TLIN:TB {at} bb Z=Zb E=Eb deg F={N(centre)}");
            b.AppendLine($"  R:RRF bb bb1 R={N(Math.Max(f.RfR / f.Lines, 1e-6))}");
            b.AppendLine("  L:LRF bb1 bb2 L=Lrf");
            b.AppendLine("  C:CRF bb2 0 C=Crf");
        }
        _ = w0;
        return at;
    }
}
