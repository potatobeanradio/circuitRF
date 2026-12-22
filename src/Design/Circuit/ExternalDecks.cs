using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Core.Netlist.Spice;
using CircuitRF.Core.Netlist.Vacask;
using CircuitRF.Design.Layout.Em.ParametricEm;
using CircuitRF.Engine.Transient;

namespace CircuitRF.Design.Circuit;

/// <summary>
/// The decks an external solver runs, written beside a bench's <c>.cnl</c> (brief VCK-2 R-vck2-5): Generate Netlist's
/// extra files. <b>It owns no translation</b> — each deck is <see cref="VacaskDeckWriter"/>'s or <see cref="SpiceDeckWriter"/>'s —
/// and it is the one place that decides which analyses belong to which solver, so the GUI command holds no logic of its own.
/// </summary>
public static class ExternalDecks
{
    public const string VacaskSolver = "vacask", NgspiceSolver = "ngspice";

    /// <summary>The <c>Solver=</c> an analysis names, lower case, or null for none (native): every analysis type that carries the key
    /// (<see cref="Analysis.SolverOf"/>).</summary>
    public static string? SolverOf(Analysis a) => Analysis.SolverOf(a) is var s && s != Analysis.SolverNative ? s : null;

    /// <summary>A bench's name as a file stem: every character a file name cannot hold becomes an underscore.</summary>
    public static string StemOf(string name)
    {
        var bad = System.IO.Path.GetInvalidFileNameChars();
        string stem = new([.. System.IO.Path.GetFileNameWithoutExtension(name).Select(c => Array.IndexOf(bad, c) >= 0 ? '_' : c)]);
        return stem.Length == 0 ? "bench" : stem;
    }

    /// <summary>What the external solver of <paramref name="a"/> would be given, with nothing converted or compiled: every refusal, how each
    /// S-parameter block would be written, and the fitted lines. What <c>check</c> and <c>explain</c> report.</summary>
    public static (IReadOnlyList<string> Refusals, IReadOnlyList<SnpUse> Touchstone, IReadOnlyList<SpiceLineReport> Lines) Look(
        ElaboratedNetlist nl, Analysis a, TestBench tb, Library lib)
    {
        if (SolverOf(a) == VacaskSolver)
        {
            var v = VacaskDeckWriter.Write(new VacaskDeckRequest
            {
                Netlist = nl, Analyses = [a], Bench = tb, Library = lib, Fits = new TransientSpiceFits(), SnpModels = SnpModelSource.Current, LookOnly = true,
            });
            return ([.. v.Refusals.Select(r => r.Message)], v.Touchstone, []);
        }
        if (Ngspice(nl, a, tb, lib) is not { } request) return ([], [], []);
        var s = SpiceDeckWriter.Write(request with { CompileVerilogA = false, LookOnly = true });
        return ([.. s.Refusals.Select(r => r.Message)], s.Touchstone, s.Lines);
    }

    /// <summary>The ngspice deck of an analysis that solver runs here (transient, AC, DC, S-parameters), or null for one it does not.</summary>
    public static SpiceDeckRequest? Ngspice(ElaboratedNetlist nl, Analysis a, TestBench tb, Library lib, string bench = "", string version = "") => a switch
    {
        TransientAnalysis tran => new SpiceDeckRequest
        {
            Netlist = nl, Analysis = tran, BenchName = bench, Version = version, Bench = tb, Library = lib, Fits = new TransientSpiceFits(),
            SnpModels = SnpModelSource.Current,
        },
        AcAnalysis ac => SpiceDeckRequest.ForAc(nl, ac, bench, version) with { Bench = tb, Library = lib, Fits = new TransientSpiceFits(), SnpModels = SnpModelSource.Current },
        DcAnalysis dc => SpiceDeckRequest.ForDc(nl, dc, bench, version) with { Bench = tb, Library = lib, Fits = new TransientSpiceFits(), SnpModels = SnpModelSource.Current },
        SParameterAnalysis sp => SpiceDeckRequest.ForSParam(nl, sp, bench, version) with { Bench = tb, Library = lib, Fits = new TransientSpiceFits(), SnpModels = SnpModelSource.Current },
        _ => null,
    };

    /// <summary>One deck written, or the reasons it was not.</summary>
    public sealed record Result(string Solver, string? Path, IReadOnlyList<string> Refusals, IReadOnlyList<string> Notes);

    /// <summary>
    /// For the enabled analyses of the bench in <paramref name="netlistPath"/> that name VACASK, <c>&lt;stem&gt;.vacask.sim</c> with its
    /// Verilog-A sources and README; for those that name ngspice, <c>&lt;stem&gt;.ngspice.cir</c>. A bench naming neither writes
    /// nothing and returns an empty list.
    /// </summary>
    public static IReadOnlyList<Result> WriteBeside(string netlistPath, string stem, string version)
    {
        var results = new List<Result>();
        string dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(netlistPath))!;
        var circuit = PreparedCircuit.FromFile(netlistPath, dir);
        if (circuit.Tb is not { } tb || circuit.Lib is not { } lib) return results;
        var vacask = tb.Analyses.Where(a => a.Enabled && SolverOf(a) == VacaskSolver).Select(a => a.Name).ToList();
        var ngspice = tb.Analyses.Where(a => a.Enabled && SolverOf(a) == NgspiceSolver && Analysis.SolverRefusal(a) is null).ToList();
        if (vacask.Count == 0 && ngspice.Count == 0) return results;

