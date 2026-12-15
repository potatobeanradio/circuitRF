using System.Text.Json.Nodes;
using CircuitRF.Core.Design;
using CircuitRF.Design.Circuit;
using CircuitRF.Design.Results;
using CircuitRF.Design.Workspace;
using RfCore.Data;
using RfCore.Export;

using CircuitRF.Design.Em3d;
using CircuitRF.Engine;
using CircuitRF.Design.Remote;

namespace CircuitRF.Cli;

/// <summary>
/// <c>circuitrf simulate &lt;path.cnl|path.csch&gt;</c> — Simulate, as a verb (brief-em3d-146 R-em3d146-1; <c>cli.md</c> §48): every enabled
/// analysis of the bench, or those named with <c>-a</c>, into one result with the measurements across all of them.
///
/// <para><b>It owns no simulation.</b> The run is <see cref="CircuitEvaluation"/>'s plan and execute, the two calls the window's Simulate
/// makes, and the file is <see cref="ResultsWriter.WriteRun"/>'s, under the name the window gives it. Every other run verb runs one
/// analysis; this one is what a computer without a window runs when a whole bench is sent to it.</para>
///
/// <para><b>Exit codes:</b> 0 done · 1 refused, or an analysis failed (what finished is written) · 2 an analysis did not converge, its
/// result written · 130 cancelled, nothing written.</para>
/// </summary>
internal static class Simulate
{
    private const string Verb = "simulate";

    public static int Run(string[] args)
    {
        string? input = null, output = null, source = null;
        var names = new List<string>();
        var sets = new List<(string Name, string Expr)>();
        var em = new EmModelRun();
        bool all = false, dry = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (em.TryTake(Verb, args, ref i, out int? emRefusal)) { if (emRefusal is { } r) return r; continue; }
            string a = args[i];
            bool hasValue = i + 1 < args.Length;
            switch (a)
            {
                case "-a" or "--analysis" when hasValue: names.Add(args[++i]); break;
                case "-o" or "--output" or "--export" when hasValue: output = args[++i]; break;
                // The schematic a netlist was extracted from: what an analysis run by EM finds its layout from.
                case "--source" when hasValue: source = args[++i]; break;
                case "--all": all = true; break;
                case "--dry-run": dry = true; break;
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
            Console.Error.WriteLine("Usage: circuitrf simulate <file.cnl|.csch> [-a name]... [--set var=expr]... [--em on|off] [--em-max-solves N]");
            Console.Error.WriteLine("                          [--dry-run] [--all] [-o out.{npy,mat,txt}]");
            return code;
        }
        JsonRun.InputPath = input;
        if (!File.Exists(input)) return JsonRun.Fail(CliDiagnostics.FileNotFound(input));
        var kind = DocumentKinds.Classify(input);
        if (kind is not (DocumentKind.Netlist or DocumentKind.Schematic))
            return JsonRun.Fail(CliDiagnostics.RunWrongDocumentKind(Verb, input, DocumentKinds.Name(kind)));

        string full = Path.GetFullPath(input);
        bool schematic = kind == DocumentKind.Schematic;
        var circuit = schematic ? CircuitSource.PrepareSchematic(full) : PreparedCircuit.FromFile(full, Path.GetDirectoryName(full));
        if (source is not null) circuit.SourcePath = Path.GetFullPath(source);
        if (circuit.ReadError is { } unread) return JsonRun.Fail(CliDiagnostics.RunFailed(unread));
        foreach (var (name, expr) in sets) Console.Error.WriteLine($"[circuitRF] set {name} = {expr}");

        var plan = CircuitEvaluation.Plan(circuit, new CircuitEvaluationRequest { Sets = sets, Analyses = names.Count > 0 ? names : null, Em = em.Em });
        if (plan.Status != RunStatus.Success) return JsonRun.Fail(CliDiagnostics.RunFailed(plan.StatusMessage));
        foreach (string line in plan.Notes.Concat(plan.Lines)) Console.Error.WriteLine($"[circuitRF] {line}");
        JsonRun.Analysis = string.Join(", ", plan.ResultNames);
        JsonRun.AllCubes = all;
        JsonRun.InlineCubeLimit = 10_000;

        if (plan.HasEm)
        {
            var count = CircuitEvaluation.CountEmSolves(plan, RunHost.Control);
            if (count.Any) { Console.Error.WriteLine("EM: " + count.Sentence); JsonRun.Note(CliDiagnostics.EmSolveCount(count.Sentence)); }
            foreach (string line in count.Unreached) { Console.Error.WriteLine("Warning: " + line); JsonRun.Note(CliDiagnostics.EmUnreached(line)); }
            if (!dry && CircuitEvaluation.EmLimitRefusal(count, em.MaxSolves) is { } over)
            {
                plan.Discard();
                return JsonRun.Fail(CliDiagnostics.EmTooManySolves(over));
            }
        }
        if (dry) return DryRun(plan);

        if (RunHost.Control is { } control) control.Total = plan.TotalWorkUnits;
        var result = CircuitEvaluation.Execute(plan, RunHost.Control);
        if (plan.Notes.Count > 0) result = result.WithLeadingNotes(plan.Notes);
        JsonRun.Simulate = CircuitRunReport.Of(plan, result).ToJson();
        return Report(result, output, grouped =>
        {
            // Where the window's Simulate writes: the workspace's results folder, or one beside the document outside a workspace.
            string folder = Path.GetDirectoryName(full)!;
            string root = (schematic ? WorkspaceRootFinder.WorkspaceDirOf(folder) ?? CliEntry.HostWorkspace : null) ?? folder;
            return ResultsWriter.WriteRun(root, schematic ? ResultsWriter.SchematicKey(full) : Path.GetFileNameWithoutExtension(full), grouped,
                                          schematic ? CircuitSource.LoadSchematic(full).Model.ResultsFileName : null);
        });
    }

