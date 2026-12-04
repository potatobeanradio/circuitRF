using System.Globalization;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Core.Tests.Composed;
using CircuitRF.Engine.HarmonicBalance;
using RfCore.Data;
using RfCore.Export;
using static CircuitRF.Engine.Tests.Composed.ComposedFetEquivalenceTests;

namespace CircuitRF.Engine.Tests.HarmonicBalance;

/// <summary>
/// The electrothermal loop around harmonic balance (<see cref="HbElectrothermal"/>), against closed forms. A diode with
/// <c>Eg=0 Xti=0</c> has a temperature-independent Is, so at a fixed current its voltage — and its dissipation — is exactly
/// linear in kelvin: P = a·T_K, a = I·N·(k/q)·ln(1 + I/Is). The loop's fixed point is then T_K = T_base,K/(1 − R·a).
/// </summary>
public sealed class HbElectrothermalTests
{
    private const double Is = 1e-14, Tb = 25.0;
    private static double TbK => Tb + Temperature.KelvinOffset;
    private static string N(double x) => x.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>W/K of a diode carrying <paramref name="i"/>.</summary>
    private static double A(double i) => i * Temperature.ThermalVoltage(1.0) * Math.Log(1 + i / Is);

    private static string Diode(string name, double i)
        => $"Idc:I{name} a{name} 0 Idc={N(i)}\nDiode:{name} a{name} 0 Is={N(Is)} N=1 Eg=0 Xti=0\n";

    private static string Hb(string keys) => $"analysis HB1 type=hb Tone=1e9 MaxHarm=3 Tol=1e-13 {keys}\n";

    private static (DataSet Ds, ElaboratedNetlist Nl) Run(string cnl, string? baseDir = null)
    {
        var (lib, tb) = new CnlReader().Read($"temp = {N(Tb)}\n" + cnl);
        var nl = new Elaborator(lib).Elaborate(tb);
        var hba = tb.Analyses.OfType<CircuitRF.Core.Design.HarmonicBalanceAnalysis>().Single();
        var ds = new HbEngine(nl, tb, lib: lib, baseDirectory: baseDir).Run(HbEngine.Resolve(hba, nl.ResolvedGlobals));
        return (ds, nl);
    }

    private static double[] Temps(DataSet ds) => ds["DeviceTemp"].RealValues;
    private static int Iter(DataSet ds) => (int)ds["ThermalIter"].RealValues[0];

    /// <summary>The fixed point, and the iteration count of T ← T + α(G − T): the residual after n updates is
    /// T_base,K·k·qⁿ with q = 1 − α(1 − k), so the loop stops at the first n where that is below the tolerance.</summary>
    [Theory]
    [InlineData(1.0)]
    [InlineData(0.5)]
    public void Scalar_ConvergesToTheClosedForm_AtTheContractionRate(double alpha)
    {
        double i = 1e-3, k = 0.5, r = k / A(i), tol = 1e-3;
        var (ds, nl) = Run(Diode("D1", i) + Hb($"ThermalDevices=\"D1\" Rth=\"{N(r)}\" ThermalTol={N(tol)} ThermalMaxIter=60 ThermalDamping={N(alpha)}"));

        double q = 1 - alpha * (1 - k);
        int expected = 0;
        while (TbK * k * Math.Pow(q, expected) >= tol) expected++;
        Assert.Equal(expected, Iter(ds));
        Assert.True(ds["ThermalResidual"].RealValues[0] < tol);

        double exact = TbK / (1 - k) - Temperature.KelvinOffset;
        Assert.Equal(exact, Temps(ds)[0], 2 * tol / (1 - k));
        Assert.Equal(A(i) * (Temps(ds)[0] + Temperature.KelvinOffset), ds["DevicePdiss"].RealValues[0], 1e-9);
        Assert.Contains(nl.Notes, n => n.StartsWith("Electrothermal:", StringComparison.Ordinal) && n.Contains("D1", StringComparison.Ordinal));
        Assert.Equal(["D1"], ds["DeviceTemp"].Axes[0].Labels!);
    }

