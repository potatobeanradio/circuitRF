// ================================================================
//  NgspiceRunner.cs  —  an analysis solved by ngspice: transient, AC, DC, S-parameters
//  (docs/design/transient.md §9.3; brief TRN-7 R-trn7-4..7)
//
//  The bench is written by SpiceDeckWriter (TRN-6) into a scratch folder with its name map, ngspice is run on it in batch
//  mode with a binary rawfile as its output, and the rawfile is read back (RawFileReader), its vectors renamed through the map
//  and resampled onto the output grid with the native engine's own interpolation. The DataSet has the native run's cubes.
//  ngspice is a separate process, never a linked library (D8): a crash in it is a failed run, refused with its last message.
// ================================================================

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using CircuitRF.Core.Netlist;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist.Spice;
using CircuitRF.Engine.Vacask;
using NumFlat;
using RfCore;
using RfCore.Data;
using RfCore.Spice;

namespace CircuitRF.Engine.Transient;

/// <summary>The ngspice a run uses: its program and the version <c>ngspice -v</c> printed.</summary>
public sealed record NgspiceProgram(string Path, string Version);

/// <summary>Runs a transient analysis on ngspice (brief TRN-7). The program comes from <see cref="Locate"/>; with none, the run is
/// refused with <see cref="NotFound"/> and never runs native (D2, R-trn7-7).</summary>
public static class NgspiceRunner
{
    /// <summary>The refusal when no usable ngspice is discovered: where to install one and the verb that does it (R-trn7-7).</summary>
    public const string NotFound =
        "Solver=ngspice, and no usable ngspice was found on this machine. Install it, or name the one you have, in Settings ▸ Solvers; " +
        "headless: circuitrf solver install ngspice. The run does not fall back to the native solver.";

    /// <summary>The CLI verb that installs ngspice, which <see cref="NotFound"/> names.</summary>
    public const string InstallVerb = "circuitrf solver install ngspice";

    /// <summary>Finds the ngspice to run. Installed by <c>src/Design</c> (its discovery, <c>SolverDiscovery.Ngspice</c>), read at the
    /// moment a run needs it so an install or a changed setting is seen with no restart. Null finds nothing.</summary>
    public static Func<NgspiceProgram?>? Locator { get; set; }

    private static readonly AsyncLocal<Func<NgspiceProgram?>?> Scoped = new();