    /// <summary>brief-em3d-146 — a window's run on a host, brought back by <c>remote collect</c>: written where the window writes it.</summary>
    internal static int Collect(RemoteRunRecord record, RunControl control)
    {
        string O(string key) => record.Options.GetValueOrDefault(key) ?? "";
        var result = HostCircuitRun.Collect(new RemoteRunRequest(record.Host) { Collect = record, Work = record.Work }, control);
        return Report(result, null, grouped => ResultsWriter.WriteRun(record.ResultsRoot, O("results"), grouped, O("file") is { Length: > 0 } f ? f : null));
    }

    private static int Report(RunResult result, string? output, Func<DataSet, ResultsWriteOutcome> write)
    {
        foreach (string w in result.Warnings) Console.Error.WriteLine($"[circuitRF] warning: {w}");
        if (result.Status == RunStatus.Cancelled) return 130;
        if (result.Status != RunStatus.Success || result.GroupedResults is not { } grouped)
            return JsonRun.Fail(CliDiagnostics.RunFailed(result.StatusMessage));

        foreach (string note in result.Notes) Console.WriteLine(note);
        if (grouped.ContainsGroup(DataSet.MeasurementsGroup))
            foreach (var (name, cube) in grouped.CubesIn(DataSet.MeasurementsGroup)) CliEntry.PrintCube($"  {name}", cube, 24, false);
        JsonRun.Data = grouped;

        if (output is not null)
        {
            var format = CliEntry.FormatFromExtension(output);
            CliEntry.EnsureOutputDirectory(output);
            DataSetExporter.Export(grouped, output, format, new ExportOptions(Format: format));
        }
        else
        {
            var written = write(grouped);
            if (written.Error is { } why) return JsonRun.Fail(CliDiagnostics.RunFailed($"the results could not be written: {why}"));
            output = written.Written.FirstOrDefault();
        }
        if (output is not null)
        {
            Console.WriteLine($"Wrote {output}");
            JsonRun.AddOutput(JsonRun.KindOf(output), output);
        }
        foreach (string e in result.Errors) JsonRun.Report(CliDiagnostics.RunFailed(e));
        return result.Errors.Count > 0 ? 1 : result.Convergence.Any(c => c.Converged == false) ? 2 : 0;
    }

    /// <summary>R-em3d146-6: the size of the run and what it would need, with nothing solved.</summary>
    private static int DryRun(RunPlan plan)
    {
        var e = CircuitRunEstimate.Of(plan);
        plan.Discard();
        if (e is null) return JsonRun.Fail(CliDiagnostics.RunFailed("the run could not be sized"));
        Console.WriteLine(e.Sentence);
        foreach (var a in e.Analyses)
            Console.WriteLine($"  {a.Name}: {a.Points:N0} point{(a.Points == 1 ? "" : "s")}, memory {(a.MemoryBytes is { } b ? CircuitRF.Design.Em3d.MachineMemory.Format(b) : "unknown before solving")}");
        JsonRun.Simulate = new JsonObject
        {
            ["Estimate"] = new JsonObject
            {
                ["Nodes"] = e.Nodes, ["Components"] = e.Components, ["NonlinearNodes"] = e.NonlinearNodes, ["Points"] = e.Points, ["MemoryBytes"] = e.MemoryBytes,
                ["Analyses"] = new JsonArray([.. e.Analyses.Select(a => (JsonNode)new JsonObject
                    { ["Name"] = a.Name, ["Line"] = a.Line, ["Points"] = a.Points, ["MemoryBytes"] = a.MemoryBytes })]),
            },
            ["Lines"] = new JsonArray([.. plan.Lines.Select(l => (JsonNode)l)]),
        };
        return 0;
    }
}
