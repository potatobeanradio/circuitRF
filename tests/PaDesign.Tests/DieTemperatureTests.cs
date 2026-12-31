using Xunit;

namespace CircuitRF.PaDesign.Tests;

/// <summary>A die's temperature from its own heat, a package each, against the same layers solved another way; and how a bench is told it.</summary>
public sealed class DieTemperatureTests
{
    /// <summary>A lead frame on 45 plated holes: 139 °C and 106 °C by a series written apart from this one.</summary>
    [Fact]
    public void ALeadlessPackagesDies_ConductDownThePadsHoles()
    {
        HeatStrip[] dies = [new(1.4e-3, 2.3e-3, 0.2e-3, 0.55e-3, 5.6), new(1.4e-3, -2.3e-3, 0.2e-3, 1.55e-3, 3.0)];
        double[] t = new FlangeThermal(FlangeThermal.Leadless(3.8e-3, 9e-3, 0.508e-3, 45, 0.3e-3, 25e-6, coin: false), dies).At(85).DieC;
        Assert.InRange(t[0], 136, 142);
        Assert.InRange(t[1], 103, 109);
    }

    /// <summary>Two dies on four bars each in a laminate of five metals: 55 °C and 22 °C over the pad by finite differences on even cells.</summary>
    [Fact]
    public void AModulesDies_ConductDownTheirBars()
    {
        const double mm = 1e-3, um = 1e-6;
        BarDie Die(double y, double half) => new(0.05 * mm, y * mm, 0.9 * mm, 2 * half * mm, 0.15 * mm, 2 * (half - 0.1) * mm,
            [.. new[] { -0.325, -0.075, 0.175, 0.425 }.Select(x => (x * mm, y * mm, 0.1 * mm, 2 * half * mm))]);
        (double, bool)[] layers = [(25 * um, true), (100 * um, false), (18 * um, true), (60 * um, false), (18 * um, true), (60 * um, false), (18 * um, true), (100 * um, false), (25 * um, true)];
        var m = new BarThermal(layers, [Die(-0.1, 0.30), Die(1.25, 0.56)], 100 * um, 0.12 * mm);
        double[] t = m.Temperatures([4.74, 3.43], 0, _ => FlangeThermal.SiliconCarbideK(150)).Die;
        Assert.InRange(t[0], 52, 58);
        Assert.InRange(t[1], 19, 25);
    }

    private const string Bench = "define A_die_main (G D)\n  parameters F=1 Heat=1\n  ComposedFET:M1 G D 0 tj File=\"m\" SelfHeating=Heat\nend A_die_main\ndefine A_die_peak (G D)\n  parameters F=1 Heat=1\n"
        + "  ComposedFET:M1 G D 0 tj File=\"m\" SelfHeating=Heat\nend A_die_peak\ndefine A_pkg (G D)\n  parameters F=1 Heat=1\n  A_die_main:XM1 G D F=F Heat=Heat\n  A_die_peak:XP1 G D F=F Heat=Heat\nend A_pkg\ntemp=100\nA_pkg:X1 g d F=1 Heat=0\n";

    [Fact]
    public void EachDie_HasAVariableOfTheBench_AndOneTemperatureLeavesItAsItWas()
    {
        Assert.Equal(Bench, DieTemperatures.Same(100).Put(Bench));
        string own = new DieTemperatures(139, 106, 90).Put(Bench);
        Assert.Equal(Bench, DieTemperatures.Without(own));
        Assert.Contains("temp=100\nTmain=139\nTpeak=106\n", own);
        Assert.Contains("  A_die_peak:XP1 G D F=F Heat=Heat Tdie=Tpeak\n", own);
        Assert.Contains("SelfHeating=Heat Temp=Tdie\nend A_die_peak", own);
        Assert.Contains("A_pkg:X1 g d F=1 Heat=0 Tmain=Tmain Tpeak=Tpeak\n", own);
        Assert.Contains("temp=25\nTmain=25\nTpeak=25\n", DieTemperatures.All(own, 25));
    }
}