    /// <summary>Two devices: T_K = (I − R·diag(a))⁻¹·T_base,K, to 1e-6 relative.</summary>
    [Fact]
    public void Mutual_MatchesTheMatrixClosedForm()
    {
        double i1 = 1e-3, i2 = 2e-3, a1 = A(i1), a2 = A(i2);
        double r11 = 0.3 / a1, r22 = 0.3 / a2, r12 = 0.1 / a2, r21 = 0.1 / a1;
        var (ds, _) = Run(Diode("D1", i1) + Diode("D2", i2) +
                          Hb($"ThermalDevices=\"D1 D2\" Rth=\"{N(r11)} {N(r12)}; {N(r21)} {N(r22)}\" ThermalTol=1e-7 ThermalMaxIter=100"));
        // (I − R·diag(a)) T = Tb·1
        double m11 = 1 - r11 * a1, m12 = -r12 * a2, m21 = -r21 * a1, m22 = 1 - r22 * a2, det = m11 * m22 - m12 * m21;
        double t1 = TbK * (m22 - m12) / det, t2 = TbK * (m11 - m21) / det;
        var t = Temps(ds);
        Assert.Equal(t1, t[0] + Temperature.KelvinOffset, t1 * 1e-6);
        Assert.Equal(t2, t[1] + Temperature.KelvinOffset, t2 * 1e-6);
    }

    /// <summary>R·a ≥ 1 is thermal runaway: reported, NaN, and stopped well before ThermalMaxIter.</summary>
    [Fact]
    public void Runaway_IsReported_NotIterated()
    {
        double i = 1e-3;
        var (ds, nl) = Run(Diode("D1", i) + Hb($"ThermalDevices=\"D1\" Rth=\"{N(1.2 / A(i))}\" ThermalMaxIter=20"));
        Assert.True(double.IsNaN(Temps(ds)[0]));
        Assert.True(Iter(ds) < 20);
        Assert.Contains(nl.Warnings, w => w.Contains("thermal runaway", StringComparison.Ordinal));
    }

    private static readonly string Hot = ComposedTestModels.WriteTemp(ComposedTestModels.Model(ModelTemperature.Range(0, 200), n0: 4) is var m
        ? m with
        {
            Thermal = ModelThermal.Single(50, 1e-9),
            Core = m.Core with
            {
                Id = Constituent.Equation(ComposedTestModels.IdEq + "*(1-0.002*(T-25))", ["vgs", "vds", "T"], ComposedTestModels.IdParams),
            },
        }
        : null!, "electrothermal-hot.cmodel");

    private static (DataSet Ds, ElaboratedNetlist Nl) FetAndDiode(double r11, string fet = "")
        => Run(Bench(0, 6) + $"ComposedFET:X1 g d 0 File=\"{Hot}\" {fet}\n" + Diode("D2", 1e-3) +
               Hb($"ThermalDevices=\"X1 D2\" Rth=\"{N(r11)} 20000; 100 30000\" ThermalTol=1e-6 ThermalMaxIter=100"));

