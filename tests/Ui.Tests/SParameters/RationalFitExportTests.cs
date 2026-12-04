// ================================================================
//  `circuitrf snp --fit` — a Touchstone file's rational fit, its passivity,
//  and the fit as a SPICE subcircuit.
//
//  The file is the committed band-pass of the transient gates
//  (testdata/transient/bandpass_1ghz.py): a passive two-port whose data is
//  its own reference. Every reported number is recomputed here from the
//  file and the model, and the subcircuit is read back through circuitRF's
//  own SPICE import and run as an S-parameter analysis.
// ================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Core.Netlist.Spice;
using CircuitRF.Design.Schematic;
using CircuitRF.Diagnostics;
using CircuitRF.Engine;
using CircuitRF.Engine.Modeling;
using CircuitRF.Engine.Transient;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.SParameters;
using NumFlat;
using RfCore;
using RfCore.Data;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.SParameters;

public sealed class RationalFitExportTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("crf-rfit-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private static string Bandpass => Path.Combine(RepoRoot(), "testdata", "transient", "bandpass_1ghz.s2p");

    private static RationalFileFit Fit(string path, out List<Diagnostic> said)
    {
        said = [];
        var fit = RationalFileFit.Of(path, said);
        Assert.True(fit is not null, string.Join("\n", said.Select(d => d.Render())));
        return fit!;
    }

    /// <summary>σmax of a 2×2 S by NumFlat's SVD, independent of RationalPassivity's closed form. (The textbook
    /// σ1² = (‖S‖² + √(‖S‖⁴ − 4|det S|²))/2 cancels catastrophically on a nearly lossless network, where σ1 ≈ σ2 ≈ 1.)</summary>
    private static double Sigma2(RationalModel m, Complex s)
    {
        var a = new Mat<Complex>(2, 2);
        for (int r = 0; r < 4; r++) a[r / 2, r % 2] = m.Evaluate(r, s);
        var sv = a.Svd().S;
        return Math.Max(sv[0], sv[1]);
    }

    /// <summary>The largest σmax on a grid of this test's own — 20,001 points from DC to the top, a logarithmic tail to 100× the
    /// top, every pole's frequency — and at s → ∞.</summary>
    private static double DenseSigma(RationalModel m, double top)
    {
        var hz = Enumerable.Range(0, 20001).Select(i => top * i / 20000.0)
            .Concat(Enumerable.Range(1, 400).Select(i => top * Math.Pow(100, i / 400.0)))
            .Concat(m.Poles.Where(p => p.Imaginary > 0).Select(p => p.Imaginary / (2 * Math.PI)));
        var atInfinity = new RationalModel { Poles = [], Residues = [[], [], [], []], D = m.D, E = m.E };
        double worst = Sigma2(atInfinity, 0);
        foreach (double f in hz) worst = Math.Max(worst, Sigma2(m, new Complex(0, 2 * Math.PI * f)));
        return worst;
    }

    private string Scaled(string name, double factor)
    {
        // S21 and S12 made `factor` times too large: a file that makes energy, as transient gate 4 builds it
        string path = Path.Combine(_dir, name);
        File.WriteAllLines(path, File.ReadAllLines(Bandpass).Select(l =>
        {
            if (l.StartsWith('!') || l.StartsWith('#')) return l;
            var c = l.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 3; i <= 6; i++) c[i] = (factor * double.Parse(c[i], CultureInfo.InvariantCulture)).ToString("R", CultureInfo.InvariantCulture);
            return string.Join(' ', c);
        }));
        return path;
    }

    // ── (a) the fit and its numbers ──────────────────────────────────────

    /// <summary>
    /// (a) The band-pass is fitted under its tolerance; the reported relative RMS error, the largest |ΔS| and where, and σmax
    /// and where, are what a recomputation from the file and the model gives; the fit is the one a transient run swaps in for
    /// the same file over the same band, number for number; and the pane's lines, which the viewer's Fit action lists, say
    /// all of it.
    /// </summary>
    [Fact]
    public async System.Threading.Tasks.Task A_APassiveTwoPort_IsFittedUnderTolerance_AndEveryReportedNumberIsRecomputed()
    {
        var fit = Fit(Bandpass, out var said);
        output.WriteLine($"order {fit.Order}, error {fit.RelativeError:G3}, max |ΔS| {fit.MaxError:G3} at {fit.MaxErrorHz:G4} Hz, " +
                         $"σ {fit.SigmaFitted:R} at {fit.SigmaFittedHz:G6} Hz → {fit.Passivity!.SigmaAfter:R}, change {fit.Passivity.Perturbation:G3}");
        Assert.Equal((2, 50.0, 500, 1e10), (fit.Ports, fit.Z0, fit.Points, fit.TopHz));
        Assert.True(fit.RelativeError <= fit.Tolerance && fit.Tolerance == 1e-3);
        Assert.True(fit.Exportable);
        Assert.Equal(["snp.fit.dc-extrapolated"], said.Select(d => d.Id));   // the file starts at 20 MHz

        // the error, from the file read afresh
        var snp = TouchstoneIO.ReadFile(Bandpass);
        double d2 = 0, s2 = 0, worst = 0, worstHz = 0;
        for (int k = 0; k < snp.FrequencyCount; k++)
            for (int r = 0; r < 4; r++)
            {
                var data = snp.Matrices[k][r / 2, r % 2];
                double d = (fit.Fitted.EvaluateAtHz(r, snp.Frequencies[k]) - data).Magnitude;
                d2 += d * d; s2 += data.Magnitude * data.Magnitude;
                if (d > worst) { worst = d; worstHz = snp.Frequencies[k]; }
            }
        Assert.Equal(Math.Sqrt(d2 / s2), fit.RelativeError, 1e-12 * fit.RelativeError + 1e-300);
        Assert.Equal(worst, fit.MaxError, 1e-15);
        Assert.Equal(worstHz, fit.MaxErrorHz);

        // σmax: the value at its reported place by an independent formula, and no higher peak on a denser grid of our own
        double at = Sigma2(fit.Fitted, new Complex(0, 2 * Math.PI * fit.SigmaFittedHz));
        Assert.Equal(at, fit.SigmaFitted, 1e-12);
        Assert.True(DenseSigma(fit.Fitted, fit.TopHz) <= fit.SigmaFitted + 1e-9);

        // the same fit a transient run of the file over DC to its top swaps in: no second fitter
        var (lib, tb) = new CnlReader().Read($"""
            SnP:F1 a b 0 NumPorts=2 File="{Bandpass}"
            R:R1 a 0 R=50
            R:R2 b 0 R=50
            """);
        var nl = new Elaborator(lib).Elaborate(tb);
        using (var run = TransientRealization.Apply(nl, fit.TopHz))
        {
            var t = Assert.Single(run.Fits);
            Assert.Equal((t.Order, t.RelativeError, t.SigmaBefore, t.SigmaAfter, t.Perturbation),
                         (fit.Order, fit.RelativeError, fit.Passivity.SigmaBefore, fit.Passivity.SigmaAfter, fit.Passivity.Perturbation));
            Assert.Equal(fit.SigmaFitted, t.SigmaBefore);
        }

        var lines = SParameterViewerPreset.FitFacts(fit).ToDictionary(r => r.Label, r => r.Value);
        Assert.StartsWith($"{fit.Order}, DC to 10 GHz", lines["Fit order"]);
        Assert.Contains("over 500 points (tolerance 0.001)", lines["Fit error"]);
        Assert.Contains(SParameterViewerPreset.Hz(fit.MaxErrorHz), lines["Largest |ΔS|"]);

        var vm = new SParameterViewerViewModel();
        vm.Show(Bandpass, TouchstoneSource.Read(Bandpass, out var refusal), refusal);
        Assert.Empty(vm.FitFacts);
        await vm.FitCommand.ExecuteAsync(null);
        Assert.Equal(SParameterViewerPreset.FitFacts(fit), vm.FitFacts.Select(r => (r.Label, r.Value)));
        Assert.Equal(said.Select(d => d.Render()), vm.FitNotes);
    }

    // ── (b) passivity ────────────────────────────────────────────────────

    /// <summary>
    /// (b) The band-pass with S21 and S12 2 % too large: the fit is reported not passive, enforcement brings σmax to 1 on the
    /// check grid and on a denser one of this test's own, the change is reported and warned about, and the pane says both.
    /// </summary>
    [Fact]
    public void B_ANonPassiveFile_IsReportedAsSuch_AndTheEnforcedFitIsPassiveOnTheCheckGrid()
    {
        var fit = Fit(Scaled("active.s2p", 1.02), out var said);
        var p = fit.Passivity!;
        output.WriteLine($"σ {fit.SigmaFitted:R} at {fit.SigmaFittedHz:G6} Hz → {p.SigmaAfter:R} at {p.WorstHz:G6} Hz, " +
                         $"change {p.Perturbation:G3}, dense {DenseSigma(fit.Model, fit.TopHz):R}");
        Assert.True(fit.SigmaFitted > 1.015);
        Assert.Equal(p.SigmaBefore, fit.SigmaFitted);
        Assert.True(p.Passive && p.SigmaAfter <= 1 + RationalPassivity.Slack);
        Assert.True(p.Perturbation > fit.Tolerance);
        Assert.True(fit.Exportable);
        Assert.Contains(said, d => d.Id == "snp.fit.passivity-change" && d.Severity == DiagnosticSeverity.Warning);

        // the check grid, recomputed: σmax of the enforced model where enforcement measured it, and nowhere much above it
        Assert.Equal(Sigma2(fit.Model, new Complex(0, 2 * Math.PI * p.WorstHz)), p.SigmaAfter, 1e-12);
        Assert.True(DenseSigma(fit.Model, fit.TopHz) <= 1 + 1e-6);

        var lines = SParameterViewerPreset.FitFacts(fit).ToDictionary(r => r.Label, r => r.Value);
        Assert.StartsWith(fit.SigmaFitted.ToString("0.######", CultureInfo.InvariantCulture), lines["σmax fitted"]);
        Assert.Contains("relative RMS of S", lines["Change"]);
    }

    // ── (c) the subcircuit, read back ────────────────────────────────────

    /// <summary>
    /// (c) The passive fit written as a subcircuit is plain SPICE (R, C, E and G), carries the file's name, the order and the
    /// error and no path, imports through circuitRF's own SPICE reader with every element a linear one, and — placed between two
    /// 50 Ω terminations and run as an S-parameter analysis — reproduces the fit's S at every point of the file and beyond it.
    /// </summary>
    [Fact]
    public void C_TheSubcircuit_ReadBackThroughSpiceImport_ReproducesTheFit()
    {
        var fit = Fit(Bandpass, out _);
        string text = fit.ToSubcircuit("test")!;
        string cir = Path.Combine(_dir, "bp.cir");
        File.WriteAllText(cir, text);

        Assert.Contains("bandpass_1ghz.s2p", text);
        Assert.Contains($"order {fit.Order}", text);
        Assert.Contains($"relative RMS {fit.RelativeError.ToString("G3", CultureInfo.InvariantCulture)}", text);
        Assert.DoesNotContain(Path.GetDirectoryName(Bandpass)!, text);
        Assert.DoesNotContain(_dir, text);
        var elements = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] is not ('*' or '.')).ToList();
        Assert.All(elements, l => Assert.Contains(l[0], "RCEG"));
        Assert.Contains(".subckt bandpass_1ghz p1 p2 ref", text);

        // circuitRF's import: the reader and the translation the SpiceModel component and Copy to Workspace as Cell use
        var read = SpiceNetlistReader.ReadDeck($".include \"bp.cir\"\nX1 a b 0 bandpass_1ghz\n.end\n", "deck", _dir);
        Assert.Empty(read.IncompleteCells);
        var (lib, tb, why) = SpiceModelNetlist.DeckBench(read, "deck");
        Assert.True(why is null, why + "\n" + string.Join("\n", read.Notes));
        tb!.Instances.Add(new Instance("T1", "Term", ["a", "0"], [new ParameterAssignment("Num", "1")]));
        tb.Instances.Add(new Instance("T2", "Term", ["b", "0"], [new ParameterAssignment("Num", "2")]));
        var nl = new Elaborator(lib).Elaborate(tb);
        var kinds = nl.Components.Select(c => c.ComponentType).Distinct().OrderBy(x => x).ToList();
        output.WriteLine($"{nl.Components.Count} elements: {string.Join(", ", kinds)}");
        Assert.Equal(["C", "R", "Term", "VCCS", "VCVS"], kinds);

        double[] hz = [1e6, .. TouchstoneIO.ReadFile(Bandpass).Frequencies, 2e10, 1e11];
        var s = DataSetBuilder.ToSnp(SParameterEngine.Run(nl, hz));
        double dS = 0, vswr = 1;
        for (int k = 0; k < hz.Length; k++)
            for (int r = 0; r < 4; r++)
            {
                var model = fit.Model.EvaluateAtHz(r, hz[k]);
                var back = s.Matrices[k][r / 2, r % 2];
                dS = Math.Max(dS, (back - model).Magnitude);
                if (r is 0 or 3) vswr = Math.Max(vswr, RfHelpers.VswrFromGamma(model, back));
            }
        output.WriteLine($"subcircuit against the fit, {hz.Length} frequencies: max |ΔS| {dS:G3}, worst reflection VSWR {vswr:R}");
        Assert.True(dS <= 1e-9, $"|ΔS| {dS:G3}");
        Assert.True(vswr <= 1 + 1e-8, $"VSWR {vswr:R}");
    }

    // ── (d) refusals ─────────────────────────────────────────────────────

    private string WriteNetwork(string name, double[] hz, Func<double, Complex[,]> s, Complex[]? perPort = null)
    {
        var mats = hz.Select(f =>
        {
            var v = s(f);
            var m = new Mat<Complex>(2, 2);
            for (int i = 0; i < 2; i++) for (int j = 0; j < 2; j++) m[i, j] = v[i, j];
            return m;
        }).ToArray();
        string path = Path.Combine(_dir, name);
        TouchstoneIO.WriteFile(new SNP(hz, mats, MatrixType.S, MatrixFormat.RI, new Complex(50, 0)) { Z0PerPort = perPort }, path);
        return path;
    }

    /// <summary>
    /// (d) Each refusal by its code: one point is too few for any order; ports referred to different impedances; a reference
    /// the fitter cannot use; and a long delay no order reaches — that last one still reported, not made passive, not exported,
    /// and the pane saying so.
    /// </summary>
    [Fact]
    public void D_Refusals_AreCodedDiagnostics()
    {
        static Complex[,] Pad(double f) => new Complex[,] { { 0.1, 0.9 }, { 0.9, 0.1 } };
        static string Only(string path, out RationalFileFit? fit)
        {
            var said = new List<Diagnostic>();
            fit = RationalFileFit.Of(path, said);
            var d = Assert.Single(said);
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            return d.Id;
        }

        Assert.Equal("snp.fit.too-few-points", Only(WriteNetwork("one.s2p", [1e9], Pad), out var none));
        Assert.Null(none);
        Assert.Equal("snp.fit.mixed-reference", Only(WriteNetwork("refs.ts", [0, 1e9, 2e9], Pad, [50, 75]), out none));
        Assert.Null(none);
        string negative = Path.Combine(_dir, "neg.s2p");
        File.WriteAllText(negative, "# GHz S RI R -50\n0 0.1 0 0.9 0 0.9 0 0.1 0\n1 0.1 0 0.9 0 0.9 0 0.1 0\n");
        Assert.Equal("snp.fit.failed", Only(negative, out none));
        Assert.Null(none);

        // 10 ns of line over DC to 10 GHz: a hundred turns of phase no order up to the fitter's own stop follows
        var hz = Enumerable.Range(0, 401).Select(i => 2.5e7 * i).ToArray();
        string delay = WriteNetwork("delay.s2p", hz, f =>
        {
            var t = Complex.Exp(new Complex(0, -2 * Math.PI * f * 10e-9));
            return new Complex[,] { { 0, t }, { t, 0 } };
        });
        Assert.Equal("snp.fit.tolerance-missed", Only(delay, out var miss));
        Assert.NotNull(miss);
        output.WriteLine($"delay: order {miss!.Order}, error {miss.RelativeError:G3}");
        Assert.True(miss.RelativeError > miss.Tolerance);
        Assert.Null(miss.Passivity);
        Assert.False(miss.Exportable);
        Assert.Null(miss.ToSubcircuit("test"));
        Assert.Contains(SParameterViewerPreset.FitFacts(miss), r => r.Label == "σmax passive" && r.Value.StartsWith("not enforced"));
    }

    // ── the verb ─────────────────────────────────────────────────────────

    /// <summary>
    /// The verb as a process: <c>--fit -o x.cir</c> prints the pane's lines, writes the subcircuit the in-process call writes
    /// (but for the version on its first line) and carries the numbers in <c>--json</c>; a fit that cannot be exported writes
    /// nothing and exits 1 with its code.
    /// </summary>
    [Fact]
    public void E_TheVerb_PrintsTheFitPane_WritesTheSubcircuit_OrRefusesIt()
    {
        var fit = Fit(Bandpass, out _);
        string cir = Path.Combine(_dir, "out", "bp.cir");
        var (exit, stdout, stderr) = RunCli("snp", Bandpass, "--fit", "-o", cir);
        Assert.True(exit == 0, stderr);
        Assert.Contains("Rational fit", stdout);
        foreach (var (label, value) in SParameterViewerPreset.FitFacts(fit))
            Assert.Contains($"{label,-12}  {value}", stdout);
        string[] Body(string t) => [.. t.Split('\n').Skip(1)];
        Assert.Equal(Body(fit.ToSubcircuit("test")!), Body(File.ReadAllText(cir)));

        var (jexit, json, _) = RunCli("snp", Bandpass, "--fit", "--json");
        Assert.Equal(0, jexit);
        var j = JsonDocument.Parse(json).RootElement.GetProperty("result").GetProperty("snp").GetProperty("fit");
        Assert.Equal(fit.Order, j.GetProperty("order").GetInt32());
        Assert.Equal(fit.RelativeError, j.GetProperty("relativeError").GetDouble());
        Assert.True(j.GetProperty("exportable").GetBoolean());

        var hz = Enumerable.Range(0, 401).Select(i => 2.5e7 * i).ToArray();
        string delay = WriteNetwork("delay.s2p", hz, f =>
        {
            var t = Complex.Exp(new Complex(0, -2 * Math.PI * f * 10e-9));
            return new Complex[,] { { 0, t }, { t, 0 } };
        });
        string refused = Path.Combine(_dir, "delay.cir");
        var (rexit, _, rerr) = RunCli("snp", delay, "-o", refused);
        Assert.Equal(1, rexit);
        Assert.Contains("is not made passive and is not exported", rerr);
        Assert.False(File.Exists(refused));
    }

    // ── helpers ──────────────────────────────────────────────────────────

    private static (int ExitCode, string StdOut, string StdErr) RunCli(params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = RepoRoot(), RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        string cliDir = System.Reflection.CustomAttributeExtensions
            .GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>(typeof(RationalFitExportTests).Assembly)
            .First(a => a.Key == "CliDir").Value!;
        psi.ArgumentList.Add(Path.GetFullPath(Path.Combine(cliDir, "CircuitRF.Cli.dll")));
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        proc.WaitForExit();
        return (proc.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
    }

    private static string RepoRoot([CallerFilePath] string here = "")
    {
        var dir = Path.GetDirectoryName(here);
        while (dir is not null && !File.Exists(Path.Combine(dir, "circuitRF.slnx")))
            dir = Path.GetDirectoryName(dir);
        Assert.True(dir is not null, "Could not locate the repo root.");
        return dir!;
    }
}
