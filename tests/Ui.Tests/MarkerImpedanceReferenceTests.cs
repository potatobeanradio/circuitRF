// ================================================================
//  MarkerImpedanceReferenceTests.cs — what a marker's impedance row is read against (issue #100),
//  the extra reflection rows, and Engineering format on complex readouts.
//
//  Issue #100 compared a marker against another tool's and found different impedances for the same
//  S-parameters. Both were right: circuitRF printed the true input impedance, (Z0* + Z0·Γ)/(1 − Γ)
//  against the port's own 57+j19 Ω reference, and the other reading was the chart point read
//  against 50 Ω. The marker now says which reference it uses and lets the user choose: Port, Chart
//  (z = (1 + Γ)/(1 − Γ), what the grid shows), a Value Zv, or another port.
//
//  ORACLE: the issue's circuit with ideal parts, run through the engine, and the hand formulas
//  computed here from the part values. Zin = jωL1 + 1/(jωC1 + 1/(jωL2 + 50)) at 2.44 GHz is
//  72.72 − j23.17 Ω, and does not depend on Term1.
// ================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Engine;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.DataDisplay.ViewModels;
using NumFlat;
using RfCore;
using RfCore.Data;
using RfCore.Export;
using Xunit;

namespace CircuitRF.Ui.Tests;

