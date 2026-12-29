using System;
using System.IO;
using System.Linq;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist.Spice;
using CircuitRF.Core.Netlist.Vacask;
using CircuitRF.Design.Circuit;
using CircuitRF.Design.Schematic;
using CircuitRF.Engine;
using CircuitRF.Engine.Transient;
using CircuitRF.Ui.ViewModels;
using Xunit;

namespace CircuitRF.Ui.Tests.Transient;

/// <summary>
/// A placed SPICE file under <c>Solver=ngspice</c>: ngspice is given the file, every other solver circuitRF's translation, and a
/// definition circuitRF cannot translate runs on ngspice alone. The fixtures are synthetic.
/// </summary>
[Collection("VACASK live")]   // the live run reads the solver discovery other tests stub
public sealed class SpicePassThroughTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("crf-spice-pass-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private const string Parts = """
        .model qx NPN (IS=1e-15 BF=120)
        .model zx NMF (VTO=-1.5 BETA=2e-2 B=0.3 ALPHA=2)
        .model quiet RES (T_ABS=-273.15)
        .subckt good a b g=4
        E1 mid 0 VALUE={g*V(a)}
        R1 mid b quiet 1e3
        .ends
        .subckt poly a b
        E1 b 0 POLY(1) a 0 0 2
        .ends
        """;

    private (ElaboratedNetlist Nl, TestBench Tb, Library Lib) Bench(string cnl, string parts = Parts)
    {
        File.WriteAllText(Path.Combine(_dir, "parts.lib"), parts);
        string path = Path.Combine(_dir, "b.cnl");
        File.WriteAllText(path, cnl);
        var c = PreparedCircuit.FromFile(path, _dir);
        Assert.True(c.ReadError is null, c.ReadError);
        return (new Elaborator(c.Lib!) { BaseDirectory = _dir }.Elaborate(c.Tb!), c.Tb!, c.Lib!);
    }

    private SpiceDeck Deck(string cnl, string parts = Parts)
    {
        var (nl, tb, _) = Bench(cnl + "\nanalysis DC1 type=dc Solver=ngspice\n", parts);
        return SpiceDeckWriter.Write(SpiceDeckRequest.ForDc(nl, tb.Analyses.OfType<DcAnalysis>().Single()));
    }

    private static string[] Elements(SpiceDeck deck) =>
        [.. deck.Text!.Split('\n').SkipWhile(l => !l.StartsWith(".options", StringComparison.Ordinal)).Skip(1)
                .Where(l => l.Length > 0 && char.IsLetter(l[0])).Select(l => l.Split(" ;")[0].Trim())];

    [Fact]
    public void APlacedSubcircuit_IsItsFile_UnlessTranslateIsOn()
    {
        const string cnl = "VDC:V1 in 0 Vdc=1 V\nSpiceModel:X1 in out File=\"parts.lib\" Name=\"good\" g=5";
        var file = Deck(cnl);
        Assert.Equal(["V1 in 0 DC 1", "X1 in out good params: g=5"], Elements(file).Order());
        Assert.Contains("parts.lib\"", file.Text!);
        Assert.Equal("ps", file.Compatibility);

        var translated = Deck(cnl + " Translate=yes");
        Assert.DoesNotContain("parts.lib", translated.Text!);
        Assert.Null(translated.Compatibility);
        Assert.DoesNotContain(Elements(translated), l => l.StartsWith('X'));
    }

    /// <summary>A card is one line of its own letter in the SPICE terminal order, which for a MESFET is not circuitRF's (gate first);
    /// one the instance changes is a card only the translation states.</summary>
    [Fact]
    public void APlacedCard_IsItsFile_InSpiceTerminalOrder_AndAChangedOneIsTranslated()
    {
        const string cnl = "VDC:V1 d 0 Vdc=1 V\nVDC:V2 g 0 Vdc=0 V\nSpiceModel:Z1 g d 0 File=\"parts.lib\" Name=\"zx\"\nSpiceModel:Q1 d g 0 File=\"parts.lib\" Name=\"qx\"";
        var lines = Elements(Deck(cnl));
        Assert.Contains("Z1 d g 0 zx", lines);
        Assert.Contains("Q1 d g 0 qx", lines);
        Assert.DoesNotContain(Elements(Deck(cnl + " Bf=50")), l => l.EndsWith(" qx", StringComparison.Ordinal));
    }

    [Fact]
    public void APartCircuitRfCannotTranslate_RunsOnNgspiceOnly_AndEveryOtherSolverSaysWhy()
    {
        const string cnl = "VDC:V1 in 0 Vdc=1 V\nSpiceModel:X1 in out File=\"parts.lib\" Name=\"poly\"\nR:R1 out 0 R=50 Ohm";
        var deck = Deck(cnl);
        Assert.True(deck.Ok, string.Join("\n", deck.Refusals));
        Assert.Contains("X1 in out poly", Elements(deck));

        var (nl, tb, _) = Bench(cnl + "\nanalysis DC1 type=dc Solver=vacask\n");
        string native = Assert.Throws<InvalidOperationException>(() => NonlinearDcEngine.Run(nl)).Message;
        Assert.Contains("X1 (poly) runs on ngspice only", native);
        Assert.Contains("polynomial", native);
        Assert.Contains("X1 (poly) runs on ngspice only", Assert.Single(TransientElements.Problems(nl)));
        var vacask = VacaskDeckWriter.Write(new VacaskDeckRequest { Netlist = nl, Analyses = tb.Analyses });
        Assert.Contains("runs on ngspice only", Assert.Single(vacask.Refusals).Message);

        Assert.Contains("cannot translate it", Assert.Single(Deck(cnl.Replace("Name=", "Translate=yes Name=")).Refusals).Message);
    }

    /// <summary>ngspice does not read a Laplace transfer on an element line either, so there is no solver to leave the part to.</summary>
    [Fact]
    public void ALaplaceSource_RunsNowhere_SoItIsRefusedWhenPlaced()
    {
        File.WriteAllText(Path.Combine(_dir, "parts.lib"), ".subckt lap a b\nE1 b 0 LAPLACE {V(a)} = {1/(1+s*1e-9)}\n.ends\n");
        var def = Assert.Single(SpiceModelPeek.Read(Path.Combine(_dir, "parts.lib")).Definitions);
        Assert.Null(def.NgspiceOnly);
        Assert.Contains("neither circuitRF nor ngspice", def.Refusal);
    }

    /// <summary>A comment between a line and its continuation stays in its own definition, with the continuation after it.</summary>
    [Fact]
    public void ACommentBeforeAContinuation_LosesNothing()
    {
        const string part = ".subckt dd a b\nD1 a b dx\n.model dx D (IS=1e-14\n* series resistance\n+ RS=100)\n.ends\n";
        var deck = Deck("VDC:V1 a 0 Vdc=1 V\nSpiceModel:X1 a 0 File=\"parts.lib\" Name=\"dd\"", part + "V9 q 0 5\n");
        Assert.Contains(part.TrimEnd(), Assert.Single(deck.Includes).Text);
    }

    /// <summary>One BSIM3 file takes the compatibility mode from every file, so a part that needs it is named.</summary>
    [Fact]
    public void ABsim3FileBesideOneThatNeedsTheMode_IsSaid()
    {
        File.WriteAllText(Path.Combine(_dir, "mos.lib"), ".model m NMOS (LEVEL=8 VERSION=3.3.0 TOX=1e-8)");
        var deck = Deck("VDC:V1 d 0 Vdc=1 V\nSpiceModel:M1 d d 0 0 File=\"mos.lib\" Name=\"m\"\nSpiceModel:X1 d out File=\"parts.lib\" Name=\"good\"");
        Assert.Contains(deck.Warnings, w => w.Contains("mos.lib") && w.Contains("parts.lib"));
    }

    /// <summary>A part taken by its block, as a vendor library's is, stays taken by it when only ngspice runs it.</summary>
    [Fact]
    public void APartTakenByItsBlock_LeavesTheRestOfTheFileOut_OnNgspiceOnlyToo()
    {
        string path = Path.Combine(_dir, "parts.lib");
        File.WriteAllText(path, Parts);
        var file = SpiceModelPeek.Read(path);
        var keys = SpiceModelNetlist.Build(file.Definitions.Single(d => d.Name == "poly"), file.Scan, path, new Library("l"), [], block: true).SpiceKeys;
        Assert.Contains(keys, k => k.Name == SpiceCallKeys.Block);

        var deck = Deck("VDC:V1 in 0 Vdc=1 V\nSpiceFile:X1 in out SpiceFile=\"parts.lib\" SpiceName=\"poly\" SpiceWhy=\"w\" SpiceBlock=\"yes\"");
        Assert.DoesNotContain("good", Assert.Single(deck.Includes).Text);
    }

    /// <summary>A card only ngspice reads takes no parameter from the instance; the change is reported, not lost.</summary>
    [Fact]
    public void AChangedParameterOnANgspiceOnlyCard_IsReported()
    {
        File.WriteAllText(Path.Combine(_dir, "parts.lib"), ".model q NPN (LEVEL=8 BF=120)");
        var model = new SchematicEditModel { SchematicDirectory = _dir };
        var comp = new EditableComponent { InstanceName = "Q1", Symbol = SymbolKind.SpiceModel };
        foreach (var (name, value) in new[] { ("File", "parts.lib"), ("Name", "q"), ("Bf", "50") })
            comp.Parameters.Add(new EditableParameter { Name = name, Expression = value });
        model.Components.Add(comp);
        Assert.Contains(NetExtractor.Extract(model).Conflicts, c => c.Contains("Bf not applied"));
    }

    /// <summary>A sweep of an ngspice analysis is ngspice's; <c>check</c> read it as circuitRF's own.</summary>
    [Fact]
    public void Check_ReadsASweepAsTheAnalysisInsideIt()
    {
        File.WriteAllText(Path.Combine(_dir, "parts.lib"), Parts);
        string Checked(string solver)
        {
            string path = Path.Combine(_dir, "s.cnl");
            File.WriteAllText(path, "vv = 1\nVdc:V1 in 0 Vdc=vv V\nSpiceModel:X1 in out File=\"parts.lib\" Name=\"poly\"\nR:R1 out 0 R=50 Ohm\n"
                + $"analysis DC1 type=dc{solver}\nanalysis SW1 type=parametric_sweep Var=vv Start=1 Stop=2 Step=1 Inner=DC1\n");
            var (_, stdout, stderr) = CircuitRF.Ui.Tests.Em3d.CliProcess.Run(_dir, [], "check", path);
            return stdout + stderr;
        }
        Assert.DoesNotContain("ngspice only", Checked(" Solver=ngspice"));
        Assert.Contains("ngspice only", Checked(""));
    }

    /// <summary><c>I[p]</c> and <c>Q[p]</c> are <c>I[p,0]</c> and <c>I[p,1]</c>; both decks left the short spelling's current out, silently.</summary>
    [Fact]
    public void TheShortSpellingOfADevicesEquation_IsTheLongOne_InBothDecks()
    {
        string[] Decks(string eq)
        {
            var (nl, tb, _) = Bench($"VDC:V1 a 0 Vdc=1 V\nSDD:E1 a 0 {eq}\nanalysis T type=tran Stop=1u Step=10n\n");
            var vacask = VacaskDeckWriter.Write(new VacaskDeckRequest { Netlist = nl, Analyses = tb.Analyses });
            var spice = SpiceDeckWriter.Write(new SpiceDeckRequest { Netlist = nl, Analysis = tb.Analyses.OfType<TransientAnalysis>().Single() });
            Assert.True(vacask.Ok && spice.Ok);
            return [vacask.Text!, spice.Text!];
        }
        Assert.Equal(Decks("I[1,0]=0.01*_v1 I[1,1]=1e-9*_v1"), Decks("I[1]=0.01*_v1 Q[1]=1e-9*_v1"));
    }

    /// <summary>A simulator that reads only a voltage source's current is given one in series with the part a device senses, once however many devices
    /// read it, and the run's own netlist is left as it was.</summary>
    [Fact]
    public void ASensedPartsCurrent_GoesThroughASourceOfItsOwn_InBothDecks()
    {
        var (nl, tb, _) = Bench("VDC:V1 a 0 Vdc=1 V\nL:L1 a b L=1 nH\nVCVS:E9 b 0 c 0 E=2\nR:RC c 0 R=1\nSDD:E1 o 0 V[1]=_c1+_c2 C[1]=L1 C[2]=E9\n"
                              + "SDD:E2 o2 0 V[1]=_c1 C[1]=L1\nR:R1 o 0 R=1\nR:R2 o2 0 R=1\nanalysis T type=tran Stop=1u Step=10n\n");
        int before = nl.Components.Count;
        var spice = SpiceDeckWriter.Write(new SpiceDeckRequest { Netlist = nl, Analysis = tb.Analyses.OfType<TransientAnalysis>().Single() });
        var vacask = VacaskDeckWriter.Write(new VacaskDeckRequest { Netlist = nl, Analyses = tb.Analyses });
        Assert.True(spice.Ok, string.Join("\n", spice.Refusals));
        Assert.True(vacask.Ok, string.Join("\n", vacask.Refusals));
        foreach (string text in new[] { spice.Text!, vacask.Text! })
            Assert.Equal(2, text.Split('\n').Count(l => l.EndsWith("L1.I[1]", StringComparison.Ordinal) && !l.StartsWith('*') && !l.StartsWith("//")
                                                      || l.EndsWith("E9.I[1]", StringComparison.Ordinal) && !l.StartsWith('*') && !l.StartsWith("//")));
        Assert.Equal(before, nl.Components.Count);
    }

    /// <summary>A parallel RLC's sensed current is its inductor's; an impedance that is no resistance and inductance is refused, naming the way to run it.</summary>
    [Fact]
    public void AParallelRlcIsReadAtItsInductor_AndAnImpedanceThatNeedsAFitSaysSo()
    {
        string[] Lines(string cnl, bool ok)
        {
            var (nl, tb, _) = Bench($"VDC:V1 a 0 Vdc=1 V\n{cnl}\nanalysis T type=tran Stop=1u Step=10n\n");
            var spice = SpiceDeckWriter.Write(new SpiceDeckRequest { Netlist = nl, Analysis = tb.Analyses.OfType<TransientAnalysis>().Single() });
            var vacask = VacaskDeckWriter.Write(new VacaskDeckRequest { Netlist = nl, Analyses = tb.Analyses });
            Assert.Equal((ok, ok), (spice.Ok, vacask.Ok));
            return ok ? [spice.Text!, vacask.Text!] : [Assert.Single(spice.Refusals).Message, Assert.Single(vacask.Refusals).Message];
        }
        Assert.All(Lines("PRLC:X1 a 0 R=100 L=10n C=1p\nSDD:E1 o 0 V[1]=_c1 C[1]=X1\nR:R1 o 0 R=1", ok: true), t => Assert.Contains("X1.L.I[1]", t));
        Assert.All(Lines("Z_Port:B1 a 0 Z[1,1]=60+40/(1+j*freq*1e-9)", ok: false), t => Assert.Contains("SnpAs=fit", t));
    }

    internal const string RlcAndZPort = "Port:P1 a 0 Num=1 Z=50 Ohm\nPort:P2 b 0 Num=2 Z=50 Ohm\nSRLC:X1 a b R=70 L=5n C=10p\nPRLC:X2 b 0 R=200 L=5n C=2p\nR:RM m 0 R=10\n"
        + "Z_Port:B1 a m b m Z[1,1]=60+j*2*pi*freq*2e-9 Z[1,2]=20+j*2*pi*freq*3e-10 Z[2,1]=20+j*2*pi*freq*3e-10 Z[2,2]=40\n"
        + "analysis SP1 type=sparam start=1 GHz stop=2 GHz step=1 GHz Noise=yes Solver=";

    /// <summary>Series and parallel RLCs and an impedance block, noise included, in one S-parameter run.</summary>
    [NgspiceFact]
    public void RlcPartsAndAnImpedanceBlock_OnNgspice_AgreeWithCircuitRf()
    {
        var (nl, tb, _) = Bench(RlcAndZPort + "ngspice\n");
        var sp = tb.Analyses.OfType<SParameterAnalysis>().Single();
        Agree(NgspiceRunner.RunSParam(sp, nl, _dir), nl, sp);
    }

    internal static void Agree(RfCore.Data.DataSet theirs, ElaboratedNetlist nl, SParameterAnalysis sp)
    {
        var ours = SParameterEngine.Run(nl, sp.Expand(nl.ResolvedGlobals), AnalysisSettings.Default.WithNoiseOf(sp));
        foreach (string cube in new[] { "S", "Cs" })
        {
            var (a, b) = (theirs[cube], ours[cube]);
            Assert.Equal(b.ComplexValues.Length, a.ComplexValues.Length);
            double scale = Enumerable.Range(0, b.ComplexValues.Length).Max(k => b.ComplexValues[k].Magnitude);
            for (int k = 0; k < b.ComplexValues.Length; k++)
                Assert.True((a.ComplexValues[k] - b.ComplexValues[k]).Magnitude <= 1e-4 * scale, $"{cube}[{k}]: {a.ComplexValues[k]} against {b.ComplexValues[k]}");
        }
    }

    /// <summary>In an included file the compatibility mode takes LEVEL=8 for BSIM4, silently, so a BSIM3 card is read in ngspice's own.</summary>
    [Fact]
    public void ABsim3File_IsReadInNgspicesOwnMode()
    {
        const string cnl = "VDC:V1 d 0 Vdc=1 V\nSpiceModel:M1 d d 0 0 File=\"parts.lib\" Name=\"m\"";
        Assert.Null(Deck(cnl, ".model m NMOS (LEVEL=8 VERSION=3.3.0 TOX=1e-8)").Compatibility);
        Assert.Equal("ps", Deck(cnl, ".model m NMOS (LEVEL=8 TOXE=2e-9)").Compatibility);
    }

    /// <summary>ngspice would draw a statistical value at random on every run; and it silently keeps one of two definitions of a name.</summary>
    [Fact]
    public void AStatisticalFileIsTranslated_AndTwoDefinitionsOfANameAreRefused()
    {
        var drawn = Deck("VDC:V1 a 0 Vdc=1 V\nSpiceModel:X1 a 0 File=\"parts.lib\" Name=\"s\"", ".subckt s a b\nR1 a b {agauss(1e3,10,3)}\n.ends\n");
        Assert.DoesNotContain("parts.lib\"\n", drawn.Text!);
        Assert.Contains("circuitRF's translation", Assert.Single(drawn.Warnings));

        File.WriteAllText(Path.Combine(_dir, "other.lib"), ".model core D (IS=1e-9)\n.subckt two a b\nD1 a b core\n.ends\n");
        var clash = Deck("VDC:V1 a 0 Vdc=1 V\nSpiceModel:X1 a 0 File=\"parts.lib\" Name=\"one\"\nSpiceModel:X2 a 0 File=\"other.lib\" Name=\"two\"",
                         ".model core D (IS=1e-14)\n.subckt one a b\nD1 a b core\n.ends\n");
        Assert.Contains("card core", Assert.Single(clash.Refusals).Message);
    }

    /// <summary>A file with a test bench of its own adds none of it to the deck.</summary>
    [Fact]
    public void AFilesOwnTestBench_IsLeftOut()
    {
        var deck = Deck("VDC:V1 in 0 Vdc=1 V\nSpiceModel:X1 in out File=\"parts.lib\" Name=\"good\"", Parts + "\nV9 in 0 5\n.tran 1n 1u\n.end\n");
        string text = Assert.Single(deck.Includes).Text;
        Assert.Contains(".subckt good", text);
        Assert.DoesNotContain("V9", text);
        Assert.DoesNotContain(".tran", text);
    }

    /// <summary>The file and its translation give one answer, noise included: the card's -273.15 °C is a resistor with no noise.</summary>
    [NgspiceFact]
    public void TheFileOnNgspice_AgreesWithTheTranslationOnCircuitRf()
    {
        var (nl, tb, _) = Bench("Port:P1 in 0 Num=1 Z=50 Ohm\nPort:P2 out 0 Num=2 Z=50 Ohm\nSpiceModel:X1 in out File=\"parts.lib\" Name=\"good\"\n"
                                + "analysis SP1 type=sparam start=1 GHz stop=2 GHz step=1 GHz Noise=yes Solver=ngspice\n");
        var sp = tb.Analyses.OfType<SParameterAnalysis>().Single();
        Agree(NgspiceRunner.RunSParam(sp, nl, _dir), nl, sp);
    }

    /// <summary>A zero-volt source inside the file is a current sensor: its current is recorded, and so is its first net, which the run was refused for.</summary>
    [NgspiceFact]
    public void ACurrentSensorInsideTheFile_RunsInATransientOnNgspice()
    {
        const string sensed = ".subckt sensed a b\nR1 a m 1e3\nV1 m b 0\nH1 h 0 V1 1e3\nR2 h 0 1e3\n.ends\n";
        var (nl, tb, _) = Bench("V_Pulse:VS in 0 V1=0 V2=1 Delay=0.1u Rise=1n Fall=1n Width=10u Period=40u\nR:RL out 0 R=1 kOhm\n"
                                + "SpiceModel:X1 in out File=\"parts.lib\" Name=\"sensed\"\nanalysis TR1 type=tran Solver=ngspice Stop=1u Step=10n\nlabelednets out\n", sensed);
        var p = TransientRunner.Resolve(tb.Analyses.OfType<TransientAnalysis>().Single(), nl.ResolvedGlobals);
        var ds = TransientRunner.Run(p, nl, AnalysisSettings.Default.WithRunFiles(_dir, "s", "test"));
        Assert.Equal(0.5e-3, ds["I"].RealValues[^1], 1e-8);
        Assert.Equal(0.25e-3, ds["P"].RealValues[^1], 1e-8);   // the probe's own net times its current
    }

    [Fact]
    public void TheSpiceLineOfACell_RoundTripsItsSectionAndBlock()
    {
        const string cnl = "define p (a b)\n  spice \"x.lib\" section=tt block\n  R:R1 a b R=1 Ohm\nend p\n";
        var (lib, tb) = new CircuitRF.Core.Netlist.CnlReader().Read(cnl);
        var cell = lib.Find("p")!;
        Assert.Equal(("x.lib", "tt", true), (cell.SpiceSource, cell.SpiceSection, cell.SpiceBlock));
        Assert.Contains("spice \"x.lib\" section=tt block", CircuitRF.Core.Netlist.CnlWriter.Write(tb, lib));
    }

    /// <summary>The panel's box writes one hidden row and takes it away again; the panel says when a part runs on ngspice only.</summary>
    [Fact]
    public void TheTranslateBox_IsOneRow_AndTheStatusSaysNgspiceOnly()
    {
        File.WriteAllText(Path.Combine(_dir, "parts.lib"), Parts);
        var model = new SchematicEditModel { SchematicDirectory = _dir };
        var comp = new EditableComponent { InstanceName = "X1", Symbol = SymbolKind.SpiceModel };
        comp.Parameters.Add(new EditableParameter { Name = "File", Expression = "parts.lib" });
        comp.Parameters.Add(new EditableParameter { Name = "Name", Expression = "poly" });
        model.Components.Add(comp);
        var editor = new ParameterEditorViewModel();
        editor.SetTargetDirect(new SchematicViewModel(model), comp, showClose: false);
        Assert.False(editor.SpiceModelTranslate);
        Assert.Contains("runs on ngspice only", editor.SpiceModelStatus);

        editor.SpiceModelTranslate = true;
        var row = Assert.Single(comp.Parameters, p => p.Name == "Translate");
        Assert.Equal(("yes", false), (row.Expression, row.ShowOnSchematic));
        editor.SpiceModelTranslate = false;
        Assert.DoesNotContain(comp.Parameters, p => p.Name == "Translate");
    }
}
