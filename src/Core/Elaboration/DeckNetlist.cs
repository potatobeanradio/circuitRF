using System.Numerics;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Core.Elaboration;

/// <summary>
/// The netlist an external simulator's deck is written from: a copy in which the parts that simulator has no element for are the elements it
/// has, the same circuit. A run's own netlist is left as it was. One restatement for every dialect, so the writers cannot differ on it.
/// <list type="bullet">
/// <item>A series or parallel RLC (<c>SRLC</c>, <c>SRL</c>, … <c>PLC</c>) is its R, L and C.</item>
/// <item>A <c>Z_Port</c> whose impedance is a resistance plus an inductance, <c>A + jωB</c>, is that in controlled sources. Any other needs a fit.</item>
/// <item>A current an equation-defined device reads, of a part that is no voltage source, flows through a 0 V source and the device reads that: a
/// simulator's equation names the current of a voltage source and of nothing else.</item>
/// </list>
/// </summary>
public static class DeckNetlist
{
    /// <param name="isSource">Whether the deck writes a component as a voltage source of its own name.</param>
    /// <param name="hz">The frequencies the deck's analyses use, 0 first.</param>
    /// <param name="noise">An analysis counts thermal noise.</param>
    /// <returns><paramref name="nl"/> itself when it has none of these.</returns>
    internal static ElaboratedNetlist For(ElaboratedNetlist nl, Func<ElaboratedComponent, bool> isSource, IReadOnlyList<double> hz, bool noise)
    {
        ElaboratedNetlist? copy = null;
        var inductor = new Dictionary<string, string>(StringComparer.Ordinal);     // the part's path, and its inductor's

        for (int i = 0, count = nl.Components.Count; i < count; i++)
            if (nl.Components[i] is { Multiplicity: 1 } ec && Rlc(copy ?? nl, ec) is { } parts)
            {
                // the nets Rlc named are the copy's
                if (copy is null) { copy = nl.Copy(); parts = Rlc(copy, ec)!; }
                Put(copy, i, parts);
                if (ec.Model is IInductiveBranch) inductor[ec.InstancePath] = ec.InstancePath + ".L";
            }

        ReadThroughSources(nl, ref copy, isSource, inductor);

        for (int i = 0, count = (copy ?? nl).Components.Count; i < count; i++)
            if ((copy ?? nl).Components[i] is { Multiplicity: 1, Model: ZPortModel z } ec && Affine(z, hz) is { } ab
                && NoiseFactor(ec, z, ab.A, ab.B, hz, noise) is { } factor)
            {
                copy ??= nl.Copy();
                Put(copy, i, ZPort(copy, ec, ab.A, ab.B, factor));
            }

        return copy ?? nl;
    }

    /// <summary>
    /// Restates, in <paramref name="nl"/> itself, each series RLC with a capacitance that a <c>Mutual</c> couples. The transient steps such a part as a
    /// rational fit, which has no inductor's branch: the coupling was stamped on whatever row the part's had been, and the run answered without it.
    /// </summary>
    public static void SplitCoupled(ElaboratedNetlist nl)
    {
        for (int k = 0, count = nl.Components.Count; k < count; k++)
        {
            var mutual = nl.Components[k];
            if (mutual.Model is not MutualInductanceModel) continue;
            var parameters = mutual.Parameters.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            var names = new string[2];
            bool split = false;
            for (int e = 0; e < 2; e++)
            {
                string key = $"Inductor{e + 1}";
                names[e] = parameters.TryGetValue(key, out var v) && v.Kind == ValueKind.String ? v.AsString().Trim('"') : "";
                var part = HeldVoltages.ControlTarget(nl, mutual.InstancePath, names[e]);
                string own = names[e] + ".L";     // as the Mutual names it, from its own cell
                if (part is { Multiplicity: 1, Model: SeriesRlcModel or SeriesLcModel } && Rlc(nl, part) is { } parts && parts.Find(p => p.Model is InductorModel) is { } l)
                {
                    // the inductor in the part's own place, since a Mutual reads the branches of what was stamped before it
                    int at = nl.Components.IndexOf(part);
                    nl.Replace(at, l);
                    foreach (var p in parts) if (!ReferenceEquals(p, l)) nl.AddComponent(p);
                }
                else if (part is not null || HeldVoltages.ControlTarget(nl, mutual.InstancePath, own) is null) continue;
                names[e] = own;     // split here, or for an earlier Mutual
                parameters[key] = new Value(own);
                split = true;
            }
            if (!split) continue;
            var model = new MutualInductanceModel(names[0], names[1]);
            var now = new ElaboratedComponent(mutual.ComponentType, mutual.InstancePath, mutual.Nodes, parameters, model);
            nl.Replace(k, now);
            model.Resolve(nl, now);
        }
    }

