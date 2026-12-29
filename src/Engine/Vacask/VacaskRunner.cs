// ================================================================
//  VacaskRunner.cs  —  DC, S-parameter and transient analyses solved by VACASK
//  (docs/design/vacask-and-snp2le.md V-2, V-7, §2.6; brief VCK-3 R-vck3-3, R-vck3-4)
//
//  The bench is written by VacaskDeckWriter (VCK-2) into a scratch folder with its Verilog-A sources, VACASK is run on the deck as
//  a separate process, and each analysis's rawfile is read back (RawFileReader), its vectors renamed through the deck's name map
//  and put into the cubes the native analysis fills — so plots, measurements, markers and the Data Display work unchanged.
//  VACASK is never a linked library: a crash in it is a failed run, refused with its last message.
// ================================================================

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using CircuitRF.Core.Netlist;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist.Vacask;
using CircuitRF.Engine.Transient;
using NumFlat;
using RfCore;
using RfCore.Data;
using RfCore.Spice;

namespace CircuitRF.Engine.Vacask;

/// <summary>The VACASK a run uses: its program, the version it printed, and the Verilog-A compiler found beside it (null when it has
/// none, or one that does not run: such a copy runs every netlist except circuitRF's own Verilog-A devices).</summary>
public sealed record VacaskProgram(string Path, string Version, string? CompilerPath);

/// <summary>A run VACASK could not do: refused, with VACASK's own last message when it had one, and never run natively instead.</summary>
public class VacaskRefusedException(string message) : InvalidOperationException(message);

/// <summary>VACASK reported success on a solution no circuit has.</summary>
public sealed class VacaskRunawayException(string message) : VacaskRefusedException(message);

/// <summary>Runs DC, S-parameter and transient analyses on VACASK (brief VCK-3). The program comes from <see cref="Locate"/>; with
/// none, the run is refused with <see cref="NotFound"/> and never runs native (<c>transient.md</c> D2).</summary>
public static partial class VacaskRunner
{
    /// <summary>The CLI verb that installs VACASK, which <see cref="NotFound"/> names.</summary>
    public const string InstallVerb = "circuitrf solver install vacask";

    /// <summary>The refusal when no usable VACASK is discovered: where to install one and the verb that does it.</summary>
    public const string NotFound =
        "Solver=vacask, and no usable VACASK was found on this machine. Install it, or name the one you have, in Settings ▸ Solvers; " +
        "headless: " + InstallVerb + ". The run does not fall back to the native solver.";

    /// <summary>Finds the VACASK to run. Installed by <c>src/Design</c> (its discovery, <c>SolverDiscovery.Vacask</c>), read at the
    /// moment a run needs it so an install or a changed setting is seen with no restart. Null finds nothing.</summary>
    public static Func<VacaskProgram?>? Locator { get; set; }

    private static readonly AsyncLocal<Func<VacaskProgram?>?> Scoped = new();

    /// <summary>Replaces <see cref="Locator"/> for this asynchronous flow until disposed: a test's stub, which other tests running
    /// beside it do not see.</summary>
    public static IDisposable Override(Func<VacaskProgram?> locate)
    {
        var before = Scoped.Value;
        Scoped.Value = locate;
        return new Restore(() => Scoped.Value = before);
    }

    private sealed class Restore(Action undo) : IDisposable { public void Dispose() => undo(); }

    /// <summary>The VACASK a run would use now, or null.</summary>
    public static VacaskProgram? Locate() => (Scoped.Value ?? Locator)?.Invoke();

    /// <summary>The metadata cube a VACASK run's DataSet carries: its axis labels are <c>Vacask.Version = 0.3.4</c>,
    /// <c>Vacask.Deck = …</c> and each approximate translation's note.</summary>
    public const string ProvenanceCube = "__Vacask";

    /// <summary>The <c>key = value</c> lines of <see cref="ProvenanceCube"/>; empty when the DataSet was not solved by VACASK.</summary>
    public static IReadOnlyList<string> Provenance(DataSet data)
        => data.Contains(ProvenanceCube) && data[ProvenanceCube].Axes is [var a] && a.Labels is { } l ? l : [];

