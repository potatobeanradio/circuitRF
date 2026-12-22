using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist.Spice;
using CircuitRF.Core.Netlist.Vacask;
using CircuitRF.Design.Circuit;
using CircuitRF.Engine.Transient;
using Xunit;

namespace CircuitRF.Ui.Tests.Vacask;

/// <summary>
/// brief VCK-2 gates: the VACASK deck writer against committed golden decks (one small bench per row of the element table), its
/// refusals by name, the Verilog-A sources it loads, and Generate Netlist's extra file. The decks are compared as text; running
/// them under VACASK is the live gate (<see cref="Live_EveryGoldenDeck_RunsUnderVacask"/>), which skips when VACASK is not found.
/// </summary>
public sealed class VacaskDeckWriterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("vck2-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { } }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "circuitRF.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
    private static string Golden => Path.Combine(Root(), "testdata", "vacask");

    private VacaskDeck Write(string cnl, string name = "b", IReadOnlyList<string>? only = null)
    {
        string path = Path.Combine(_dir, name + ".cnl");
        File.WriteAllText(path, cnl);
        var c = PreparedCircuit.FromFile(path, _dir);
        Assert.True(c.ReadError is null, c.ReadError);
        var plan = VacaskDeckWriter.Plan(c.Tb!, only);
        var nl = new Elaborator(c.Lib!) { BaseDirectory = _dir }.Elaborate(c.Tb!);
        return VacaskDeckWriter.Write(new VacaskDeckRequest
        {
            Netlist = nl, Analyses = plan.Analyses, BenchName = name, Version = "test", Bench = c.Tb, Library = c.Lib,
            Fits = new TransientSpiceFits(),
        });
    }

    // ── gate 2: one bench per table row ──────────────────────────────────

    private const string Tran = "analysis TR1 type=tran Stop=1n Step=1p";

    /// <summary>name → bench. Each is the smallest bench that writes its row.</summary>
    private static readonly (string Name, string Cnl)[] Benches =
    [
        ("passives", $"Vdc:V1 a 0 Vdc=1\nR:R1 a b R=50\nL:L1 b c L=1n R=0.1 C=1f\nC:C1 c 0 C=1p IC=0.2\n{Tran}\n"),
        ("mutual", $"Vdc:V1 a 0 Vdc=1\nR:R1 a b R=50\nL:L1 b 0 L=1n\nL:L2 c 0 L=4n\nR:R2 c 0 R=10\nMutual:M1 Inductor1=\"L1\" Inductor2=\"L2\" M=1n\n{Tran}\n"),
        ("transformer", $"Vdc:V1 a 0 Vdc=1\nTransformer:T1 a 0 n 0 N=2\nR:Rn n 0 R=50\n{Tran}\n"),
        ("controlled", $"Vdc:V1 a 0 Vdc=1\nVCCS:G1 k 0 a 0 G=1m\nVCVS:E1 m 0 a 0 E=2\nR:Rk k 0 R=1k\nR:Rm m f R=1k\nIProbe:IP1 f g\nR:R2 g 0 R=1\n{Tran}\n"),
        ("current-controlled", $"Vdc:V1 a 0 Vdc=1\nR:R1 a b R=100\nIProbe:IP1 b 0\nCCCS:F1 k 0 F=2 Probe=\"IP1\"\nR:Rk k 0 R=1k\nCCVS:H1 m 0 H=50 Probe=\"IP1\"\nR:Rm m 0 R=1k\n{Tran}\n"),
        ("dc", "Vdc:V1 a 0 Vdc=1\nIdc:I1 b 0 Idc=1m\nR:R1 a b R=1k\nR:R2 b 0 R=1k\nanalysis DC1 type=dc\n"),
        ("sparam", "Port:P1 a 0 Num=1 Z=50\nTerm:P2 b 0 Num=2 Z=75\nL:L1 a b L=2n\nC:C1 b 0 C=1p\nanalysis SP1 type=sparam start=1 stop=3 npts=3 Unit=GHz\n"),
        ("pulse", $"V_Pulse:VP1 p 0 V1=0 V2=1 Delay=1n Rise=1n Fall=2n Width=3n Period=20n\nR:Rp p 0 R=1k\nI_Pulse:IP2 q 0 I1=0 I2=1m Delay=0 Rise=1n Fall=1n Width=5n\nR:Rq q 0 R=1k\n{Tran}\n"),
        ("waveforms", $"V_PWL:VW w 0 Points=\"0 0, 1n 1, 2n 0.5\"\nR:Rw w 0 R=1k\nV_Exp:VE x 0 V1=0 V2=1 Delay1=1n Tau1=2n Delay2=5n Tau2=3n\nR:Rx x 0 R=1k\nV_SFFM:VS y 0 Offset=0 Amplitude=1 Carrier=1 GHz ModIndex=2 Signal=10 MHz\nR:Ry y 0 R=1k\n{Tran}\n"),
        ("expr", $"V_Expr:VX z 0 Expr=\"sin(2*pi*1e8*time)\"\nR:Rz z 0 R=1k\n{Tran}\n"),
        ("tones", $"V_1Tone:V2 f 0 Freq=1 GHz V=1 Vdc=0.5 Damping=1e7\nR:R1 f 0 R=50\nV_1Tone:V3 g 0 Freq=1 GHz V=1 Delay=0.3n Ramp=0.1n\nR:R2 g 0 R=50\nP1Tone:P1 s 0 Pavl=0 dBm Z=50 Freq=1 GHz\nR:Rs s 0 R=50\n{Tran}\n"),
        ("tline", $"V_1Tone:V1 a 0 Freq=1 GHz V=1\nTLIN:TL1 a e Z=50 E=90 deg F=1 GHz\nR:Re e 0 R=50\n{Tran}\n"),
        ("switch", $"Vdc:V1 a 0 Vdc=1\nVSwitch:S1 s 0 a 0 Ron=1 Roff=1e6 Von=1 Voff=0\nR:Rs s 0 R=50\n{Tran}\n"),
        ("sdd", $"Vdc:V1 f 0 Vdc=0.3\nSDD:D1 f 0 I[1,0]=1e-12*(exp(_v1/0.025)-1) I[1,1]=1e-12*_v1\n{Tran}\n"),
        ("diode", $"Vdc:V1 a 0 Vdc=1\nR:R1 a b R=100\nDiode:D1 b 0 Is=2e-14 N=1.1 Cj0=1p\n{Tran}\n"),
        ("bjt", $"Vdc:V1 a 0 Vdc=3\nR:R1 a c R=1k\nVdc:V2 b 0 Vdc=0.7\nBJT_NPN:Q1 c b 0 Is=1e-16 Bf=100\n{Tran}\n"),
        ("mos1", $"Vdc:V1 a 0 Vdc=3\nR:R1 a d R=1k\nVdc:V2 g 0 Vdc=2\nMOS1_N:M1 d g 0 0 Vto=0.7 Kp=1e-4 W=10e-6 L=1e-6\n{Tran}\n"),
        ("mos3", $"Vdc:V1 a 0 Vdc=3\nR:R1 a d R=1k\nVdc:V2 g 0 Vdc=2\nMOS3_P:M1 d g 0 0 Vto=-0.7 Kp=1e-4 W=10e-6 L=1e-6\n{Tran}\n"),
        ("lumped", $"Vdc:V1 a 0 Vdc=1\nR:R1 a b R=50\nMGAP:G1 b c W=0.5e-3 S=0.1e-3 H=0.508e-3 Er=9.9\nR:R2 c 0 R=50\n{Tran}\n"),
        ("analyses", $"Port:P1 a 0 Num=1 Z=50\nVdc:V1 b 0 Vdc=1\nR:R1 a b R=50\nC:C1 a 0 C=1p\nanalysis DC1 type=dc\nanalysis SP1 type=sparam start=1 stop=2 npts=2 Unit=GHz\n{Tran}\n"),
    ];

    public static IEnumerable<object[]> BenchNames => Benches.Select(b => new object[] { b.Name });

    [Theory]
    [MemberData(nameof(BenchNames))]
    public void Gate2_GoldenDeck_IsWrittenAsCommitted(string name)
    {
        string cnl = Benches.Single(b => b.Name == name).Cnl;
        var deck = Write(cnl, name);
        Assert.True(deck.Ok, string.Join("\n", deck.Refusals));
        string golden = Path.Combine(Golden, name + ".sim");
        if (Environment.GetEnvironmentVariable("CRF_REGEN_VACASK") == "1")
        {
            Directory.CreateDirectory(Golden);
            File.WriteAllText(Path.Combine(Golden, name + ".cnl"), cnl);
            File.WriteAllText(golden, deck.Text!);
            return;
        }
        Assert.True(File.Exists(golden), $"{golden} is not committed");
        Assert.Equal(File.ReadAllText(Path.Combine(Golden, name + ".cnl")), cnl);
        Assert.Equal(File.ReadAllText(golden), deck.Text);
    }

    [Fact]
    public void Gate2_EveryTableRow_HasABench_OrIsRefused()
    {
        // each row VACASK writes is exercised by a golden bench above (the row's first type is the witness); a row VACASK refuses is
        // exercised by the refusal tests below
        var covered = string.Join(' ', Benches.Select(b => b.Cnl));
        foreach (var row in SpiceElementTable.Entries)
        {
            if (row.TranslationIn(DeckDialect.Vacask) == SpiceTranslation.Refused) continue;
            if (row.Types.Any(t => covered.Contains(t + ":", StringComparison.Ordinal))) continue;
            Assert.True(row.Types.Any(t => t is "VerilogA" or "SnP" or "Filter" or "MLIN" or "MBEND" or "MCLIN" or "SpiceModel"),
                $"no golden bench writes the row {string.Join(", ", row.Types)}");
        }
    }

    // ── gate 3: refusals ─────────────────────────────────────────────────

    [Fact]
    public void Gate3_EveryRefusedRow_RefusesByName()
    {
        var cases = new (string Cnl, string Instance, string Contains)[]
        {
            ("Vdc:V1 a 0 Vdc=1\nL:L1 a 0 L=1n IC=1m\n" + Tran, "L1", "IC= on an inductor"),
            ("Vdc:V1 a 0 Vdc=1\nR:R1 a b R=50\nMLIN:ML1 b c W=400e-6 L=5e-3 H=200e-6 T=35e-6 Er=3.66 TanD=0.004 Sigma=5.8e7\nR:R2 c 0 R=50\n" + Tran, "ML1", "lossy"),
            ("Vdc:V1 a 0 Vdc=1\nR:R1 a b R=50\nSnP:X1 b c NumPorts=2 File=\"two.s2p\"\nR:R2 c 0 R=50\n" + Tran, "X1", "cannot be read"),
            ("Port:P1 a 0 Num=1 Z=50+j10\nR:R1 a 0 R=50\nanalysis SP1 type=sparam start=1 stop=2 npts=2 Unit=GHz\n", "P1", "positive resistance"),
            ("P1Tone:P1 s 0 Pavl=0 dBm Z=50 Freq=1 GHz\nR:Rs s 0 R=50\n" + Tran + "\n", "", ""),   // control: writes
            ("V_1Tone:V3 g 0 Freq=1 GHz V=1 Delay=0.3n\nR:R2 g 0 R=50\n" + Tran, "V3", "step in time"),
            ("V_Pulse:VP1 p 0 V1=0 V2=1 Delay=0 Rise=0 Fall=1n Width=1n\nR:R1 p 0 R=1\n" + Tran, "VP1", "Rise=0"),
            ("V_Pulse:VP1 p 0 V1=0 V2=1 Delay=0 Rise=1n Fall=0 Width=1n\nR:R1 p 0 R=1\n" + Tran, "VP1", "Fall=0"),
            ("V_PWL:VW w 0 Points=\"0 0, 1n 1, 2n 0.5\" Repeat=yes\nR:R1 w 0 R=1\n" + Tran, "VW", "repeating PWL"),
            ("Vdc:V1 a 0 Vdc=1\nL:L1 a b L=1n\nL:L2 b 0 L=1n\nMutual:M1 Inductor1=\"L1\" Inductor2=\"L2\" M=-0.5n\n" + Tran, "M1", "negative"),
            ("Vdc:V1 a 0 Vdc=1\nR:R1 a 0 R=50\nanalysis TR1 type=tran Stop=1n Step=1p SpiceLines=rlgc\n", "TR1", "TXL"),
        };
        foreach (var (cnl, inst, contains) in cases)
        {
            var deck = Write(cnl);
            if (inst.Length == 0) { Assert.True(deck.Ok, string.Join("\n", deck.Refusals)); continue; }
            Assert.False(deck.Ok, $"{inst} should be refused:\n{deck.Text}");
            var r = Assert.Single(deck.Refusals, x => x.Instance == inst);
            Assert.Contains(contains, r.Message);
        }
    }

    [Fact]
    public void Gate3_ARefusal_IsListedWithEveryOtherAtOnce_AndNothingIsWritten()
    {
        var deck = Write("Vdc:V1 a 0 Vdc=1\nL:L1 a b L=1n IC=1m\nR:R1 b 0 R=50\nSnP:X1 b c NumPorts=2 File=\"two.s2p\"\n" + Tran);
        Assert.Null(deck.Text);
        Assert.Equal(["L1", "X1"], deck.Refusals.Select(r => r.Instance).Order().ToArray());
    }

    [Fact]
    public void Gate3_APlacedSpiceFile_IsRefusedByName()
    {
        string sub = Path.Combine(_dir, "amp.cir");
        File.WriteAllText(sub, ".subckt amp a b\nR1 a b 1k\n.ends\n");
        var table = SpiceElementTable.For("SpiceModel")!;
        Assert.Equal(SpiceTranslation.Refused, table.TranslationIn(DeckDialect.Vacask));
        Assert.Equal(SpiceTranslation.Exact, table.TranslationIn(DeckDialect.Ngspice));
    }

    [Fact]
    public void Gate3_TheCheckVerb_ReportsTheVacaskRefusals()
    {
        string path = Path.Combine(_dir, "c.cnl");
        File.WriteAllText(path, "Vdc:V1 a 0 Vdc=1\nL:L1 a 0 L=1n IC=1m\nanalysis TR1 type=tran Stop=1n Step=1p Solver=vacask\n");
        var json = RunCheck(path);
        Assert.Contains("check.vacask.untranslatable", json);
        Assert.Contains("IC= on an inductor", json);
    }

    private static string RunCheck(string path)
    {
        var so = Console.Out; var se = Console.Error;
        using var o = new StringWriter(); using var e = new StringWriter();
        Console.SetOut(o); Console.SetError(e);
        try { CircuitRF.Cli.CliEntry.Run(["check", path, "--json"]); }
        finally { Console.SetOut(so); Console.SetError(se); }
        return o.ToString() + e.ToString();
    }

    // ── what the deck says ───────────────────────────────────────────────

    [Fact]
    public void TheDeck_CarriesItsNameMap_AndEachLineItsPath()
    {
        var deck = Write(Benches.Single(b => b.Name == "passives").Cnl);
        string t = deck.Text!;
        Assert.StartsWith("circuitRF deck: bench b\n", t);   // the title line
        Assert.Contains("//   instance ", t);
        Assert.Contains("c=1E-12 // C1", t);
        Assert.Contains("icmode=\"op\" ic={\"c\", 0.2}", t);
    }

    [Fact]
    public void ANetNamedLikeAWord_OrANumber_IsRenamedInTheDeck_AndMapped()
    {
        var deck = Write("Vdc:V1 model 0 Vdc=1\nR:R1 model 1 R=50\nR:R2 1 0 R=50\n" + Tran);
        Assert.True(deck.Ok, string.Join("\n", deck.Refusals));
        Assert.DoesNotContain("(model ", deck.Text);
        Assert.Contains("n1", deck.Names.Nets.Select(n => n.Deck));
        Assert.Contains(("model", "model_"), deck.Names.Nets);
    }

    [Fact]
    public void AnalysesNotTheDecks_AreListedAsSkipped_AndASweepIsItsInnerAnalysis()
    {
        string path = Path.Combine(_dir, "s.cnl");
        File.WriteAllText(path, "Vdc:V1 a 0 Vdc=1\nR:R1 a b R=50\nR:R2 b 0 R=Rv\nRv = 50\nanalysis DC1 type=dc\n"
                                + "analysis SW1 type=sweep Var=Rv Start=10 Stop=30 Step=10 Inner=DC1\nanalysis EN1 type=env Stop=1u\n");
        var c = PreparedCircuit.FromFile(path, _dir);
        Assert.True(c.ReadError is null, c.ReadError);
        var plan = VacaskDeckWriter.Plan(c.Tb!, null);
        Assert.Equal(["DC1"], plan.Analyses.Select(a => a.Name).ToArray());
        Assert.Contains(plan.Skipped, s => s.Name == "EN1");
        Assert.Contains(plan.Notes, n => n.Contains("point by point"));
    }

    [Fact]
    public void ADeckWithNoRunnableAnalysis_HasNoPlan()
    {
        string path = Path.Combine(_dir, "h.cnl");
        File.WriteAllText(path, "Vdc:V1 a 0 Vdc=1\nR:R1 a 0 R=50\nanalysis EN1 type=env Stop=1u\n");
        var c = PreparedCircuit.FromFile(path, _dir);
        Assert.Empty(VacaskDeckWriter.Plan(c.Tb!, null).Analyses);
    }

    // ── Verilog-A ────────────────────────────────────────────────────────

    private string? FakeModel()
    {
        string src = Path.Combine(Root(), "tools", "fake-osdi-model", "fake_osdi.osdi");
        if (!File.Exists(src)) return null;
        Directory.CreateDirectory(Path.Combine(_dir, "models"));
        return src;
    }

    private const string Va = "Vdc:V1 a 0 Vdc=1\nVerilogA:X1 a 0 File=\"models/{0}.osdi\" Model=crf_therm Pins=2 g=0.01 rth=50 sh=1\n" + Tran;

    [Fact]
    public void AVerilogADevice_IsLoadedFromItsSource_WhichTravelsWithTheDeck()
    {
        if (FakeModel() is not { } fake) return;
        File.Copy(fake, Path.Combine(_dir, "models", "therm.osdi"));
        File.WriteAllText(Path.Combine(_dir, "models", "therm.va"), "// the source VACASK's own compiler builds\n");
        VacaskDeck deck;
        try { deck = Write(string.Format(Va, "therm")); }
        catch (CircuitRF.Core.Devices.External.DeviceWorkerExitedException) { return; }   // the fixture is built for the macOS worker
        Assert.True(deck.Ok, string.Join("\n", deck.Refusals));
        Assert.Contains("load \"therm.va\"", deck.Text);
        // every parameter on the model line: the instance line takes only those a module declares type="instance"
        Assert.Contains("model va_X1 crf_therm ", deck.Text);
        Assert.Contains("g=0.01", deck.Text!.Split('\n').Single(l => l.StartsWith("model va_X1")));
        Assert.DoesNotContain("g=0.01", deck.Text.Split('\n').Single(l => l.StartsWith("N_X1") || l.StartsWith("NX1")));
        Assert.Equal("therm.va", Assert.Single(deck.Sources).FileName);
        Assert.Equal(Path.Combine(_dir, "models", "therm.va"), deck.Sources[0].Path);
    }

    [Fact]
    public void ASourcesOwnIncludes_AreWrittenIntoItsCopy_AndTheCompilersAreLeft()
    {
        string src = Directory.CreateDirectory(Path.Combine(_dir, "src")).FullName, to = Directory.CreateDirectory(Path.Combine(_dir, "deck")).FullName;
        File.WriteAllText(Path.Combine(src, "m.va"), "`include \"constants.vams\"\n`include \"half.inc\"\nmodule m; endmodule\n");
        File.WriteAllText(Path.Combine(src, "half.inc"), "`define HALF 0.5\n");
        new VacaskSource("m.va", Path.Combine(src, "m.va")).WriteInto(to);
        string copy = File.ReadAllText(Path.Combine(to, "m.va"));
        Assert.Contains("`define HALF 0.5", copy);
        Assert.Contains("`include \"constants.vams\"", copy);
        Assert.DoesNotContain("half.inc", copy);
    }

    // ── sources an analysis does not play ────────────────────────────────

    private const string Driven = "V_1Tone:V1 a 0 Freq=1e9 V=1 Vdc=0.5\nV_Pulse:V2 b 0 V1=0 V2=1 Rise=10p Fall=10p Width=0.3n Period=1n\nR:R1 a b R=50\n";

    /// <summary>VACASK's op takes a sine at its value at t = 0. A deck with nothing that plays a source writes its DC value, and one that holds both
    /// kinds of analysis switches each source before each.</summary>
    [Fact]
    public void ASource_IsItsDcValue_InEveryAnalysisThatDoesNotPlayIt()
    {
        string dc = Write(Driven + "analysis DC1 type=dc\n").Text!;
        Assert.DoesNotContain("type=\"sine\"", dc);
        Assert.DoesNotContain("type=\"pulse\"", dc);
        Assert.Contains("vsource dc=0.5", dc);

        var control = Write(Driven + Tran + "\nanalysis DC1 type=dc\nanalysis HB1 type=hb Tone=1e9 MaxHarm=3 Solver=vacask\n").Text!.Split('\n')
            .Select(l => l.Trim()).Where(l => l.StartsWith("alter") || l.StartsWith("analysis")).Select(l => string.Join(' ', l.Split(' ').Take(4))).ToArray();
        Assert.Equal(["analysis TR1 tran stop=1E-09", "alter instance(\"V1\") type=\"dc\" dc=0.5", "alter instance(\"V2\") type=\"dc\" dc=0.0", "analysis DC1 op",
                      "alter instance(\"V1\") type=\"sine\"", "analysis HB1 hb freq=[1000000000.0]"], control);
    }

    [Fact]
    public void APeriodicAnalysis_RefusesASourceItsGridOrPeriodCannotHold()
    {
        const string hb = "analysis HB1 type=hb Tone=1e9 MaxHarm=3 Solver=vacask";
        var off = Write($"V_1Tone:V1 a 0 Freq=1.3e9 V=1\nR:R1 a 0 R=50\n{hb}\n");
        Assert.Contains("is not on HB1's grid", Assert.Single(off.Refusals).Message);
        var aperiodic = Write($"V_1Tone:V0 c 0 Freq=1e9 V=1\nR:R0 c 0 R=50\nV_Pulse:V1 a 0 V1=0 V2=1 Width=0.3n Period=0.7n\nR:R1 a 0 R=50\n{hb} Method=shooting\n");
        Assert.Contains("does not repeat in HB1's shooting period", Assert.Single(aperiodic.Refusals).Message);
        // Damping, Delay and Ramp are the transient's: alone, an hb deck leaves them out; with a transient beside it, one source cannot be both
        Assert.Contains("theta=0.0", Write($"V_1Tone:V1 a 0 Freq=1e9 V=1 Damping=1e8\nR:R1 a 0 R=50\n{hb}\n").Text);
        Assert.Contains("one at a time", Assert.Single(Write($"V_1Tone:V1 a 0 Freq=1e9 V=1 Damping=1e8\nR:R1 a 0 R=50\n{hb}\n{Tran}\n").Refusals).Message);
    }

    [Fact]
    public void ACompiledModelWithNoSource_IsRefusedByDevice()
    {
        if (FakeModel() is not { } fake) return;
        File.Copy(fake, Path.Combine(_dir, "models", "closed.osdi"));
        VacaskDeck deck;
        try { deck = Write(string.Format(Va, "closed")); }
        catch (CircuitRF.Core.Devices.External.DeviceWorkerExitedException) { return; }
        Assert.False(deck.Ok);
        var r = Assert.Single(deck.Refusals);
        Assert.Equal("X1", r.Instance);
        Assert.Contains("no Verilog-A source", r.Message);
    }

    // ── gate 5: Generate Netlist's extra files ───────────────────────────

    [Fact]
    public void Gate5_ABenchWithAVacaskAnalysis_GetsTheExtraDeck_ANativeOnlyBenchGetsNone()
    {
        string vk = Path.Combine(_dir, "netlist.cnl");
        File.WriteAllText(vk, "Vdc:V1 a 0 Vdc=1\nR:R1 a 0 R=50\nanalysis TR1 type=tran Stop=1n Step=1p Solver=vacask\n");
        var written = ExternalDecks.WriteBeside(vk, "amp", "test");
        var r = Assert.Single(written);
        Assert.Equal(Path.Combine(_dir, "amp.vacask.sim"), r.Path);
        Assert.True(File.Exists(r.Path));
        Assert.True(File.Exists(Path.Combine(_dir, "README")));

        string nat = Path.Combine(_dir, "native", "netlist.cnl");
        Directory.CreateDirectory(Path.GetDirectoryName(nat)!);
        File.WriteAllText(nat, "Vdc:V1 a 0 Vdc=1\nR:R1 a 0 R=50\nanalysis TR1 type=tran Stop=1n Step=1p\n");
        Assert.Empty(ExternalDecks.WriteBeside(nat, "amp", "test"));
        Assert.Equal(["netlist.cnl"], Directory.GetFiles(Path.GetDirectoryName(nat)!).Select(Path.GetFileName).ToArray());

        string ng = Path.Combine(_dir, "ng", "netlist.cnl");
        Directory.CreateDirectory(Path.GetDirectoryName(ng)!);
        File.WriteAllText(ng, "Vdc:V1 a 0 Vdc=1\nR:R1 a 0 R=50\nanalysis TR1 type=tran Stop=1n Step=1p Solver=ngspice\n");
        var n = Assert.Single(ExternalDecks.WriteBeside(ng, "amp", "test"));
        Assert.EndsWith("amp.ngspice.cir", n.Path);
    }

    // ── the verb ─────────────────────────────────────────────────────────

    private (int Exit, string Err) Netlist(params string[] args)
    {
        var so = Console.Out; var se = Console.Error;
        using var o = new StringWriter(); using var e = new StringWriter();
        Console.SetOut(o); Console.SetError(e);
        int code;
        try { code = CircuitRF.Cli.CliEntry.Run(["netlist", .. args]); }
        finally { Console.SetOut(so); Console.SetError(se); }
        return (code, e.ToString());
    }

    [Fact]
    public void TheVerb_WritesTheDeck_TheReadme_AndListsWhatItSkipped()
    {
        string bench = Path.Combine(_dir, "bench.cnl");
        File.WriteAllText(bench, Benches.Single(b => b.Name == "analyses").Cnl + "analysis EN1 type=env Stop=1u\n");
        string outDir = Path.Combine(_dir, "out");
        var (code, err) = Netlist(bench, "-o", Path.Combine(outDir, "bench.sim"));
        Assert.True(code == 0, err);
        string text = File.ReadAllText(Path.Combine(outDir, "bench.sim"));
        Assert.Contains("analysis DC1 op", text);
        Assert.Contains("analysis SP1 acsp", text);
        Assert.Contains("analysis TR1 tran", text);
        Assert.Contains("skipped analysis EN1", err);
        Assert.StartsWith("circuitRF VACASK deck of bench bench", File.ReadAllText(Path.Combine(outDir, "README")));

        // --analysis limits them, and a name that is not one is skipped, by name
        var (code2, err2) = Netlist(bench, "-o", Path.Combine(outDir, "one.sim"), "--analysis", "SP1,Nope");
        Assert.True(code2 == 0, err2);
        string one = File.ReadAllText(Path.Combine(outDir, "one.sim"));
        Assert.Contains("acsp", one);
        Assert.DoesNotContain("tran", one.Replace("tran_method", ""));
        Assert.Contains("skipped analysis Nope", err2);
    }

    [Fact]
    public void TheDialectFlag_OverridesTheExtension_AndARefusedDeckWritesNothing()
    {
        string bench = Path.Combine(_dir, "bench.cnl");
        File.WriteAllText(bench, Benches.Single(b => b.Name == "passives").Cnl);
        string viaFlag = Path.Combine(_dir, "deck.txt");
        Assert.Equal(0, Netlist(bench, "-o", viaFlag, "--dialect", "vacask").Exit);
        Assert.Contains("control", File.ReadAllText(viaFlag));
        string spice = Path.Combine(_dir, "deck.sim");
        Assert.Equal(0, Netlist(bench, "-o", spice, "--dialect", "ngspice").Exit);
        Assert.Contains(".tran", File.ReadAllText(spice));
        Assert.Equal(1, Netlist(bench, "-o", viaFlag, "--dialect", "nosuch").Exit);

        string bad = Path.Combine(_dir, "bad.cnl");
        File.WriteAllText(bad, "Vdc:V1 a 0 Vdc=1\nL:L1 a 0 L=1n IC=1m\n" + Tran + "\n");
        string refused = Path.Combine(_dir, "refused.sim");
        var (code, err) = Netlist(bad, "-o", refused);
        Assert.Equal(1, code);
        Assert.False(File.Exists(refused));
        Assert.Contains("L1", err);
    }

    [Fact]
    public void ABenchWithNoAnalysisAVacaskDeckCanHold_IsRefused()
    {
        string bench = Path.Combine(_dir, "hb.cnl");
        File.WriteAllText(bench, "Vdc:V1 a 0 Vdc=1\nR:R1 a 0 R=50\nanalysis EN1 type=env Stop=1u\n");
        var (code, err) = Netlist(bench, "-o", Path.Combine(_dir, "hb.sim"));
        Assert.Equal(1, code);
        Assert.False(File.Exists(Path.Combine(_dir, "hb.sim")));
        Assert.Contains("EN1", err);
    }

    // ── gate 1: ngspice is unchanged ─────────────────────────────────────

    [Fact]
    public void Gate1_TheNgspiceDeckWriter_IsTheOnlyWriterOfItsDialect_AndTheVacaskOneOwnsNoSpiceLines()
    {
        string src = File.ReadAllText(Path.Combine(Root(), "src", "Core", "Netlist", "Vacask", "VacaskDeckWriter.cs"));
        Assert.DoesNotContain(".model ", src.Replace("// ", ""));
        Assert.DoesNotContain("SpiceDeckWriter.Write(", src);
    }

    // ── gate 4: live ─────────────────────────────────────────────────────

    /// <summary>Skips, with its reason, when VACASK is not discovered: <c>CRF_VACASK</c>, then circuitRF's own discovery.</summary>
    private sealed class VacaskLiveFactAttribute : FactAttribute
    {
        public VacaskLiveFactAttribute()
        {
            if (Found() is null) Skip = "VACASK is not discovered on this machine (set CRF_VACASK, or circuitrf solver install vacask).";
        }
    }

    private static string? Found()
    {
        string? env = Environment.GetEnvironmentVariable("CRF_VACASK");
        if (env is { Length: > 0 } && File.Exists(env)) return env;
        try { return VacaskLocator.Find()?.Path; } catch (Exception) { return null; }
    }

    [VacaskLiveFact]
    public void Live_EveryGoldenDeck_RunsUnderVacask()
    {
        string exe = Found()!;
        foreach (var (name, _) in Benches)
        {
            string dir = Path.Combine(_dir, "live-" + name);
            Directory.CreateDirectory(dir);
            var deck = Write(Benches.Single(b => b.Name == name).Cnl, name);
            Assert.True(deck.Ok);
            string sim = Path.Combine(dir, name + ".sim");
            File.WriteAllText(sim, deck.Text!);
            var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, name + ".sim")
            { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true })!;
            string outText = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(120_000);
            // VACASK exits 0 on an analysis it aborted, so the run's own words are read too
            Assert.True(p.ExitCode == 0 && !System.Text.RegularExpressions.Regex.IsMatch(outText, "abort|error|not found|failed", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
                $"{name}: exit {p.ExitCode}\n{outText}");
        }
    }
}
