// ================================================================
//  VacaskRunner.Periodic.cs  —  harmonic balance, shooting and the oscillator, solved by VACASK
//  (docs/design/vacask-and-snp2le.md V-3, §2.7; brief VCK-5)
//
//  The bench is written by VacaskDeckWriter as an hb (Method=hb) or a pss (Method=shooting, and the oscillator), and the rawfile is
//  read back into the cubes the native harmonic balance writes: V[node, harmonic] (or [node, mixIndex] for several tones),
//  I[branch, harmonic] of every IProbe, the probes' power, Converged, Residual and ToneFreqs, so measurements, markers and the HB
//  preset read it unchanged. A shooting run adds the period itself in the Period group. The device-port currents and INl of a native
//  run are circuitRF's own internals and are not written.
// ================================================================

using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist.Vacask;
using CircuitRF.Engine.HarmonicBalance;
using RfCore;
using RfCore.Data;
using RfCore.Spice;

namespace CircuitRF.Engine.Vacask;

public static partial class VacaskRunner
{
    /// <summary>The cube a VACASK run's DataSet carries the period in, as <c>Period.V</c> [time, node] and <c>Period.I</c> [time, branch].</summary>
    public const string PeriodGroup = "Period";

    /// <summary>The harmonic balance (Method=hb) or shooting (Method=shooting) of <paramref name="a"/> on <paramref name="nl"/>, on VACASK.</summary>
    public static DataSet RunHb(HarmonicBalanceAnalysis a, ElaboratedNetlist nl, AnalysisSettings? settings, RunControl? control = null)
    {
        string who = $"HB '{a.Name}'";
        var setup = Resolve(() => VacaskPeriodic.Resolve(a, nl));
        Dictionary<string, double>? start = null;
        Run Solve(bool again) => Execute(a, who, nl, settings?.OutputDirectory, control, settings?.BenchName ?? "", settings?.ProgramVersion ?? "",
                                         msg => new VacaskRefusedException(msg), restartFrom: setup.Shooting || again ? null : () => start = StartDc(nl, settings),
                                         startDc: again ? start : null);
        DataSet Pack(Run r) => PackPeriodic(nl, r, r.Plot(setup.Shooting ? "periodic steady state" : "harmonic balance", who,
                                            msg => new VacaskRefusedException(msg)), setup, who, oscillator: false, out _);
        var run = Solve(again: false);
        DataSet ds;
        try { ds = Pack(run); }
        // a solution that ran away is a failure from 0 V that VACASK did not notice, so it gets the same second run
        catch (VacaskRunawayException) when (!setup.Shooting && start is null && (start = StartDc(nl, settings)) is not null)
        {
            nl.AddNoteOnce($"vacask-restart:{a.Name}", RestartNote(who, run.Tag));
            run = Solve(again: true);
            ds = Pack(run);
        }
        if (setup.SsHz.Length > 0) AddPortS(a, nl, run, ds, setup, who);
        AddProvenance(ds, run);
        nl.AddNoteOnce($"vacask-method:{a.Name}", setup.Shooting
            ? $"{who}: solved by VACASK's shooting (pss) over one period of {(1e9 / setup.FundamentalHz):G6} ns, {setup.Harmonics} harmonics, stabilised for {setup.TStabS * 1e9:G6} ns."
            : $"{who}: solved by VACASK's harmonic balance (hb), {(setup.ToneHz.Length == 1 ? $"{setup.MaxHarm} harmonics" : $"diamond order {setup.MaxMix}")}.");
        return ds;
    }