public sealed class MarkerImpedanceReferenceTests : IDisposable
{
    private const double F = 2.44e9;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"crf_zref_{Guid.NewGuid():N}");

    public MarkerImpedanceReferenceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    public static TheoryData<double, double> Term1s => new() { { 57, 19 }, { 50, 0 }, { 10, -80 } };

    // ---- the circuit and the hand formulas ------------------------------------------------

    /// <summary>Term1 — L1 4.7 nH series — C1 1 pF shunt — L2 5.6 nH series — Term2 50 Ω, ideal parts, at 2.44 GHz.</summary>
    private static DataSet Run(Complex term1)
    {
        static string N(double v) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        string z1 = term1.Imaginary == 0 ? N(term1.Real)
            : $"{N(term1.Real)}{(term1.Imaginary < 0 ? "-" : "+")}{N(Math.Abs(term1.Imaginary))}*j";
        var tb = new TestBench("issue100");
        tb.Instances.Add(new Instance("Term1", "Term", ["p1", "0"], [new("Num", "1", null), new("Z", z1, "Ohm")]));
        tb.Instances.Add(new Instance("L1", "L", ["p1", "a"], [new("L", "4.7", "nH")]));
        tb.Instances.Add(new Instance("C1", "C", ["a", "0"], [new("C", "1", "pF")]));
        tb.Instances.Add(new Instance("L2", "L", ["a", "p2"], [new("L", "5.6", "nH")]));
        tb.Instances.Add(new Instance("Term2", "Term", ["p2", "0"], [new("Num", "2", null), new("Z", "50", "Ohm")]));
        return SParameterEngine.Run(new Elaborator().Elaborate(tb), [F]);
    }

    private static Complex HandZin()
    {
        double w = 2 * Math.PI * F;
        var j = Complex.ImaginaryOne;
        return j * w * 4.7e-9 + Complex.One / (j * w * 1e-12 + Complex.One / (j * w * 5.6e-9 + 50));
    }

    /// <summary>The power-wave reflection of <paramref name="z"/> at a port of reference <paramref name="zp"/>.</summary>
    private static Complex Gamma(Complex z, Complex zp) => (z - Complex.Conjugate(zp)) / (z + zp);

    private static Complex Chart(Complex g) => (Complex.One + g) / (Complex.One - g);

    /// <summary>A network trace of the run's S, with the port references the run reports.</summary>
    private static Trace NetworkTrace(DataSet ds)
    {
        var s = new Mat<Complex>(2, 2);
        for (int i = 0; i < 2; i++)
            for (int k = 0; k < 2; k++)
                s[i, k] = ds.S(i + 1, k + 1).ComplexValues[0];
        var z0 = ds["Z0"].ComplexValues;
        var t = new Trace(new SNP([F], [s], MatrixType.S, MatrixFormat.RI, z0[0]), MatrixType.S, 0, 0,
                          DependentVarFormat.Complex)
        {
            SourceZ0PerPort   = z0,
            SourceZ0IsUnusual = z0.Any(z => z != new Complex(50, 0)),
        };
        t.BuildPath(PlotType.Smith, FreqUnit.GHz);
        return t;
    }

    private static Marker MarkerOn(Trace t) => new(t, F, false, false, 1) { MaximumFractionDigits = 6 };

    private static string Ohms(Complex z) => ComplexStringHelper.Format(z, "G4") + " Ω";

    // ---- issue #100, every reference, at the three Term1 values ----------------------------

    [Theory, MemberData(nameof(Term1s))]
    public void IssueCircuit_TheEngineAgreesWithTheHandCalculation(double r, double x)
    {
        var term1 = new Complex(r, x);
        var ds = Run(term1);
        var s11 = ds.S(1, 1).ComplexValues[0];
        Assert.Equal(term1, ds["Z0"].ComplexValues[0]);
        Assert.True((s11 - Gamma(HandZin(), term1)).Magnitude < 1e-9, $"S11 {s11} against {Gamma(HandZin(), term1)}");

        double expected = (r, x) switch { (57, 19) => 0.1253, (50, 0) => 0.2598, _ => 0.9130 };
        Assert.Equal(expected, s11.Magnitude, 3);
    }

    /// <summary>Port is the default and reads the true input impedance — the same number at every Term1.</summary>
    [Theory, MemberData(nameof(Term1s))]
    public void Port_ReadsTheTrueInputImpedance_WhateverTerm1Is(double r, double x)
    {
        var term1 = new Complex(r, x);
        var t = NetworkTrace(Run(term1));
        var m = MarkerOn(t);
        Assert.Equal(MarkerImpedanceReference.Port, m.ImpedanceReference);

        var zin = HandZin();
        Assert.Equal(72.72, zin.Real, 2);
        Assert.Equal(-23.17, zin.Imaginary, 2);
        Assert.Equal($"impedance={m.FormatImpedanceComplex(zin)} Ω (port 1: {Ohms(term1)})", t.GetMarkerImpedanceString(m));
    }

    [Fact]
    public void Port_NamesTheComplexReferenceItIsReadAgainst()
    {
        var t = NetworkTrace(Run(new Complex(57, 19)));
        Assert.EndsWith(" Ω (port 1: 57+j19 Ω)", t.GetMarkerImpedanceString(MarkerOn(t)));
    }

    /// <summary>Chart is what the grid shows under the point — 1.276 − j0.073 at 57+j19, where the old normalised
    /// row read Zin/Z0 = 1.026 − j0.749.</summary>
    [Theory, MemberData(nameof(Term1s))]
    public void Chart_ReadsWhatTheGridShows(double r, double x)
    {
        var term1 = new Complex(r, x);
        var t = NetworkTrace(Run(term1));
        var m = MarkerOn(t);
        m.ImpedanceReference = MarkerImpedanceReference.Chart;

        var z = Chart(Gamma(HandZin(), term1));
        Assert.Equal($"impedance={m.FormatImpedanceComplex(z)} (chart)", t.GetMarkerImpedanceString(m));
        if (term1 == new Complex(57, 19))
        {
            Assert.Equal(1.2758, z.Real, 4);
            Assert.Equal(-0.0731, z.Imaginary, 4);
            Assert.NotEqual(m.FormatImpedanceComplex(HandZin() / term1), m.FormatImpedanceComplex(z));
        }
    }

    [Theory, MemberData(nameof(Term1s))]
    public void Value_ReadsThePointAgainstTheChosenImpedance(double r, double x)
    {
        var term1 = new Complex(r, x);
        var t = NetworkTrace(Run(term1));
        var m = MarkerOn(t);
        var z = Chart(Gamma(HandZin(), term1));

        foreach (var zv in new[] { new Complex(50, 0), new Complex(75, 0), new Complex(57, 19) })
        {
            m.ImpedanceReference      = MarkerImpedanceReference.Value;
            m.ImpedanceReferenceValue = zv;
            Assert.Equal($"impedance={m.FormatImpedanceComplex(zv * z)} Ω ({Ohms(zv)})", t.GetMarkerImpedanceString(m));
        }

        var at50 = 50 * z;
        if (term1 == new Complex(57, 19)) { Assert.Equal(63.79, at50.Real, 2); Assert.Equal(-3.66, at50.Imaginary, 2); }
        if (term1 == new Complex(10, -80)) { Assert.Equal(363.59, at50.Real, 2); Assert.Equal(-515.85, at50.Imaginary, 2); }
    }

    [Fact]
    public void Term1At50_PortAndValue50_ReadTheSame()
    {
        var t = NetworkTrace(Run(new Complex(50, 0)));
        var port = MarkerOn(t);
        var v50 = MarkerOn(t);
        v50.ImpedanceReference = MarkerImpedanceReference.Value;

        string Number(string row) => row[..row.IndexOf(" Ω", StringComparison.Ordinal)];
        Assert.Equal(Number(t.GetMarkerImpedanceString(port)), Number(t.GetMarkerImpedanceString(v50)));
        Assert.Equal($"impedance={port.FormatImpedanceComplex(HandZin())}", Number(t.GetMarkerImpedanceString(v50)));
    }

    /// <summary>Port 2's reference is 50 Ω and real, so reading against it is reading against 50 Ω.</summary>
    [Theory, MemberData(nameof(Term1s))]
    public void AnotherPort_ReadsAgainstThatPortsReference(double r, double x)
    {
        var term1 = new Complex(r, x);
        var t = NetworkTrace(Run(term1));
        var m = MarkerOn(t);
        Assert.Equal([2], t.MarkerReferencePorts(m));

        m.ImpedanceReferencePort = 2;
        var expected = 50 * (Complex.Conjugate(new Complex(50, 0)) / 50 + Gamma(HandZin(), term1)) / (1 - Gamma(HandZin(), term1));
        Assert.Equal($"impedance={m.FormatImpedanceComplex(expected)} Ω (port 2: 50 Ω)", t.GetMarkerImpedanceString(m));
    }

    /// <summary>The S-Parameter Viewer's Smith hover is a new marker's row, so it reads ohms and keeps the reference.</summary>
    [Fact]
    public void ViewerHover_ReadsPortInOhms_AndKeepsTheReference()
    {
        var s = new Mat<Complex>(1, 1);
        s[0, 0] = new Complex(0.5, 0.1);
        var t = new Trace(new SNP([F], [s], MatrixType.S, MatrixFormat.RI, 50), MatrixType.S, 0, 0, DependentVarFormat.Complex);
        string row = t.GetMarkerImpedanceString(new Marker(t, F, false, false, 0));
        Assert.Equal("impedance=142.3+j38.46 Ω (port 1: 50 Ω)", row);
        Assert.EndsWith("\nZ=142.3+j38.46 Ω (port 1: 50 Ω)", SParameterViewerPreset.SmithHover("S(1,1)", F, s[0, 0], row));
    }

    /// <summary>A marker moved onto a trace without that port reads at its own port rather than at a made-up one.</summary>
    [Fact]
    public void AnotherPort_ThatTheTraceDoesNotHave_ReadsAtTheMarkersOwnPort()
    {
        var s = new Mat<Complex>(1, 1);
        s[0, 0] = new Complex(0.2, -0.1);
        var one = new Trace(new SNP([F], [s], MatrixType.S, MatrixFormat.RI, 50), MatrixType.S, 0, 0, DependentVarFormat.Complex);
        var m = new Marker(one, F, false, false, 1) { ImpedanceReferencePort = 2 };
        Assert.Empty(one.MarkerReferencePorts(m));
        Assert.Equal($"impedance={m.FormatImpedanceComplex(50 * Chart(s[0, 0]))} Ω (port 1: 50 Ω)", one.GetMarkerImpedanceString(m));
    }

    [Fact]
    public void Admittance_IsOneOverTheImpedance_InTheSameReference()
    {
        var term1 = new Complex(57, 19);
        var t = NetworkTrace(Run(term1));
        var m = MarkerOn(t);
        m.ReadAdmittance = true;
        Assert.Equal($"admittance={m.FormatImpedanceComplex(1 / HandZin())} S (port 1: 57+j19 Ω)", t.GetMarkerImpedanceString(m));

        m.ImpedanceReference = MarkerImpedanceReference.Chart;
        var y = 1 / Chart(Gamma(HandZin(), term1));
        Assert.Equal($"admittance={m.FormatImpedanceComplex(y)} (chart)", t.GetMarkerImpedanceString(m));
        Assert.True((y - (1 - Gamma(HandZin(), term1)) / (1 + Gamma(HandZin(), term1))).Magnitude < 1e-12);
    }

    // ---- a real reference: Chart is the old normalised row, exactly ---------------------------

    [Theory]
    [InlineData(50.0, 0.3, -0.2)]
    [InlineData(75.0, -0.6, 0.1)]
    [InlineData(12.5, 0.05, 0.9)]
    [InlineData(50.0, 0.0, 0.0)]
    public void RealReference_ChartEqualsTheOldNormalizedRow(double z0, double gr, double gi)
    {
        var g = new Complex(gr, gi);
        var s = new Mat<Complex>(1, 1);
        s[0, 0] = g;
        var t = new Trace(new SNP([F], [s], MatrixType.S, MatrixFormat.RI, z0), MatrixType.S, 0, 0, DependentVarFormat.Complex);
        var m = new Marker(t, F, false, false, 1) { ImpedanceReference = MarkerImpedanceReference.Chart };

        // The row before issue #100: Zn = Z/Z0, Z = Z0·(Z0*/Z0 + Γ)/(1 − Γ).
        var zr = new Complex(z0, 0);
        var oldNormalized = zr * (Complex.Conjugate(zr) / zr + g) / (1 - g) / zr;
        Assert.Equal($"impedance={m.FormatImpedanceComplex(oldNormalized)} (chart)", t.GetMarkerImpedanceString(m));
    }

    [Fact]
    public void NormZSwitch_MigratesToChart_OnlyWhereItWasRead()
    {
        var t = NetworkTrace(Run(new Complex(50, 0)));
        var reflection = new Marker(t, F, false, false, 1) { UseNormalizedImpedance = true };
        Assert.Equal(MarkerImpedanceReference.Chart, Marker.NormZReference(reflection, onContour: false));
        reflection.UseNormalizedImpedance = false;
        Assert.Equal(MarkerImpedanceReference.Port, Marker.NormZReference(reflection, onContour: false));

        // A free marker and a contour marker always printed ohms; their stored switch says nothing.
        var free = new Marker(t, F, false, false, 2) { UseNormalizedImpedance = true, FreePosition = true };
        Assert.Equal(MarkerImpedanceReference.Port, Marker.NormZReference(free, onContour: false));
        var contour = new Marker(t, F, false, false, 3) { UseNormalizedImpedance = true };
        Assert.Equal(MarkerImpedanceReference.Port, Marker.NormZReference(contour, onContour: true));

        // A new marker starts on Port with the switch off, so it writes nothing new.
        var fresh = new Marker(t, F, false, false, 4);
        Assert.False(fresh.UseNormalizedImpedance);
        Assert.Equal(MarkerImpedanceReference.Port, fresh.ImpedanceReference);
    }

    // ---- every path that prints an impedance honours the reference ---------------------------

    [Fact]
    public void CubeBoundPath_HonoursTheReference()
    {
        var term1 = new Complex(57, 19);
        var ds = Run(term1);
        Assert.True(CubeTraceSpecParser.TryParse("S[:, 1, 1]", ds, out var cube, out var slice, out _, out var err), err);
        var t = new Trace(new SNP([F], 1), MatrixType.S, 0, 0, DependentVarFormat.Complex) { CubeName = cube, Slice = slice };
        TraceResolve.SetCubeDataFrom(t, ds, PlotType.Smith, FreqUnit.GHz);
        Assert.True(t.IsCubeBound);
        Assert.Equal(term1, t.MarkerZ0);

        var m = MarkerOn(t);
        m.PositionStatic = t.Points[0];
        var z = Chart(Gamma(HandZin(), term1));
        Assert.Equal($"impedance={m.FormatImpedanceComplex(HandZin())} Ω (port 1: 57+j19 Ω)", t.GetMarkerImpedanceString(m));
        m.ImpedanceReference = MarkerImpedanceReference.Chart;
        Assert.Equal($"impedance={m.FormatImpedanceComplex(z)} (chart)", t.GetMarkerImpedanceString(m));
        m.ImpedanceReference = MarkerImpedanceReference.Value;
        Assert.Contains($"impedance={m.FormatImpedanceComplex(50 * z)} Ω (50 Ω)",
                        t.BuildMarkerBoxLines(m, FreqUnit.GHz).Select(l => l.Text));
        m.ImpedanceReference = MarkerImpedanceReference.Port;
        m.ImpedanceReferencePort = 2;
        Assert.Equal($"impedance={m.FormatImpedanceComplex(50 * z)} Ω (port 2: 50 Ω)", t.GetMarkerImpedanceString(m));
    }

    [Fact]
    public void FreeMarker_HonoursTheReference()
    {
        var t = NetworkTrace(Run(new Complex(50, 0)));   // a free marker reads against the trace's Z0, 50 Ω here
        var g = new Complex(0.2, -0.4);
        var m = MarkerOn(t);
        m.FreePosition = true;
        m.PositionStatic = new System.Numerics.Vector2((float)g.Real, (float)g.Imaginary);
        var gf = new Complex(m.PositionStatic.X, m.PositionStatic.Y);

        List<string> Lines() => t.BuildMarkerBoxLines(m, FreqUnit.GHz).Select(l => l.Text).ToList();
        Assert.Equal($"Z={m.FormatImpedanceComplex(50 * Chart(gf))} Ω (50 Ω)", Lines()[2]);
        m.ImpedanceReference = MarkerImpedanceReference.Chart;
        Assert.Equal($"Z={m.FormatImpedanceComplex(Chart(gf))} (chart)", Lines()[2]);
        m.ImpedanceReference = MarkerImpedanceReference.Value;
        m.ImpedanceReferenceValue = 75;
        m.ReadAdmittance = true;
        Assert.Equal($"Y={m.FormatImpedanceComplex(1 / (75 * Chart(gf)))} S (75 Ω)", Lines()[2]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ContourMarker_HonoursTheReference(bool gammaPlane)
    {
        var t = new Trace(new SNP([1e9], 1), MatrixType.S, 0, 0, DependentVarFormat.Db)
        {
            ContourData = new ContourData { MetricName = "Pout", GammaPlane = gammaPlane, EvaluateMetric = (_, _) => 40.0 },
        };
        var coord = gammaPlane ? new Complex(0.25, 0.25) : new Complex(30, -12);
        var m = new Marker(t, 0, false, false, 1)
        {
            MarkerKind = MarkerKind.Contour,
            PositionStatic = new System.Numerics.Vector2((float)coord.Real, (float)coord.Imaginary),
        };
        var c = new Complex(m.PositionStatic.X, m.PositionStatic.Y);
        string ZRow() => t.BuildMarkerBoxLines(m, FreqUnit.GHz, plotTraces: [t]).Select(l => l.Text).Single(l => l.StartsWith("Z="));

        var zOhms = gammaPlane ? 50 * Chart(c) : c;
        // On a rectangular impedance plot the coordinate is the impedance, so its own reference is not named.
        Assert.Equal($"Z={m.FormatImpedanceComplex(zOhms)} Ω" + (gammaPlane ? " (50 Ω)" : ""), ZRow());
        m.ImpedanceReference = MarkerImpedanceReference.Chart;
        Assert.Equal($"Z={m.FormatImpedanceComplex(gammaPlane ? Chart(c) : RfHelpers.G2Z(RfHelpers.Z2G(c / 50)))} (chart)", ZRow());
    }

    // ---- E2: the reflection rows ----------------------------------------------------------

    [Theory, MemberData(nameof(Term1s))]
    public void ReflectionRows_MatchTheHandFormulas(double r, double x)
    {
        var term1 = new Complex(r, x);
        var t = NetworkTrace(Run(term1));
        var m = MarkerOn(t);
        var lines = t.BuildMarkerBoxLines(m, FreqUnit.GHz).Select(l => l.Text).ToList();
        Assert.DoesNotContain(lines, l => l.StartsWith("VSWR=") || l.StartsWith("RL=") || l.StartsWith("Q="));

        m.Readouts = MarkerReadouts.Vswr | MarkerReadouts.ReturnLoss | MarkerReadouts.MismatchLoss | MarkerReadouts.Q;
        lines = t.BuildMarkerBoxLines(m, FreqUnit.GHz).Select(l => l.Text).ToList();
        double g = Gamma(HandZin(), term1).Magnitude;
        string N(double v) => m.FormatString.Format(v, m.MaximumFractionDigits);
        int at = lines.IndexOf(t.GetMarkerImpedanceString(m));
        Assert.True(at > 0);
        Assert.Equal(
            [$"VSWR={N((1 + g) / (1 - g))}", $"RL={N(-20 * Math.Log10(g))} dB", $"ML={N(-10 * Math.Log10(1 - g * g))} dB",
             $"Q={N(Math.Abs(HandZin().Imaginary) / HandZin().Real)}"],
            lines.Skip(at + 1).Take(4));
        if (term1 == new Complex(57, 19))
            Assert.Equal(1.2865, (1 + g) / (1 - g), 4);

        // Q is of the row's own value, so it follows the reference; VSWR is of the plotted Γ, so it does not.
        m.ImpedanceReference = MarkerImpedanceReference.Value;
        m.ImpedanceReferenceValue = new Complex(57, 19);
        var zv = m.ImpedanceReferenceValue * Chart(Gamma(HandZin(), term1));
        lines = t.BuildMarkerBoxLines(m, FreqUnit.GHz).Select(l => l.Text).ToList();
        Assert.Contains($"Q={N(Math.Abs(zv.Imaginary) / zv.Real)}", lines);
        Assert.Contains($"VSWR={N((1 + g) / (1 - g))}", lines);
    }

    // ---- Phase 0.1: Engineering on a complex readout --------------------------------------

    [Fact]
    public void EveryFormatCombination_FormatsWithoutThrowing_AndEngineeringIsPrefixed()
    {
        var t = NetworkTrace(Run(new Complex(57, 19)));
        var mu = new Trace(t.Data, MatrixType.S, 0, 0, DependentVarFormat.Db) { Derived = DerivedParameters.Mu };
        var family = new Trace(new SNP([F], 1), MatrixType.S, 0, 0, DependentVarFormat.Db);
        family.SetCubeData([F], null, [1e-12], "freq", "Hz", PlotType.Rect, FreqUnit.GHz);
        family.FamilyCurves.Add(new Trace.FamilyCurve { RawReal = [1e-12] });

        foreach (var mf in Enum.GetValues<MatrixFormat>())
            foreach (var pf in Enum.GetValues<PrecisionFormat>())
                foreach (bool admittance in new[] { false, true })
                {
                    var m = new Marker(t, F, false, false, 1)
                    {
                        MatrixFormat = mf, MatrixFormatImpedance = mf, FormatString = pf, MaximumFractionDigits = 3,
                        ReadAdmittance = admittance, Readouts = MarkerReadouts.Vswr | MarkerReadouts.ReturnLoss
                                                                | MarkerReadouts.MismatchLoss | MarkerReadouts.Q,
                    };
                    var lines = t.BuildMarkerBoxLines(m, FreqUnit.GHz).Select(l => l.Text).ToList();
                    Assert.All(lines, l => Assert.False(string.IsNullOrEmpty(l)));
                    Assert.StartsWith("Load Stability, µ=", mu.MuString(m));
                    Assert.NotEqual("", family.FormatFamilyCellForMarker(0, 0, m));
                    Assert.NotEqual("", m.FormatComplex(new Complex(-0.2, 1e-5)));
                }

        var eng = new Marker(t, F, false, false, 1)
        {
            FormatString = PrecisionFormat.S, MaximumFractionDigits = 3, MatrixFormat = MatrixFormat.RI,
            MatrixFormatImpedance = MatrixFormat.RI, ReadAdmittance = true,
        };
        Assert.Equal("150.000 µ-j2.500 M", eng.FormatComplex(new Complex(1.5e-4, -2.5e6)));
        Assert.Equal("1.000 p", family.FormatFamilyCell(0, 0, PrecisionFormat.S, 3));
        var y = 1 / HandZin();   // 12.5 mS, where Fixed would print 0.012
        Assert.Equal($"admittance={EngineeringFormat.Value(y.Real, 3)}+j{EngineeringFormat.Value(y.Imaginary, 3)} S (port 1: 57+j19 Ω)",
                     t.GetMarkerImpedanceString(eng));
        Assert.Contains(" m", t.GetMarkerImpedanceString(eng));
    }

    /// <summary>A Table plot's tab-delimited export with Engineering: the frequency and the cells carry prefixes. It used to
    /// build "S3" as a .NET format and the export failed.</summary>
    [Fact]
    public void TableTextExport_WithEngineering_WritesPrefixedValues()
    {
        var s = new Mat<Complex>(1, 1);
        s[0, 0] = new Complex(1.5e-4, 0);
        var plot = new Plot(PlotType.Table, FreqUnit.Hz) { FormatString = PrecisionFormat.S, MaximumFractionDigits = 3 };
        plot.Traces.Add(new Trace(new SNP([F], [s], MatrixType.S, MatrixFormat.RI, 50), MatrixType.S, 0, 0, DependentVarFormat.Mag)
        {
            FormatString = PrecisionFormat.S, MaximumFractionDigits = 3,
        });
        string path = Path.Combine(_dir, "table.txt");
        CircuitRF.Ui.DataDisplay.PlotExporter.WriteTabText(path, plot, showFilePrefix: false);
        Assert.Equal("2.440 G\t150.000 µ", File.ReadAllLines(path)[1]);
    }

    // ---- persistence, copy, editor, undo ------------------------------------------------------

    private static readonly string[] NewKeys =
        ["ImpedanceReference", "ImpedanceReferenceValue", "ImpedanceReferencePort", "ReadAdmittance", "Readouts"];

    /// <summary>A display written before issue #100: a Smith plot of the run's S(1,1) with two markers, Norm Z on
    /// and off. The marker records are exactly what <see cref="MarkerConfig"/> writes at its defaults.</summary>
    private string WriteOldDisplay(out JsonArray markers)
    {
        DataSetExporter.Export(Run(new Complex(57, 19)), Path.Combine(_dir, "issue100.npy"), ExportFormat.Npy);
        var normOn  = new MarkerConfig { Id = Guid.NewGuid().ToString("D"), Name = "m1", Index = 1, UseNormalizedImpedance = true,
                                         InfoBoxX = 40, InfoBoxY = 40, MatrixFormat = MatrixFormat.MA };
        var normOff = new MarkerConfig { Id = Guid.NewGuid().ToString("D"), Name = "m2", Index = 2, UseNormalizedImpedance = false,
                                         InfoBoxX = 40, InfoBoxY = 160, MatrixFormat = MatrixFormat.MA };
        markers = new JsonArray(JsonSerializer.SerializeToNode(normOn, DataDisplayJson.Options),
                                JsonSerializer.SerializeToNode(normOff, DataDisplayJson.Options));
        foreach (var key in NewKeys) Assert.DoesNotContain($"\"{key}\"", markers.ToJsonString());

        string cdd = Path.Combine(_dir, "old.cdd");
        File.WriteAllText(cdd, $$"""
            {"FormatVersion":2,"SelectedDataSource":"issue100.npy","Tabs":[{"Name":"Tab 1","Plots":[
             {"Left":0,"Top":0,"Width":420,"Height":420,"PlotType":"Smith","FreqUnit":"GHz","Traces":[
              {"SourcePath":"issue100.npy","Row":0,"Col":0,"MatrixType":"S","YAxis":"Complex","Z0":"57+j19","Z0Override":false,
               "CubeName":"S","CubeSlice":[
                {"AxisName":"freq","Role":"KeepAsX","Index":0,"RangeStart":0,"RangeEndExclusive":-1,"Label":""},
                {"AxisName":"i","Role":"PinToIndex","Index":0,"RangeStart":0,"RangeEndExclusive":-1,"Label":""},
                {"AxisName":"j","Role":"PinToIndex","Index":0,"RangeStart":0,"RangeEndExclusive":-1,"Label":""}],
               "Markers":{{markers.ToJsonString()}}}]}]}]}
            """);
        return cdd;
    }

    private async Task<DisplayWindowViewModel> OpenAsync(string cdd)
    {
        var w = new DisplayWindowViewModel();
        w.DataSourceLibrary.ResultsRootProvider = () => _dir;
        w.DataSourceLibrary.RefreshAvailableDataSources();
        await w.LoadAllAsync(cdd);
        return w;
    }

    private static JsonArray SavedMarkers(string cdd) =>
        JsonNode.Parse(File.ReadAllText(cdd))!["Tabs"]![0]!["Plots"]![0]!["Traces"]![0]!["Markers"]!.AsArray();

    [Fact]
    public async Task OldDisplay_LoadsAsChartAndPort_AndReSavesItsMarkersUnchanged()
    {
        var w = await OpenAsync(WriteOldDisplay(out var original));
        var trace = w.DataDisplay!.Plots[0].PlotVM.Plot.Traces[0];
        Assert.True(trace.IsCubeBound);
        Assert.Equal(MarkerImpedanceReference.Chart, trace.Markers[0].ImpedanceReference);
        Assert.Equal(MarkerImpedanceReference.Port,  trace.Markers[1].ImpedanceReference);
        Assert.EndsWith(" (chart)", trace.GetMarkerImpedanceString(trace.Markers[0]));
        Assert.EndsWith(" (port 1: 57+j19 Ω)", trace.GetMarkerImpedanceString(trace.Markers[1]));

        string resaved = Path.Combine(_dir, "resaved.cdd");
        await w.SaveAllAsync(resaved);
        var again = SavedMarkers(resaved);
        Assert.Equal(original.Count, again.Count);
        for (int i = 0; i < original.Count; i++)
            Assert.True(JsonNode.DeepEquals(original[i], again[i]), $"{original[i]!.ToJsonString()}\n{again[i]!.ToJsonString()}");
    }

    [Fact]
    public async Task NewSettings_AreSavedOnlyWhenSet_AndSurviveReloadAndCopy()
    {
        var w = await OpenAsync(WriteOldDisplay(out _));
        var trace = w.DataDisplay!.Plots[0].PlotVM.Plot.Traces[0];
        var m = trace.Markers[1];
        m.ImpedanceReference      = MarkerImpedanceReference.Value;
        m.ImpedanceReferenceValue = new Complex(75, -5);
        m.ReadAdmittance          = true;
        m.Readouts                = MarkerReadouts.Vswr | MarkerReadouts.Q;

        var copy = new Marker(m);
        Assert.Equal((m.ImpedanceReference, m.ImpedanceReferenceValue, m.ReadAdmittance, m.Readouts),
                     (copy.ImpedanceReference, copy.ImpedanceReferenceValue, copy.ReadAdmittance, copy.Readouts));

        string saved = Path.Combine(_dir, "set.cdd");
        await w.SaveAllAsync(saved);
        var json = SavedMarkers(saved);
        foreach (var key in NewKeys) Assert.Null(json[0]![key]);
        Assert.Equal("Value", (string?)json[1]!["ImpedanceReference"]);
        Assert.Equal("75-j5", (string?)json[1]!["ImpedanceReferenceValue"]);
        Assert.Null(json[1]!["ImpedanceReferencePort"]);

        var reopened = await OpenAsync(saved);
        var back = reopened.DataDisplay!.Plots[0].PlotVM.Plot.Traces[0].Markers[1];
        Assert.Equal(MarkerImpedanceReference.Value, back.ImpedanceReference);
        Assert.Equal(new Complex(75, -5), back.ImpedanceReferenceValue);
        Assert.True(back.ReadAdmittance);
        Assert.Equal(MarkerReadouts.Vswr | MarkerReadouts.Q, back.Readouts);

        // Another port, and Chart on a marker whose switch was off: each written, each read back.
        back.ImpedanceReference = MarkerImpedanceReference.Port;
        back.ImpedanceReferencePort = 2;
        var first = reopened.DataDisplay!.Plots[0].PlotVM.Plot.Traces[0].Markers[0];
        first.UseNormalizedImpedance = false;
        first.ImpedanceReference = MarkerImpedanceReference.Chart;
        string saved2 = Path.Combine(_dir, "set2.cdd");
        await reopened.SaveAllAsync(saved2);
        var third = (await OpenAsync(saved2)).DataDisplay!.Plots[0].PlotVM.Plot.Traces[0];
        Assert.Equal(MarkerImpedanceReference.Chart, third.Markers[0].ImpedanceReference);
        Assert.Equal((MarkerImpedanceReference.Port, 2), (third.Markers[1].ImpedanceReference, third.Markers[1].ImpedanceReferencePort));
    }

    [Fact]
    public async Task Editor_OffersTheGroup_AndEachChangeIsOneUndoStep()
    {
        var w = await OpenAsync(WriteOldDisplay(out _));
        var display = w.DataDisplay!;
        var container = display.Plots[0];
        var trace = container.PlotVM.Plot.Traces[0];
        var marker = trace.Markers[1];
        var editor = new MarkerEditorViewModel(container.GetOrCreateInfoBoxVm(marker, trace));
        display.UndoRedo.Clear();
        string before = Path.Combine(_dir, "before.cdd");
        await w.SaveAllAsync(before);

        Assert.True(editor.ShowImpedanceFormatSelector);
        Assert.Equal(["Port", "Chart", "Value", "Port 2"], editor.ReferenceItems.Select(i => i.Label));
        Assert.Equal("Port", editor.SelectedReference!.Label);
        Assert.False(editor.ShowReferenceValue);

        editor.SelectedReference = editor.ReferenceItems[2];
        Assert.True(editor.ShowReferenceValue);
        editor.ReferenceValueText = "75";
        editor.CommitReferenceValue();
        Assert.Equal((MarkerImpedanceReference.Value, new Complex(75, 0)), (marker.ImpedanceReference, marker.ImpedanceReferenceValue));
        Assert.EndsWith(" Ω (75 Ω)", trace.GetMarkerImpedanceString(marker));

        editor.ReferenceValueText = "nonsense";
        editor.CommitReferenceValue();
        Assert.Equal("75", editor.ReferenceValueText);

        // Choosing Value and typing 75 straight after is one step, as quick edits of one trace are (the edit history
        // joins them for 1.5 s): undo puts the marker back on Port, redo on Value at 75. Undo restores a copy of the
        // plot, so the live marker is looked up again each time.
        Marker Live() => container.PlotVM.Plot.Traces[0].Markers[1];
        display.UndoRedo.Undo();
        Assert.Equal(MarkerImpedanceReference.Port, Live().ImpedanceReference);
        Assert.False(display.UndoRedo.CanUndo);
        display.UndoRedo.Redo();
        Assert.Equal((MarkerImpedanceReference.Value, new Complex(75, 0)), (Live().ImpedanceReference, Live().ImpedanceReferenceValue));

        // The next change is a step of its own.
        var again = new MarkerEditorViewModel(container.GetOrCreateInfoBoxVm(Live(), container.PlotVM.Plot.Traces[0]));
        Assert.Equal(("Value", "75"), (again.SelectedReference!.Label, again.ReferenceValueText));
        again.ShowQ = true;
        Assert.Equal(MarkerReadouts.Q, Live().Readouts);
        display.UndoRedo.Undo();
        Assert.Equal((MarkerReadouts.None, MarkerImpedanceReference.Value), (Live().Readouts, Live().ImpedanceReference));

        display.UndoRedo.Undo();
        Assert.Equal(MarkerImpedanceReference.Port, Live().ImpedanceReference);
        Assert.False(display.UndoRedo.CanUndo);
        string after = Path.Combine(_dir, "after.cdd");
        await w.SaveAllAsync(after);
        // The restore seats each marker on its curve sample, which the fixture's stored (0, 0) is not; the rest is
        // the marker as it was.
        JsonArray Settings(string cdd)
        {
            var markers = SavedMarkers(cdd);
            foreach (var m in markers) { m!.AsObject().Remove("PositionStaticX"); m.AsObject().Remove("PositionStaticY"); }
            return markers;
        }
        Assert.True(JsonNode.DeepEquals(Settings(before), Settings(after)),
                    $"{Settings(before).ToJsonString()}\n{Settings(after).ToJsonString()}");
    }

    /// <summary>The Smith Chart tool's markers are the Data Display's, so its `.csmith` keeps the same settings — and a
    /// marker at the defaults writes none of them.</summary>
    [Fact]
    public void SmithChartFile_KeepsTheSettings_AndWritesNothingAtTheDefaults()
    {
        var t = NetworkTrace(Run(new Complex(50, 0)));
        var plain = new Marker(t, F, false, false, 1) { FreePosition = true };
        var set = new Marker(t, F, false, false, 2)
        {
            FreePosition = true, ImpedanceReference = MarkerImpedanceReference.Value, ImpedanceReferenceValue = new Complex(57, 19),
            ReadAdmittance = true, Readouts = MarkerReadouts.ReturnLoss | MarkerReadouts.Q,
        };
        var design = new CircuitRF.Design.Smith.SmithDesign();
        design.Markers.Add(CircuitRF.Render.Smith.SmithMarkerBridge.FromMarker(plain, "S(1,1)"));
        design.Markers.Add(CircuitRF.Render.Smith.SmithMarkerBridge.FromMarker(set, "S(1,1)"));
        string json = CircuitRF.Design.Smith.SmithDesignIo.SerializeUnvalidated(design);
        var markers = JsonNode.Parse(json)!["Markers"]!.AsArray();
        foreach (var key in NewKeys) Assert.Null(markers[0]![key]);

        var back = CircuitRF.Design.Smith.SmithDesignIo.DeserializeUnvalidated(json).Markers
                   .Select(m => CircuitRF.Render.Smith.SmithMarkerBridge.ToMarker(m, t)).ToList();
        Assert.Equal((MarkerImpedanceReference.Port, false, MarkerReadouts.None),
                     (back[0].ImpedanceReference, back[0].ReadAdmittance, back[0].Readouts));
        Assert.Equal((set.ImpedanceReference, set.ImpedanceReferenceValue, true, set.Readouts),
                     (back[1].ImpedanceReference, back[1].ImpedanceReferenceValue, back[1].ReadAdmittance, back[1].Readouts));
    }

    /// <summary>In the Smith Chart tool a change made in a marker's editor is the document's: an undo step, kept by the
    /// next rebuild (which every element edit ends in), and the open editor goes on editing the marker that is drawn —
    /// the tool rebuilds its markers from the document, so a change that never reached it came undone. Quick changes to
    /// one marker join one step, as on a Data Display; a save ends it.</summary>
    [Fact]
    public void SmithChartTool_EditorChangesAreUndoSteps_AndSurviveTheNextRebuild()
    {
        var design = new CircuitRF.Design.Smith.SmithDesign();
        design.Generator.Rows.Add(new CircuitRF.Design.Smith.SmithGeneratorRow(2e9, 25.0, 10.0));
        design.Elements.Add(new CircuitRF.Design.Smith.SmithElement
        {
            Kind = CircuitRF.Design.Smith.SmithElementKind.L, Placement = CircuitRF.Design.Smith.SmithPlacement.Series,
            Name = "L1", Values = { LHenry = 3.3e-9 },
        });
        var vm = new CircuitRF.Ui.Smith.SmithChartViewModel(design);
        var placed = vm.ChartPlot.Traces.First(t => !t.IsAnnotation && t.Points.Count > 1);
        placed.Markers.Add(new Marker(placed, 0.0, false, false, 1) { FreePosition = true, PositionStatic = new Vector2(0.37f, -0.21f) });
        vm.HarvestMarkers();   // the placement: a step of its own, after which the chart's traces are new objects
        Marker Live() => vm.ChartPlot.Traces.SelectMany(t => t.Markers).Single();
        var trace = vm.ChartPlot.Traces.Single(t => t.Markers.Count > 0);
        var editor = new MarkerEditorViewModel(vm.ChartContainer.GetOrCreateInfoBoxVm(Live(), trace));
        int before = vm.UndoRedo.Entries.Count();
        var format = Live().MatrixFormat == MatrixFormat.RI ? MatrixFormat.MA : MatrixFormat.RI;

        editor.Name            = "i";   // typed a letter at a time
        editor.Name            = "in";
        editor.ReadAdmittance  = true;
        editor.ShowQ           = true;
        editor.MatrixFormat    = format;
        Assert.Equal(before + 1, vm.UndoRedo.Entries.Count());
        vm.MarkSaved();
        editor.SelectedReference = editor.ReferenceItems.First(i => i.Reference == MarkerImpedanceReference.Chart);
        Assert.Equal(before + 2, vm.UndoRedo.Entries.Count());

        vm.RebuildChart();
        Assert.Equal(("in", true, MarkerReadouts.Q, format, MarkerImpedanceReference.Chart),
                     (Live().Name, Live().ReadAdmittance, Live().Readouts, Live().MatrixFormat, Live().ImpedanceReference));

        vm.UndoRedo.Undo();
        Assert.Equal(("in", true, MarkerImpedanceReference.Port), (Live().Name, Live().ReadAdmittance, Live().ImpedanceReference));
        vm.UndoRedo.Undo();
        Assert.Equal(("m1", false, MarkerReadouts.None), (Live().Name, Live().ReadAdmittance, Live().Readouts));
        Assert.NotEqual(format, Live().MatrixFormat);
    }

    [Fact]
    public void RePointingAMarker_KeepsItsReferenceAndRows()
    {
        var t = NetworkTrace(Run(new Complex(57, 19)));
        var m = MarkerOn(t);
        m.ImpedanceReference = MarkerImpedanceReference.Value;
        m.ImpedanceReferenceValue = 75;
        m.ReadAdmittance = true;
        m.Readouts = MarkerReadouts.ReturnLoss;
        var moved = MarkerInfoBoxViewModel.MovedTo(m, NetworkTrace(Run(new Complex(50, 0))));
        Assert.Equal((m.ImpedanceReference, m.ImpedanceReferenceValue, m.ReadAdmittance, m.Readouts),
                     (moved.ImpedanceReference, moved.ImpedanceReferenceValue, moved.ReadAdmittance, moved.Readouts));
    }
}
