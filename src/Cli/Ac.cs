using System.Globalization;
using System.Numerics;
using CircuitRF.Engine;
using CircuitRF.Core.Design;
using CircuitRF.Design.Circuit;
using RfCore.Data;
using RfCore.Export;

namespace CircuitRF.Cli;

/// <summary>
/// <c>circuitrf ac &lt;path.cnl|path.csch&gt;</c> — a bench's AC analyses, headless (brief VCK-4; <c>cli.md</c> §46).
///
/// <para><b>It owns no simulation.</b> The run is <see cref="CircuitEvaluation.Execute"/>, which dispatches the AC analysis exactly as
/// Simulate does, and promotes a named analysis inside a <c>parametric_sweep</c> to the sweep. <c>--start</c>, <c>--stop</c>,
/// <c>--points</c>, <c>--log</c> and <c>--solver</c> REPLACE the directive (§5), so the run is the GUI's run of the edited bench;
/// <c>--set</c> overrides a global before elaboration.</para>
///
/// <para>stdout carries, per recorded net and IProbe, the response at the first and the last frequency and its peak (dB for a net,
/// dB re 1 A for a probe); the complex vectors are in <c>-o</c>'s file.</para>
///
/// <para><b>Exit codes:</b> 0 ran · 1 refused or failed (no stimulus, an operating point that did not converge) · 130 cancelled.</para>
/// </summary>
internal static class Ac
{
    private const string Verb = "ac";