    /// <summary>A device that heats itself in its model keeps its own rise; the loop adds only the others' heat to it, so
    /// its diagonal entry changes nothing. With SelfHeating=false it takes the whole row.</summary>
    [Fact]
    public void SelfHeatingDevice_IsNotCountedTwice()
    {
        var (a, nl) = FetAndDiode(50);
        var (b, _) = FetAndDiode(5000);
        double pFet = a["DevicePdiss"].RealValues[0], pDiode = a["DevicePdiss"].RealValues[1];
        Assert.True(pFet > 1e-3, $"the FET dissipates {pFet} W");
        Assert.Equal(pFet, b["DevicePdiss"].RealValues[0], pFet * 1e-6);
        Assert.Equal(Temps(a)[0], Temps(b)[0], 1e-5);

        double ownRise = a["V"].At("node", Array.IndexOf(a["V"].Axes[0].Labels!, "X1.t")).ComplexValues[0].Real;
        Assert.True(ownRise > 1, $"the FET's own rise is {ownRise} K");
        Assert.Equal(Tb + 20000 * pDiode, Temps(a)[0] - ownRise, 1e-4);
        Assert.Contains(nl.Notes, n => n.Contains("heats itself in its own model", StringComparison.Ordinal));

        var (off, offNl) = FetAndDiode(50, "SelfHeating=false");
        double p0 = off["DevicePdiss"].RealValues[0], p1 = off["DevicePdiss"].RealValues[1];
        Assert.Equal(Tb + 50 * p0 + 20000 * p1, Temps(off)[0], 1e-4);
        Assert.DoesNotContain(offNl.Notes, n => n.Contains("heats itself in its own model", StringComparison.Ordinal));
    }

    /// <summary>A thermal result's Rth, by source name and divided by its symmetry; without the symmetry it is refused.</summary>
    [Fact]
    public void RthFile_ReadsBySource_AndDividesBySymmetry()
    {
        string dir = Directory.CreateTempSubdirectory("crf-et-").FullName;
        double i1 = 1e-3, i2 = 2e-3, a1 = A(i1), a2 = A(i2);
        // sources F2, F1: the file's order is not the devices' order
        double[,] m = { { 0.6 / a2, 0.2 / a1 }, { 0.2 / a2, 0.6 / a1 } };
        void Write(string name, bool symmetry)
        {
            var ds = new DataSet();
            var ax = new double[] { 0, 1 };
            string[] names = ["F2", "F1"];
            ds.AddToGroup("smallsignal", "Rth", new DataCube([new Axis("rise", ax, "", names), new Axis("source", ax, "", names)],
                                                             [m[0, 0], m[0, 1], m[1, 0], m[1, 1]]) { Unit = "°C/W" });
            if (symmetry) ds.AddToGroup("smallsignal", "Rth:Symmetry", DataCube.Scalar(2));
            DataSetExporter.Export(ds, Path.Combine(dir, name), ExportFormat.Npy);
        }
        Write("sym.thermal.npy", true);
        Write("bare.thermal.npy", false);

        string body = Diode("D1", i1) + Diode("D2", i2);
        var (fromFile, _) = Run(body + Hb("ThermalDevices=\"D1=F1 D2=F2\" Rth=\"sym.thermal.npy\" ThermalTol=1e-7 ThermalMaxIter=100"), dir);
        var (direct, _) = Run(body + Hb($"ThermalDevices=\"D1 D2\" Rth=\"{N(m[1, 1] / 2)} {N(m[1, 0] / 2)}; {N(m[0, 1] / 2)} {N(m[0, 0] / 2)}\" ThermalTol=1e-7 ThermalMaxIter=100"));
        Assert.Equal(Temps(direct)[0], Temps(fromFile)[0], 1e-6);
        Assert.Equal(Temps(direct)[1], Temps(fromFile)[1], 1e-6);

        var ex = Assert.Throws<HbElectrothermalException>(() => Run(body + Hb("ThermalDevices=\"D1=F1 D2=F2\" Rth=\"bare.thermal.npy\""), dir));
        Assert.Equal("hb.electrothermal.rth-file", ex.Diagnostic.Id);
    }