    /// <summary>Replaces <see cref="Locator"/> for this asynchronous flow until disposed: a test's stub, which other tests running
    /// beside it do not see.</summary>
    public static IDisposable Override(Func<NgspiceProgram?> locate)
    {
        var before = Scoped.Value;
        Scoped.Value = locate;
        return new Restore(() => Scoped.Value = before);
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    /// <summary>The ngspice a run would use now, or null.</summary>
    public static NgspiceProgram? Locate() => (Scoped.Value ?? Locator)?.Invoke();

    /// <summary>The metadata cube a ngspice run's DataSet carries: its axis labels are <c>Ngspice.Version = 47</c> and
    /// <c>Ngspice.Deck = …</c> (R-trn7-6).</summary>
    public const string ProvenanceCube = "__Ngspice";

    /// <summary>The <c>key = value</c> lines of <see cref="ProvenanceCube"/>; empty when the DataSet was not solved by ngspice.</summary>
    public static IReadOnlyList<string> Provenance(DataSet data)
        => data.Contains(ProvenanceCube) && data[ProvenanceCube].Axes is [var a] && a.Labels is { } l ? l : [];

    /// <summary>Solves <paramref name="p"/> on <paramref name="nl"/> with ngspice. The deck, its map, ngspice's log and its rawfile
    /// are kept in a scratch folder under <paramref name="outputDirectory"/> (the system temp folder when null).</summary>
    public static DataSet Run(TransientParams p, ElaboratedNetlist nl, string? outputDirectory, RunControl? control = null,
                              string benchName = "", string version = "")
    {
        string who = p.Name.Length > 0 ? $"transient '{p.Name}'" : "transient";
        var a = p.Directive ?? throw new TransientRefusedException($"{who}: the ngspice solver needs the analysis directive.");
        var program = Locate() ?? throw new TransientRefusedException($"{who}: {NotFound}");
        control?.ThrowIfCancellationRequested();
        if (LimitCheck.For(nl) is not null)
            nl.AddWarningOnce("limits.not-checked:ngspice", LimitCheck.NotChecked(who, "a run by the external solver is not read for them").Render());

        var deck = SpiceDeckWriter.Write(new SpiceDeckRequest
        {
            Netlist = nl, Analysis = a, BenchName = benchName, Version = version, Fits = new TransientSpiceFits(),
            SnpModels = SnpModelSource.Current, Cancel = control?.Token ?? default,
        });
        if (deck.Text is not { } text)
            throw new TransientRefusedException(
                $"{who}: the SPICE dialect has no exact translation of {deck.Refusals.Count} element{(deck.Refusals.Count == 1 ? "" : "s")}, " +
                "so ngspice was not run: " + string.Join("; ", deck.Refusals.Select(r => r.Message)));

        string dir = ScratchFolder(outputDirectory, p.Name);
        string deckPath = Path.Combine(dir, "deck" + SpiceDeckWriter.Extension);
        string mapPath = Path.Combine(dir, "names.txt");
        string rawPath = Path.Combine(dir, "out.raw");
        string logPath = Path.Combine(dir, "ngspice.log");
        File.WriteAllText(deckPath, text, new UTF8Encoding(false));
        foreach (var i in deck.Includes) File.WriteAllText(Path.Combine(dir, i.FileName), i.Text, new UTF8Encoding(false));
        foreach (var f in deck.Files) File.Copy(f.SourcePath, Path.Combine(dir, f.FileName), overwrite: true);
        File.WriteAllText(mapPath, MapText(deck), new UTF8Encoding(false));

        string tag = $"ngspice {program.Version}";
        var (exit, stdout, stderr) = Execute(program.Path, Arguments(deck, rawPath, deckPath), dir, control, logPath);
        var said = stderr.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToList();
        // ngspice's own messages, verbatim, prefixed with its name and version (R-trn7-4)
        foreach (var line in said) nl.AddNoteOnce($"ngspice-msg:{line}", $"{tag}: {line}");
        string Last() => Why(stdout, stderr) ?? (said.Count > 0 ? said[^1]
                          : stdout.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0)) ?? "it printed nothing";

        if (exit != 0)
            throw new TransientRefusedException($"{who}: {tag} stopped with exit code {exit}: {Last()} (its deck and log: {dir})");
        if (!File.Exists(rawPath))
            throw new TransientRefusedException($"{who}: {tag} wrote no rawfile: {Last()} (its deck and log: {dir})");

        RawPlot plot;
        try
        {
            plot = RawFileReader.Read(rawPath).LastOrDefault(pl => pl.Plotname.Contains("transient", StringComparison.OrdinalIgnoreCase))
                   ?? throw new InvalidDataException("it holds no transient plot");
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or FormatException or OverflowException)
        {
            throw new TransientRefusedException($"{who}: {tag}'s rawfile could not be read: {ex.Message} (its deck and log: {dir})");
        }

        var ds = Pack(p, nl, deck, plot, who, tag, Last);
        AddProvenance(ds, ProvenanceOf(program, deckPath, deck));
        foreach (string w in deck.Warnings) nl.AddWarningOnce($"ngspice-warn:{w}", w);
        nl.AddNoteOnce($"ngspice-ran:{p.Name}", $"{who} was solved by {tag} ({program.Path}); its deck: {deckPath}");
        // the approximate translations, each labelled (R-trn7-6)
        foreach (var (_, sentence) in deck.Fits) nl.AddNoteOnce($"ngspice-fit:{sentence}", sentence);
        foreach (var l in deck.Lines) nl.AddNoteOnce($"ngspice-line:{l.Instance}", l.Sentence);
        return ds;
    }