    /// <summary>Every net's DC voltage, which a harmonic balance VACASK could not converge from 0 V starts from; null when DC does not converge.</summary>
    private static Dictionary<string, double>? StartDc(ElaboratedNetlist nl, AnalysisSettings? settings)
    {
        try
        {
            if (NonlinearDcEngine.Run(nl, settings) is not { Converged: true } dc) return null;
            return Enumerable.Range(1, Math.Min(nl.Nodes.Count - 1, dc.NodeVoltages.Length)).ToDictionary(nl.Nodes.NameOf, i => dc.NodeVoltages[i - 1]);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException)) { return null; }   // VACASK's own words are the refusal
    }

    /// <summary>The operating point of each oscillator analysis's kick net, by analysis name: the kick is added to it. The DC engine finds it; an analysis
    /// whose net or operating point it cannot find is left out, and its kick starts from 0 V.</summary>
    public static IReadOnlyDictionary<string, double> KickDc(ElaboratedNetlist nl, IEnumerable<Analysis> analyses, AnalysisSettings? settings = null)
    {
        var at = new Dictionary<string, double>();
        double[]? volts = null;
        foreach (var a in analyses.OfType<OscillatorAnalysis>())
            try
            {
                if (VacaskPeriodic.Resolve(a, nl).KickNet is not { } net || !nl.Nodes.TryGetIndex(net, out int node) || node <= 0) continue;
                volts ??= NonlinearDcEngine.Run(nl, settings) is { Converged: true } dc ? [.. dc.NodeVoltages] : [];
                if (node - 1 < volts.Length) at[a.Name] = volts[node - 1];
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }     // the writer refuses the analysis by name if it has to
        return at;
    }

    /// <summary>The oscillator analysis <paramref name="a"/> of <paramref name="nl"/> by VACASK's <c>pss</c> of a free-running circuit:
    /// <c>Fosc</c> from the converged period, <c>Aosc</c> the amplitude at the OscProbe, and the harmonic-balance cubes at that frequency.</summary>
    public static DataSet RunOsc(OscillatorAnalysis a, ElaboratedNetlist nl, AnalysisSettings? settings, RunControl? control = null)
    {
        string who = $"Oscillator '{a.Name}'";
        var setup = Resolve(() => VacaskPeriodic.Resolve(a, nl));
        var run = Execute(a, who, nl, settings?.OutputDirectory, control, settings?.BenchName ?? "", settings?.ProgramVersion ?? "",
                          msg => new VacaskRefusedException(msg), KickDc(nl, [a], settings));
        var plot = run.Plot("periodic steady state", who, msg => new VacaskRefusedException(msg));
        var ds = PackPeriodic(nl, run, plot, setup, who, oscillator: true, out double fosc);
        AddProvenance(ds, run);
        nl.AddNoteOnce($"vacask-method:{a.Name}",
            $"{who}: solved by VACASK's shooting (pss, free-running), kicked at {setup.KickNet} by {setup.KickV:G4} V; period {1e9 / fosc:G8} ns.");
        return ds;
    }

    /// <summary>
    /// S-parameters under drive from the <c>hbac</c> of each port (brief VCK-6): <c>S</c> [ssfreq, i, j] and <c>Z0</c> [port], the cubes the native
    /// <c>SParams=yes</c> run writes, at the zero sideband. Port j is excited by an incident power wave of 1 (its source's EMF is 2·√Z0), so with the
    /// other ports terminated in their own Z0 the outgoing wave of port k is <c>V_k/√Z0_k − δ_kj</c>.
    /// </summary>
    private static void AddPortS(HarmonicBalanceAnalysis a, ElaboratedNetlist nl, Run run, DataSet ds, VacaskPeriodic s, string who)
    {
        var ports = nl.Components.Where(c => !c.InstancePath.Contains('.') && c.Model is PortModel or TermModel or P1ToneModel)
            .Select((c, k) => (C: c, Num: c.Parameters.TryGetValue("Num", out var nv) ? (int)nv.AsReal() : k + 1))
            .OrderBy(x => x.Num).ToArray();
        int n = ports.Length;
        if (n == 0) throw new VacaskRefusedException(PeriodicDiagnostics.NoPorts(who).Render());
        var z0 = ports.Select(p => p.C.Model is P1ToneModel p1 ? p1.GetDeclaredZ(1)
            : p.C.Parameters.TryGetValue("Z", out var zv) ? (zv.Kind == Core.Expressions.ValueKind.Complex ? zv.AsComplex() : new Complex(zv.AsReal(), 0)) : new Complex(50, 0)).ToArray();
        int nf = s.SsHz.Length;
        var vals = new Complex[nf * n * n];
        for (int j = 0; j < n; j++)
        {
            string raw = VacaskDeckWriter.SsId(a.Name, j + 1) + ".raw";
            var plot = run.Plot("small-signal harmonic balance", who, msg => new VacaskRefusedException(msg), raw);
            var freq = plot.RealOf("frequency") ?? throw new VacaskRefusedException($"{who}: {run.Tag}'s {raw} has no frequency vector: {run.Last()}");
            if (freq.Length != nf || plot.Complex is null)
                throw new VacaskRefusedException($"{who}: {run.Tag}'s {raw} holds {freq.Length} small-signal frequencies, not the {nf} asked for: {run.Last()}");
            Complex[] Node(int idx)
            {
                if (idx <= 0) return new Complex[nf];
                string net = run.Deck.Names.Net(nl.Nodes.NameOf(idx));
                // the zero sideband: the variable named <net>;<weights> whose weights are all zero
                var v = plot.Variables.FirstOrDefault(x => x.Name.StartsWith(net + ";", StringComparison.Ordinal)
                    && x.Name[(net.Length + 1)..].Split(',').All(w => w.Trim() == "0"))
                    ?? throw new VacaskRefusedException($"{who}: {run.Tag}'s {raw} has no vector for net {net} at the zero sideband: {run.Last()}");
                return plot.Complex![v.Index];
            }
            for (int k = 0; k < n; k++)
            {
                var vp = Node(ports[k].C.Nodes[0]); var vm = Node(ports[k].C.Nodes.Length > 1 ? ports[k].C.Nodes[1] : 0);
                double sq = Math.Sqrt(z0[k].Real);
                for (int f = 0; f < nf; f++) vals[(f * n + k) * n + j] = (vp[f] - vm[f]) / sq - (k == j ? 1 : 0);
            }
        }
        int[] nums = [.. ports.Select(p => p.Num)];
        if (nums.Distinct().Count() != n) nums = [.. Enumerable.Range(1, n)];
        var portAxis = nums.Select(x => (double)x).ToArray();
        ds.Add("S", new DataCube([new Axis("ssfreq", (double[])s.SsHz.Clone(), "Hz"), new Axis("i", portAxis, "port"), new Axis("j", (double[])portAxis.Clone(), "port")], vals));
        ds.Add("Z0", DataSetBuilder.WithPortNumbers(DataSetBuilder.BuildZ0Cube(z0), nums));
    }

    private static VacaskPeriodic Resolve(Func<VacaskPeriodic> resolve)
    {
        try { return resolve(); }
        catch (InvalidOperationException ex) when (ex is not VacaskRefusedException) { throw new VacaskRefusedException(ex.Message); }
    }

    private const double RunawayVolts = 1e12;

    private static DataSet PackPeriodic(ElaboratedNetlist nl, Run run, RawPlot plot, VacaskPeriodic s, string who, bool oscillator, out double foscHz)
    {
        string tag = run.Tag;
        foscHz = s.FundamentalHz;
        VacaskRefusedException Missing(string what) => new(AcDiagnostics.ExternalMissing(who, tag, what, run.Last()).Render());

        // The nets and probes read: every user net (the native cube's node axis), every IProbe
        var nodeNames = new List<string>();
        for (int i = 1; i < nl.Nodes.Count; i++)
        {
            string name = nl.Nodes.NameOf(i);
            if (!name.StartsWith("__", StringComparison.Ordinal)) nodeNames.Add(name);
        }
        var probes = nl.Components.Where(c => c.Model is IProbeModel && c.Nodes.Length >= 2).ToArray();
        string[] probeNames = [.. probes.Select(c => c.InstancePath)];
        var oscProbe = oscillator ? nl.Components.First(c => c.InstancePath == s.Probe) : null;
        string Flow(ElaboratedComponent c) => run.Deck.Names.Instance(c.InstancePath, 'V') + ":flow(br)";

        double fund = s.FundamentalHz;
        int K;                         // the harmonics of the single-tone cube
        Complex[][] node, branch;      // [node][harmonic], [probe][harmonic]
        Complex[] probeSeries = [];    // the OscProbe's fundamental quantity, for the oscillator's amplitude and phase reference
        double[]? time = null;
        double[][]? nodeWave = null, branchWave = null;

        if (s.Shooting)
        {
            time = plot.RealOf("time") ?? throw Missing("a time vector");
            if (time.Length < 3) throw Missing("a period of points");
            double period = time[^1] - time[0];
            fund = oscillator ? 1 / period : s.FundamentalHz;
            if (!oscillator && Math.Abs(period * s.FundamentalHz - 1) > 1e-6)
                throw new VacaskRefusedException(PeriodicDiagnostics.WrongPeriod(who, tag, (period * 1e9).ToString("G8"), (1e9 / s.FundamentalHz).ToString("G8"), run.Last()).Render());
            K = s.Harmonics;
            double[] Wave(string v, string what) => plot.RealOf(v) ?? throw Missing($"the vector {v} ({what})");
            nodeWave = [.. nodeNames.Select(n => Wave(run.Deck.Names.Net(n), $"net {n}"))];
            branchWave = [.. probes.Select(c => Wave(Flow(c), $"IProbe {c.InstancePath}"))];
            var all = nodeWave.Concat(branchWave).ToList();
            double[]? oscWave = null;
            if (oscillator)
            {
                if (s.Shunt)
                {
                    int ia = oscProbe!.Nodes[0] > 0 ? nodeNames.IndexOf(nl.Nodes.NameOf(oscProbe.Nodes[0])) : -1;
                    int ib = oscProbe.Nodes[1] > 0 ? nodeNames.IndexOf(nl.Nodes.NameOf(oscProbe.Nodes[1])) : -1;
                    oscWave = new double[time.Length];
                    for (int j = 0; j < time.Length; j++) oscWave[j] = (ia >= 0 ? nodeWave[ia][j] : 0) - (ib >= 0 ? nodeWave[ib][j] : 0);
                }
                else oscWave = Wave(Flow(oscProbe!), "the OscProbe's loop current");
                all.Add(oscWave);
            }
            var spec = Harmonics(time, all, K);
            node = spec.Take(nodeWave.Length).ToArray();
            branch = spec.Skip(nodeWave.Length).Take(branchWave.Length).ToArray();
            if (oscillator) probeSeries = spec[^1];
        }
        else
        {
            var freq = plot.RealOf("frequency") ?? throw Missing("a frequency vector");
            if (plot.Complex is null) throw Missing("complex phasors");
            Complex[] Vec(string v, string what) => plot.Find(v) is { } rv ? plot.Complex![rv.Index] : throw Missing($"the vector {v} ({what})");
            var nodeVec = nodeNames.Select(n => Vec(run.Deck.Names.Net(n), $"net {n}")).ToArray();
            var branchVec = probes.Select(c => Vec(Flow(c), $"IProbe {c.InstancePath}")).ToArray();
            // VACASK's test is on the change relative to the solution, so a Newton that ran away passes it (measured on 0.3.4: 1e197 V, exit 0)
            for (int i = 0; i < nodeVec.Length; i++)
                if (nodeVec[i].Select(z => z.Magnitude).FirstOrDefault(v => !(v < RunawayVolts)) is var bad && bad != 0)
                    throw new VacaskRunawayException(PeriodicDiagnostics.Runaway(who, nodeNames[i], bad.ToString("G3"), tag).Render());
            if (s.ToneHz.Length > 1)
                return PackLattice(nl, run, s, who, nodeNames.ToArray(), probes, probeNames, freq, nodeVec, branchVec);
            // a single tone: the harmonics 0..K of the one fundamental, each at its own frequency on VACASK's grid
            K = s.MaxHarm;
            Complex At(Complex[] v, int k)
            {
                double hz = k * s.ToneHz[0];
                int at = Array.FindIndex(freq, f => Math.Abs(f - hz) <= 1e-6 * Math.Max(1, hz));
                return at >= 0 ? v[at] : throw new VacaskRefusedException(PeriodicDiagnostics.OffGrid(who, $"harmonic {k}", (hz / 1e9).ToString("G8"), tag).Render());
            }
            node = [.. nodeVec.Select(v => Enumerable.Range(0, K + 1).Select(k => At(v, k)).ToArray())];
            branch = [.. branchVec.Select(v => Enumerable.Range(0, K + 1).Select(k => At(v, k)).ToArray())];
        }

        // An oscillator's phase has no reference of its own; the native one puts the probe's fundamental at phase 0
        double aosc = 0;
        if (oscillator)
        {
            // The circuit's own DC solution is a periodic solution too, and shooting converges to it when the kick leaves the state
            // symmetric (a common-mode kick on a differential pair) or the circuit does not start: an answer, and not an oscillation.
            double level = node.Length == 0 ? 0 : node.Max(v => v.Length > 1 ? v[1].Magnitude : 0);
            if (!(level > 1e-3 * Math.Abs(s.KickV)))
                throw new VacaskRefusedException(PeriodicDiagnostics.NoOscillation(who, tag, level.ToString("G3"), Math.Abs(s.KickV).ToString("G3")).Render());
            aosc = probeSeries.Length > 1 ? probeSeries[1].Magnitude : 0;
            if (probeSeries.Length > 1 && aosc > 0)
            {
                var rot = Complex.Conjugate(probeSeries[1]) / aosc;
                for (int k = 0; k <= K; k++)
                {
                    var r = Complex.Pow(rot, k);
                    foreach (var v in node) v[k] *= r;
                    foreach (var v in branch) v[k] *= r;
                }
            }
        }
        foscHz = fund;

        var ds = SingleTone(nl, nodeNames, probes, probeNames, node, branch, fund, K);
        if (s.Shooting && s.ToneHz.Length > 1)
        {
            // several tones that are whole multiples of the fundamental: the single-tone result read onto the mixing indices
            // the analysis asked for, as the native run does for such a set
            var lattice = new MixingLattice(s.ToneHz.Length, s.MaxMix);
            ds = HbEngine.OntoMixingIndices(ds, lattice, s.ToneHz, fund, K);
        }
        if (oscillator)
        {
            ds.Add("Fosc", new DataCube(Array.Empty<Axis>(), [fund]) { Unit = "Hz" });
            ds.Add("Aosc", new DataCube(Array.Empty<Axis>(), [aosc]) { Unit = s.Shunt ? "V" : "A" });
        }
        if (s.Shooting && time is not null)
        {
            var timeAxis = new Axis("time", (double[])time.Clone(), "s");
            var nodeAxis = new Axis("node", Idx(nodeNames.Count), "V", [.. nodeNames]);
            var v = new double[time.Length * nodeNames.Count];
            for (int j = 0; j < time.Length; j++) for (int n = 0; n < nodeNames.Count; n++) v[j * nodeNames.Count + n] = nodeWave![n][j];
            ds.AddToGroup(PeriodGroup, "V", new DataCube([timeAxis, nodeAxis], v));
            if (probes.Length > 0)
            {
                var i = new double[time.Length * probes.Length];
                for (int j = 0; j < time.Length; j++) for (int b = 0; b < probes.Length; b++) i[j * probes.Length + b] = branchWave![b][j];
                ds.AddToGroup(PeriodGroup, "I", new DataCube([timeAxis, new Axis("branch", Idx(probes.Length), "A", probeNames)], i));
            }
        }
        return ds;
    }

    private static double[] Idx(int n) { var a = new double[n]; for (int i = 0; i < n; i++) a[i] = i; return a; }

    /// <summary>
    /// The harmonics 0..<paramref name="k"/> of each waveform over the period, as the native HB's full-amplitude phasors
    /// (<c>x = Re Σ X_k e^(jkωt)</c>, DC the mean): <c>X_k = (2/T)∫ x e^(-jkωt) dt</c> by the trapezoid rule over VACASK's own
    /// time points, which are at most T/pss_minpts apart.
    /// </summary>
    internal static Complex[][] Harmonics(double[] t, IReadOnlyList<double[]> waves, int k)
    {
        double t0 = t[0], period = t[^1] - t[0];
        var res = waves.Select(_ => new Complex[k + 1]).ToArray();
        for (int h = 0; h <= k; h++)
        {
            var re = new double[waves.Count]; var im = new double[waves.Count];
            double w = 2 * Math.PI * h / period;
            for (int j = 0; j + 1 < t.Length; j++)
            {
                double dt = t[j + 1] - t[j];
                double c0 = Math.Cos(w * (t[j] - t0)), s0 = Math.Sin(w * (t[j] - t0));
                double c1 = Math.Cos(w * (t[j + 1] - t0)), s1 = Math.Sin(w * (t[j + 1] - t0));
                for (int n = 0; n < waves.Count; n++)
                {
                    double x0 = waves[n][j], x1 = waves[n][j + 1];
                    re[n] += 0.5 * dt * (x0 * c0 + x1 * c1);
                    im[n] -= 0.5 * dt * (x0 * s0 + x1 * s1);
                }
            }
            double scale = h == 0 ? 1 / period : 2 / period;
            for (int n = 0; n < waves.Count; n++) res[n][h] = new Complex(re[n] * scale, im[n] * scale);
        }
        return res;
    }

    /// <summary>The cubes of a single-tone HB run: <c>V</c> and <c>I</c> over [node|branch, harmonic], the probes' power, and the scalars.</summary>
    private static DataSet SingleTone(ElaboratedNetlist nl, List<string> nodeNames, ElaboratedComponent[] probes, string[] probeNames,
                                      Complex[][] node, Complex[][] branch, double f0, int k)
    {
        int k1 = k + 1;
        var harmonic = new Axis("harmonic", Idx(k1), "");
        var nodeAxis = new Axis("node", Idx(nodeNames.Count), "", [.. nodeNames]);
        var v = new Complex[nodeNames.Count * k1];
        for (int n = 0; n < nodeNames.Count; n++) for (int h = 0; h < k1; h++) v[n * k1 + h] = node[n][h];
        var ds = new DataSet();
        ds.Add("V", new DataCube([nodeAxis, harmonic], v));
        ds.Add("Converged", DataCube.Scalar(1.0));
        ds.Add("Residual", DataCube.Scalar(0.0));
        ds.Add("ToneFreqs", new DataCube([new Axis("tone", [1.0], "")], [f0]));
        var labeled = nodeNames.Where(n => nl.Nodes.LabeledNames.Contains(n)).Distinct().ToArray();
        if (labeled.Length > 0)
            ds.Add("__LabeledNodes", new DataCube([new Axis("label", Idx(labeled.Length), "", labeled)], new double[labeled.Length]));
        if (probes.Length > 0)
        {
            var branchAxis = new Axis("branch", Idx(probes.Length), "", probeNames);
            var i = new Complex[probes.Length * k1];
            for (int b = 0; b < probes.Length; b++) for (int h = 0; h < k1; h++) i[b * k1 + h] = branch[b][h];
            ds.Add("I", new DataCube([branchAxis, harmonic], i));
            ds.Add("__ProbeBranches", new DataCube([new Axis("probe", Idx(probes.Length), "", probeNames)], new double[probes.Length]));
            // each probe's power at every harmonic: the voltage at its first net with the current through it
            var p = new double[probes.Length * k1];
            var pf = new double[probes.Length];
            for (int b = 0; b < probes.Length; b++)
            {
                int ni = probes[b].Nodes[0] > 0 ? nodeNames.IndexOf(nl.Nodes.NameOf(probes[b].Nodes[0])) : -1;
                for (int h = 0; h < k1; h++)
                {
                    Complex vk = ni >= 0 ? node[ni][h] : Complex.Zero, ik = branch[b][h];
                    p[b * k1 + h] = h == 0 ? vk.Real * ik.Real : 0.5 * (vk.Real * ik.Real + vk.Imaginary * ik.Imaginary);
                }
                if (k >= 1) pf[b] = p[b * k1 + 1];
            }
            var bAxis = new Axis("branch", Idx(probes.Length), "", probeNames);
            ds.Add("Pprobe_W", new DataCube([bAxis, harmonic], p));
            ds.Add("Pprobe_fund_W", new DataCube([bAxis], pf));
        }
        return ds;
    }

    /// <summary>The index in <paramref name="grid"/> of each of <paramref name="targets"/> (frequencies match to 1e-6 relative), or in
    /// <paramref name="missing"/> the index of the first target the grid does not hold, else -1: the two grids' shared frequencies are
    /// the only ones a result is made from.</summary>
    internal static int[] MatchGrid(double[] targets, double[] grid, out int missing)
    {
        missing = -1;
        var at = new int[targets.Length];
        for (int i = 0; i < targets.Length; i++)
        {
            double t = targets[i];
            at[i] = Array.FindIndex(grid, f => Math.Abs(f - t) <= 1e-6 * Math.Max(1, t) + 1e-3);
            if (at[i] < 0 && missing < 0) missing = i;
        }
        return at;
    }

    /// <summary>Several tones by VACASK's harmonic balance: each retained product of the native lattice read at its frequency on VACASK's
    /// grid (a negative-frequency representative as the conjugate of its magnitude's), refused by name when the grid has none.</summary>
    private static DataSet PackLattice(ElaboratedNetlist nl, Run run, VacaskPeriodic s, string who, string[] nodeNames,
                                       ElaboratedComponent[] probes, string[] probeNames, double[] freq, Complex[][] nodeVec, Complex[][] branchVec)
    {
        var lattice = new MixingLattice(s.ToneHz.Length, s.MaxMix);
        int m = lattice.MixCount;
        var hz = Enumerable.Range(0, m).Select(i => lattice.FrequencyOf(i, s.ToneHz)).ToArray();
        int[] at = MatchGrid([.. hz.Select(Math.Abs)], freq, out int missing);
        if (missing >= 0)
            throw new VacaskRefusedException(PeriodicDiagnostics.OffGrid(who, $"the product {lattice.Label(missing)}", (Math.Abs(hz[missing]) / 1e9).ToString("G8"), run.Tag).Render());
        Complex Pick(Complex[] v, int i) => hz[i] < 0 ? Complex.Conjugate(v[at[i]]) : v[at[i]];
        var mixAxis = new Axis("mixIndex", hz, "Hz", [.. Enumerable.Range(0, m).Select(lattice.Label)]);
        var nodeAxis = new Axis("node", Idx(nodeNames.Length), "", nodeNames);
        var v = new Complex[nodeNames.Length * m];
        for (int n = 0; n < nodeNames.Length; n++) for (int i = 0; i < m; i++) v[n * m + i] = Pick(nodeVec[n], i);
        var ds = new DataSet();
        ds.Add("V", new DataCube([nodeAxis, mixAxis], v));
        ds.Add("Converged", DataCube.Scalar(1.0));
        ds.Add("Residual", DataCube.Scalar(0.0));
        ds.Add("ToneFreqs", new DataCube([new Axis("tone", [.. Enumerable.Range(1, s.ToneHz.Length).Select(t => (double)t)], "")], (double[])s.ToneHz.Clone()));
        ds.Add("MetaMixOrder", new DataCube([new Axis("order", [1.0], "")], [lattice.MaxMixOrder]));
        var labeled = nodeNames.Where(n => nl.Nodes.LabeledNames.Contains(n)).Distinct().ToArray();
        if (labeled.Length > 0)
            ds.Add("__LabeledNodes", new DataCube([new Axis("label", Idx(labeled.Length), "", labeled)], new double[labeled.Length]));
        if (probes.Length > 0)
        {
            var bAxis = new Axis("branch", Idx(probes.Length), "", probeNames);
            var i2 = new Complex[probes.Length * m];
            for (int b = 0; b < probes.Length; b++) for (int i = 0; i < m; i++) i2[b * m + i] = Pick(branchVec[b], i);
            ds.Add("I", new DataCube([bAxis, mixAxis], i2));
            ds.Add("__ProbeBranches", new DataCube([new Axis("probe", Idx(probes.Length), "", probeNames)], new double[probes.Length]));
        }
        return ds;
    }
}
