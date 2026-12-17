using System;
using System.Linq;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Core.Netlist.Spice;
using CircuitRF.Design.Schematic;
using CircuitRF.Engine;
using CircuitRF.Engine.Transient;
using CircuitRF.Ui.ViewModels;
using Xunit;

namespace CircuitRF.Ui.Tests;

/// <summary>InitC, and the IC row of C and L: from the schematic to the starting state of a transient run.</summary>
public sealed class InitCTests
{
    private static ElaboratedNetlist Nl(string cnl, out TransientParams p)
    {
        var (lib, tb) = new CnlReader().Read(cnl);
        var nl = new Elaborator(lib).Elaborate(tb);
        p = TransientRunner.Resolve(tb.Analyses.OfType<TransientAnalysis>().Single(), nl.ResolvedGlobals);
        return nl;
    }

    private static double Start(string cnl, string net)
    {
        var nl = Nl(cnl, out var p);
        var v = TransientRunner.Run(p, nl)["V"];
        return v.RealValues[Array.IndexOf(v.Axes[1].Labels!, net)];
    }

    private const string Rc = "R:R1 out 0 R=1 kOhm\nC:C1 out 0 C=1 nF\n";
    private const string Tran = "analysis TR1 type=tran Stop=1u Step=10n";

    [Fact]
    public void HoldsItsNet_AndTheAnalysisIcWins()
    {
        Assert.Equal(2, Start(Rc + "InitC:InitC1 out V=2\n" + Tran, "out"), 4);
        Assert.Equal(2, Start(Rc + "InitC:InitC1 out V=2\n" + Tran + " InitialState=zero", "out"), 4);
        Assert.Equal(3, Start(Rc + "InitC:InitC1 out V=2\n" + Tran + " IC=\"out=3\"", "out"), 4);
        // two that disagree are refused, unless the analysis states the net itself
        string two = Rc + "InitC:InitC1 out V=2\nInitC:InitC2 out V=1\n" + Tran;
        Assert.Contains("InitC2", Assert.Throws<TransientRefusedException>(() => Start(two, "out")).Message);
        Assert.Equal(3, Start(two + " IC=\"out=3\"", "out"), 4);
        // and so is a grounded capacitor that states another voltage for the net
        Assert.Throws<TransientRefusedException>(() =>
            Start("R:R1 out 0 R=1 kOhm\nC:C1 out 0 C=1 nF IC=1\nInitC:InitC1 out V=2\n" + Tran, "out"));
    }

    [Fact]
    public void InsideACell_ItTakesTheInstancesParameter()
    {
        const string cnl = """
            define Tank ( a )
            parameters V0=1
            R:R1 a 0 R=1 kOhm
            C:C1 a m C=1 nF
            R:R2 m 0 R=1 Ohm
            InitC:InitC1 a V=V0*2
            end Tank
            Tank:X1 n1 V0=2
            Tank:X2 n2
            analysis TR1 type=tran Stop=1u Step=10n
            """;
        Assert.Equal(4, Start(cnl, "n1"), 4);
        Assert.Equal(2, Start(cnl, "n2"), 4);
    }