    /// <summary>
    /// brief VCK-4 — the AC analysis <paramref name="a"/> of <paramref name="nl"/>, on ngspice (<c>.op</c> then <c>.ac</c>): the cubes the native
    /// run fills, <c>V[freq, node]</c>, <c>I[freq, branch]</c> and <c>OP.V</c>, at the bench's own frequencies. A sweep no one
    /// <c>.ac</c> line can say is several.
    /// </summary>
    public static DataSet RunAc(AcAnalysis a, ElaboratedNetlist nl, string? outputDirectory, RunControl? control = null,
                                string benchName = "", string version = "")
    {
        string who = $"AC '{a.Name}'";
        var run = RunDeck(SpiceDeckRequest.ForAc(nl, a, benchName, version), who, nl, outputDirectory, control);
        var (deck, plots, tag, dir) = (run.Deck, run.Plots, run.Tag, run.Dir);
        string Last() => run.Last;
        var parts = InOrder(plots, "AC ", deck.SweepPieces)
                    ?? throw new InvalidOperationException(AcDiagnostics.ExternalMissing(who, tag, "an AC plot of each part of the sweep", $"{Last()} (its deck and log: {dir})").Render());
        var opPlot = plots.LastOrDefault(pl => pl.Plotname.Contains("operating", StringComparison.OrdinalIgnoreCase));

        double[] freq = [.. deck.SweepPieces.SelectMany(p => p)];

        System.Numerics.Complex[] Vector(string deckVector, string what)
            => [.. parts.SelectMany(plot => plot.Find(deckVector) is { } rv ? plot.Complex![rv.Index]
             : throw new InvalidOperationException(AcDiagnostics.ExternalMissing(who, tag, $"the vector {deckVector} ({what})", Last()).Render()))];

        bool Has(string v) => parts.All(p => p.Find(v) is not null);
        var rec = Reported(nl, deck, Has);
        var byNet = deck.Saved.Where(s => s.Vector.StartsWith("v(", StringComparison.OrdinalIgnoreCase))
                              .GroupBy(s => s.CircuitRf, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Vector, StringComparer.Ordinal);
        int nf = freq.Length, nn = rec.Length;
        var v = new System.Numerics.Complex[nf * nn];
        for (int k = 0; k < nn; k++)
        {
            var col = byNet.TryGetValue(rec[k].name, out var dv) ? Vector(dv, $"net {rec[k].name}")
                      : throw new InvalidOperationException(AcDiagnostics.ExternalMissing(who, "the deck", $"a voltage of net {rec[k].name}", "it saves none").Render());
            for (int f = 0; f < nf; f++) v[f * nn + k] = col[f];
        }
        var probes = ReportedProbes(nl, deck, Has);
        var byPath = deck.Saved.Where(s => s.Vector.StartsWith("i(", StringComparison.OrdinalIgnoreCase))
                               .ToDictionary(s => s.CircuitRf, s => s.Vector, StringComparer.Ordinal);
        System.Numerics.Complex[]? iv = null;
        if (probes.Length > 0)
        {
            iv = new System.Numerics.Complex[nf * probes.Length];
            for (int k = 0; k < probes.Length; k++)
            {
                var col = byPath.TryGetValue(probes[k].InstancePath, out var dv) ? Vector(dv, $"IProbe {probes[k].InstancePath}")
                          : throw new InvalidOperationException(AcDiagnostics.ExternalMissing(who, "the deck", $"a current of {probes[k].InstancePath}", "it saves none").Render());
                for (int f = 0; f < nf; f++) iv[f * probes.Length + k] = col[f];
            }
        }
        double[]? op = null;
        if (opPlot is not null)
        {
            op = new double[nn];
            for (int k = 0; k < nn; k++)
                if (byNet.TryGetValue(rec[k].name, out var dv) && opPlot.RealOf(dv) is { Length: > 0 } r) op[k] = r[0];
        }

        var ds = SParameterEngine.PackAc(nl, freq, [.. rec.Select(r => r.name)], v, [.. probes.Select(c => c.InstancePath)], iv, op);
        AddProvenance(ds, run.Provenance);
        return ds;
    }

    // ── DC, S-parameters ─────────────────────────────────────────────────

    /// <summary>ngspice's command line. <c>-n</c> leaves the user's own start-up file out, so a compatibility mode the deck needs is stated here.</summary>
    private static string[] Arguments(SpiceDeck deck, string rawPath, string deckPath) =>
        [.. new[] { "-b", "-n" }, .. deck.Compatibility is { } mode ? ["-D", $"ngbehavior={mode}"] : Array.Empty<string>(), "-r", rawPath, deckPath];

    /// <summary>The recorded nodes the run has a voltage for: every one of the bench's own, and those inside a SPICE part given to ngspice as it
    /// is that ngspice reported too.</summary>
    private static (string name, int row)[] Reported(ElaboratedNetlist nl, SpiceDeck deck, Func<string, bool> has)
    {
        var vector = deck.Saved.Where(s => deck.Inner.Contains(s.CircuitRf)).GroupBy(s => s.CircuitRf, StringComparer.Ordinal)
                               .ToDictionary(g => g.Key, g => g.First().Vector, StringComparer.Ordinal);
        return [.. TransientEngine.RecordedNodes(nl).Where(r => !vector.TryGetValue(r.name, out var v) || has(v))];
    }

    private static ElaboratedComponent[] ReportedProbes(ElaboratedNetlist nl, SpiceDeck deck, Func<string, bool> has)
    {
        var vector = deck.Saved.Where(s => s.Vector.StartsWith("i(", StringComparison.OrdinalIgnoreCase) && deck.Inner.Contains(s.CircuitRf))
                               .ToDictionary(s => s.CircuitRf, s => s.Vector, StringComparer.Ordinal);
        return [.. nl.Components.Where(c => c.Model is IProbeModel && c.Nodes.Length >= 2)
                                .Where(c => !vector.TryGetValue(c.InstancePath, out var v) || has(v))];
    }

