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
        .subckt laplace a b
        E1 b 0 LAPLACE {V(a)} = {1/(1+s*1e-9)}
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
        const string cnl = "VDC:V1 in 0 Vdc=1 V\nSpiceModel:X1 in out File=\"parts.lib\" Name=\"laplace\"\nR:R1 out 0 R=50 Ohm";
        var deck = Deck(cnl);
        Assert.True(deck.Ok, string.Join("\n", deck.Refusals));
        Assert.Contains("X1 in out laplace", Elements(deck));

        var (nl, tb, _) = Bench(cnl + "\nanalysis DC1 type=dc Solver=vacask\n");
        string native = Assert.Throws<InvalidOperationException>(() => NonlinearDcEngine.Run(nl)).Message;
        Assert.Contains("X1 (laplace) runs on ngspice only", native);
        Assert.Contains("Laplace expression", native);
        Assert.Contains("X1 (laplace) runs on ngspice only", Assert.Single(TransientElements.Problems(nl)));
        var vacask = VacaskDeckWriter.Write(new VacaskDeckRequest { Netlist = nl, Analyses = tb.Analyses });
        Assert.Contains("runs on ngspice only", Assert.Single(vacask.Refusals).Message);

        Assert.Contains("cannot translate it", Assert.Single(Deck(cnl.Replace("Name=", "Translate=yes Name=")).Refusals).Message);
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
        var file = NgspiceRunner.RunSParam(sp, nl, _dir);
        var ours = SParameterEngine.Run(nl, sp.Expand(nl.ResolvedGlobals), AnalysisSettings.Default.WithNoiseOf(sp));
        foreach (string cube in new[] { "S", "Cs" })
        {
            var (a, b) = (file[cube], ours[cube]);
            Assert.Equal(b.ComplexValues.Length, a.ComplexValues.Length);
            double scale = Enumerable.Range(0, b.ComplexValues.Length).Max(k => b.ComplexValues[k].Magnitude);
            for (int k = 0; k < b.ComplexValues.Length; k++)
                Assert.True((a.ComplexValues[k] - b.ComplexValues[k]).Magnitude <= 1e-4 * scale, $"{cube}[{k}]: {a.ComplexValues[k]} against {b.ComplexValues[k]}");
        }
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
        comp.Parameters.Add(new EditableParameter { Name = "Name", Expression = "laplace" });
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