    /// <summary>Under a sweep the cubes stack, and each point is its own single run.</summary>
    [Fact]
    public void Sweep_StacksTheCubes_AndEachPointIsItsSingleRun()
    {
        double r = 0.3 / A(2e-3);
        string Body(string current) => $"Ib = {current}\nIdc:ID1 aD1 0 Idc=Ib\nDiode:D1 aD1 0 Is={N(Is)} N=1 Eg=0 Xti=0\n" +
                                       Hb($"ThermalDevices=\"D1\" Rth=\"{N(r)}\" ThermalTol=1e-4 ThermalMaxIter=60");
        var (lib, tb) = new CnlReader().Read($"temp = {N(Tb)}\n" + Body("1e-3") +
                                            "analysis SW type=parametric_sweep Var=Ib Values=1e-3,2e-3,3e-3 Inner=HB1\n");
        var swept = ParametricSweepEngine.Run(tb.Analyses.OfType<CircuitRF.Core.Design.ParametricSweepAnalysis>().First(), lib, tb);
        var cube = swept["DeviceTemp"];
        Assert.Equal(["Ib", "device"], cube.Axes.Select(a => a.Name));
        string[] currents = ["1e-3", "2e-3", "3e-3"];
        for (int k = 0; k < 3; k++)
            Assert.Equal(Temps(Run(Body(currents[k])).Ds)[0], cube.RealValues[k], 4e-4);
    }

    /// <summary>Each Error id, through the run.</summary>
    [Theory]
    [InlineData("ThermalDevices=\"D9\" Rth=\"50\"", "hb.electrothermal.unknown-device")]
    [InlineData("ThermalDevices=\"R1\" Rth=\"50\"", "hb.electrothermal.no-dissipation")]
    [InlineData("ThermalDevices=\"D1\" Rth=\"50 60\"", "hb.electrothermal.rth-shape")]
    [InlineData("ThermalDevices=\"D1\" Rth=\"-5\"", "hb.electrothermal.rth-invalid")]
    [InlineData("ThermalDevices=\"D1=F1\" Rth=\"none.thermal.npy\"", "hb.electrothermal.rth-file")]
    [InlineData("ThermalDevices=\"D1\" Rth=\"50\" ThermalDamping=1.5", "hb.electrothermal.bad-setting")]
    [InlineData("ThermalDevices=\"D1\" Rth=\"50\" ThermalTol=0", "hb.electrothermal.bad-setting")]
    public void Refusals_AreCoded(string keys, string id)
    {
        var ex = Assert.Throws<HbElectrothermalException>(() => Run(Diode("D1", 1e-3) + "R:R1 aD1 0 R=1e6\n" + Hb(keys)));
        Assert.Equal(id, ex.Diagnostic.Id);
    }

    [Fact]
    public void MultiTone_IsRefused()
    {
        var (_, tb) = new CnlReader().Read(Diode("D1", 1e-3) +
            "analysis HB1 type=hb NumFreqs=2 Tone[1]=1e9 Tone[2]=1.1e9 ThermalDevices=\"D1\" Rth=\"50\"\n");
        var hba = tb.Analyses.OfType<CircuitRF.Core.Design.HarmonicBalanceAnalysis>().Single();
        var ex = Assert.Throws<HbElectrothermalException>(() => HbEngine.Resolve(hba, new Dictionary<string, CircuitRF.Core.Expressions.Value>()));
        Assert.Equal("hb.electrothermal.multitone", ex.Diagnostic.Id);
    }

    /// <summary>Without ThermalDevices nothing is added, and the keys round-trip through the writer.</summary>
    [Fact]
    public void WithoutTheKeys_NoCubes_AndTheKeysRoundTrip()
    {
        var (ds, _) = Run(Diode("D1", 1e-3) + Hb(""));
        Assert.False(ds.Contains("DeviceTemp"));
        Assert.False(ds.Contains("ThermalIter"));

        var (_, tb) = new CnlReader().Read(Diode("D1", 1e-3) + Hb("ThermalDevices=\"D1\" Rth=\"52.9\" ThermalTol=0.05 ThermalMaxIter=7 ThermalDamping=0.5"));
        string line = CnlWriter.Write(tb).Split('\n').Single(l => l.StartsWith("analysis HB1", StringComparison.Ordinal));
        Assert.Contains("ThermalDevices=\"D1\" Rth=\"52.9\" ThermalTol=0.05 ThermalMaxIter=7 ThermalDamping=0.5", line, StringComparison.Ordinal);
    }
}