    private static void Put(ElaboratedNetlist nl, int index, List<ElaboratedComponent> parts)
    {
        nl.Replace(index, parts[0]);
        foreach (var p in parts.Skip(1)) nl.AddComponent(p);
    }

    // ── series and parallel RLC ──────────────────────────────────────────

    /// <summary>The elements of a series or parallel RLC, or null for another part. No capacitance is an open in series, as the part itself has it.</summary>
    private static List<ElaboratedComponent>? Rlc(ElaboratedNetlist nl, ElaboratedComponent ec)
    {
        if (ec.Model is not (SeriesRlcBranchModel or ParallelRlcBranchModel)) return null;
        bool series = ec.Model is SeriesRlcBranchModel;
        double? Of(string key) => ec.Parameters.TryGetValue(key, out var v) ? v.AsReal() : null;
        // which of the three it has is its kind's, not the line's
        string kind = ec.Model switch
        {
            SeriesRlModel or ParallelRlModel => "RL", SeriesRcModel or ParallelRcModel => "RC", SeriesLcModel or ParallelLcModel => "LC", _ => "RLC",
        };
        double? r = kind.Contains('R') ? Of("R") : null, l = kind.Contains('L') ? Of("L") : null, c = kind.Contains('C') ? Of("C") : null;
        if (series && r == 0) r = null;

        var made = new List<(string Key, double Value)>();
        if (r is { } rv) made.Add(("R", rv));
        if (l is { } lv) made.Add(("L", lv));
        if (c is { } cv) made.Add(("C", cv));
        var parts = new List<ElaboratedComponent>();
        int from = ec.Nodes[0];
        for (int k = 0; k < made.Count; k++)
        {
            var (key, value) = made[k];
            string path = $"{ec.InstancePath}.{key}";
            int to = !series || k == made.Count - 1 ? ec.Nodes[1] : nl.Nodes.GetOrAssign("__" + path);
            // an inductance of 0 is a short, which a 0 V source is in every dialect
            var part = key switch
            {
                "L" when value == 0 => HeldVoltages.Part("Vdc", path, [from, to], "Vdc", 0, new VdcModel()),
                "L" => HeldVoltages.Part("L", path, [from, to], "L", value, new InductorModel()),
                "C" => HeldVoltages.Part("C", path, [from, to], "C", value, new CapacitorModel()),
                _ => Resistor(path, from, to, value, ec.NoiseOff),
            };
            parts.Add(part);
            if (series) from = to;
        }
        return parts;
    }

    private static ElaboratedComponent Resistor(string path, int a, int b, double ohms, bool noiseOff)
        => new("R", path, [a, b], new Dictionary<string, Value>(StringComparer.Ordinal) { ["R"] = new Value(ohms) }, new ResistorModel()) { NoiseOff = noiseOff };

    // ── currents a device or a Mutual names ──────────────────────────────