        ElaboratedNetlist nl;
        try
        {
            using (EmEvaluationScope.Begin(countOnly: true))
                nl = new Elaborator(lib) { BaseDirectory = circuit.BaseDirectory }.Elaborate(tb);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (vacask.Count > 0) results.Add(new Result(VacaskSolver, null, [$"the bench could not be elaborated ({ex.Message.TrimEnd('.')})."], []));
            if (ngspice.Count > 0) results.Add(new Result(NgspiceSolver, null, [$"the bench could not be elaborated ({ex.Message.TrimEnd('.')})."], []));
            return results;
        }
        using (nl)
        {
            if (vacask.Count > 0)
            {
                var plan = VacaskDeckWriter.Plan(tb, vacask);
                var notes = plan.Skipped.Select(s => $"{s.Name} is not written: {s.Why}.").Concat(plan.Notes).ToList();
                if (plan.Analyses.Count == 0)
                    results.Add(new Result(VacaskSolver, null, ["no analysis naming VACASK is one a VACASK deck can hold."], notes));
                else
                {
                    var deck = VacaskDeckWriter.Write(new VacaskDeckRequest
                    {
                        Netlist = nl, Analyses = plan.Analyses, BenchName = stem, Version = version, Bench = tb, Library = lib,
                        KickDc = CircuitRF.Engine.Vacask.VacaskRunner.KickDc(nl, plan.Analyses), Fits = new TransientSpiceFits(), SnpModels = SnpModelSource.Current,
                    });
                    if (deck.Text is null) results.Add(new Result(VacaskSolver, null, [.. deck.Refusals.Select(r => r.Message)], notes));
                    else
                    {
                        string path = System.IO.Path.Combine(dir, stem + ".vacask" + VacaskDeckWriter.Extension);
                        VacaskDeckFiles.Write(path, deck.Text, deck, stem, version);
                        results.Add(new Result(VacaskSolver, path, [], [.. notes, .. deck.Warnings]));
                    }
                }
            }
            foreach (var one in ngspice.Take(1))
            {
                var deck = SpiceDeckWriter.Write(Ngspice(nl, one, tb, lib, stem, version)!);
                if (deck.Text is null) results.Add(new Result(NgspiceSolver, null, [.. deck.Refusals.Select(r => r.Message)], []));
                else
                {
                    string path = System.IO.Path.Combine(dir, stem + ".ngspice" + SpiceDeckWriter.Extension);
                    File.WriteAllText(path, deck.Text, new System.Text.UTF8Encoding(false));
                    WriteIncludes(dir, deck.Includes, deck.Files);
                    results.Add(new Result(NgspiceSolver, path, [], [.. ngspice.Count > 1
                        ? [$"the bench has {ngspice.Count} analyses naming ngspice; the deck is for {one.Name}."] : Array.Empty<string>(), .. deck.Warnings]));
                }
            }
        }
        return results;
    }

    /// <summary>snp2le's models, and the Touchstone files a deck reads as they are, beside it.</summary>
    public static void WriteIncludes(string dir, IReadOnlyList<DeckInclude> includes, IReadOnlyList<DeckFile>? files = null)
    {
        foreach (var f in files ?? []) File.Copy(f.SourcePath, System.IO.Path.Combine(dir, f.FileName), overwrite: true);
        foreach (var i in includes) File.WriteAllText(System.IO.Path.Combine(dir, i.FileName), i.Text, new System.Text.UTF8Encoding(false));
    }
}

/// <summary>A VACASK deck, its Verilog-A sources and its one-line README, written beside each other.</summary>
public static class VacaskDeckFiles
{
    private const string Mark = "circuitRF VACASK deck";

    public static void Write(string output, string text, VacaskDeck deck, string bench, string version)
    {
        string? dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(output));
        if (dir is { Length: > 0 }) Directory.CreateDirectory(dir);
        File.WriteAllText(output, text, new System.Text.UTF8Encoding(false));
        dir ??= ".";
        foreach (var s in deck.Sources) s.WriteInto(dir);
        ExternalDecks.WriteIncludes(dir, deck.Includes);
        string readme = System.IO.Path.Combine(dir, "README");
        // a README of the user's own is left alone
        if (!File.Exists(readme) || File.ReadLines(readme).FirstOrDefault()?.StartsWith(Mark, StringComparison.Ordinal) == true)
            File.WriteAllText(readme, $"{Mark} of bench {bench}, written by circuitRF {version}; run it with: vacask {System.IO.Path.GetFileName(output)}\n",
                new System.Text.UTF8Encoding(false));
    }
}
