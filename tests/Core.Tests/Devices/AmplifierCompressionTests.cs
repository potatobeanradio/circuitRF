using CircuitRF.Core;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Expressions;
using Xunit;

namespace CircuitRF.Core.Tests.Devices;

/// <summary>
/// The Amp's compression laws (<c>Model=</c>): the IP3 default unchanged, and Rapp, Saleh and a table each reproducing
/// its own single-tone AM-AM as the block's fundamental — the Fourier coefficient a harmonic-balance run takes of the
/// block's output — at the closed form written out here.
/// </summary>
public class AmplifierCompressionTests
{
    private const double Z = 50, GainDb = 20;
    private static readonly double G = 2.0 * Math.Pow(10, GainDb / 20);   // the matched voltage gain, 2·√(10^(Gain/10))

    private static double PeakVolts(double dBm) => Math.Sqrt(2e-3 * Math.Pow(10, dBm / 10) * Z);

    private static AmplifierModel Make(params (string K, object V)[] p)
    {
        var d = new Dictionary<string, Value> { ["Gain"] = new Value(GainDb) };
        foreach (var (k, v) in p) d[k] = v is string s ? new Value(s) : new Value(Convert.ToDouble(v));
        return Assert.IsType<AmplifierModel>(ComponentModelFactory.TryCreate("Amp", d));
    }

    /// <summary>The block's single-tone output, as its gain compression in dB at an available input power.</summary>
    private static double CompressionDb(AmplifierModel m, double pinDbm, double gainDb = GainDb)
    {
        double r = PeakVolts(pinDbm), a = 0;
        const int n = 512;
        for (int k = 0; k < n; k++)
        {
            double th = 2 * Math.PI * (k + 0.5) / n;
            a += -m.Evaluate(new PortVoltages([r * Math.Cos(th), 0])).I[1] * Z * Math.Cos(th);
        }
        a *= 2.0 / n;
        return 20 * Math.Log10(a / (2.0 * Math.Pow(10, gainDb / 20) * r));
    }

    [Fact]
    public void Ip3_Blank_OrNamed_IsTheTanhItAlwaysWas()
    {
        var blank = Make(("IP3", 10.0), ("IP3Ref", "Input"));
        var named = Make(("IP3", 10.0), ("IP3Ref", "Input"), ("Model", "IP3"));
        double vsat = PeakVolts(10) / 2;
        foreach (double v in new[] { 0.001, 0.05, 0.2, 0.5, 2.0 })
        {
            var a = blank.Evaluate(new PortVoltages([v, 0]));
            var b = named.Evaluate(new PortVoltages([v, 0]));
            Assert.Equal(-G * vsat * Math.Tanh(v / vsat) / Z, a.I[1], 14);
            Assert.Equal(a.I[1], b.I[1]);
            Assert.Equal(a.Dg[1, 0], b.Dg[1, 0]);
        }
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(2.0)]
    [InlineData(5.0)]
    public void Rapp_ItsFundamentalIsTheClosedForm(double p)
    {
        const double psat = 30;   // output, dBm: 10 dBm input-referred at 20 dB gain
        var m = Make(("Model", "Rapp"), ("Psat", psat), ("Smooth", p));
        foreach (double pin in new[] { -20.0, 0, 5, 10, 15, 25 })
        {
            double closed = -10 / p * Math.Log10(1 + Math.Pow(10, p * (pin - (psat - GainDb)) / 10));
            Assert.Equal(closed, CompressionDb(m, pin), 0.01);
        }
        // Its P1dB and, at p = 1 only, its intercept.
        var law = AmAmCurve.Rapp(psat - GainDb, p);
        Assert.Equal(psat - GainDb + 10 / p * Math.Log10(Math.Pow(10, p / 10) - 1), law.Ip1dbDbm, 6);
        Assert.Equal(-1, CompressionDb(m, law.Ip1dbDbm), 0.01);
        if (p == 1) Assert.Equal(psat - GainDb + 10 * Math.Log10(2), law.Iip3Dbm, 9);
        else Assert.True(double.IsPositiveInfinity(law.Iip3Dbm));
    }

    [Fact]
    public void Saleh_ItsFundamentalIsTheClosedForm_PeakingAtPsat()
    {
        const double psat = 30;
        var m = Make(("Model", "Saleh"), ("Psat", psat));
        double rs = psat - GainDb + 20 * Math.Log10(2);   // A(r) = r/(1 + r²/rs²), peak rs/2 at r = rs
        foreach (double pin in new[] { -20.0, 0, 10, 16.02, 20 })
            Assert.Equal(-20 * Math.Log10(1 + Math.Pow(10, (pin - rs) / 10)), CompressionDb(m, pin), 0.01);
        // The peak output is Psat.
        Assert.Equal(psat, rs + GainDb + CompressionDb(m, rs), 0.01);
        var law = AmAmCurve.Saleh(psat - GainDb);
        Assert.Equal(rs + 10 * Math.Log10(Math.Pow(10, 0.05) - 1), law.Ip1dbDbm, 6);
        Assert.Equal(rs, law.Iip3Dbm, 9);
    }

    [Theory]
    [InlineData("Pin [dBm], Pout [dBm]", false)]
    [InlineData("Pin (dBm)  Gain (dB)", true)]
    public void Table_ReproducesItsPoints_TakesItsGain_AndSaturatesAboveIt(string header, bool gainColumn)
    {
        double[] pin = [-30, -10, 0, 5, 10, 15];
        double[] pout = [-15, 5, 14.6, 18.5, 21, 22];   // 15 dB small-signal gain, compressing
        string path = Path.Combine(Path.GetTempPath(), $"crf-amam-{Guid.NewGuid():N}.txt");
        File.WriteAllLines(path, [$"# an AM-AM sweep", header,
            .. pin.Select((p, i) => FormattableString.Invariant($"{p}, {(gainColumn ? pout[i] - p : pout[i])}"))]);
        try
        {
            var m = Make(("Model", "Table"), ("File", path));
            Assert.Equal(15, 20 * Math.Log10(m.SAt(2 * Math.PI * 1e9)[1, 0].Magnitude), 9);   // Gain=20 is not read: the table's is
            for (int i = 0; i < pin.Length; i++)
                Assert.Equal(pout[i], pin[i] + 15 + CompressionDb(m, pin[i], 15), 0.01);
            // Above the table the output is held at the last row's.
            Assert.Equal(22, 25 + 15 + CompressionDb(m, 25, 15), 0.05);
            var law = AmplifierTable.Read(path);
            Assert.True(double.IsPositiveInfinity(law.Iip3Dbm));
            Assert.Equal(-1, law.CompressionDb(law.Ip1dbDbm), 6);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ALawThatCannotBeRead_IsRefusedByName()
    {
        Assert.Contains("Rap", Assert.Throws<ParameterRefusalException>(() => Make(("Model", "Rap"))).Message);
        Assert.Contains("Psat", Assert.Throws<ParameterRefusalException>(() => Make(("Model", "Rapp"))).Message);
        Assert.Contains("File", Assert.Throws<ParameterRefusalException>(() => Make(("Model", "Table"))).Message);
        string path = Path.Combine(Path.GetTempPath(), $"crf-amam-{Guid.NewGuid():N}.txt");
        File.WriteAllLines(path, ["Pin, Pout, Phase", "-10, 5, 0", "0, 14, 2"]);
        try { Assert.Contains("AM-PM", Assert.Throws<ParameterRefusalException>(() => Make(("Model", "Table"), ("File", path))).Message); }
        finally { File.Delete(path); }
    }
}