    /// <summary>The first error ngspice printed, with the line after a heading that ends in a colon; null when it printed none.
    /// Its last line is only "fatal error in ngspice".</summary>
    internal static string? Why(string stdout, string stderr)
    {
        foreach (string text in new[] { stderr, stdout })
        {
            var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            int k = lines.FindIndex(l => l.StartsWith("Error", StringComparison.OrdinalIgnoreCase)
                                         && !l.StartsWith("ERROR: fatal error", StringComparison.Ordinal));
            if (k >= 0) return lines[k].EndsWith(':') && k + 1 < lines.Count ? $"{lines[k]} {lines[k + 1]}" : lines[k];
        }
        return null;
    }

    /// <summary>What one run of ngspice left: its deck, its plots, and what it said.</summary>
    private sealed record DeckRun(SpiceDeck Deck, IReadOnlyList<RawPlot> Plots, string Tag, string Dir, string Last, IReadOnlyList<string> Provenance);

    /// <summary>Writes the deck of <paramref name="request"/> (an AC, a DC or an S-parameter analysis), runs ngspice on it and reads every plot back.
    /// Nothing found, a refused element, an exit code or an unreadable rawfile is a failed run, never a native one.</summary>
    private static DeckRun RunDeck(SpiceDeckRequest request, string who, ElaboratedNetlist nl, string? outputDirectory, RunControl? control)
    {
        var program = Locate() ?? throw new InvalidOperationException($"{who}: {NotFound}");
        control?.ThrowIfCancellationRequested();
        if (LimitCheck.For(nl) is not null)
            nl.AddWarningOnce("limits.not-checked:ngspice", LimitCheck.NotChecked(who, "a run by the external solver is not read for them").Render());

        var deck = SpiceDeckWriter.Write(request with { Fits = new TransientSpiceFits(), SnpModels = SnpModelSource.Current, Cancel = control?.Token ?? default });
        if (deck.Text is not { } text)
            throw new InvalidOperationException(
                $"{who}: the SPICE dialect has no exact translation of {deck.Refusals.Count} element{(deck.Refusals.Count == 1 ? "" : "s")}, " +
                "so ngspice was not run: " + string.Join("; ", deck.Refusals.Select(r => r.Message)));

        string dir = ScratchFolder(outputDirectory, request.Target.Name);
        string deckPath = Path.Combine(dir, "deck" + SpiceDeckWriter.Extension);
        string rawPath = Path.Combine(dir, "out.raw");
        File.WriteAllText(deckPath, text, new UTF8Encoding(false));
        foreach (var i in deck.Includes) File.WriteAllText(Path.Combine(dir, i.FileName), i.Text, new UTF8Encoding(false));
        foreach (var f in deck.Files) File.Copy(f.SourcePath, Path.Combine(dir, f.FileName), overwrite: true);
        File.WriteAllText(Path.Combine(dir, "names.txt"), MapText(deck), new UTF8Encoding(false));

        string tag = $"ngspice {program.Version}";
        var (exit, stdout, stderr) = Execute(program.Path, Arguments(deck, rawPath, deckPath), dir, control, Path.Combine(dir, "ngspice.log"));
        var said = stderr.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToList();
        foreach (var line in said) nl.AddNoteOnce($"ngspice-msg:{line}", $"{tag}: {line}");
        string last = Why(stdout, stderr) ?? (said.Count > 0 ? said[^1] : stdout.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0)) ?? "it printed nothing";
        if (exit != 0) throw new InvalidOperationException(NgspiceDiagnostics.Exit(who, tag, exit, last, dir).Render());
        if (!File.Exists(rawPath)) throw new InvalidOperationException(NgspiceDiagnostics.Missing(who, tag, "rawfile", last, dir).Render());
        foreach (string w in deck.Warnings) nl.AddWarningOnce($"ngspice-warn:{w}", w);
        if (deck.Files.Count > 0) ReadTouchstoneMessages(stdout, who, tag, dir, nl);