    public static int Run(string[] args)
    {
        string? input = null, output = null, start = null, stop = null, points = null, solver = null;
        bool? log = null;
        var names = new List<string>();
        var sets = new List<(string Name, string Expr)>();
        bool all = false;
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            bool hasValue = i + 1 < args.Length;
            switch (a)
            {
                case "-a" or "--analysis" when hasValue: names.Add(args[++i]); break;
                case "-o" or "--output" or "--export" when hasValue: output = args[++i]; break;
                case "--start" when hasValue: start = args[++i]; break;
                case "--stop" when hasValue: stop = args[++i]; break;
                case "--points" or "--npts" when hasValue: points = args[++i]; break;
                case "--log": log = true; break;
                case "--linear": log = false; break;
                case "--solver" when hasValue: solver = args[++i]; break;
                case "--all": all = true; break;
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
            Console.Error.WriteLine("Usage: circuitrf ac <file.cnl|.csch> [-a name]... [--set var=expr]... [--start f] [--stop f] [--points n]");
            Console.Error.WriteLine("                    [--log|--linear] [--solver native|ngspice|vacask] [--all] [-o out.{mat,npy,txt}]");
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

        var acs = tb.Analyses.OfType<AcAnalysis>().Where(t => t.Enabled).Select(t => t.Name).ToList();
        if (names.Count == 0) names = acs;
        if (names.Count == 0)
            return JsonRun.Fail(CliDiagnostics.NoAnalysis(Verb, "the design declares no enabled AC analysis (analysis <name> type=ac Start=... Stop=... Points=...)."));
        foreach (string n in names)
            if (!acs.Contains(n, StringComparer.OrdinalIgnoreCase)
                && !(tb.Analyses.FirstOrDefault(a => a.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) is { Enabled: true } named
                     && ChainSelector.BaseOfChain(named, tb) is AcAnalysis { Enabled: true }))
                return JsonRun.Fail(CliDiagnostics.NoAnalysis(Verb, $"'{n}' is not an enabled AC analysis of this design" +
                                                                   (acs.Count > 0 ? $" (it has {string.Join(", ", acs)})." : ".")));

        int npts = 0;
        if (points is not null && !(int.TryParse(points, NumberStyles.Integer, CultureInfo.InvariantCulture, out npts) && npts >= 1))
            return JsonRun.Fail(CliDiagnostics.RunFailed($"--points must be a whole number of at least 1, not '{points}'."));

        // §5: an override replaces the directive, so every point of a sweep re-resolves it.
        if ((start ?? stop ?? points ?? solver) is not null || log is not null)
            for (int i = 0; i < tb.Analyses.Count; i++)
            {
                if (tb.Analyses[i] is not AcAnalysis t || !Requested(t)) continue;
                var f = t.Freq;
                var kindOf = log is null ? f.Kind : log.Value ? SweepKind.Log : SweepKind.Linear;
                // a value stated here is in Hz unless it carries its own unit (the expression engine's); the directive's units are replaced with it
                string s0 = start ?? f.StartExpr, s1 = stop ?? f.StopExpr;
                string u0 = start is null ? f.StartUnit : "Hz", u1 = stop is null ? f.StopUnit : "Hz";
                var spec = points is not null || f.Mode == FreqSpecMode.PointCount
                    ? new FrequencySpec(s0, s1, points is not null ? npts : f.NumPoints!.Value, kindOf, u0, u1)
                    : new FrequencySpec(s0, s1, f.StepExpr, kindOf, u0, u1, f.StepUnit);
                tb.Analyses[i] = t.With(t.Name, spec, solver);
            }
        foreach (var (name, expr) in sets) Console.Error.WriteLine($"[circuitRF] set {name} = {expr}");
        JsonRun.AllCubes = all;

        bool Requested(AcAnalysis t) => names.Any(n => n.Equals(t.Name, StringComparison.OrdinalIgnoreCase)
            || (tb.Analyses.FirstOrDefault(a => a.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) is { } named
                && ReferenceEquals(ChainSelector.BaseOfChain(named, tb), t)));
        JsonRun.InlineCubeLimit = 10_000;

        var request = new CircuitEvaluationRequest { Sets = sets, Analyses = names, Control = RunHost.Control, Measurements = true };
        var plan = CircuitEvaluation.Plan(circuit, request);
        foreach (string line in plan.Lines) Console.Error.WriteLine($"[circuitRF] {line}");
        var result = CircuitEvaluation.Execute(plan, request.Control, request.Measurements, [], null);
        if (plan.Notes.Count > 0) result = result.WithLeadingNotes(plan.Notes);
        foreach (string w in result.Warnings) Console.Error.WriteLine($"[circuitRF] warning: {w}");
        if (result.Status == RunStatus.Cancelled) return 130;
        if (result.Status != RunStatus.Success || result.Results.Count == 0)
            return JsonRun.Fail(CliDiagnostics.RunFailed(result.StatusMessage));
        foreach (string note in result.Notes) Console.WriteLine(note);

        var grouped = result.GroupedResults ?? new DataSet();
        foreach (string group in grouped.Groups)
        {
            Console.WriteLine();
            Console.WriteLine($"{group}:");
            var cubes = grouped.CubesIn(group).ToDictionary(kv => kv.Key, kv => kv.Value);
            Summarise(cubes, "V", "dB re 1 V");
            Summarise(cubes, "I", "dB re 1 A");
            if (group == DataSet.MeasurementsGroup)
                foreach (var (name, cube) in cubes)
                    CliEntry.PrintCube($"  {name}", cube, 24, false);
        }
        foreach (string e in result.Errors.Where(e => e.StartsWith("measurements:", StringComparison.Ordinal)))
            Console.Error.WriteLine($"[circuitRF] warning: {e}");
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

    /// <summary>One line per signal of a [freq, signal] cube: its level at the first and at the last frequency and where it peaks. A
    /// swept cube (more axes) is named and left to the file.</summary>
    internal static void Summarise(Dictionary<string, DataCube> cubes, string name, string unit)
    {
        if (!cubes.TryGetValue(name, out var cube)) return;
        if (cube.Axes.Count != 2 || cube.Axes[0].Name != "freq")
        {
            Console.WriteLine($"  {name}: [{string.Join(", ", cube.Axes.Select(a => $"{a.Name}({a.Values.Length})"))}] (in the exported file)");
            return;
        }
        var inv = CultureInfo.InvariantCulture;
        int nf = cube.Axes[0].Values.Length, ns = cube.Axes[1].Values.Length;
        Complex[] values = cube.ComplexValues;
        var labels = cube.Axes[1].Labels ?? [.. Enumerable.Range(0, ns).Select(i => i.ToString(inv))];
        double[] f = cube.Axes[0].Values;
        Console.WriteLine(string.Format(inv, "  {0}  ({1} points, {2:G4} to {3:G4} Hz)   at first   at last   peak      at ({4})",
            name, nf, f[0], f[^1], unit));
        static double Db(Complex c) => 20 * Math.Log10(Math.Max(c.Magnitude, 1e-300));
        for (int s = 0; s < ns; s++)
        {
            double peak = double.NegativeInfinity; int at = 0;
            for (int k = 0; k < nf; k++) { double d = Db(values[k * ns + s]); if (d > peak) { peak = d; at = k; } }
            Console.WriteLine(string.Format(inv, "    {0,-20} {1,9:F3} {2,9:F3} {3,9:F3} at {4:G5} Hz", labels[s],
                Db(values[s]), Db(values[(nf - 1) * ns + s]), peak, f[at]));
        }
    }
}