    /// <summary>A parallel RLC's current is that of its inductor alone, as DC reads it.</summary>
    private static void ReadThroughSources(ElaboratedNetlist nl, ref ElaboratedNetlist? copy, Func<ElaboratedComponent, bool> isSource,
                                           Dictionary<string, string> inductor)
    {
        for (int i = 0, count = nl.Components.Count; i < count; i++)
        {
            var ec = nl.Components[i];
            var renamed = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            if (ec.Model is MutualInductanceModel)
            {
                foreach (string key in new[] { "Inductor1", "Inductor2" })
                    if (ec.Parameters.TryGetValue(key, out var v) && v.Kind == ValueKind.String
                        && HeldVoltages.ControlTarget(nl, ec.InstancePath, v.AsString().Trim('"'))?.InstancePath is { } part && inductor.TryGetValue(part, out string? path))
                        renamed[key] = path;
            }
            else if (ec.Model is SddModel sdd)
                foreach (var (n, refInst, port) in sdd.ControlRefs)
                {
                    if (HeldVoltages.ControlTarget(nl, ec.InstancePath, refInst) is not { } target) continue;
                    bool moved = inductor.TryGetValue(target.InstancePath, out string? own);
                    // as it is by now: a part may have been given a source, or be its own elements
                    if (HeldVoltages.Named(copy ?? nl, own ?? target.InstancePath) is not { } now) continue;
                    if (isSource(now)) { if (moved) renamed[$"C[{n}]"] = own; continue; }
                    int? net = HeldVoltages.FittedNet(now, port) ?? (port <= 1 && now.Model is VcvsModel or ToneSourceModel or InductorModel ? 0 : null);
                    if (net is not { } t) continue;
                    copy ??= nl.Copy();
                    renamed[$"C[{n}]"] = HeldVoltages.InSeries(copy, now, t, Math.Max(port, 1));
                    renamed[$"Cport[{n}]"] = null;
                }
            if (renamed.Count == 0) continue;
            var parameters = ec.Parameters.Where(kv => !renamed.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            foreach (var (key, path) in renamed) if (path is not null) parameters[key] = new Value(path);
            copy!.Replace(i, HeldVoltages.With(copy.Components[i], copy.Components[i].Nodes, parameters));
        }
    }

    // ── Z_Port ───────────────────────────────────────────────────────────

    /// <summary>A and B of <c>Z = A + jωB</c> when that is the impedance at every frequency used, else null.</summary>
    private static (double[,] A, double[,] B)? Affine(ZPortModel z, IReadOnlyList<double> hz)
    {
        const double Tol = 1e-9;
        int n = z.PortCount;
        try
        {
            var z0 = z.ImpedanceAt(0);
            double top = hz[^1];
            var zt = top > 0 ? z.ImpedanceAt(top) : z0;
            var a = new double[n, n];
            var b = new double[n, n];
            double scale = 0;
            for (int p = 0; p < n; p++)
                for (int q = 0; q < n; q++)
                {
                    if (!Complex.IsFinite(z0[p, q]) || !Complex.IsFinite(zt[p, q])) return null;
                    a[p, q] = z0[p, q].Real;
                    b[p, q] = top > 0 ? zt[p, q].Imaginary / (2 * Math.PI * top) : 0;
                    scale = Math.Max(scale, Math.Max(z0[p, q].Magnitude, zt[p, q].Magnitude));
                }
            foreach (double f in hz)
            {
                var zf = z.ImpedanceAt(f);
                for (int p = 0; p < n; p++)
                    for (int q = 0; q < n; q++)
                        if (!((zf[p, q] - new Complex(a[p, q], 2 * Math.PI * f * b[p, q])).Magnitude <= Tol * scale)) return null;
            }
            return (a, b);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }     // no value at 0 Hz, say: a fit's to state, or refuse
    }

    /// <summary>
    /// F with <c>F·Fᵀ = (A + Aᵀ)/2</c>: the thermal noise of a passive block is an open-circuit voltage at each port of covariance <c>4kT·Re Z</c>, which F
    /// makes of one 1 Ω resistor's noise per port. Empty when it makes none, as in the S-parameter noise analysis: no noise counted, <c>Noise=no</c>,
    /// or a block that is not passive. Null when <c>A + jωB</c> alone does not state it (B not symmetric).
    /// </summary>
    private static double[,]? NoiseFactor(ElaboratedComponent ec, ZPortModel z, double[,] a, double[,] b, IReadOnlyList<double> hz, bool noise)
    {
        int n = z.PortCount;
        var f = new double[n, n];
        if (!noise || ec.NoiseOff || !z.IsPassiveOver(hz)) return f;
        double scale = 0;
        for (int p = 0; p < n; p++)
            for (int q = 0; q < n; q++) scale = Math.Max(scale, Math.Abs(a[p, q]));
        for (int p = 0; p < n; p++)
            for (int q = 0; q < p; q++)
                if (Math.Abs(b[p, q] - b[q, p]) > 1e-9 * Math.Max(Math.Abs(b[p, q]), Math.Abs(b[q, p]))) return null;
        for (int q = 0; q < n; q++)     // Cholesky, a zero pivot being a direction that makes no noise
        {
            double d = a[q, q];
            for (int k = 0; k < q; k++) d -= f[q, k] * f[q, k];
            if (d <= 1e-12 * scale) continue;
            f[q, q] = Math.Sqrt(d);
            for (int p = q + 1; p < n; p++)
            {
                double s = (a[p, q] + a[q, p]) / 2;
                for (int k = 0; k < q; k++) s -= f[p, k] * f[q, k];
                f[p, q] = s / f[q, q];
            }
        }
        return f;
    }

    /// <summary>Per port, a 0 V source that senses its current and, in series from there to the port's − net, a source for each term: <c>A[p,q]·I_q</c>,
    /// <c>B[p,q]·dI_q/dt</c> (I_q through 1 H, on a net of its own) and the noise.</summary>
    private static List<ElaboratedComponent> ZPort(ElaboratedNetlist nl, ElaboratedComponent ec, double[,] a, double[,] b, double[,] noise)
    {
        int n = ec.Model.PortCount;
        string path = ec.InstancePath;
        int Net(string name) => nl.Nodes.GetOrAssign($"__{path}.{name}");
        string Sense(int q) => $"{path}.P[{q + 1}]";
        var parts = new List<ElaboratedComponent>();
        for (int q = 0; q < n; q++)
        {
            if (Enumerable.Range(0, n).Any(p => b[p, q] != 0))
            {
                parts.Add(HeldVoltages.Part("CCCS", $"{path}.F[{q + 1}]", [0, Net($"d{q + 1}")], "F", 1, CccsModel.Of(Sense(q))));
                parts.Add(HeldVoltages.Part("L", $"{path}.L[{q + 1}]", [Net($"d{q + 1}"), 0], "L", 1, new InductorModel()));
            }
            if (Enumerable.Range(0, n).Any(p => noise[p, q] != 0)) parts.Add(Resistor($"{path}.N[{q + 1}]", Net($"n{q + 1}"), 0, 1, noiseOff: false));
        }
        for (int p = 0; p < n; p++)
        {
            var terms = new List<(string Name, Func<string, int[], ElaboratedComponent> Make)>();
            for (int q = 0; q < n; q++)
            {
                int src = q, port = p;
                if (a[p, q] != 0)
                    terms.Add(($"A[{p + 1},{q + 1}]", (at, nets) => HeldVoltages.Part("CCVS", at, nets, "H", a[port, src], CcvsModel.Of(Sense(src)))));
                if (b[p, q] != 0)
                    terms.Add(($"B[{p + 1},{q + 1}]", (at, nets) => HeldVoltages.Part("VCVS", at, [.. nets, Net($"d{src + 1}"), 0], "E", b[port, src], new VcvsModel())));
                if (noise[p, q] != 0)
                    terms.Add(($"E[{p + 1},{q + 1}]", (at, nets) => HeldVoltages.Part("VCVS", at, [.. nets, Net($"n{src + 1}"), 0], "E", noise[port, src], new VcvsModel())));
            }
            int minus = ec.Nodes[2 * p + 1];
            int from = terms.Count == 0 ? minus : Net($"p{p + 1}");
            parts.Add(HeldVoltages.Part("Vdc", Sense(p), [ec.Nodes[2 * p], from], "Vdc", 0, new VdcModel()));
            for (int k = 0; k < terms.Count; k++)
            {
                int to = k == terms.Count - 1 ? minus : Net($"p{p + 1}_{k + 1}");
                parts.Add(terms[k].Make($"{path}.{terms[k].Name}", [from, to]));
                from = to;
            }
        }
        return parts;
    }

    /// <summary>0, a grid up to <paramref name="topHz"/> and the frequencies stated, in order.</summary>
    internal static double[] Frequencies(double topHz, IEnumerable<double> stated)
        => [.. new[] { 0.0 }.Concat(topHz > 0 ? Enumerable.Range(1, 64).SelectMany(k => new[] { topHz * k / 64, topHz * Math.Pow(10, -k / 8.0) }) : [])
                            .Concat(stated).Where(f => f >= 0 && double.IsFinite(f)).Distinct().Order()];
}
