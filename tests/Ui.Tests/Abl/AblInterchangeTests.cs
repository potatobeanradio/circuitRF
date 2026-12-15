// Brief ABL-1 §7: reading, importing and exporting ABL, on a hand-written library and on files circuitRF did not write.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Xml.Linq;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Interchange.Abl;
using CircuitRF.Design.Schematic;
using CircuitRF.Engine;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Abl;

public sealed class AblInterchangeTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "crf-abl-" + Guid.NewGuid().ToString("N")[..8])).FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ── a library written by hand ────────────────────────────────────────────────────────────────

    private static string Part(string library, string cell, string name, double x, double y, double angle, string pins,
                               string parameters = "", string flags = "", bool mirrorX = false, bool mirrorY = false)
    {
        string N(double v) => v.ToString("0.00000", CultureInfo.InvariantCulture);
        var sb = new StringBuilder($"<a:Instance libraryName='{library}' cellName='{cell}' viewName='symbol' instanceName='{name}' {flags}><a:Parameters>");
        foreach (string p in parameters.Split('|', StringSplitOptions.RemoveEmptyEntries))
            sb.Append($"<a:Parameter name='{p[..p.IndexOf('=')]}' value='{p[(p.IndexOf('=') + 1)..]}' visible='true'/>");
        sb.Append($"</a:Parameters><a:PlacementTransform x='{N(x)}' y='{N(y)}' angle='{N(angle)}' xScale='1' yScale='1' mirrorX='{(mirrorX ? "true" : "false")}' mirrorY='{(mirrorY ? "true" : "false")}'/><a:InstPins>");
        foreach (string p in pins.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] t = p.Split(':');
            sb.Append($"<a:InstPin instTermName='{(t.Length > 2 ? t[2] : "P" + t[0])}' instTermNumber='{t[0]}' pinName='P__{t[0]}'><a:Net name='{t[1]}'/></a:InstPin>");
        }
        return sb.Append("</a:InstPins></a:Instance>").ToString();
    }

    private static string Wire(string net, string points) =>
        $"<a:Wire layerNum='228'><a:Net name='{net}'/><a:GenPolyline width='0'><a:CenterLine hasArcs='false'><a:Points>{points}</a:Points></a:CenterLine></a:GenPolyline></a:Wire>";

    private static string Cell(string name, string shapes, params string[] instances) =>
        $"<a:Cell name='{name}'><a:Views><a:SchematicView name='schematic'><a:Shapes>{shapes}</a:Shapes><a:Instances>{string.Concat(instances)}</a:Instances></a:SchematicView></a:Views></a:Cell>";

    /// <summary>The prefix and namespace are not the usual ones, and a referenced technology states other units: neither may matter.</summary>
    private static string Xml(params string[] cells) =>
        "<a:ABLRoot xmlns:a='urn:test' version='1.13'><a:Library name='mine'><a:Technology><a:ReferencedTechnologies>"
                   + "<a:ReferencedTechnology><a:Technology><a:TechUnits><a:SchematicUnits oaUserUnits='micron'/></a:TechUnits></a:Technology></a:ReferencedTechnology>"
                   + "</a:ReferencedTechnologies><a:TechUnits><a:SchematicUnits oaUserUnits='inch'/></a:TechUnits></a:Technology>"
                   + $"<a:Cells>{string.Concat(cells)}</a:Cells></a:Library></a:ABLRoot>";

    private static AblLibrary Library(params string[] cells)
    {
        var read = AblReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(Xml(cells))), "mine.xml");
        Assert.True(read.Library is not null, read.Refusal);
        return read.Library!;
    }

    /// <summary>A three-element low-pass filter: the shunt parts share a wired ground, and pins are listed second first.</summary>
    private static string Filter(string seriesFlags = "") => Cell("filter",
        Wire("in", "0,0 1,0 2,0") + Wire("out", "3,0 4,0 5,0") + Wire("gnd", "1,-1 4,-1") + Wire("gnd", "2.5,-1 2.5,-1.25") + Wire("gnd", "0,-1 0,-1.5") + Wire("gnd", "5,-1 5,-1.5"),
        Part("ads_simulation", "Term", "Term1", 0, 0, -90, "2:gnd 1:in", "Num=1|Z=50 Ohm|Noise=yes|Vdc="),
        Part("ads_simulation", "Term", "Term2", 5, 0, -90, "1:out 2:gnd", "Num=2|Z=75 Ohm"),
        Part("ads_rflib", "C", "C1", 1, 0, -90, "2:gnd 1:in", "C=Cs pF|Temp=|_M="),
        Part("ads_rflib", "L", "L1", 2, 0, 0, "2:out 1:in", "L=6.8 nH", seriesFlags),
        Part("ads_rflib", "C", "C2", 4, 0, -90, "2:gnd 1:out", "C=2.2 pF"),
        Part("ads_rflib", "GROUND", "G1", 2.5, -1.25, -90, "1:gnd", "", "isGround='true'"),
        Part("ads_rflib", "GROUND", "G2", 0, -1.5, -90, "1:gnd", "", "isGround='true'"),
        Part("ads_rflib", "GROUND", "G3", 5, -1.5, -90, "1:gnd", "", "isGround='true'"),
        Part("ads_datacmps", "VAR", "VAR1", 0, 2, 0, "", "X=Cs=3.3", "isVAR='true'"),
        Part("ads_simulation", "S_Param", "SP1", 2, 2, 0, "", "Start=0.5 GHz|Stop=3 GHz|Step=0.25 GHz|CalcS=yes"));

    private AblImportResult Import(AblLibrary library, string into, params string[] cells)
    {
        string target = Directory.CreateDirectory(Path.Combine(_dir, into)).FullName;
        var r = AblImport.Import(library, "mine.xml", target, new AblImportOptions { Cells = cells.Length > 0 ? cells : null });
        foreach (string m in r.Messages) output.WriteLine(m);
        Assert.True(r.Ok, r.Refusal);
        return r;
    }

    private static string Csch(string cellDir) => Directory.GetFiles(CellFolder.SubFolderPath(cellDir, ViewType.Schematic), "*.csch").Single();

    private static EditableComponent Placed(string cellDir, string name) =>
        SchematicPersistence.LoadFromFile(Csch(cellDir)).model.Components.Single(c => c.InstanceName == name);

    private static (TestBench Tb, Complex[] S) Run(string cellDir)
    {
        var (lib, tb) = SchematicCircuit.FromSchematic(Csch(cellDir));
        return (tb, SOf(lib, tb));
    }

    private static Complex[] SOf(Library lib, TestBench tb)
    {
        double[] freqs = [.. Enumerable.Range(0, 11).Select(i => 0.5e9 + i * 0.25e9)];
        return SParameterEngine.Run(new Elaborator(lib).Elaborate(tb), freqs)["S"].ComplexValues;
    }

    private static double Worst(Complex[] a, Complex[] b) => a.Zip(b, (x, y) => (x - y).Magnitude).Max();

    /// <summary>Each net as the pins on it, whatever it is called.</summary>
    private static List<string> Nets(TestBench tb) =>
        [.. tb.Instances.SelectMany(i => i.NetBindings.Select((n, k) => (n, Pin: $"{i.InstanceName}.{k}"))).GroupBy(x => x.n)
              .Select(g => (g.Key == "0" ? "0: " : "") + string.Join(" ", g.Select(x => x.Pin).Order(StringComparer.Ordinal))).Order(StringComparer.Ordinal)];

    // ── import ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void AnImportedFilterRunsAsTheSameCircuitWrittenHere()
    {
        var r = Import(Library(Filter()), "a");
        Assert.True(r.Matched);
        Assert.Empty(r.SymbolCells);
        Assert.All(r.Parts, p => Assert.Equal(AblBecomes.Native, p.Becomes));
        var (tb, s) = Run(r.Cells[0]);
        var sweep = Assert.IsType<SParameterAnalysis>(Assert.Single(tb.Analyses));
        Assert.Equal(11, sweep.Freq.Expand().Length);

        var mine = new TestBench("t");
        mine.Instances.Add(new Instance("Term1", "Term", ["in", "0"], [new("Num", "1"), new("Z", "50", "Ohm")]));
        mine.Instances.Add(new Instance("Term2", "Term", ["out", "0"], [new("Num", "2"), new("Z", "75", "Ohm")]));
        mine.Instances.Add(new Instance("C1", "C", ["in", "0"], [new("C", "3.3", "pF")]));
        mine.Instances.Add(new Instance("L1", "L", ["in", "out"], [new("L", "6.8", "nH")]));
        mine.Instances.Add(new Instance("C2", "C", ["out", "0"], [new("C", "2.2", "pF")]));
        Assert.True(Worst(s, SOf(new Library("t"), mine)) < 1e-6);

        // Drawn as the file draws it: the wired ground keeps its wire and its one ground symbol.
        var model = SchematicPersistence.LoadFromFile(Csch(r.Cells[0])).model;
        Assert.Equal(3, model.Components.Count(c => c.Symbol == SymbolKind.Ground));
        Assert.Equal((1000.0, 500.0), model.Components.Where(c => c.Symbol == SymbolKind.Ground).Select(c => (c.X, c.Y)).Single(p => p.X == 1000));
    }

    [Theory]   // where terminal 2 lands, worked by hand: one inch along x, turned counter-clockwise, then mirrored
    [InlineData(0, false, false, 1, 0)]
    [InlineData(90, false, false, 0, 1)]
    [InlineData(180, false, false, -1, 0)]
    [InlineData(270, false, false, 0, -1)]
    [InlineData(0, true, false, 1, 0)]
    [InlineData(90, true, false, 0, -1)]
    [InlineData(0, false, true, -1, 0)]
    [InlineData(90, false, true, 0, 1)]
    public void ATwoPinPartLandsWhereTheFilePutsIt(double angle, bool mirrorX, bool mirrorY, double dx, double dy)
    {
        var r = Import(Library(Cell("c", "", Part("ads_rflib", "R", "R1", 2, 3, angle, "1:a 2:b", "R=10 Ohm", "", mirrorX, mirrorY))), "a");
        var c = Placed(r.Cells[0], "R1");
        var pins = SymbolPortDefs.For(c).Select(p => SchematicGeometry.LocalToWorld(p.LocalX, p.LocalY, c.X, c.Y, c.Rotation, c.MirrorX)).ToList();
        Assert.Equal((800.0, -1200.0), pins[0]);
        Assert.Equal((800 + 400 * dx, -1200 - 400 * dy), pins[1]);
    }

    private static string Pair(string part, string extra = "") => Cell("c", "",
        Part("ads_simulation", "Term", "Term1", 0, 0, -90, "1:a 2:g", "Num=1|Z=50 Ohm"), Part("ads_simulation", "Term", "Term2", 9, 0, -90, "1:b 2:g", "Num=2|Z=50 Ohm"),
        Part("ads_rflib", "GROUND", "G1", 0, -1, -90, "1:g", "", "isGround='true'"), part, extra);

    private static Complex[] Pair(params Instance[] between)
    {
        var mine = new TestBench("t");
        mine.Instances.Add(new Instance("P1", "Term", ["a", "0"], [new("Num", "1"), new("Z", "50", "Ohm")]));
        mine.Instances.Add(new Instance("P2", "Term", ["b", "0"], [new("Num", "2"), new("Z", "50", "Ohm")]));
        foreach (var i in between) mine.Instances.Add(i);
        return SOf(new Library("t"), mine);
    }

    private const string Board = "H=20 mil|Er=3.5|Mur=1|Cond=5.8e7|Hu=1e33 mm|T=35 um|TanD=0.002|Rough=0 um";
    private static readonly ParameterAssignment[] OnBoard = [new("H", "0.508", "mm"), new("T", "35", "um"), new("Er", "3.5"), new("Sigma", "5.8e7"), new("TanD", "0.002")];

    [Fact]
    public void MicrostripIsNative_OnTheSubstrateTheFileStates()
    {
        string two = Part("ads_tlines", "MSUB", "Board", 0, 4, 0, "", Board) + Part("ads_tlines", "MSUB", "Film", 2, 4, 0, "", Board.Replace("20 mil", "5 mil", StringComparison.Ordinal).Replace("3.5", "9.8", StringComparison.Ordinal));
        var r = Import(Library(Pair(Part("ads_tlines", "MLIN", "TL1", 1, 0, 0, "1:a 2:m", "Subst=\"Board\"|W=44 mil|L=12 mm|Wall1=1.0E+30 mil|Mod=Kirschning"),
                                    Part("ads_tlines", "MLIN", "TL2", 4, 0, 0, "1:m 2:b", "Subst=\"Film\"|W=0.2 mm|L=5 mm") + two)), "a");
        Assert.True(r.Matched);
        Assert.Empty(r.SymbolCells);
        Assert.True(File.Exists(r.Technology));
        var film = OnBoard.Select(o => o.Name switch { "H" => new ParameterAssignment("H", "0.127", "mm"), "Er" => new ParameterAssignment("Er", "9.8"), _ => o });
        var mine = Pair(new Instance("T1", "MLIN", ["a", "m"], [new("W", "1.1176", "mm"), new("L", "12", "mm"), .. OnBoard]),
                        new Instance("T2", "MLIN", ["m", "b"], [new("W", "0.2", "mm"), new("L", "5", "mm"), .. film]));
        Assert.True(Worst(Run(r.Cells[0]).S, mine) < 1e-9);
    }

    [Fact]
    public void TransformersAndCoupledInductorsAreNative()
    {
        var r = Import(Library(Pair(Part("ads_rflib", "TF", "TF1", 2, 0, 0, "1:a 3:g 2:b 4:g", "T=2"))), "a");
        Assert.True(r.Matched);
        // 2:1 down to 50 Ohm is 200 Ohm seen from port 1.
        Assert.Equal(0.6, Run(r.Cells[0]).S[0].Real, 6);

        r = Import(Library(Pair(Part("ads_rflib", "L", "La", 2, 0, -90, "1:a 2:g", "L=4 nH"), Part("ads_rflib", "L", "Lb", 4, 0, -90, "1:b 2:g", "L=9 nH")
                                + Part("ads_rflib", "Mutual", "M1", 3, 1, 0, "", "K=0.5|M=|Inductor1=\"La\"|Inductor2=\"Lb\""))), "b");
        var mine = Pair(new Instance("La", "L", ["a", "0"], [new("L", "4", "nH")]), new Instance("Lb", "L", ["b", "0"], [new("L", "9", "nH")]),
                        new Instance("M1", "Mutual", [], [new("Inductor1", "\"La\""), new("Inductor2", "\"Lb\""), new("M", "3", "nH")]));
        Assert.True(Worst(Run(r.Cells[0]).S, mine) < 1e-9);
    }

    [Fact]
    public void APartWithNoCounterpartTakesTheSuggestion_OrWhatIsChosenForIt()
    {
        var library = Library(Cell("c", Wire("a", "0,0 1,0"),
            Part("ads_rflib", "R", "R1", 1, 0, 0, "1:a 2:b", "R=10 Ohm|TC1=0.001"),       // a temperature coefficient, which circuitRF's has not
            Part("kit", "R", "R3", 4, 2, 0, "1:c 2:a", "R=12 Ohm"),                        // somebody else's R
            Part("kit", "XYZ", "X1", 0, 2, 90, "3:c:S 1:a:D 2:b:G", "Q=20 uS|T=1 nsec|Cgs=")));
        var r = Import(library, "a");
        Assert.True(r.Matched);
        Assert.Equal(["R1 Native", "R3 Native", "X1 SymbolCell"], r.Parts.Select(p => $"{p.Instance} {p.Becomes}"));
        Assert.Contains(r.Messages, m => m.Contains("R1", StringComparison.Ordinal) && m.Contains("TC1=0.001", StringComparison.Ordinal));
        Assert.Equal("12", Placed(r.Cells[0], "R3").Parameters.Single(p => p.Name == "R").Expression);
        var q = Placed(r.Cells[0], "X1");
        Assert.Equal(("1", "ns"), (q.Parameters.Single(p => p.Name == "T").Expression, q.Parameters.Single(p => p.Name == "T").Unit));
        Assert.Equal(AblImport.SymbolOnly, r.Types.Single(t => t.Cell == "XYZ").Suggested);

        AblImportResult Mapped(string into, string part, string becomes) =>
            AblImport.Import(library, "mine.xml", Directory.CreateDirectory(Path.Combine(_dir, into)).FullName, new AblImportOptions { Map = new Dictionary<string, string> { [part] = becomes } });
        var chosen = Mapped("b", "kit/XYZ", "FET_Statz");
        Assert.True(chosen.Ok && chosen.Matched, chosen.Refusal);
        Assert.Equal(SymbolKind.FetStatz, Placed(chosen.Cells[0], "X1").Symbol);
        Assert.Empty(chosen.SymbolCells);
        Assert.Equal(3, Mapped("c", "R", AblImport.SymbolOnly).SymbolCells.Count);   // the name alone is every library's part of that name
        Assert.Contains("NoSuch", Mapped("d", "XYZ", "NoSuch").Refusal, StringComparison.Ordinal);
        Assert.Contains("ABC", Mapped("d", "ABC", "R").Refusal, StringComparison.Ordinal);

        // The same parts again: the symbol cell already there is used.
        Directory.Delete(r.Cells[0], recursive: true);
        Assert.Empty(Import(library, "a").SymbolCells);
    }

    [Fact]
    public void ACellOfTheFileIsAnInstanceOfIt_WhateverTheOrder()
    {
        string top = Cell("top", "",
            Part("ads_simulation", "Term", "Term1", 0, 0, -90, "1:in 2:g", "Num=1|Z=50 Ohm"), Part("ads_simulation", "Term", "Term2", 5, 0, -90, "1:out 2:g", "Num=2|Z=50 Ohm"),
            Part("ads_rflib", "GROUND", "G1", 0, -1, -90, "1:g", "", "isGround='true'"),
            Part("mine", "pad", "X1", 2, 0, 0, "2:out:B 1:in:A"));
        string pad = Cell("pad", "", Part("ads_rflib", "R", "R1", 0, 0, 0, "1:A 2:B", "R=25 Ohm"));
        var r = Import(Library(top, pad), "a", "top");
        Assert.True(r.Matched);
        Assert.Equal(["top", "pad"], r.Cells.Select(Path.GetFileName));
        var s = Run(r.Cells[0]).S;
        Assert.Equal(0.8, s[2].Real, 9);   // 2·50 / (2·50 + 25)
    }

    [Fact]
    public void DeactivatedIsOpen_AndDeactivatedShortIsShort()
    {
        Assert.Equal(DisableState.Open, Placed(Import(Library(Filter("deactivated='true'")), "a").Cells[0], "L1").Disable);
        Assert.Equal(DisableState.Short, Placed(Import(Library(Filter("deactivated='true' deactivatedShort='true'")), "b").Cells[0], "L1").Disable);
    }

    [Fact]
    public void SourcesKeepTheirSignPowerAndPhase()
    {
        var r = Import(Library(Cell("c", "",
            Part("ads_sources", "I_DC", "I1", 0, 0, 0, "1:a 2:b", "Idc=2 mA"), Part("ads_sources", "V_DC", "V1", 0, 2, 0, "1:a 2:b", "Vdc=3 V"),
            Part("ads_sources", "P_1Tone", "P1", 0, 4, 0, "1:a 2:b", "Num=1|Z=50 Ohm|P=polar(dbmtow(10),30)|Freq=2 GHz|Noise=yes"),
            Part("ads_sources", "V_1Tone", "V2", 0, 6, 0, "1:a 2:b", "V=polar(2,0) V|Freq=1 GHz"))), "a");
        Assert.True(r.Matched);
        var (_, tb) = SchematicCircuit.FromSchematic(Csch(r.Cells[0]));
        Instance I(string n) => tb.Instances.Single(i => i.InstanceName == n);
        Assert.Equal(["b", "a"], I("I1").NetBindings);   // the file's draws current in at terminal 1; circuitRF's drives it out of its first pin
        Assert.Equal(["a", "b"], I("V1").NetBindings);
        string P(string n, string p) => I(n).Overrides.Single(o => o.Name == p) is var o ? $"{o.Expression} {o.Unit}" : "";
        Assert.Equal(("10 dBm", "30 deg", "2 V"), (P("P1", "Pavl"), P("P1", "Phase"), P("V2", "V")));
    }

    [Theory]
    [InlineData("10.0 pF", "10.0", "pF")]
    [InlineData("1.0 nsec", "1.0", "ns")]
    [InlineData("2*log(x)+ln(y) Ohm", "2*log10(x)+ln(y)", "Ohm")]   // log is base 10 there and natural here
    [InlineData("50+j*10", "50+j*10", "")]
    [InlineData("file{DAC1, 1}", null, null)]
    [InlineData("spline(x)", null, null)]
    public void AValueIsReadWithTheMeaningItHas(string text, string? expression, string? unit) =>
        Assert.Equal(expression is null ? null : (expression, unit!), AblValue.Parse(text));

    [Fact]
    public void AValueThatCannotBeReadIsAVariableLeftUndefined_AndTheRunNamesIt()
    {
        var r = Import(Library(Cell("c", "", Part("ads_rflib", "R", "R1", 0, 0, 0, "1:a 2:b", "R=spline(x) Ohm"))), "a");
        Assert.Contains(r.Messages, m => m.Contains("R1_R is not defined", StringComparison.Ordinal) && m.Contains("spline(x)", StringComparison.Ordinal));
        var e = Assert.ThrowsAny<Exception>(() => { var (lib, tb) = SchematicCircuit.FromSchematic(Csch(r.Cells[0])); new Elaborator(lib).Elaborate(tb); });
        output.WriteLine(e.Message);
        Assert.Contains("R1_R", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ARefusalWritesNothing()
    {
        var read = AblReader.Read(new MemoryStream("<a:ABLRoot xmlns:a='x'>\n<a:Library>\n</a:Wrong>"u8.ToArray()), "bad.xml");
        Assert.Contains("line 3", read.Refusal, StringComparison.Ordinal);
        Directory.CreateDirectory(Path.Combine(_dir, "filter"));
        var r = AblImport.Import(Library(Cell("other", "", Part("kit", "Q", "Q1", 0, 0, 0, "1:a")), Filter()), "mine.xml", _dir);
        Assert.False(r.Ok);
        Assert.Equal(["filter"], Directory.GetFileSystemEntries(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public void TheUserPageListsEveryPart()
    {
        string page = File.ReadAllText(FixturePaths.Find("docs/user/src/reference/abl-interchange.md")!);
        Assert.All(AblPartMap.Rows.Where(r => r.Kind is not (SymbolKind.Snp or SymbolKind.Filter)), row => Assert.Contains($"`{row.Cell}`", page, StringComparison.Ordinal));
    }

    // ── loopback (R-abl-34) ──────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("deactivated='true' deactivatedShort='true'")]
    public void DesignToAblToDesign_IsTheSameCircuit(string seriesFlags)
    {
        string first = Import(Library(Filter(seriesFlags)), "a").Cells[0];
        string one = Path.Combine(_dir, "one.xml"), two = Path.Combine(_dir, "two.xml");
        var w = AblExport.Write([first], one);
        Assert.True(w.Ok, w.Refusal);
        Assert.True(AblExport.Write([Csch(first)], two).Ok);
        Assert.Equal(File.ReadAllText(one).Replace("\"one\"", "\"two\""), File.ReadAllText(two));

        var back = Import(AblReader.Read(one).Library!, "b");
        Assert.True(back.Matched);
        Assert.Equal(Placed(first, "L1").Disable, Placed(back.Cells[0], "L1").Disable);
        var (tb1, s1) = Run(first);
        var (tb2, s2) = Run(back.Cells[0]);
        Assert.Equal(Nets(tb1), Nets(tb2));
        Assert.Equal(tb1.Analyses.OfType<SParameterAnalysis>().Single().Freq.Expand(), tb2.Analyses.OfType<SParameterAnalysis>().Single().Freq.Expand());
        Assert.True(Worst(s1, s2) < 1e-12);
    }

    /// <summary>Everything circuitRF places, in its own names: a cell with ports and a parameter, variables, an analysis ABL's
    /// own blocks do not hold, a measurement, a microstrip line, and parts ABL has no name for.</summary>
    [Fact]
    public void EveryComponentIsExported_AndComesBackAsItself()
    {
        string ws = Directory.CreateDirectory(Path.Combine(_dir, "ws")).FullName;
        EditableComponent C(SymbolKind kind, string name, double x, double y, params (string, string, string)[] values)
        {
            var c = new EditableComponent { Symbol = kind, InstanceName = name, X = x, Y = y };
            foreach (var (n, e, u) in values) c.Parameters.Add(new EditableParameter { Name = n, Expression = e, Unit = u, ShowOnSchematic = true });
            return c;
        }
        static void Label(SchematicEditModel m, EditableComponent c, int pin, string net)
        {
            var p = AblParts.PinsOf(c)[pin];
            m.NetLabels.Add(new EditableNetLabel { X = c.X + p.X, Y = c.Y + p.Y, Name = net });
        }

        var top = new SchematicEditModel();
        var hb = new HarmonicBalanceAnalysis("HB1") { ToneExpr = "2", ToneUnit = "GHz", MaxHarmonicExpr = "5" };
        top.Analyses.Add(hb);
        var parts = new (EditableComponent C, string[] Nets)[]
        {
            (C(SymbolKind.P1Tone, "SRC", 0, 0, ("Num", "1", ""), ("Z", "50", "Ohm"), ("Pavl", "Pin", "dBm"), ("Freq", "2", "GHz")), ["in", "0"]),
            (C(SymbolKind.Mlin, "TL1", 1000, 0, ("W", "1.1", "mm"), ("L", "len", "mm")), ["in", "g"]),
            (C(SymbolKind.FetCurtice, "Q1", 2000, 0, ("Beta", "0.05", ""), ("Vto", "-2", "V")), ["g", "out", "0"]),
            (C(SymbolKind.Term, "Term2", 3000, 0, ("Num", "2", ""), ("Z", "50", "Ohm")), ["out", "0"]),
            (C(SymbolKind.Var, "VAR1", 0, 2000, ("Pin", "10", ""), ("len", "12", "")), []),
            (C(SymbolKind.Meas, "MEAS1", 1000, 2000, ("Pout", "dBm(HB1.P(\"out\"))   ; in the 50 Ohm", "")), []),
        };
        foreach (var (c, nets) in parts)
        {
            top.Components.Add(c);
            for (int k = 0; k < nets.Length; k++)
                if (nets[k] != "0") Label(top, c, k, nets[k]);
                else { var p = AblParts.PinsOf(c)[k]; top.Components.Add(NetlistSchematic.NewGround(c.X + p.X, c.Y + p.Y, 0, 1, top.Components.Count)); }
        }
        CellCreate.Create(ws, "amp", schematic: top);

        string file = Path.Combine(_dir, "out.xml");
        var w = AblExport.Write([Path.Combine(ws, "amp")], file);
        Assert.True(w.Ok, w.Refusal);
        foreach (string m in w.Messages) output.WriteLine(m);
        string[] placed = [.. XDocument.Load(file).Descendants().Where(e => L(e) == "Instance").Select(e => $"{A(e, "libraryName")}/{A(e, "cellName")}").Distinct()];
        foreach (string part in new[] { "circuitRF/P1Tone", "circuitRF/MLIN", "circuitRF/FET_Curtice", "ads_simulation/Term", "circuitRF/VAR", "circuitRF/Analysis", "circuitRF/MEAS" })
            Assert.Contains(part, placed, StringComparer.Ordinal);

        var back = Import(AblReader.Read(file).Library!, "back");
        Assert.True(back.Matched);
        Assert.Empty(back.SymbolCells);
        TestBench Bench(string dir) => SchematicCircuit.FromSchematic(Csch(dir)).Tb;
        var (a, b) = (Bench(Path.Combine(ws, "amp")), Bench(back.Cells[0]));
        Assert.Equal(Nets(a), Nets(b));
        static string Of(Instance i) => $"{i.Reference} {i.InstanceName} " + string.Join(" ", i.Overrides.Where(o => i.Reference != "MLIN" || o.Name is "W" or "L").Select(o => $"{o.Name}={o.Expression} {o.Unit}"));
        Assert.Equal(a.Instances.Select(Of).Order(StringComparer.Ordinal), b.Instances.Select(Of).Order(StringComparer.Ordinal));
        Assert.Equal(a.GlobalVariables.Select(v => $"{v.Name}={v.Expression}"), b.GlobalVariables.Select(v => $"{v.Name}={v.Expression}"));
        Assert.Equal(AnalysisSerialization.Serialize(a.Analyses, []), AnalysisSerialization.Serialize(b.Analyses, []));
        Assert.Equal(a.Measurements.Select(m => m.Expression), b.Measurements.Select(m => m.Expression));
    }

    [Fact]
    public void AnExportedCellTakesTheCellsItPlacesWithIt()
    {
        string top = Cell("top", "",
            Part("ads_simulation", "Term", "Term1", 0, 0, -90, "1:in 2:g", "Num=1|Z=50 Ohm"), Part("ads_simulation", "Term", "Term2", 5, 0, -90, "1:out 2:g", "Num=2|Z=50 Ohm"),
            Part("ads_rflib", "GROUND", "G1", 0, -1, -90, "1:g", "", "isGround='true'"), Part("mine", "pad", "X1", 2, 0, 0, "2:out:B 1:in:A", "Rs=25 Ohm"));
        var first = Import(Library(top, Cell("pad", "", Part("ads_rflib", "R", "R1", 0, 0, 0, "1:A 2:B", "R=Rs"))), "a");
        // The cell declares the parameter, as a cell made here does.
        string ccell = Path.Combine(first.Cells[1], CellFolder.CcellFileName);
        var pad = CellPersistence.LoadFromFile(ccell);
        pad.Parameters = [new CcellParameter { Name = "Rs", DefaultExpression = "10", Unit = "Ohm" }];
        CellPersistence.SaveToFile(ccell, pad);

        string file = Path.Combine(_dir, "top.xml");
        var w = AblExport.Write([first.Cells[0]], file);
        Assert.Equal(["top", "pad"], w.Cells);
        var back = Import(AblReader.Read(file).Library!, "b");
        Assert.True(back.Matched);
        Assert.Equal(0.8, Run(first.Cells[0]).S[2].Real, 9);
        Assert.Equal(0.8, Run(back.Cells[0]).S[2].Real, 9);
        Assert.Equal("10", Assert.Single(CellPersistence.LoadFromFile(Path.Combine(back.Cells[1], CellFolder.CcellFileName)).Parameters).DefaultExpression);
    }

    // ── entry points ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void ConvertImportsAndExportsWhatTheWindowDoes()
    {
        string file = Path.Combine(_dir, "mine.xml"), into = Path.Combine(_dir, "cli");
        File.WriteAllText(file, Xml(Filter(), Cell("other", "", Part("ads_rflib", "R", "R1", 0, 0, 0, "1:a 2:b", "R=1 Ohm"))));
        Assert.Equal(CircuitRF.Design.Layout.Interchange.InterchangeFormat.Abl, CircuitRF.Design.Layout.Interchange.InterchangeDetect.Detect(file));
        Assert.Equal((0, "filter\nother"), Cli("convert", file, "--list-cells"));

        Assert.Equal((0, Path.Combine(into, "filter")), Cli("convert", file, "-o", into, "--cell", "filter"));
        string here = Import(AblReader.Read(file).Library!, "here", "filter").Cells[0];
        static string NoDate(string f) => System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(f), "\"ImportedUtc\": \"[^\"]*\"", "");
        Assert.Equal(NoDate(Csch(here)), NoDate(Csch(Path.Combine(into, "filter"))));

        string mine = Path.Combine(_dir, "x", "out.xml"), theirs = Path.Combine(_dir, "out.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(mine)!);
        Assert.Equal(0, Cli("convert", into, "-o", theirs, "--to", "abl").Exit);   // a folder is every cell in it
        Assert.True(AblExport.Write([here], mine).Ok);
        Assert.Equal(File.ReadAllText(mine), File.ReadAllText(theirs));

        Assert.Equal(1, Cli("convert", file, "-o", Path.Combine(_dir, "a.gds")  , "--to", "gdsii").Exit);
        string ws = Directory.CreateDirectory(Path.Combine(_dir, "ws")).FullName;
        Assert.Equal((0, Path.Combine(ws, "other")), Cli("import", "schematic", file, "--into", ws, "--cell", "other", "--map", "R=L"));
        Assert.Equal(SymbolKind.Inductor, Placed(Path.Combine(ws, "other"), "R1").Symbol);
    }

    [Fact]
    public async System.Threading.Tasks.Task TheDialogImportsAPartAsWhatIsChosenForIt()
    {
        string file = Path.Combine(_dir, "mine.xml");
        File.WriteAllText(file, Xml(Cell("c", "", Part("kit", "XYZ", "X1", 0, 0, 0, "1:a 2:b 3:c"))));
        var vm = new CircuitRF.Ui.ViewModels.ImportAblViewModel(file, _dir);
        await vm.Loaded;
        var row = Assert.Single(vm.Parts);
        Assert.Equal((0, "symbol only (suggested)"), (row.Choice, row.Choices[0]));
        row.Choice = row.Values.ToList().IndexOf("FET_Statz");
        await vm.Loaded;
        Assert.Same(row, Assert.Single(vm.Parts));
        Assert.Equal(SymbolKind.FetStatz, Placed(vm.Import().Cells[0], "X1").Symbol);
    }

    private (int Exit, string Out) Cli(params string[] args)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "circuitRF.slnx"))) root = root.Parent;
        var info = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add(Directory.GetFiles(Path.Combine(root!.FullName, "src", "Cli", "bin"), "CircuitRF.Cli.dll", SearchOption.AllDirectories)
            .MaxBy(File.GetLastWriteTimeUtc)!);
        foreach (string a in args) info.ArgumentList.Add(a);
        info.Environment[CircuitRF.Design.UserStateDirectory.EnvironmentVariable] = Path.Combine(_dir, "state");
        using var p = System.Diagnostics.Process.Start(info)!;
        var error = p.StandardError.ReadToEndAsync();
        string text = p.StandardOutput.ReadToEnd().Replace("\r\n", "\n").Trim();
        p.WaitForExit();
        output.WriteLine(error.Result);
        return (p.ExitCode, text);
    }

    /// <summary>What the second loop may lose, by element path: what is not read yet, where a label is drawn, and an internal flag.</summary>
    private static readonly string[] KnownLosses =
    [
        "Library/Technology/", "Library/LibraryPreferences", "Instance/AnnotationLocation", "Instance@specialFlagCode", "SchematicView/Shapes/oaText",
        "InstPin@isNetForced",
    ];

    [FixtureFact("testdata/abl-sources/library-a.xml", "real ABL files are never committed; see testdata/abl-sources/README.md")]
    public void RealFileToDesignToAbl_KeepsEverythingTheImportCarried()
    {
        foreach (string file in Directory.GetFiles(FixturePaths.Find("testdata/abl-sources")!, "*.xml"))
        {
            var read = AblReader.Read(file);
            Assert.True(read.Library is not null, read.Refusal);
            string target = Directory.CreateDirectory(Path.Combine(_dir, Path.GetFileNameWithoutExtension(file))).FullName;
            var r = AblImport.Import(read.Library!, file, target);
            foreach (string m in r.Messages) output.WriteLine(m);
            Assert.True(r.Ok && r.Matched, r.Refusal);
            string back = Path.Combine(_dir, "back.xml");
            var w = AblExport.Write(r.Cells, back);
            Assert.True(w.Ok, w.Refusal);

            // Every element and attribute name, by its path, that the real file has and ours does not, and the reverse.
            var theirs = Shape(file);
            var ours = Shape(back);
            Assert.DoesNotContain(theirs.Except(ours), p => !KnownLosses.Any(k => p.Contains(k, StringComparison.Ordinal)));
            Assert.DoesNotContain(ours.Except(theirs), p => !p.Contains("Library/Technology/", StringComparison.Ordinal));
            // Every instance with its part, parameters, place and pins; every net as the pins on it; every wire the file draws.
            // A part written under circuitRF's name for it has that name's parameters and terminals.
            string[] renamed = [.. r.Parts.Where(p => p.Becomes == AblBecomes.Native && AblPartMap.Rows.Any(x => x.Cell == p.SourceCell && x.ExportLibrary is null)).Select(p => p.Instance)];
            Assert.Equal(Instances(file, renamed), Instances(back, renamed));
            Assert.Equal(NetsOf(file, renamed), NetsOf(back, renamed));
            Assert.Equal(renamed.Order(StringComparer.Ordinal), XDocument.Load(back).Descendants().Where(e => L(e) == "Instance" && A(e, "libraryName") == AblParts.Library).Select(e => A(e, "instanceName")).Order(StringComparer.Ordinal));
            Assert.Empty(WiresOf(file).Except(WiresOf(back)));
        }
    }

    private static string L(XElement e) => e.Name.LocalName;

    private static string A(XElement e, string name) => e.Attribute(name)?.Value ?? "";

    private static HashSet<string> Shape(string file) =>
        [.. XDocument.Load(file).Descendants().SelectMany(e =>
        {
            string path = string.Join("/", e.AncestorsAndSelf().Reverse().Select(L));
            return e.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => $"{path}@{a.Name.LocalName}").Prepend(path);
        })];

    private static string Numbers(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v.ToString("0.###", CultureInfo.InvariantCulture) : s;

    private static List<string> Instances(string file, string[] but) =>
        [.. XDocument.Load(file).Descendants().Where(e => L(e) == "Instance" && !but.Contains(A(e, "instanceName"))).Select(i =>
            string.Join(" ", new[] { "libraryName", "cellName", "viewName", "instanceName", "deactivated", "deactivatedShort", "isGround", "isVAR" }.Select(a => A(i, a)))
            + " | " + string.Join(" ", i.Descendants().Where(e => L(e) == "Parameter").Select(p => $"{A(p, "name")}={A(p, "value")}"))
            + " | " + string.Join(" ", i.Elements().Single(e => L(e) == "PlacementTransform").Attributes().Select(a => Numbers(a.Value)))
            + " | " + string.Join(" ", i.Descendants().Where(e => L(e) == "InstPin").Select(p => $"{A(p, "instTermNumber")}:{A(p, "instTermName")}:{A(p, "pinName")}").Order(StringComparer.Ordinal)))
            .Order(StringComparer.Ordinal)];

    private static List<string> NetsOf(string file, string[] but) =>
        [.. XDocument.Load(file).Descendants().Where(e => L(e) == "InstPin" && !but.Contains(A(e.Ancestors().First(a => L(a) == "Instance"), "instanceName")))
              .GroupBy(p => (Cell: A(p.Ancestors().First(e => L(e) == "Cell"), "name"), Net: A(p.Elements().First(), "name")))
              .Select(g => g.Key.Cell + ": " + string.Join(" ", g.Select(p => $"{A(p.Ancestors().First(e => L(e) == "Instance"), "instanceName")}.{A(p, "instTermNumber")}").Order(StringComparer.Ordinal)))
              .Order(StringComparer.Ordinal)];

    private static List<string> WiresOf(string file) =>
        [.. XDocument.Load(file).Descendants().Where(e => L(e) == "Points").Select(p => string.Join(" ", p.Value.Split([' ', ',']).Select(Numbers)))];
}
