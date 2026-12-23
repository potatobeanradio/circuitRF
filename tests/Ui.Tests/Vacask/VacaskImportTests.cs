using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Expressions;
using CircuitRF.Core.Netlist;
using CircuitRF.Core.Netlist.Spice;
using CircuitRF.Core.Netlist.Vacask;
using CircuitRF.Design.Circuit;
using CircuitRF.Design.Schematic;
using CircuitRF.Engine;
using CircuitRF.Engine.Transient;
using CircuitRF.Ui.Schematic;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Vacask;

/// <summary>
/// File ▸ Import ▸ Netlist… on a VACASK deck. The round trip is the main gate: every committed deck circuitRF's writer produced
/// is imported, the drawing is extracted, and the writer writes it again — the same circuit has to come out.
/// </summary>
public sealed class VacaskImportTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("crf-vacask-import-").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Golden
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "circuitRF.slnx"))) dir = dir.Parent;
            return Path.Combine(dir!.FullName, "testdata", "vacask");
        }
    }

    private NetlistImportResult Import(string path)
    {
        var read = NetlistImport.Read(path);
        Assert.True(read.Ok, read.Refusal);
        Assert.Equal(NetlistFileKind.Vacask, read.Kind);
        var r = NetlistImport.Import(read, _dir, "Imported");
        foreach (string l in r.Notes) output.WriteLine("note: " + l);
        foreach (string l in r.Warnings) output.WriteLine("warning: " + l);
        Assert.True(r.Ok, r.Refusal);
        return r;
    }

    private string Extract(NetlistImportResult r)
    {
        string cnl = SchematicCircuit.CnlTextOf(SchematicPersistence.LoadFromFile(r.SchematicPath!).model, "tb");
        output.WriteLine(cnl);
        return cnl;
    }

    /// <summary>A deck's elements and models with what a name alone decides taken out: names, comments, order.</summary>
    private static List<string> Circuit(string deck)
    {
        string body = deck[..deck.IndexOf("\ncontrol", StringComparison.Ordinal)];
        var lines = body.Split('\n').Skip(1).Select(l => Regex.Replace(l, @"\s*//.*$", "").Trim())
                        .Where(l => l.Length > 0 && !l.StartsWith("load", StringComparison.Ordinal)).ToList();
        var models = lines.Where(l => l.StartsWith("model ", StringComparison.Ordinal)).Select(l => l.Split(' ', 3))
                          .ToDictionary(w => w[1], w => string.Join(' ', w.Skip(2)));
        return [.. lines.Where(l => !l.StartsWith("model ", StringComparison.Ordinal))
            .Select(l => Regex.Match(l, @"^\S+ (\([^)]*\)) (.*)$"))
            .Select(m => (Nets: m.Groups[1].Value, Tail: m.Groups[2].Value.Split(' ', 2)))
            .Select(x => $"{x.Nets} {(models.TryGetValue(x.Tail[0], out var card) ? card : x.Tail[0])} {(x.Tail.Length > 1 ? x.Tail[1] : "")}")
            .Order(StringComparer.Ordinal)];
    }

    public static TheoryData<string> Decks => [.. Directory.GetFiles(Golden, "*.sim").Select(f => Path.GetFileNameWithoutExtension(f)!).Order()];

    [Theory]
    [MemberData(nameof(Decks))]
    public void ADeckCircuitRfWrote_ImportedAndWrittenAgain_IsTheSameCircuit(string name)
    {
        string deck = Path.Combine(Golden, name + ".sim");
        var r = Import(deck);
        Assert.Empty(r.Warnings);

        // the analyses are not part of an imported cell, so the bench's own are put back
        string analyses = string.Join('\n', File.ReadLines(Path.Combine(Golden, name + ".cnl")).Where(l => l.StartsWith("analysis", StringComparison.Ordinal)));
        string bench = Path.Combine(_dir, "again.cnl");
        File.WriteAllText(bench, Extract(r) + "\n" + analyses + "\n");
        var c = PreparedCircuit.FromFile(bench, _dir);
        Assert.True(c.ReadError is null, c.ReadError);
        var again = VacaskDeckWriter.Write(new VacaskDeckRequest
        {
            Netlist = new Elaborator(c.Lib!) { BaseDirectory = _dir }.Elaborate(c.Tb!), Analyses = VacaskDeckWriter.Plan(c.Tb!, null).Analyses,
            BenchName = name, Version = "test", Bench = c.Tb, Library = c.Lib, Fits = new TransientSpiceFits(),
        });
        Assert.True(again.Ok, string.Join("\n", again.Refusals));
        output.WriteLine(again.Text);
        var (was, now) = (Circuit(File.ReadAllText(deck)), Circuit(again.Text!));
        Assert.Equal(was.Count, now.Count);
        foreach (var (a, b) in was.Zip(now)) if (a != b) AssertSameEquation(a, b);
    }

    /// <summary>A behavioural source may come back bracketed differently: the same nets, and the same value wherever it is tried.</summary>
    private static void AssertSameEquation(string a, string b)
    {
        var (x, y) = (Regex.Match(a, @"^(\([^)]*\) [vi]=)(.*)$"), Regex.Match(b, @"^(\([^)]*\) [vi]=)(.*)$"));
        Assert.True(x.Success && y.Success && x.Groups[1].Value == y.Groups[1].Value, $"{a}\n{b}");
        for (int k = 0; k < 6; k++)
            Assert.Equal(At(x.Groups[2].Value, k), At(y.Groups[2].Value, k), 1e-12);

        static double At(string equation, int k)
        {
            string text = Regex.Replace(equation.Replace("$abstime", $"({k}*0.9e-10)"), @"v\((\w+),(\w+)\)",
                                        m => $"({(m.Groups[1].Value[0] - 'a' + 1) * 0.013 * k})");
            return new Evaluator().Eval(text, new Scope("t")).AsReal();
        }
    }

    // ── what circuitRF's writer never writes ────────────────────────────────────────────────────

    /// <summary>Titles, scopes, sections, M against m, whole-number division, renamed grounds and nets, conditions, multipliers and
    /// every controlled source. The voltages are VACASK 0.3.4's own operating point of this deck.</summary>
    [Fact]
    public void AHandWrittenDeck_SolvesToVacasksOwnOperatingPoint()
    {
        File.WriteAllText(Path.Combine(_dir, "models.inc"), """
            section fast
            model dx sp_diode is=5e-14 n=1.2
            endsection
            section slow
            model dx sp_diode is=1e-15 n=1
            endsection
            """);
        string path = Path.Combine(_dir, "mix.sim");
        File.WriteAllText(path, """
            r9 (a b) this first line is only the title
            ground gnd agnd
            load "resistor.osdi"
            load "spice/bjt.osdi"
            load "spice/diode.osdi"
            include "models.inc" section=fast
            model r resistor
            model v vsource
            model i isource
            model e vcvs
            model g vccs
            model f cccs
            model h ccvs
            parameters vdd=5 n=7 m=2 big=0.001M fast=1
            parameters whole=n/m

            vcc (vcc gnd) v dc=vdd
            r1 (vcc a) r r=10*100
            r2 (a agnd) r r=big       // 0.001M is 1 kilohm
            R2 (A 0) r r=2k           /* A is not a, R2 is not r2,
                                         and 0 is not ground here */
            r3 (vcc A) r r=1k
            r3b (0 gnd) r r=3k
            x1 (vcc out1) divider top=2k
            x2 (vcc out2) divider $mfactor=2
            ro (out2 gnd) r r=1k
            i1 (gnd b) i dc=1m $mfactor=3
            r4 (b gnd) r r=1k*whole
            sense (b c) v dc=0
            r5 (c gnd) r r=3k
            f1 (gnd d) f ctlinst="sense" gain=2
            r6 (d gnd) r r=1k
            h1 (k gnd) h ctlinst="sense" gain=500
            e1 (p gnd a b) e gain=-2
            g1 (gnd q a gnd) g gain=1m
            r7 (q gnd) r r=500
            b1 (s gnd) v=v(a) > 1 ? -v(a)**2 : \
                         i(sense)
            b2 (gnd t) i=1e-3*max(v(a,b),0.5)+1e-3*tanh(v(b)/2)
            r8 (t gnd) r r=1k
            q1 (cc bb gnd) nb
            rb (vcc bb) r r=100k
            rc (vcc cc) r r=1k
            d1 (vcc dd) dx
            rd (dd gnd) r r=2.2k $mfactor=2
            v5 (w gnd) v (
              type="pwl"
              wave=[0, 0.25, 1u, 2]
              scale=2 offset=1
            )
            model nb sp_bjt type=1 is=1e-16 bf=100
            @if fast == 1 && n > 5
              rf (w ww) r r=1k
            @else
              rf (w ww) r r=9k
            @end
            rg (ww gnd) r r=1k

            subckt divider(in out)
            parameters top=1k bottom=top*2 $mfactor=1
              subckt leg(x y)
              parameters z=1
                model rr resistor
                ra (x y) rr r=z
              ends
              xt (in out) leg z=top
              rl (out gnd) r r=bottom $mfactor=$mfactor
            ends divider

            control
              analysis op1 op
            endc
            """);
        var r = Import(path);
        Assert.Equal(["The net 'A' is called 'A_2': 'a' is another net.", "The net '0' is called 'n0': this deck's ground is another net."], r.Warnings);

        var (lib, tb) = new CnlReader().Read(Extract(r), "tb", _dir);
        var nl = new Elaborator(lib).Elaborate(tb);
        var v = NonlinearDcEngine.Run(nl);
        (string Net, double Volts)[] expected =
        [
            ("a", 2.5), ("A_2", 4.166666666666667), ("n0", 2.5), ("out1", 3.3333333333333335), ("out2", 1.6666666666666667), ("b", 4.5), ("d", 3),
            ("k", 0.75), ("p", 4), ("q", 1.25), ("s", 6.25), ("t", 1.478026114738814), ("cc", 0.81128), ("bb", 0.81128), ("dd", 4.222066), ("w", 1.5), ("ww", 0.75),
        ];
        // the two transistor nets move 2.7 mV a kelvin, and circuitRF's default temperature is 0.15 K under VACASK's
        var (rows, names) = nl.Nodes.ResultRows(excludeInternal: false);
        foreach (var (net, volts) in expected) Assert.Equal(volts, v.NodeVoltages[rows[names.ToList().IndexOf(net)] - 1], 1e-3);
    }

    /// <summary>What circuitRF has no part for is drawn as a placeholder with the reason, and the rest of the deck comes in.</summary>
    [Fact]
    public void WhatCircuitRfHasNoPartFor_IsAPlaceholder_AndSaidSo()
    {
        string path = Path.Combine(_dir, "odd.sim");
        File.WriteAllText(path, """
            odd parts
            load "opamp.osdi"
            model r resistor
            model op opamp
            model d sp_diode is=1e-15
            include "missing.inc"
            u1 (in 0 out) op gain=10
            d (in 0) d
            r1 (in out) r r=1k
            b1 (out 0) v=idt(v(in))
            control
              options temp=85
              analysis tr1 tran stop=1u
            endc
            """);
        var r = Import(path);
        Assert.Collection(r.Warnings.Order(StringComparer.Ordinal),
            w => Assert.StartsWith("b1 is not a component", w),
            w => Assert.Contains("temp=85", w),
            w => Assert.Contains("'missing.inc' was not found", w),
            w => { Assert.StartsWith("u1 is not a component", w); Assert.Contains("'opamp'", w); });
        var (_, tb) = new CnlReader().Read(Extract(r), "tb", _dir);
        Assert.Equal("Diode", tb.Instances.Single(i => i.InstanceName == "d").Reference);
    }

    /// <summary>A port of an S-parameter analysis whose source drives a tone is a P1Tone at the power that source has available.</summary>
    [Fact]
    public void APortThatDrivesATone_IsAP1Tone()
    {
        string path = Path.Combine(_dir, "port.sim");
        File.WriteAllText(path, """
            ports
            model r resistor
            model v vsource
            v1 (drv 0) v type="sine" ampl=2 freq=1G tdphase=90
            r1 (drv a) r r=50
            v2 (far 0) v dc=0
            r2 (b far) r r=75
            rx (a b) r r=10
            control
              analysis sp acsp ports=["v1", "r1", "v2", "r2"] values=[1G]
            endc
            """);
        var r = Import(path);
        Assert.Empty(r.Warnings);
        var (_, tb) = new CnlReader().Read(Extract(r), "tb", _dir);
        Assert.Equal(["rx", "v1", "v2"], tb.Instances.Select(i => i.InstanceName).Order(StringComparer.Ordinal));
        var p = tb.Instances.Single(i => i.InstanceName == "v1");
        Assert.Equal("P1Tone", p.Reference);
        Assert.Equal(["a", "0"], p.NetBindings);
        Assert.Equal(10.0, double.Parse(p.Overrides.Single(o => o.Name == "Pavl").Expression.Split(' ')[0]), 6);   // 2²/(8·50) = 10 mW
    }

    /// <summary>A deck that only wraps a netlist in another language names the file to import instead.</summary>
    [Fact]
    public void ADeckThatOnlyWrapsAnInclude_NamesTheFile()
    {
        string path = Path.Combine(_dir, "wrap.sim");
        File.WriteAllText(path, "wrapper\nground 0\ninclude \"rc.cir\" lang=ngspice\ncontrol\n  analysis op1 op\nendc\n");
        var read = NetlistImport.Read(path);
        Assert.False(read.Ok);
        Assert.Contains("'rc.cir' is included in another language", read.Refusal);
    }
}
