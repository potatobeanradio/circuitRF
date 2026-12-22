using CircuitRF.Core.Design;
using CircuitRF.Core.Netlist.Vacask;
using CircuitRF.Design.Circuit;
using CircuitRF.Engine.Transient;

namespace CircuitRF.Cli;

/// <summary>
/// <c>circuitrf netlist &lt;bench&gt; -o out.sim</c> — the bench written as a VACASK deck (brief VCK-2 R-vck2-4;
/// docs/design/vacask-and-snp2le.md §2.8, <c>cli.md</c> §46).
///
/// <para><b>It owns no translation.</b> Every byte of the deck comes from <see cref="VacaskDeckWriter"/>, the only writer of the
/// dialect in circuitRF, on the bench as a run would elaborate it. Beside the deck go the Verilog-A sources it loads and a
/// one-line <c>README</c>. Exit 1 and nothing written on any refusal, every refusal listed at once.</para>
/// </summary>
internal static class VacaskDeckVerb
{
    /// <summary>The deck for <paramref name="tb"/>'s analyses <paramref name="analyses"/> (null: every one a VACASK deck can hold),
    /// the plan it was written from, or the sentence why there is none.</summary>
    internal static (VacaskDeck? Deck, VacaskPlan? Plan, string? Why) Deck(Library lib, TestBench tb, string sourcePath, IReadOnlyList<string>? analyses)
    {
        var plan = VacaskDeckWriter.Plan(tb, analyses);
        if (plan.Analyses.Count == 0)
            return (null, plan, plan.Skipped.Count == 0
                ? "the bench declares no enabled analysis"
                : string.Join("; ", plan.Skipped.Select(s => $"{s.Name}: {s.Why}")));
        var nl = Check.ElaborateReadOnly(lib, tb, sourcePath);
        using (nl)
            return (VacaskDeckWriter.Write(new VacaskDeckRequest
            {
                Netlist = nl, Analyses = plan.Analyses, BenchName = Path.GetFileNameWithoutExtension(sourcePath), Version = JsonRun.Version(),
                Bench = tb, Library = lib, KickDc = CircuitRF.Engine.Vacask.VacaskRunner.KickDc(nl, plan.Analyses), Fits = new TransientSpiceFits(),
                SnpModels = CircuitRF.Core.Netlist.SnpModelSource.Current, Cancel = RunHost.Cancellation,
            }), plan, null);
    }

    public static int Run(string path, DocumentKind kind, string? csch, string? analysis, string output)
    {
        string source = csch ?? path;
        string full = Path.GetFullPath(source);
        var circuit = SpiceDeckVerb.Prepare(full, kind == DocumentKind.Netlist ? DocumentKind.Netlist : DocumentKind.Schematic);
        if (circuit.ReadError is { } readError || circuit.Tb is not { } tb || circuit.Lib is not { } lib)
            return JsonRun.Fail(CliDiagnostics.NetlistVacaskFailed(path, circuit.ReadError ?? "the design could not be read"));

        var names = analysis?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        VacaskDeck? deck;
        VacaskPlan? plan;
        string? why;
        try { (deck, plan, why) = Deck(lib, tb, full, names); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return JsonRun.Fail(CliDiagnostics.NetlistVacaskFailed(path, ex.Message));
        }
        if (why is not null) return JsonRun.Fail(CliDiagnostics.NetlistVacaskNoAnalysis(path, why));
        if (deck!.Text is not { } text)
            return JsonRun.Fail(CliDiagnostics.NetlistVacaskRefused(
                path, deck.Refusals.Count, string.Join("\n", deck.Refusals.Select(r => "  " + r.Message))));

        try { VacaskDeckFiles.Write(output, text, deck, Path.GetFileNameWithoutExtension(source), JsonRun.Version()); }
        catch (Exception ex) { return JsonRun.Fail(CliDiagnostics.NetlistWriteFailed(output, ex.Message)); }

        foreach (var (name, reason) in plan!.Skipped) Console.Error.WriteLine($"[circuitRF] skipped analysis {name}: {reason}");
        foreach (var n in plan.Notes) Console.Error.WriteLine($"[circuitRF] {n}");
        foreach (var (_, s) in deck.Fits) Console.Error.WriteLine($"[circuitRF] {s}");
        foreach (string w in deck.Warnings) Console.Error.WriteLine($"[circuitRF] warning: {w}");
        JsonRun.AddOutput("sim", output);
        Console.WriteLine(output);
        Console.Error.WriteLine($"[circuitRF] wrote the VACASK deck of {Path.GetFileName(source)} -> {output}");
        return 0;
    }
}
