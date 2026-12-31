using CircuitRF.Engine;
using CircuitRF.Core.Design;
using CircuitRF.Design.Circuit;
using RfCore.Data;
using RfCore.Export;

namespace CircuitRF.Cli;

/// <summary>
/// <c>circuitrf dpd &lt;path.cnl|path.csch&gt;</c> — a bench's predistortion analyses, headless (docs/design/dpd.md §7).
///
/// <para><b>It owns no simulation.</b> The run is <see cref="CircuitEvaluation.Execute"/>, which dispatches the DPD runner exactly as
/// Simulate does. <c>--key Key=value</c> (repeatable) REPLACES that key of the directive (cli.md §5), so the run is the GUI's run of
/// the edited bench; <c>--set</c> overrides a global before elaboration.</para>
///
/// <para>stdout carries both states (no DPD, DPD) of every dpd analysis: output power, gain, efficiency, ACLR, EVM and NMSE; the
/// spectra, AM-AM / AM-PM, CCDF, iteration log and coefficients are in <c>-o</c>'s file.</para>
///
/// <para><b>Exit codes:</b> 0 ran · 1 refused or failed · 130 cancelled.</para>
/// </summary>
internal static class Dpd
{
    private const string Verb = "dpd";

    /// <summary>A run takes from minutes to hours: its notes as they are known, and every half minute how far it is, how long is
    /// left and how many steps had to be retaken, to stderr.</summary>
    private static RunControl Watched(HashSet<string> said)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string stage = "";
        double began = 0, last = -1000;
        object gate = new();
        void Show(RunProgress p)
        {
            lock (gate)
            {
                double now = clock.Elapsed.TotalSeconds;
                if (p.Stage != stage) (stage, began, last) = (p.Stage, now, now);
                if (p.StageTotal <= 0 || p.StageCompleted <= 0 || now - last < 30) return;
                last = now;
                double part = Math.Min(1, (double)p.StageCompleted / p.StageTotal);
                Console.Error.WriteLine($"[circuitRF] {p.Stage}: {100 * part:0.0} %, about {(now - began) * (1 - part) / part / 60:0} min left{(p.StageDetail.Length > 0 ? ", " + p.StageDetail : "")}");
            }
        }
        return new RunControl
        {
            Progress = new Inline(Show), MinReportIntervalMs = 1000,
            Notes = n => { lock (gate) if (said.Add(n.Text)) Console.Error.WriteLine($"[circuitRF] {n.Text}"); },
        };
    }

    private sealed class Inline(Action<RunProgress> a) : IProgress<RunProgress>
    {
        public void Report(RunProgress value) => a(value);
    }

    public static int Run(string[] args)
    {
        string? input = null, output = null;
        var names = new List<string>();
        var sets = new List<(string Name, string Expr)>();
        var keys = new List<KeyValuePair<string, string>>();
        bool all = false, force = false;
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            bool hasValue = i + 1 < args.Length;
            switch (a)
            {
                case "-a" or "--analysis" when hasValue: names.Add(args[++i]); break;
                case "-o" or "--output" or "--export" when hasValue: output = args[++i]; break;
                case "--all": all = true; break;
                case "--force": force = true; break;
                case "--key" when hasValue:
                {
                    string kv = args[++i];
                    int eq = kv.IndexOf('=');
                    if (eq <= 0 || !DpdAnalysis.IsKey(kv[..eq].Trim())) return JsonRun.Fail(CliDiagnostics.SetMalformed(Verb, kv));
                    keys.Add(new(kv[..eq].Trim(), kv[(eq + 1)..].Trim()));
                    break;
                }
                case "--set" when hasValue:
                {
                    string kv = args[++i];
                    int eq = kv.IndexOf('=');
                    if (eq <= 0) return JsonRun.Fail(CliDiagnostics.SetMalformed(Verb, kv));
                    sets.Add((kv[..eq].Trim(), kv[(eq + 1)..].Trim()));
                    break;
                }
                default:
                    if (a.StartsWith('-')) return JsonRun.Fail(CliDiagnostics.RunUnknownOption(Verb, a));
                    if (input is not null) return JsonRun.Fail(CliDiagnostics.RunMultipleInputs(Verb, a));
                    input = a;
                    break;
            }
        }
        if (input is null)
        {
            int code = JsonRun.Fail(CliDiagnostics.InputRequired(Verb, ".cnl or .csch"));
            Console.Error.WriteLine("Usage: circuitrf dpd <file.cnl|.csch> [-a name]... [--set var=expr]... [--key Key=value]... [--all] [--force] [-o out.{mat,npy,txt}]");
            return code;
        }
        JsonRun.InputPath = input;
        if (!File.Exists(input)) return JsonRun.Fail(CliDiagnostics.FileNotFound(input));
        var kind = DocumentKinds.Classify(input);
        if (kind is not (DocumentKind.Netlist or DocumentKind.Schematic))
            return JsonRun.Fail(CliDiagnostics.RunWrongDocumentKind(Verb, input, DocumentKinds.Name(kind)));

        string full = Path.GetFullPath(input);
        var circuit = kind == DocumentKind.Schematic
            ? CircuitSource.PrepareSchematic(full)
            : PreparedCircuit.FromFile(full, Path.GetDirectoryName(full));
        if (circuit.ReadError is { } readError || circuit.Tb is not { } tb)
            return JsonRun.Fail(CliDiagnostics.RunFailed(circuit.ReadError ?? "the design could not be read"));

        var dpds = tb.Analyses.OfType<DpdAnalysis>().Where(t => t.Enabled).Select(t => t.Name).ToList();
        if (names.Count == 0) names = dpds;
        if (names.Count == 0)
            return JsonRun.Fail(CliDiagnostics.NoAnalysis(Verb, "the design declares no enabled dpd analysis (analysis <name> type=dpd ...)."));
        foreach (string n in names)
            if (!dpds.Contains(n, StringComparer.OrdinalIgnoreCase)
                && !(tb.Analyses.FirstOrDefault(a => a.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) is { Enabled: true } named
                     && ChainSelector.BaseOfChain(named, tb) is DpdAnalysis { Enabled: true }))
                return JsonRun.Fail(CliDiagnostics.NoAnalysis(Verb, $"'{n}' is not an enabled dpd analysis of this design" +
                                                                   (dpds.Count > 0 ? $" (it has {string.Join(", ", dpds)})." : ".")));
        if (keys.Count > 0)
            for (int i = 0; i < tb.Analyses.Count; i++)
                if (tb.Analyses[i] is DpdAnalysis d && Requested(d))
                    tb.Analyses[i] = d.With(keys);

        // a dpd named directly, or the one at the base of a named sweep's chain
        bool Requested(DpdAnalysis d) => names.Any(n => n.Equals(d.Name, StringComparison.OrdinalIgnoreCase)
            || (tb.Analyses.FirstOrDefault(a => a.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) is { } named
                && ReferenceEquals(ChainSelector.BaseOfChain(named, tb), d)));
        foreach (var (name, expr) in sets) Console.Error.WriteLine($"[circuitRF] set {name} = {expr}");
        foreach (var kv in keys) Console.Error.WriteLine($"[circuitRF] dpd {kv.Key} = {kv.Value}");
        JsonRun.AllCubes = all;
        JsonRun.InlineCubeLimit = 10_000;

        var said = new HashSet<string>();
        var request = new CircuitEvaluationRequest { Sets = sets, Analyses = names, Control = RunHost.Control ?? Watched(said), Measurements = true };
        // --force answers what the run asks, as `em --force` does; a plugin's host answers for itself
        request.Control!.Confirm = force ? _ => true : RunHost.AskRun;
        var plan = CircuitEvaluation.Plan(circuit, request);
        foreach (string line in plan.Lines) Console.Error.WriteLine($"[circuitRF] {line}");
        var result = CircuitEvaluation.Execute(plan, request.Control, request.Measurements, [], null);
        if (plan.Notes.Count > 0) result = result.WithLeadingNotes(plan.Notes);
        foreach (string w in result.Warnings.Where(w => !said.Contains(w))) Console.Error.WriteLine($"[circuitRF] {w}");
        if (result.Status == RunStatus.Cancelled) return 130;
        if (result.Status != RunStatus.Success || result.Results.Count == 0)
            return JsonRun.Fail(CliDiagnostics.RunFailed(result.StatusMessage));
        foreach (string note in result.Notes) Console.WriteLine(note);

        var grouped = result.GroupedResults ?? new DataSet();
        foreach (string group in grouped.Groups)
        {
            var cubes = grouped.CubesIn(group).ToDictionary(kv => kv.Key, kv => kv.Value);
            Console.WriteLine();
            Console.WriteLine($"{group}:");
            foreach (string c in new[] { "Pin_dBm", "Pavg_dBm", "Gt_dB", "DE_pct", "ACLR", "EVM_pct", "NMSE_dB", "PAPR_dB", "ACPR1_iter", "DpdCoeffs", "DpdPcomp_dBm", "DpdPeakShort_dB" })
                if (cubes.TryGetValue(c, out var cube)) CliEntry.PrintCube($"  {c}", cube, 24, false);
            if (cubes.TryGetValue("Sweep", out var sweep)) CliEntry.PrintCube("  Sweep", sweep, 2000, false);
            if (group == DataSet.MeasurementsGroup)
                foreach (var (name, cube) in cubes) CliEntry.PrintCube($"  {name}", cube, 24, false);
        }
        JsonRun.Data = grouped;
        JsonRun.Analysis = string.Join(", ", names);
        var failed = result.Convergence.Where(c => c.Converged == false && c.Detail is not null).Select(c => $"'{c.Name}': {c.Detail}").ToList();
        if (failed.Count > 0) return JsonRun.Fail(CliDiagnostics.RunFailed(string.Join("; ", failed)));

        if (output is not null)
        {
            var format = CliEntry.FormatFromExtension(output);
            CliEntry.EnsureOutputDirectory(output);
            DataSetExporter.Export(grouped, output, format, new ExportOptions(Format: format));
            Console.WriteLine($"Wrote {output}");
            JsonRun.AddOutput(JsonRun.KindOf(output), output);
        }
        return 0;
    }
}