    // ── the three analyses ───────────────────────────────────────────────

    /// <summary>The transient analysis <paramref name="p"/> of <paramref name="nl"/>, on VACASK.</summary>
    public static DataSet RunTransient(TransientParams p, ElaboratedNetlist nl, string? outputDirectory, RunControl? control = null,
                                       string benchName = "", string version = "")
    {
        string who = p.Name.Length > 0 ? $"transient '{p.Name}'" : "transient";
        var a = p.Directive ?? throw new TransientRefusedException($"{who}: the VACASK solver needs the analysis directive.");
        var run = Execute(a, who, nl, outputDirectory, control, benchName, version, msg => new TransientRefusedException(msg));
        var plot = run.Plot("transient", who, msg => new TransientRefusedException(msg));
        var ds = PackTransient(p, nl, run, plot, who);
        AddProvenance(ds, run);
        return ds;
    }

    /// <summary>The operating point of <paramref name="nl"/>, on VACASK, in the cubes <see cref="DcResultPacker"/> packs.</summary>
    public static DataSet RunDc(DcAnalysis a, ElaboratedNetlist nl, AnalysisSettings? settings, RunControl? control = null)
    {
        var result = SolveDc(a, nl, settings, control, out var provenance);
        var ds = DcResultPacker.Pack(result, nl);
        AddProvenance(ds, provenance);
        return ds;
    }