        IReadOnlyList<RawPlot> plots;
        try { plots = RawFileReader.Read(rawPath); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or FormatException or OverflowException)
        {
            throw new InvalidOperationException(NgspiceDiagnostics.Unreadable(who, tag, ex.Message, dir).Render());
        }
        nl.AddNoteOnce($"ngspice-ran:{request.Target.Name}", $"{who} was solved by {tag} ({program.Path}); its deck: {deckPath}");
        foreach (var (_, sentence) in deck.Fits) nl.AddNoteOnce($"ngspice-fit:{sentence}", sentence);
        return new DeckRun(deck, plots, tag, dir, last, ProvenanceOf(program, deckPath, deck));
    }

    /// <summary>What ngspice says of a Touchstone file it reads goes to its standard output with exit code 0, whatever became of the file: one it could
    /// not open or found no option line in is a failed run, and anything else is a file it misread.</summary>
    private static void ReadTouchstoneMessages(string stdout, string who, string tag, string dir, ElaboratedNetlist nl)
    {
        foreach (string message in stdout.Split('\n').Where(l => l.Contains("Message:", StringComparison.Ordinal))
                                          .Select(l => l[(l.IndexOf("Message:", StringComparison.Ordinal) + 8)..].Trim()).Distinct())
        {
            if (message.StartsWith("Ignoring noise parameters", StringComparison.Ordinal)) continue;     // said by the deck's own warning
            if (message.StartsWith("Can not open", StringComparison.Ordinal) || message.StartsWith("No option line", StringComparison.Ordinal)
                || message.StartsWith("Error", StringComparison.Ordinal))
                throw new InvalidOperationException(NgspiceDiagnostics.Touchstone(who, tag, message, dir).Render());
            nl.AddWarningOnce($"ngspice-touchstone:{message}", WrongResult.Say($"{tag} misread a Touchstone file: {message}"));
        }
    }

    /// <summary>The DC analysis <paramref name="a"/> on ngspice (<c>.op</c>), in the native run's cubes.</summary>
    public static DataSet RunDc(DcAnalysis a, ElaboratedNetlist nl, string? outputDirectory, RunControl? control = null, string benchName = "", string version = "")
    {
        var ds = DcResultPacker.Pack(SolveDc(a, nl, outputDirectory, control, benchName, version, out var provenance), nl);
        AddProvenance(ds, provenance);
        return ds;
    }

    /// <summary>The same as the DC engine's own result: every node, and every IProbe's current.</summary>
    public static NonlinearDcEngine.DcResult SolveDc(DcAnalysis a, ElaboratedNetlist nl, string? outputDirectory, RunControl? control, string benchName,
                                                     string version, out IReadOnlyList<string> provenance)
    {
        string who = $"DC '{a.Name}'";
        var run = RunDeck(SpiceDeckRequest.ForDc(nl, a, benchName, version), who, nl, outputDirectory, control);
        var plot = run.Plots.LastOrDefault(pl => pl.Plotname.Contains("operating", StringComparison.OrdinalIgnoreCase))
                   ?? throw new InvalidOperationException(NgspiceDiagnostics.Missing(who, run.Tag, "operating point", run.Last, run.Dir).Render());
        var nodeV = new double[Math.Max(0, nl.Nodes.Count - 1)];
        for (int i = 0; i < nodeV.Length; i++)
            // a net inside a SPICE part ngspice read itself may have no counterpart there: no value, never 0 V
            if (plot.RealOf(run.Deck.InnerNet(nl.Nodes.NameOf(i + 1)) is { } inner ? inner : $"v({run.Deck.Names.Net(nl.Nodes.NameOf(i + 1))})") is { Length: > 0 } v)
                nodeV[i] = v[0];
            else if (run.Deck.InnerNet(nl.Nodes.NameOf(i + 1)) is not null) nodeV[i] = double.NaN;
        var probes = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var ec in nl.Components.Where(c => c.Model is IProbeModel))
            if (plot.RealOf(run.Deck.InnerNet(ec.InstancePath, "i(v.") ?? $"i({run.Deck.Names.Instance(ec.InstancePath, 'V')})") is { Length: > 0 } iv) probes[ec.InstancePath] = iv[0];
        provenance = run.Provenance;
        return new NonlinearDcEngine.DcResult(nodeV, converged: true, iters: 0, residual: 0, new NonlinearDcEngine.ConvergenceTrace(), probes);
    }

    /// <summary>
    /// The S-parameter analysis <paramref name="a"/> on ngspice (<c>.sp</c>): <c>S</c> and <c>Z0</c>, and with its noise on the noise cubes. A sweep no
    /// one line can say is several, and ngspice writes a plot for each in the reverse of their order, so they are matched by their frequencies.
    /// </summary>
    public static DataSet RunSParam(SParameterAnalysis a, ElaboratedNetlist nl, string? outputDirectory, RunControl? control = null, string benchName = "", string version = "")
    {
        string who = $"S-parameter '{a.Name}'";
        var run = RunDeck(SpiceDeckRequest.ForSParam(nl, a, benchName, version), who, nl, outputDirectory, control);
        var ports = VacaskRunner.Ports(nl);
        int n = ports.Count;
        InvalidOperationException Missing(string what) => new(NgspiceDiagnostics.Missing(who, run.Tag, what, run.Last, run.Dir).Render());

        var pieces = run.Deck.SweepPieces;
        double[] freq = [.. pieces.SelectMany(p => p)];
        var parts = InOrder(run.Plots, "SP ", pieces) ?? throw Missing("S-parameters of a part of the sweep");
        var mats = new Mat<Complex>[freq.Length];
        int at = 0;
        foreach (var (plot, piece) in parts.Zip(pieces))
        {
            var sv = new Complex[n, n][];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++) sv[i, j] = plot.Find($"S_{i + 1}_{j + 1}") is { } rv ? plot.Complex![rv.Index] : throw Missing($"vector S_{i + 1}_{j + 1}");
            for (int f = 0; f < piece.Length; f++, at++)
            {
                mats[at] = new Mat<Complex>(n, n);
                for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) mats[at][i, j] = sv[i, j][f];
            }
        }

        var z0 = ports.Select(p => p.Z0).ToArray();
        var ds = DataSetBuilder.FromSnp(new SNP(freq, mats, MatrixType.S, MatrixFormat.RI, z0[0]));
        ds.Add("Z0", DataSetBuilder.BuildZ0Cube(z0));
        if (a.Noise)
        {
            var density = NoiseDensities(run, freq.Length, Missing);
            VacaskRunner.AddNoiseCubes(ds, freq, mats, z0, tag => density[tag]);
        }
        int[] nums = [.. ports.Select(p => p.Num)];
        if (!nums.Select((x, k) => x == k + 1).All(b => b) && nums.Distinct().Count() == nums.Length)
            foreach (string cube in new[] { "S", "Z0", "Cs" })
                if (ds.Contains(cube)) ds.Add(cube, DataSetBuilder.WithPortNumbers(ds[cube], nums));
        AddProvenance(ds, run.Provenance);
        return ds;
    }

    /// <summary>The complex plot of each part of a sweep, in the sweep's order (ngspice writes them in its reverse), or null where one is missing.</summary>
    private static List<RawPlot>? InOrder(IReadOnlyList<RawPlot> plots, string kind, IReadOnlyList<double[]> pieces)
    {
        var left = plots.Where(pl => pl.Plotname.StartsWith(kind, StringComparison.OrdinalIgnoreCase) && pl.IsComplex).ToList();
        var found = new List<RawPlot>();
        foreach (var piece in pieces)
        {
            if (left.FirstOrDefault(pl => SameGrid(FrequencyOf(pl), piece)) is not { } plot) return null;
            left.Remove(plot);
            found.Add(plot);
        }
        return found;
    }

    private static double[] FrequencyOf(RawPlot plot) => plot.RealOf("frequency") ?? [];

    /// <summary>ngspice steps a grid by adding or multiplying, so its points sit within rounding of the ones asked for.</summary>
    private static bool SameGrid(double[] got, double[] asked) =>
        got.Length == asked.Length && got.Zip(asked, (x, y) => Math.Abs(x - y) <= 1e-6 * Math.Max(Math.Abs(y), 1e-3)).All(b => b);

    /// <summary>Each noise output's density in V²/Hz over the whole sweep, by its tag. ngspice names no noise plot; the first output written is a
    /// resistor of known density, so where it comes back says whether the plots are in the lines' order or its reverse.</summary>
    private static Dictionary<string, double[]> NoiseDensities(DeckRun run, int points, Func<string, InvalidOperationException> missing)
    {
        var plots = run.Plots.Where(pl => pl.Plotname.Contains("Noise Spectral Density", StringComparison.OrdinalIgnoreCase)).ToList();
        var (tags, pieces) = (run.Deck.NoiseTags, run.Deck.SweepPieces);
        if (plots.Count != tags.Count * pieces.Count) throw missing($"noise plot for each of its {tags.Count * pieces.Count} noise lines ({plots.Count} found)");
        double[] Of(RawPlot p) => [.. (p.RealOf("onoise_spectrum") ?? throw missing("vector onoise_spectrum")).Select(v => v * v)];
        double known = 4 * Temperature.Boltzmann * Temperature.NominalK;
        bool IsMark(int first) => Enumerable.Range(first, pieces.Count).All(k => Of(plots[k]).All(d => Math.Abs(d / known - 1) < 1e-3));
        if (IsMark(plots.Count - pieces.Count)) plots.Reverse();
        else if (!IsMark(0)) throw missing("noise plot in an order that can be told");
        var result = new Dictionary<string, double[]>(StringComparer.Ordinal);
        for (int t = 0; t < tags.Count; t++)
        {
            var all = new List<double>(points);
            for (int k = 0; k < pieces.Count; k++)
            {
                var plot = plots[t * pieces.Count + k];
                if (!SameGrid(FrequencyOf(plot), pieces[k])) throw missing($"noise of a part of the sweep ({tags[t]})");
                all.AddRange(Of(plot));
            }
            result[tags[t]] = [.. all];
        }
        return result;
    }

    /// <summary>The run's record: the program, the deck, and how each S-parameter block was written into it.</summary>
    private static IReadOnlyList<string> ProvenanceOf(NgspiceProgram program, string deckPath, SpiceDeck deck) =>
        [$"Ngspice.Version = {program.Version}", $"Ngspice.Deck = {deckPath}", .. deck.Touchstone.Select(u => $"Ngspice.Touchstone = {u.Record}")];

    /// <summary>Puts a run's record into a DataSet of it.</summary>
    public static void AddProvenance(DataSet ds, IReadOnlyList<string> record)
    {
        string[] lines = [.. record];
        ds.Add(ProvenanceCube, new DataCube([new Axis("field", [.. Enumerable.Range(0, lines.Length).Select(i => (double)i)], "", lines)],
                                            [.. Enumerable.Range(0, lines.Length).Select(i => (double)i)]));
    }

    /// <summary>The DataSet of the run: the native run's cubes from ngspice's points.</summary>
    private static DataSet Pack(TransientParams p, ElaboratedNetlist nl, SpiceDeck deck, RawPlot plot, string who, string tag, Func<string> last)
    {
        double[] t = plot.RealOf("time") ?? throw new TransientRefusedException($"{who}: {tag}'s rawfile has no time vector: {last()}");
        // ngspice may mark a point's time negative in some builds' padding; the magnitude is the time
        for (int k = 0; k < t.Length; k++) t[k] = Math.Abs(t[k]);
        if (t.Length == 0) throw new TransientRefusedException($"{who}: {tag}'s rawfile has no points: {last()}");

        double[] Vector(string deckVector, string what)
            => plot.RealOf(deckVector) ?? throw new TransientRefusedException(
                $"{who}: {tag}'s rawfile has no vector {deckVector} ({what}): {last()}");

        bool Has(string v) => plot.RealOf(v) is not null;
        var rec = Reported(nl, deck, Has);
        var byNet = deck.Saved.Where(s => s.Vector.StartsWith("v(", StringComparison.OrdinalIgnoreCase))
                              .GroupBy(s => s.CircuitRf, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Vector, StringComparer.Ordinal);
        var nodeVec = rec.Select(r => byNet.TryGetValue(r.name, out var v) ? Vector(v, $"net {r.name}")
                                      : throw new TransientRefusedException($"{who}: the deck saves no voltage of net {r.name}.")).ToArray();

        var probes = ReportedProbes(nl, deck, Has);
        var byPath = deck.Saved.Where(s => s.Vector.StartsWith("i(", StringComparison.OrdinalIgnoreCase))
                               .ToDictionary(s => s.CircuitRf, s => s.Vector, StringComparer.Ordinal);
        var probeVec = probes.Select(c => byPath.TryGetValue(c.InstancePath, out var v) ? Vector(v, $"IProbe {c.InstancePath}")
                                         : throw new TransientRefusedException($"{who}: the deck saves no current of {c.InstancePath}.")).ToArray();
        // the probe's first net, a recorded net (RecordedNodes adds it)
        var probeNodeCol = probes.Select(c => c.Nodes[0] > 0 ? Array.FindIndex(rec, r => r.row == c.Nodes[0] - 1) : -1).ToArray();

        int nRec = rec.Length, nPr = probes.Length;
        double[] Point(int k)
        {
            var s = new double[nRec + nPr];
            for (int i = 0; i < nRec; i++) s[i] = nodeVec[i][k];
            // the dialect's branch current through a source flows from its positive node to its negative inside the source: the
            // IProbe is written as a zero-volt source from its first net to its second, so that is circuitRF's own direction
            for (int i = 0; i < nPr; i++) s[nRec + i] = probeVec[i][k];
            return s;
        }

        var tOut = TransientEngine.OutputGrid(p, who);
        // a rawfile that stops short of Stop (a run ngspice ended early with exit 0) was padded flat to Stop by Resample, and every
        // measure over the tail read the last point
        if (t[^1] < tOut[^1] * (1 - 1e-6))
            throw new TransientRefusedException(string.Create(CultureInfo.InvariantCulture,
                $"{who}: {tag}'s rawfile ends at {t[^1]:G6} s, short of Stop ({tOut[^1]:G6} s): {last()}"));
        var outVals = Resample(t, Point, tOut);
        var result = new TransientRunResult
        {
            Time = tOut, NodeNames = [.. rec.Select(r => r.name)], ProbeNames = [.. probes.Select(c => c.InstancePath)],
            V = [.. outVals.Select(s => s[..nRec])], I = [.. outVals.Select(s => s[nRec..])],
            P = [.. outVals.Select(s => Enumerable.Range(0, nPr).Select(i => (probeNodeCol[i] >= 0 ? s[probeNodeCol[i]] : 0) * s[nRec + i]).ToArray())],
            VProbe = [.. outVals.Select(s => Enumerable.Range(0, nPr).Select(i => probeNodeCol[i] >= 0 ? s[probeNodeCol[i]] : 0).ToArray())],
            // ngspice's first point is the run's starting state (its operating point, or the held values under uic)
            OpV = Point(0)[..nRec],
            StepTime = p.SaveSteps ? (double[])t.Clone() : null,
            StepV = p.SaveSteps ? [.. Enumerable.Range(0, t.Length).Select(k => Point(k)[..nRec])] : null,
            AcceptedSteps = Math.Max(0, t.Length - 1),
            MaxStepS = p.MaxStepS,
        };
        var ds = TransientRunner.Pack(result, nl);
        // the native solver's own counters mean nothing here; the accepted steps are ngspice's points
        foreach (string c in new[] { "Tran.RejectedSteps", "Tran.NewtonIterations", "Tran.Factorizations", "Tran.DeviceEvaluations", "__TranMaxStep_s" })
            ds.RemoveFromGroup(DataSet.DefaultGroup, c);
        return ds;
    }

    /// <summary>Each output time's values from the points (<paramref name="t"/>, <paramref name="point"/>), through the native
    /// engine's interpolation: quadratic through the three points ending at the first at or after it, linear on the first interval
    /// and where two points share a time (a breakpoint), the first point's value before it.</summary>
    internal static double[][] Resample(double[] t, Func<int, double[]> point, double[] tOut)
    {
        var o = new double[tOut.Length][];
        int k = 0;   // the first point at or after tOut[j]
        for (int j = 0; j < tOut.Length; j++)
        {
            double tj = tOut[j];
            while (k < t.Length - 1 && t[k] < tj * (1 - 1e-12) - 1e-300) k++;
            if (k == 0 || tj <= t[0]) { o[j] = point(0); continue; }
            // past the last point — by more than the tolerance the search above used: a grid point a rounding error above a recorded one (a source's
            // breakpoint on the output grid, t = 1.0000000000000002e-9 against 1e-9) is that recorded point, not the end of the record
            if (t[k] < tj * (1 - 1e-12) - 1e-300) { o[j] = point(t.Length - 1); continue; }
            double[]? s0 = k >= 2 && t[k - 2] < t[k - 1] ? point(k - 2) : null;
            o[j] = TransientEngine.Interpolate(tj, k >= 2 ? t[k - 2] : 0, s0, t[k - 1], point(k - 1), t[k], point(k));
        }
        return o;
    }

    /// <summary>The scratch folder of one run: <c>ngspice/&lt;analysis&gt;-&lt;time&gt;</c> under the output directory.</summary>
    private static string ScratchFolder(string? outputDirectory, string analysis)
    {
        string root = outputDirectory is { Length: > 0 } ? Path.Combine(outputDirectory, "ngspice") : Path.Combine(Path.GetTempPath(), "circuitrf-ngspice");
        string safe = new string((analysis.Length > 0 ? analysis : "tran").Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').ToArray());
        string dir = Path.Combine(root, $"{safe}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string MapText(SpiceDeck deck)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# deck name = circuitRF name");
        foreach (var (net, d) in deck.Names.Nets) sb.Append("net ").Append(d).Append(" = ").AppendLine(net);
        foreach (var (path, d) in deck.Names.Instances) sb.Append("instance ").Append(d).Append(" = ").AppendLine(path);
        foreach (var (v, c) in deck.Saved) sb.Append("vector ").Append(v).Append(" = ").AppendLine(c);
        return sb.ToString();
    }

    /// <summary>Runs ngspice to its end, or kills it (and everything it started) on cancel. Its output is written to
    /// <paramref name="logPath"/> as it arrives.</summary>
    private static (int Exit, string Stdout, string Stderr) Execute(string program, IReadOnlyList<string> args, string dir,
                                                                    RunControl? control, string logPath)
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
            throw new TransientRefusedException($"ngspice at '{program}' could not be started: {ex.Message}");
        }
        // never outlive circuitRF
        EventHandler onExit = (_, _) => Kill(proc);
        AppDomain.CurrentDomain.ProcessExit += onExit;
        try
        {
            proc.StandardInput.Close();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            control?.BeginStage("ngspice");
            while (!proc.WaitForExit(50))
            {
                if (control is { } c && (c.Token.IsCancellationRequested || c.StopRequested))
                {
                    Kill(proc);
                    proc.WaitForExit();
                    throw new OperationCanceledException("the ngspice run was cancelled", c.Token);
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