    /// <summary>The deck ngspice runs carries the same holds, the analysis's IC winning there too.</summary>
    [Fact]
    public void TheSpiceDeck_HoldsTheSameNets()
    {
        static string Deck(string cnl)
        {
            var (lib, tb) = new CnlReader().Read(cnl);
            return SpiceDeckWriter.Write(new SpiceDeckRequest
            {
                Netlist = new Elaborator(lib).Elaborate(tb), Analysis = tb.Analyses.OfType<TransientAnalysis>().Single(),
                BenchName = "b", Version = "test", Bench = tb, Library = lib, Fits = new TransientSpiceFits(),
            }).Text;
        }
        Assert.Contains(".ic v(out)=2", Deck(Rc + "InitC:InitC1 out V=2\n" + Tran), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(".ic v(out)=3", Deck(Rc + "InitC:InitC1 out V=2\n" + Tran + " IC=\"out=3\""), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OnNothing_OrOnGround_IsAWarning_AndMintsNoNode()
    {
        var bare = Nl(Rc + Tran, out _);
        var nl = Nl(Rc + "InitC:InitC1 nowhere V=2\nInitC:InitC2 0 V=2\n" + Tran, out _);
        Assert.Equal(bare.Nodes.Count, nl.Nodes.Count);
        Assert.Empty(nl.InitialVoltages);
        Assert.Contains(nl.Warnings, w => w.Contains("InitC1", StringComparison.Ordinal));
        Assert.Contains(nl.Warnings, w => w.Contains("InitC2", StringComparison.Ordinal));
    }

    // ── the schematic ─────────────────────────────────────────────────────────

    private static SchematicEditModel Drawn(out EditableComponent cap)
    {
        var m = new SchematicEditModel();
        m.Components.Add(new EditableComponent { InstanceName = "R1", Symbol = SymbolKind.Resistor, X = 0, Y = 200 });
        cap = new EditableComponent { InstanceName = "C1", Symbol = SymbolKind.Capacitor, X = 0, Y = 800 };
        m.Components.Add(cap);
        var w = new EditableWire();
        w.Points.AddRange([(0, 400), (0, 600)]);
        m.Wires.Add(w);
        return m;
    }

    private static EditableComponent InitC(string name, double pinX, double pinY)
    {
        var c = new EditableComponent { InstanceName = name, Symbol = SymbolKind.InitC, X = pinX + 100, Y = pinY - 100 };
        c.Parameters.Add(new EditableParameter { Name = "V", Expression = "2", Unit = "V" });
        return c;
    }

    [Fact]
    public void DroppedMidWire_ItTakesThatNet_WithoutNamingIt_AndOneOnNothingIsReported()
    {
        var m = Drawn(out _);
        m.Components.Add(InitC("InitC1", 0, 500));
        m.Components.Add(InitC("InitC2", 3000, 3000));
        var r = NetExtractor.Extract(m);

        var inst = r.TestBench.Instances.Single(i => i.Reference == "InitC");
        Assert.Equal("InitC1", inst.InstanceName);
        Assert.Contains(inst.NetBindings[0], r.TestBench.Instances.Single(i => i.InstanceName == "R1").NetBindings);
        Assert.NotEqual("InitC1", inst.NetBindings[0]);
        Assert.Contains(r.Conflicts, c => c.Contains("InitC2 is not connected", StringComparison.Ordinal));
    }

    [Fact]
    public void TheEditorOffersIcOnACapacitor_BlankDrawsAndExtractsNothing_AndItCanBeSetAndCleared()
    {
        var m = Drawn(out var cap);
        cap.Parameters.Add(new EditableParameter { Name = "C", Expression = "1", Unit = "pF" });
        var vm = new SchematicViewModel(m);
        var editor = new ParameterEditorViewModel();
        editor.SetTargetDirect(vm, cap, showClose: false);

        var row = editor.Rows.Single(x => x.Name == "IC");
        Assert.DoesNotContain(cap.LabelParameters(), p => p.Name == "IC");
        Assert.DoesNotContain(NetExtractor.Extract(m).TestBench.Instances.Single(i => i.InstanceName == "C1").Overrides, o => o.Name == "IC");

        row.StagedExpression = "1.5";
        row.CommitExpression();
        Assert.DoesNotContain(cap.LabelParameters(), p => p.Name == "IC");   // Show on Schematic is off until ticked
        cap.Parameters.Single(p => p.Name == "IC").ShowOnSchematic = true;
        Assert.Contains(cap.LabelParameters(), p => p.Name == "IC");
        Assert.Contains(NetExtractor.Extract(m).TestBench.Instances.Single(i => i.InstanceName == "C1").Overrides,
            o => o.Name == "IC" && o.Expression == "1.5");

        row = editor.Rows.Single(x => x.Name == "IC");
        row.StagedExpression = "";
        row.CommitExpression();
        Assert.DoesNotContain(cap.LabelParameters(), p => p.Name == "IC");
    }
}