    /// <summary>The operating point of <paramref name="nl"/> on VACASK as the engine's own result type, which the <c>dc</c> verb prints
    /// its table from and packs through <see cref="DcResultPacker"/>; <paramref name="provenance"/> is for <see cref="AddProvenance(DataSet, IReadOnlyList{string})"/>.</summary>
    public static NonlinearDcEngine.DcResult SolveDc(DcAnalysis a, ElaboratedNetlist nl, AnalysisSettings? settings, RunControl? control,
                                                     out IReadOnlyList<string> provenance)
    {
        string who = $"DC '{a.Name}'";
        var run = Execute(a, who, nl, settings?.OutputDirectory, control, settings?.BenchName ?? "", settings?.ProgramVersion ?? "",
                          msg => new VacaskRefusedException(msg));
        var plot = run.Plot("operating", who, msg => new VacaskRefusedException(msg));
        var nodeV = new double[Math.Max(0, nl.Nodes.Count - 1)];
        for (int i = 0; i < nodeV.Length; i++)
        {
            string deckNet = run.Deck.Names.Net(nl.Nodes.NameOf(i + 1));
            if (plot.RealOf(deckNet) is { Length: > 0 } v) nodeV[i] = v[0];
        }
        var probes = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var ec in nl.Components.Where(c => c.Model is IProbeModel))
            if (plot.RealOf(run.Deck.Names.Instance(ec.InstancePath, 'V') + ":flow(br)") is { Length: > 0 } iv) probes[ec.InstancePath] = iv[0];
        provenance = ProvenanceOf(run);
        return new NonlinearDcEngine.DcResult(nodeV, converged: true, iters: 0, residual: 0, new NonlinearDcEngine.ConvergenceTrace(), probes);
    }

    /// <summary>The S-parameters of <paramref name="nl"/> over <paramref name="freqsHz"/>, on VACASK's <c>acsp</c>: <c>S[freq, i, j]</c>
    /// and <c>Z0</c>, the cubes the native run fills, port numbers and all.</summary>
    public static DataSet RunSParam(SParameterAnalysis a, ElaboratedNetlist nl, AnalysisSettings? settings, RunControl? control = null)
    {
        string who = $"S-parameter '{a.Name}'";
        var run = Execute(a, who, nl, settings?.OutputDirectory, control, settings?.BenchName ?? "", settings?.ProgramVersion ?? "",
                          msg => new VacaskRefusedException(msg));
        var plot = run.Plot("s-parameter", who, msg => new VacaskRefusedException(msg));

        // the ports acsp numbered: the deck lists them in the order of their Num, so the k-th is port index k
        var ports = Ports(nl);
        int n = ports.Count;
        var freq = plot.RealOf("frequency") ?? throw new VacaskRefusedException($"{who}: {run.Tag}'s rawfile has no frequency vector: {run.Last()}");
        var mats = new Mat<Complex>[freq.Length];
        var sv = new Complex[n, n][];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                var v = plot.Find($"s({i + 1},{j + 1})") is { } rv ? plot.Complex![rv.Index]
                      : throw new VacaskRefusedException($"{who}: {run.Tag}'s rawfile has no vector s({i + 1},{j + 1}): {run.Last()}");
                sv[i, j] = v;
            }
        for (int f = 0; f < freq.Length; f++)
        {
            var m = new Mat<Complex>(n, n);
            for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) m[i, j] = sv[i, j][f];
            mats[f] = m;
        }
        var z0 = ports.Select(p => p.Z0).ToArray();
        var snp = new SNP(freq, mats, MatrixType.S, MatrixFormat.RI, z0[0]);
        var ds = DataSetBuilder.FromSnp(snp);
        ds.Add("Z0", DataSetBuilder.BuildZ0Cube(z0));
        if (a.Noise) AddNoise(a, run, ds, freq, mats, z0, who);
        int[] nums = [.. ports.Select(p => p.Num)];
        bool oneToN = nums.Select((x, k) => x == k + 1).All(b => b);
        if (!oneToN && nums.Distinct().Count() == nums.Length)
        {
            ds.Add("S", DataSetBuilder.WithPortNumbers(ds["S"], nums));
            ds.Add("Z0", DataSetBuilder.WithPortNumbers(ds["Z0"], nums));
            if (ds.Contains("Cs")) ds.Add("Cs", DataSetBuilder.WithPortNumbers(ds["Cs"], nums));
        }
        AddProvenance(ds, run);
        return ds;
    }

    /// <summary>
    /// The noise cubes of an S-parameter run (brief VCK-6), from the circuit's own noise as VACASK's <c>noise</c> reports it at the sensing
    /// outputs the deck wrote. With the ports terminated in their noiseless Z0, port k's outgoing wave is b_k = V_k / √Z0_k, so the wave
    /// correlation <c>Cs[k,l] = ⟨b_k·b_l*⟩ = S_kl / √(Z0_k·Z0_l)</c> where S_kl = ⟨V_k·V_l*⟩ is the voltage density: the diagonal is the port
    /// voltage's own output density; for a pair, the density of the sum is S_kk + S_ll + 2·Re S_kl, and of V_k + jκ·V_l it is
    /// S_kk + κ²·S_ll + 2κ·Im S_kl, with κ = f / f_ref the quadrature network's scale (<see cref="VacaskDeckWriter.NoiseQuadratureRefHz"/>).
    /// The cubes are then the native ones (<c>SParameterNoise.AddCubes</c>), from the same formulas.
    /// </summary>
    private static void AddNoise(SParameterAnalysis a, Run run, DataSet ds, double[] freq, Mat<Complex>[] s, Complex[] z0, string who)
    {
        int n = z0.Length, nf = freq.Length;
        if (z0.Any(z => z.Imaginary != 0 || !(z.Real > 0)))
            throw new VacaskRefusedException($"{who}: Noise=yes on VACASK needs real, positive port impedances; the wave a complex Z0 defines is not the voltage over √Z0 the sensing outputs read.");
        double[] Density(string tag)
        {
            string raw = VacaskDeckWriter.NoiseId(a.Name, tag) + ".raw";
            var plot = run.Plot("noise", who, msg => new VacaskRefusedException(msg), raw);
            var v = plot.RealOf("onoise") ?? throw new VacaskRefusedException($"{who}: {run.Tag}'s noise rawfile {raw} has no onoise vector: {run.Last()}");
            if (v.Length != nf) throw new VacaskRefusedException($"{who}: {run.Tag}'s noise rawfile {raw} holds {v.Length} frequencies, not the {nf} asked for: {run.Last()}");
            return v;
        }
        AddNoiseCubes(ds, freq, s, z0, Density);
    }

    /// <summary>The noise cubes from the densities of the outputs both external solvers read (V²/Hz): <c>v1</c> the voltage of port 1, <c>p1_2</c> the sum
    /// of ports 1 and 2, <c>q1_2</c> port 1 plus port 2 through the quadrature network.</summary>
    internal static void AddNoiseCubes(DataSet ds, double[] freq, Mat<Complex>[] s, Complex[] z0, Func<string, double[]> Density)
    {
        int n = z0.Length, nf = freq.Length;
        var diag = Enumerable.Range(0, n).Select(i => Density($"v{i + 1}")).ToArray();
        var o = new NoiseOutput(nf, [], false, false);
        var cross = new (double[] P, double[] Q)[n, n];
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++) cross[i, j] = (Density($"p{i + 1}_{j + 1}"), Density($"q{i + 1}_{j + 1}"));
        double fRef = VacaskDeckWriter.NoiseQuadratureRefHz(freq);
        for (int f = 0; f < nf; f++)
        {
            double kappa = freq[f] / fRef;
            var c = new Mat<Complex>(n, n);
            for (int i = 0; i < n; i++)
            {
                c[i, i] = diag[i][f] / z0[i].Real;
                for (int j = i + 1; j < n; j++)
                {
                    double re = (cross[i, j].P[f] - diag[i][f] - diag[j][f]) / 2;
                    double im = (cross[i, j].Q[f] - diag[i][f] - kappa * kappa * diag[j][f]) / (2 * kappa);
                    double d = Math.Sqrt(z0[i].Real * z0[j].Real);
                    c[i, j] = new Complex(re, im) / d;
                    c[j, i] = Complex.Conjugate(c[i, j]);
                }
            }
            o.Cs[f] = c;
        }
        SParameterNoise.AddCubes(ds, freq, s, o, z0);
    }

    /// <summary>The small-signal response of <paramref name="nl"/> over <paramref name="a"/>'s frequencies, on VACASK's <c>ac</c>: the cubes the native
    /// run fills — <c>V[freq, node]</c>, <c>I[freq, branch]</c> and <c>OP.V</c> (from the operating point the deck writes beside it).</summary>
    public static DataSet RunAc(AcAnalysis a, ElaboratedNetlist nl, AnalysisSettings? settings, RunControl? control = null)
    {
        string who = $"AC '{a.Name}'";
        var run = Execute(a, who, nl, settings?.OutputDirectory, control, settings?.BenchName ?? "", settings?.ProgramVersion ?? "",
                          msg => new VacaskRefusedException(msg));
        var plot = run.Plot("ac", who, msg => new VacaskRefusedException(msg));
        var freq = plot.RealOf("frequency") ?? throw new VacaskRefusedException(AcDiagnostics.ExternalMissing(who, run.Tag, "a frequency vector", run.Last()).Render());
        if (plot.Complex is null) throw new VacaskRefusedException(AcDiagnostics.ExternalMissing(who, run.Tag, "complex vectors", run.Last()).Render());

        Complex[] Vector(string name, string what)
            => plot.Find(name) is { } rv ? plot.Complex![rv.Index]
             : throw new VacaskRefusedException(AcDiagnostics.ExternalMissing(who, run.Tag, $"the vector {name} ({what})", run.Last()).Render());

        var rec = TransientEngine.RecordedNodes(nl);
        int nf = freq.Length, nn = rec.Length;
        var v = new Complex[nf * nn];
        for (int k = 0; k < nn; k++)
        {
            var col = Vector(run.Deck.Names.Net(rec[k].name), $"net {rec[k].name}");
            for (int f = 0; f < nf; f++) v[f * nn + k] = col[f];
        }
        var probes = nl.Components.Where(c => c.Model is IProbeModel && c.Nodes.Length >= 2).ToArray();
        Complex[]? iv = null;
        if (probes.Length > 0)
        {
            iv = new Complex[nf * probes.Length];
            for (int k = 0; k < probes.Length; k++)
            {
                var col = Vector(run.Deck.Names.Instance(probes[k].InstancePath, 'V') + ":flow(br)", $"IProbe {probes[k].InstancePath}");
                for (int f = 0; f < nf; f++) iv[f * probes.Length + k] = col[f];
            }
        }

        // the operating point the deck wrote beside the analysis
        double[]? op = null;
        if (run.Deck.AcOperatingPoints.FirstOrDefault(o => o.Name == a.Name).RawFile is { Length: > 0 } opRaw)
        {
            var opPlot = run.Plot("operating", who, msg => new VacaskRefusedException(msg), opRaw);
            op = new double[nn];
            for (int k = 0; k < nn; k++)
                if (opPlot.RealOf(run.Deck.Names.Net(rec[k].name)) is { Length: > 0 } r) op[k] = r[0];
        }
        var ds = SParameterEngine.PackAc(nl, freq, [.. rec.Select(r => r.name)], v, [.. probes.Select(c => c.InstancePath)], iv, op);
        AddProvenance(ds, run);
        return ds;
    }

    internal sealed record PortInfo(int Num, Complex Z0);

    /// <summary>The circuit's ports by number: the top-level Port, Term and P1Tone, with each one's reference impedance.</summary>
    internal static List<PortInfo> Ports(ElaboratedNetlist nl)
    {
        var list = new List<PortInfo>();
        foreach (var c in nl.Components)
        {
            if (c.InstancePath.Contains('.') || c.Model is not (PortModel or TermModel or P1ToneModel)) continue;
            int num = c.Parameters.TryGetValue("Num", out var nv) ? (int)nv.AsReal() : list.Count + 1;
            Complex z = c.Model is P1ToneModel p1 ? p1.GetDeclaredZ(1)
                : c.Parameters.TryGetValue("Z", out var zv) ? (zv.Kind == Core.Expressions.ValueKind.Complex ? zv.AsComplex() : new Complex(zv.AsReal(), 0))
                : new Complex(50, 0);
            list.Add(new PortInfo(num, z));
        }
        return [.. list.OrderBy(p => p.Num)];
    }

    // ── one run ──────────────────────────────────────────────────────────

    private sealed class Run(VacaskProgram program, VacaskDeck deck, string dir, string deckPath, string rawFile, IReadOnlyList<string> said,
                             string stdout)
    {
        public VacaskProgram Program => program;
        public VacaskDeck Deck => deck;
        public string Dir => dir;
        public string DeckPath => deckPath;
        public string Tag => $"VACASK {program.Version}";
        public string Last() => (said.Count > 0 ? said[^1]
                                 : stdout.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0)) ?? "it printed nothing";

        /// <summary>The plot the analysis wrote, or a refusal naming what is missing.</summary>
        public RawPlot Plot(string what, string who, Func<string, Exception> refuse, string? rawName = null)
        {
            string path = Path.Combine(dir, rawName ?? rawFile);
            if (!File.Exists(path)) throw refuse($"{who}: {Tag} wrote no rawfile ({rawName ?? rawFile}): {Last()} (its deck and log: {dir})");
            try
            {
                var plots = RawFileReader.Read(path);
                return plots[^1];
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or FormatException or OverflowException)
            {
                throw refuse($"{who}: {Tag}'s rawfile could not be read: {ex.Message} (its deck and log: {dir})");
            }
        }
    }

    private static string RestartNote(string who, string tag)
        => $"{who}: {tag} did not converge from 0 V, so it was run again from circuitRF's DC operating point.";

    private static Run Execute(Analysis a, string who, ElaboratedNetlist nl, string? outputDirectory, RunControl? control,
                               string benchName, string version, Func<string, Exception> refuse,
                               IReadOnlyDictionary<string, double>? kickDc = null,
                               Func<IReadOnlyDictionary<string, double>?>? restartFrom = null, IReadOnlyDictionary<string, double>? startDc = null,
                               bool residualCheck = true)
    {
        var program = Locate() ?? throw refuse($"{who}: {NotFound}");
        control?.ThrowIfCancellationRequested();
        if (LimitCheck.For(nl) is not null)
            nl.AddWarningOnce("limits.not-checked:vacask", LimitCheck.NotChecked(who, "a run by the external solver is not read for them").Render());

        var deck = VacaskDeckWriter.Write(new VacaskDeckRequest
        {
            Netlist = nl, Analyses = [a], BenchName = benchName, Version = version, Fits = new TransientSpiceFits(), KickDc = kickDc, StartDc = startDc,
            ResidualCheck = residualCheck,
            SnpModels = SnpModelSource.Current, Cancel = control?.Token ?? default,
        });
        if (deck.Text is not { } text)
            throw refuse($"{who}: VACASK's dialect has no exact translation of {deck.Refusals.Count} element{(deck.Refusals.Count == 1 ? "" : "s")}, " +
                         "so VACASK was not run: " + string.Join("; ", deck.Refusals.Select(r => r.Message)));
        // the Verilog-A compiler is what turns circuitRF's own Verilog-A devices into models: a copy with none runs everything else
        if (deck.Sources.Count > 0 && program.CompilerPath is null)
            throw refuse($"{who}: {string.Join(", ", deck.Sources.Select(s => s.FileName))} {(deck.Sources.Count == 1 ? "is" : "are")} Verilog-A that VACASK's " +
                         "own compiler builds, and this copy of VACASK has no compiler that runs. Install one with " + InstallVerb + ".");

        string dir = ScratchFolder(outputDirectory, a.Name);
        string deckPath = Path.Combine(dir, "deck" + VacaskDeckWriter.Extension);
        File.WriteAllText(deckPath, text, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(dir, "names.txt"), MapText(deck), new UTF8Encoding(false));
        foreach (var s in deck.Sources) s.WriteInto(dir);
        foreach (var i in deck.Includes) File.WriteAllText(Path.Combine(dir, i.FileName), i.Text, new UTF8Encoding(false));

        string tag = $"VACASK {program.Version}";
        var (exit, stdout, stderr) = Execute(program.Path, [Path.GetFileName(deckPath)], dir, control, Path.Combine(dir, "vacask.log"), refuse);
        var said = (stdout + "\n" + stderr).Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0 && !Banner(l)).ToList();
        // VACASK's own messages, verbatim, prefixed with its name and version
        foreach (var line in said) nl.AddNoteOnce($"vacask-msg:{line}", $"{tag}: {line}");
        var run = new Run(program, deck, dir, deckPath, deck.Written[0].RawFile, said, stdout);
        // a PSS or HB that did not converge writes a rawfile of its header only, or none: the refusals below name VACASK's last word

        if (exit != 0) throw refuse($"{who}: {tag} stopped with exit code {exit}: {run.Last()} (its deck and log: {dir})");
        // VACASK exits 0 on an analysis it aborted (measured on 0.3.4), so its own words are read too
        var failed = said.LastOrDefault(l => Failure.IsMatch(l));
        if (failed is not null && restartFrom?.Invoke() is { } from)
        {
            nl.AddNoteOnce($"vacask-restart:{a.Name}", RestartNote(who, tag));
            return Execute(a, who, nl, outputDirectory, control, benchName, version, refuse, kickDc, null, from);
        }
        // The charge of a very large capacitor (a macromodel's 1 F, averaging its supplies) is rounded by more than the residual's
        // tolerance over a short step, so no step passes. The check of the solution's change still holds, as it does in ngspice.
        if (failed is not null && residualCheck && a is TransientAnalysis && failed.Contains("aborted", StringComparison.OrdinalIgnoreCase))
        {
            nl.AddNoteOnce($"vacask-residual:{a.Name}", $"{who}: {tag} aborted, so it was run again without its residual check (nr_residualcheck=0).");
            return Execute(a, who, nl, outputDirectory, control, benchName, version, refuse, kickDc, restartFrom, startDc, false);
        }
        if (failed is not null) throw refuse($"{who}: {tag}: {failed.Trim()} (its deck and log: {dir})");

        nl.AddNoteOnce($"vacask-ran:{a.Name}", $"{who} was solved by {tag} ({program.Path}); its deck: {deckPath}");
        foreach (var (_, sentence) in deck.Fits) nl.AddNoteOnce($"vacask-fit:{sentence}", sentence);
        foreach (string w in deck.Warnings) nl.AddWarningOnce($"vacask-touchstone:{w}", w);
        return run;
    }

    private static readonly Regex Failure = new(@"\b(abort|aborted|error|not found|failed|singular|too small)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>VACASK's fixed banner and progress lines, which are not messages about the run.</summary>
    private static bool Banner(string l) =>
        l.StartsWith("This is vacask", StringComparison.Ordinal) || l.StartsWith("(c)", StringComparison.Ordinal)
        || l.StartsWith("https://", StringComparison.Ordinal) || l.StartsWith("Available CPUs", StringComparison.Ordinal)
        || l.StartsWith("CPUs used", StringComparison.Ordinal) || l.StartsWith("OpenBLAS CPUs", StringComparison.Ordinal)
        || l.StartsWith("Simulating:", StringComparison.Ordinal) || l.StartsWith("Running analysis", StringComparison.Ordinal)
        || l.TrimStart().StartsWith("Elapsed time", StringComparison.Ordinal);

    private static List<string> ProvenanceOf(Run run)
    {
        var lines = new List<string> { $"Vacask.Version = {run.Program.Version}", $"Vacask.Deck = {run.DeckPath}" };
        lines.AddRange(run.Deck.Fits.Select(f => f.Sentence));
        lines.AddRange(run.Deck.Touchstone.Select(u => $"Vacask.Touchstone = {u.Record}"));
        return lines;
    }

    private static void AddProvenance(DataSet ds, Run run) => AddProvenance(ds, ProvenanceOf(run));

    /// <summary>Adds the provenance cube: <c>Vacask.Version</c>, <c>Vacask.Deck</c> and every approximate translation's note.</summary>
    public static void AddProvenance(DataSet ds, IReadOnlyList<string> lines)
    {
        ds.Add(ProvenanceCube, new DataCube([new Axis("field", [.. Enumerable.Range(0, lines.Count).Select(i => (double)i)], "", [.. lines])],
                                            new double[lines.Count]));
    }

    // ── the transient's cubes ────────────────────────────────────────────

    private static DataSet PackTransient(TransientParams p, ElaboratedNetlist nl, Run run, RawPlot plot, string who)
    {
        string tag = run.Tag;
        double[] t = plot.RealOf("time") ?? throw new TransientRefusedException($"{who}: {tag}'s rawfile has no time vector: {run.Last()}");
        if (t.Length == 0) throw new TransientRefusedException($"{who}: {tag}'s rawfile has no points: {run.Last()}");

        double[] Vector(string name, string what)
            => plot.RealOf(name) ?? throw new TransientRefusedException($"{who}: {tag}'s rawfile has no vector {name} ({what}): {run.Last()}");

        var rec = TransientEngine.RecordedNodes(nl);
        var nodeVec = rec.Select(r => Vector(run.Deck.Names.Net(r.name), $"net {r.name}")).ToArray();
        var probes = nl.Components.Where(c => c.Model is IProbeModel && c.Nodes.Length >= 2).ToArray();
        // a source's branch current flows into its positive terminal, which is circuitRF's own direction for the zero-volt probe
        var probeVec = probes.Select(c => Vector(run.Deck.Names.Instance(c.InstancePath, 'V') + ":flow(br)", $"IProbe {c.InstancePath}")).ToArray();
        var probeNodeCol = probes.Select(c => c.Nodes[0] > 0 ? Array.FindIndex(rec, r => r.row == c.Nodes[0] - 1) : -1).ToArray();

        int nRec = rec.Length, nPr = probes.Length;
        double[] Point(int k)
        {
            var s = new double[nRec + nPr];
            for (int i = 0; i < nRec; i++) s[i] = nodeVec[i][k];
            for (int i = 0; i < nPr; i++) s[nRec + i] = probeVec[i][k];
            return s;
        }

        var tOut = TransientEngine.OutputGrid(p, who);
        if (t[^1] < tOut[^1] * (1 - 1e-6))
            throw new TransientRefusedException(string.Create(CultureInfo.InvariantCulture,
                $"{who}: {tag}'s rawfile ends at {t[^1]:G6} s, short of Stop ({tOut[^1]:G6} s): {run.Last()}"));
        var outVals = NgspiceRunner.Resample(t, Point, tOut);
        var result = new TransientRunResult
        {
            Time = tOut, NodeNames = [.. rec.Select(r => r.name)], ProbeNames = [.. probes.Select(c => c.InstancePath)],
            V = [.. outVals.Select(s => s[..nRec])], I = [.. outVals.Select(s => s[nRec..])],
            P = [.. outVals.Select(s => Enumerable.Range(0, nPr).Select(i => (probeNodeCol[i] >= 0 ? s[probeNodeCol[i]] : 0) * s[nRec + i]).ToArray())],
            VProbe = [.. outVals.Select(s => Enumerable.Range(0, nPr).Select(i => probeNodeCol[i] >= 0 ? s[probeNodeCol[i]] : 0).ToArray())],
            OpV = Point(0)[..nRec],
            StepTime = p.SaveSteps ? (double[])t.Clone() : null,
            StepV = p.SaveSteps ? [.. Enumerable.Range(0, t.Length).Select(k => Point(k)[..nRec])] : null,
            AcceptedSteps = Math.Max(0, t.Length - 1),
            MaxStepS = p.MaxStepS,
        };
        var ds = TransientRunner.Pack(result, nl);
        // the native solver's own counters mean nothing here
        foreach (string c in new[] { "Tran.RejectedSteps", "Tran.NewtonIterations", "Tran.Factorizations", "Tran.DeviceEvaluations", "__TranMaxStep_s" })
            ds.RemoveFromGroup(DataSet.DefaultGroup, c);
        return ds;
    }

    // ── the process ──────────────────────────────────────────────────────

    /// <summary>The scratch folder of one run: <c>vacask/&lt;analysis&gt;-&lt;time&gt;</c> under the output directory.</summary>
    private static string ScratchFolder(string? outputDirectory, string analysis)
    {
        string root = outputDirectory is { Length: > 0 } ? Path.Combine(outputDirectory, "vacask") : Path.Combine(Path.GetTempPath(), "circuitrf-vacask");
        string safe = new string((analysis.Length > 0 ? analysis : "run").Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').ToArray());
        string dir = Path.Combine(root, $"{safe}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}-{Interlocked.Increment(ref _seq)}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static int _seq;

    private static string MapText(VacaskDeck deck)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# deck name = circuitRF name");
        foreach (var (net, d) in deck.Names.Nets) sb.Append("net ").Append(d).Append(" = ").AppendLine(net);
        foreach (var (path, d) in deck.Names.Instances) sb.Append("instance ").Append(d).Append(" = ").AppendLine(path);
        return sb.ToString();
    }

    /// <summary>Runs VACASK to its end, or kills it (and everything it started) on cancel. Its output is written to
    /// <paramref name="logPath"/> as it arrives.</summary>
    private static (int Exit, string Stdout, string Stderr) Execute(string program, IReadOnlyList<string> args, string dir, RunControl? control,
                                                                    string logPath, Func<string, Exception> refuse)
    {
        var psi = new ProcessStartInfo(program)
        {
            WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        using var log = new StreamWriter(logPath, false, new UTF8Encoding(false)) { AutoFlush = true };
        var gate = new Lock();
        using var proc = new Process { StartInfo = psi };
        proc.OutputDataReceived += (_, e) => { if (e.Data is null) return; lock (gate) { stdout.AppendLine(e.Data); log.WriteLine(e.Data); } };
        proc.ErrorDataReceived += (_, e) => { if (e.Data is null) return; lock (gate) { stderr.AppendLine(e.Data); log.WriteLine(e.Data); } };
        try { proc.Start(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw refuse($"VACASK at '{program}' could not be started: {ex.Message}");
        }
        // never outlive circuitRF
        EventHandler onExit = (_, _) => Kill(proc);
        AppDomain.CurrentDomain.ProcessExit += onExit;
        try
        {
            proc.StandardInput.Close();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            control?.BeginStage("vacask");
            while (!proc.WaitForExit(50))
            {
                if (control is { } c && (c.Token.IsCancellationRequested || c.StopRequested))
                {
                    Kill(proc);
                    proc.WaitForExit();
                    throw new OperationCanceledException("the VACASK run was cancelled", c.Token);
                }
            }
            proc.WaitForExit();   // the no-timeout overload waits for the redirected readers to reach end of stream
            lock (gate) return (proc.ExitCode, stdout.ToString(), stderr.ToString());
        }
        finally { AppDomain.CurrentDomain.ProcessExit -= onExit; }
    }

    private static void Kill(Process proc)
    {
        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
    }
}
