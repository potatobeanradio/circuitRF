using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Core.Netlist.Spice;
using CircuitRF.Design.Circuit;
using CircuitRF.Engine;
using CircuitRF.Engine.Transient;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.ViewModels;
using RfCore;
using RfCore.Data;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Transient;

/// <summary>
/// ngspice as the solver of a DC and an S-parameter analysis, against circuitRF's own engine: the operating point, S with its noise, and an S-parameter
/// block read by ngspice from its own file. Each live test is skipped, with its reason, where ngspice is not discovered.
/// </summary>
[Collection("VACASK live")]   // the Solver rows read the discovery other tests stub
public sealed class NgspiceDcSpTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("Ng Spice-").FullName;   // capitals and a space: ngspice lower-cases a deck's paths
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    private (DataSet Data, ElaboratedNetlist Nl) Run(string cnl, string solver)
    {
        NgspiceLocator.Find();
        var (lib, tb) = new CnlReader().Read(cnl.Replace(" type=", $" Solver={solver} type="));
        var nl = new Elaborator(lib) { BaseDirectory = _dir }.Elaborate(tb);
        bool ng = solver == "ngspice";
        return (tb.Analyses.Single() switch
        {
            DcAnalysis dc => ng ? NgspiceRunner.RunDc(dc, nl, _dir) : DcResultPacker.Pack(NonlinearDcEngine.Run(nl), nl),
            AcAnalysis ac => ng ? NgspiceRunner.RunAc(ac, nl, _dir) : SParameterEngine.RunAc(nl, ac.Expand(nl.ResolvedGlobals), ac.Name),
            SParameterAnalysis sp => ng ? NgspiceRunner.RunSParam(sp, nl, _dir)
                : SParameterEngine.Run(nl, sp.Expand(nl.ResolvedGlobals), AnalysisSettings.Default.WithNoiseOf(sp)),
            var a => throw new InvalidOperationException(a.GetType().Name),
        }, nl);
    }

    private static double Worst(DataSet a, DataSet b, string cube) => a[cube].ComplexValues.Zip(b[cube].ComplexValues, (x, y) => (x - y).Magnitude).Max();

    /// <summary>The largest VSWR between the two answers' reflections. A total reflection (a capacitor at 0 Hz) has none: it is 0/0 there.</summary>
    private static double WorstVswr(DataSet a, DataSet b)
    {
        int n = a["S"].Axes[^1].Length, nf = a["S"].Axes[0].Length;
        return (from f in Enumerable.Range(0, nf) from i in Enumerable.Range(0, n)
                where a["S"].ComplexValues[(f * n + i) * n + i].Magnitude < 0.999
                select RfHelpers.VswrFromGamma(a["S"].ComplexValues[(f * n + i) * n + i], b["S"].ComplexValues[(f * n + i) * n + i])).DefaultIfEmpty(1).Max();
    }

    /// <summary>A diode, a transistor stage and a waveform source whose DC value is not its value at t = 0: every node and probe the native run has.
    /// The junctions differ by the two programs' physical constants.</summary>
    [NgspiceFact]
    public void Live_Dc_MatchesTheNativeRun()
    {
        foreach (string cnl in new[]
                 {
                     "Vdc:V1 a 0 Vdc=1\nR:R1 a b R=1 kOhm\nIProbe:IP1 b c\nDiode:D1 c 0 Is=1e-14 N=1.05\nanalysis DC1 type=dc",
                     "Vdc:V1 a 0 Vdc=3\nR:R1 a c R=1 kOhm\nVdc:V2 bb 0 Vdc=0.7\nR:R2 bb b R=10\nBJT_NPN:Q1 c b 0 Is=1e-16 Bf=100\nTerm:T1 c 0 Num=1 Z=5000\nanalysis DC1 type=dc",
                     "V_Pulse:V1 a 0 V1=1 V2=3 Dc=2 Rise=1n Fall=1n Width=5n Period=20n\nR:R1 a b R=50\nP1Tone:P1 b 0 Num=1 Z=50 Freq=1 GHz Pavl=10 Phase=30\nanalysis DC1 type=dc",
                 })
        {
            var (nat, _) = Run(cnl, "native");
            var (ng, nl) = Run(cnl, "ngspice");
            var names = nat["V"].Axes[0].Labels!;
            Assert.Equal(names, ng["V"].Axes[0].Labels);
            double worst = Enumerable.Range(0, names.Length).Where(k => !names[k].StartsWith("__")).Max(k => Math.Abs(nat["V"].RealValues[k] - ng["V"].RealValues[k]));
            output.WriteLine($"DC: worst node |circuitRF - ngspice| {worst:E2} V");
            Assert.True(worst < 1e-4, $"{worst:E2} V");
            if (nat.Contains("I")) Assert.Equal(nat["I"].RealValues[0], ng["I"].RealValues[0], 1e-6);
            Assert.Contains(NgspiceRunner.Provenance(ng), l => l.StartsWith("Ngspice.Deck = "));
        }
    }

    /// <summary>One port (which ngspice alone refuses), three ports with gaps in their numbers and unequal impedances over a list no one ngspice line
    /// can say, and a biased transistor. Its base resistance is constant: ngspice's small-signal model leaves out how one that depends on the current (Irb)
    /// changes with the signal, which moves S21 by a few tenths of a percent at the same operating point.</summary>
    [NgspiceFact]
    public void Live_SParameters_MatchTheNativeRun()
    {
        foreach (var (name, cnl, tol) in new[]
                 {
                     ("one port", "Port:P1 a 0 Num=1 Z=75\nR:R1 a b R=30\nC:C1 b 0 C=2p\nanalysis SP1 type=sparam start=0 stop=4 npts=5 Unit=GHz", 1e-9),
                     ("two points", "Port:P1 a 0 Num=1 Z=75\nR:R1 a b R=30\nC:C1 b 0 C=2p\nanalysis SP1 type=sparam start=0 stop=1 npts=2 Unit=GHz", 1e-9),
                     ("three ports", "Port:P1 a 0 Num=2 Z=50\nPort:P2 b 0 Num=5 Z=75\nTerm:P3 c 0 Num=9 Z=20\nR:R1 a m R=10\nL:L1 m b L=2n\nC:C1 m c C=1p\n"
                                   + "analysis SP1 type=sparam start=1 stop=9 npts=8 Unit=GHz log", 1e-9),
                     ("transistor", "Vdc:VCC vcc 0 Vdc=5\nR:RB vcc bb R=60 kOhm\nR:RC vcc c R=300\nC:CI in bb C=20 pF\nC:CO c out C=20 pF\nPort:P1 in 0 Num=1 Z=50\n"
                                  + "Port:P2 out 0 Num=2 Z=50\nBJT_NPN:Q1 c bb 0 Is=1e-16 Bf=100 Rb=25 Rbm=25 Irb=0 Cje=0.5p Cjc=0.2p Tf=15p\nanalysis SP1 type=sparam start=0.3 stop=3 npts=10 Unit=GHz", 1e-4),
                 })
        {
            var (nat, _) = Run(cnl, "native");
            var (ng, _) = Run(cnl, "ngspice");
            Assert.Equal(nat["S"].Axes[0].Values, ng["S"].Axes[0].Values);
            Assert.Equal(nat["S"].Axes[1].Values, ng["S"].Axes[1].Values);
            Assert.Equal(nat["Z0"].ComplexValues, ng["Z0"].ComplexValues);
            double ds = Worst(nat, ng, "S"), vswr = WorstVswr(nat, ng);
            output.WriteLine($"{name}: |dS| {ds:E2}, VSWR {vswr:F6}");
            Assert.True(ds < tol && vswr < 1 + 5 * tol, $"{name}: |dS| {ds:E2}, VSWR {vswr:F6}");
        }
    }

    /// <summary>The noise of a lossy reactive two-port, of a shunt resistor alone (which has no impedance matrix, and ngspice's own noise option on .sp gets
    /// wrong), of a part at its own temperature, and of a transistor stage.</summary>
    [NgspiceFact]
    public void Live_Noise_MatchesTheNativeRun()
    {
        const string ports = "Port:P1 a 0 Num=1 Z=50\nPort:P2 b 0 Num=2 Z=50\n";
        foreach (var (name, cnl, tol) in new[]
                 {
                     ("reactive", ports + "L:L1 a m L=3n\nR:R1 m b R=12\nC:C1 b 0 C=1p\nC:C2 m 0 C=0.5p\nR:R2 a 0 R=400 Temp=100\nanalysis SP1 type=sparam start=0.5 stop=4 npts=5 Unit=GHz Noise=yes", 1e-5),
                     ("shunt", ports.Replace(" b ", " a ") + "R:R1 a 0 R=100\nanalysis SP1 type=sparam start=1 stop=2 npts=2 Unit=GHz Noise=yes", 1e-5),
                     ("transistor", "Vdc:VCC vcc 0 Vdc=5\nR:RB vcc bb R=60 kOhm\nR:RC vcc c R=300\nC:CI in bb C=20 pF\nC:CO c out C=20 pF\nPort:P1 in 0 Num=1 Z=50\n"
                                  + "Port:P2 out 0 Num=2 Z=50\nBJT_NPN:Q1 c bb 0 Is=1e-16 Bf=100 Rb=25 Rbm=25 Irb=0 Cje=0.5p Cjc=0.2p Tf=15p\nanalysis SP1 type=sparam start=0.3 stop=1.5 npts=4 Unit=GHz Noise=yes", 1e-3),
                 })
        {
            var (nat, _) = Run(cnl, "native");
            var (ng, _) = Run(cnl, "ngspice");
            double kt = 1.380649e-23 * 300, cs = Worst(nat, ng, "Cs") / nat["Cs"].ComplexValues.Max(c => c.Magnitude);
            double nf = nat["NF"].RealValues.Zip(ng["NF"].RealValues, (x, y) => Math.Abs(x - y)).Max();
            output.WriteLine($"{name}: |dCs| {cs:E2} of its largest ({nat["Cs"].ComplexValues.Max(c => c.Magnitude) / kt:G3} kT), |dNF| {nf:E2} dB");
            Assert.True(cs < tol && nf < Math.Max(tol, 1e-4), $"{name}: {cs:E2}, {nf:E2} dB");
        }
    }

    /// <summary>A file of <paramref name="n"/> ports: a line's reflection and transmission, a little different at every row.</summary>
    private string Touchstone(string name, int n, string unit, string format)
    {
        double scale = unit.ToUpperInvariant() switch { "GHZ" => 1e9, "MHZ" => 1e6, _ => 1 };
        var text = new System.Text.StringBuilder($"! a test file\n# {unit} S {format} R 50\n");
        for (int k = 1; k <= 3; k++)
        {
            var cell = new string[n, n];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                {
                    var s = Complex.FromPolarCoordinates((i == j ? 0.2 : 0.4) + 0.03 * k + 0.01 * i, -0.3 * k - 0.2 * j);
                    cell[i, j] = FormattableString.Invariant(format.ToUpperInvariant() switch
                    {
                        "RI" => $"{s.Real:R} {s.Imaginary:R}",
                        "DB" => $"{20 * Math.Log10(s.Magnitude):R} {s.Phase * 180 / Math.PI:R}",
                        _ => (FormattableString)$"{s.Magnitude:R} {s.Phase * 180 / Math.PI:R}",
                    });
                }
            text.Append((k * 1e9 / scale).ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++) text.Append(' ').Append(n == 2 ? cell[j, i] : cell[i, j]);
                if (n != 2 || i == n - 1) text.Append('\n');
            }
        }
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, text.ToString());
        return path;
    }

    /// <summary>ngspice reads a block's own file: S-parameters at the file's rows, an AC run, and an operating point through it. The file beside the deck
    /// is the user's, byte for byte, and nothing is converted.</summary>
    [NgspiceFact]
    public void Live_TouchstoneInHz_IsReadByNgspiceItself()
    {
        foreach (var (n, format) in new[] { (1, "MA"), (2, "db"), (3, "RI") })
        {
            string path = Touchstone($"Part {format}.s{n}p", n, "Hz", format);
            string nets = string.Join(' ', Enumerable.Range(1, n).Select(k => $"p{k}"));
            string ports = string.Concat(Enumerable.Range(1, n).Select(k => $"Port:P{k} p{k} 0 Num={k} Z=50\n"));
            string snp = $"SnP:X1 {nets} NumPorts={n} File=\"{path}\"\n";
            string sp = ports + snp + "analysis SP1 type=sparam start=1 stop=3 npts=3 Unit=GHz";
            var (nat, _) = Run(sp, "native");
            var (ng, nl) = Run(sp, "ngspice");
            double ds = Worst(nat, ng, "S");
            output.WriteLine($"{n}-port {format}: |dS| {ds:E2}, VSWR {WorstVswr(nat, ng):F6}");
            Assert.True(ds < 1e-9, $"{ds:E2}");
            Assert.DoesNotContain(nl.Warnings, WrongResult.Is);
            string deck = NgspiceRunner.Provenance(ng).Single(l => l.StartsWith("Ngspice.Deck = "))["Ngspice.Deck = ".Length..];
            Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(deck)!, $"touchstone1.s{n}p")));

            string load = string.Concat(Enumerable.Range(2, n - 1).Select(k => $"R:RL{k} p{k} 0 R={30 * k}\n"));
            string driven = "Vdc:V1 a 0 Vdc=1 AcMag=1\nR:RS a p1 R=50\n" + load + snp;
            Assert.True(Worst(Run(driven + "analysis AC1 type=ac Start=1G Stop=3G Points=3", "native").Data,
                              Run(driven + "analysis AC1 type=ac Start=1G Stop=3G Points=3", "ngspice").Data, "V") < 1e-9);
            var dc = Run(driven + "analysis DC1 type=dc", "native").Data["V"].RealValues.Zip(Run(driven + "analysis DC1 type=dc", "ngspice").Data["V"].RealValues, (x, y) => Math.Abs(x - y)).Max();
            Assert.True(dc < 1e-7, $"DC {dc:E2} V");     // ngspice stops at VNTOL=1e-9, and its gmin loads each net
        }
    }

    /// <summary>ngspice ignores the unit of a file in GHz and says nothing: the run goes ahead on the file as it is, and the warning that its result is
    /// wrong is red in the Messages window.</summary>
    [NgspiceFact]
    public void Live_TouchstoneInGHz_Runs_WithARedWarning()
    {
        string path = Touchstone("Part.s2p", 2, "GHz", "MA");
        string cnl = $"Port:P1 a 0 Num=1 Z=50\nPort:P2 b 0 Num=2 Z=50\nSnP:X1 a b NumPorts=2 File=\"{path}\"\nanalysis SP1 type=sparam start=1 stop=3 npts=3 Unit=GHz Noise=yes";
        var (ng, nl) = Run(cnl, "ngspice");
        var s = ng["S"].ComplexValues;
        Assert.True((s[0] - s[8]).Magnitude < 1e-9);     // the last row at every frequency: when this fails, ngspice has been repaired and the warning is out of date
        string warning = Assert.Single(nl.Warnings, WrongResult.Is);
        Assert.Contains("GHz in Part.s2p", warning);
        Assert.Contains(nl.Warnings, w => w.Contains("contributes no noise"));

        var sink = new Sink();
        var result = new RunResult(RunStatus.Success, "", [new AnalysisResult("SP1", ng)], [warning, "an ordinary warning"]);
        RunMessages.Post(sink, result, () => null);
        Assert.Equal([(MessageLevel.Error, warning), (MessageLevel.Warning, "an ordinary warning")], sink.Posted);
        Assert.Equal(MessageLevel.Warning, RunMessages.OutcomeLevel(result));
    }

    private sealed class Sink : CircuitRF.Ui.Messages.IMessageSink
    {
        public List<(MessageLevel, string)> Posted { get; } = [];
        public void Post(MessageLevel level, string text, string? filePath = null) => Posted.Add((level, text));
        public void Clear() => Posted.Clear();
    }

    /// <summary>A logarithmic sweep no single ngspice line can say is written as several: every point once and in order, one line to each part.</summary>
    [Fact]
    public void ASweepNoOneLineCanSay_IsWrittenAsSeveral()
    {
        var (lib, tb) = new CnlReader().Read("Port:P1 a 0 Num=1 Z=50\nR:R1 a 0 R=30\nanalysis SP1 type=sparam start=1 stop=9 npts=8 Unit=GHz log\n");
        var nl = new Elaborator(lib).Elaborate(tb);
        var sp = (SParameterAnalysis)tb.Analyses.Single();
        var deck = SpiceDeckWriter.Write(SpiceDeckRequest.ForSParam(nl, sp));
        Assert.True(deck.Ok, string.Join("; ", deck.Refusals.Select(r => r.Message)));
        Assert.Equal(sp.Expand(nl.ResolvedGlobals), deck.SweepPieces.SelectMany(p => p));
        Assert.True(deck.SweepPieces.Count > 1);
        Assert.Equal(deck.SweepPieces.Count, deck.Text!.Split('\n').Count(l => l.StartsWith(".sp ")));
    }

    /// <summary>The Touchstone row: ngspice reads the file itself in a new S-parameter analysis whatever Auto Convert says, offers the choice nowhere else,
    /// and a transient still converts.</summary>
    [Fact]
    public void TheTouchstoneRow_OffersTheFile_OnlyWhereNgspiceReadsIt()
    {
        var row = new SolverRowViewModel(Analysis.SolverNgspice, Analysis.SolverVacask) { ReadsTouchstone = true, IsNew = true, AutoConvertTouchstone = () => false };
        row.Selected = Analysis.SolverNgspice;
        Assert.Equal(Analysis.SnpAsFile, row.Touchstone);
        Assert.Equal("", row.SnpAsKey);
        Assert.Contains(Analysis.SnpAsFile, row.TouchstoneChoices);
        row.Selected = Analysis.SolverVacask;
        Assert.Equal(Analysis.SnpAsRefuse, row.Touchstone);
        Assert.DoesNotContain(Analysis.SnpAsFile, row.TouchstoneChoices);

        Assert.Equal(Analysis.SnpAsFile, Analysis.SnpAsOf(new DcAnalysis("D") { Solver = Analysis.SolverNgspice }));
        Assert.Equal(Analysis.SnpAsSnp2le, Analysis.SnpAsOf(new TransientAnalysis("T") { Solver = Analysis.SolverNgspice }));
        Assert.NotNull(Analysis.SolverRefusal(new DcAnalysis("D") { Solver = Analysis.SolverVacask, SnpAs = Analysis.SnpAsFile }));
        Assert.Null(Analysis.SolverRefusal(new DcAnalysis("D") { Solver = Analysis.SolverNgspice, SnpAs = Analysis.SnpAsFile }));
    }
}
