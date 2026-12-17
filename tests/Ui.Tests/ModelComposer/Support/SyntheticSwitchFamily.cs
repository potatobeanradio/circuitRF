using System.Globalization;
using System.Numerics;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Modeling;
using CircuitRF.Engine;
using CircuitRF.Engine.Modeling;
using CircuitRF.Engine.Optimization;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// brief MC-FAM gate (a)'s invented switch family: seven sizes of one truth — the switch stock network's topology with a
/// known value and periphery rule per element, and cold cores whose elements scale with N·W — measured common gate (port 1
/// the source, port 2 the drain, the gate the common terminal) behind a 15 kΩ gate-bias resistor, every point at
/// Vds = 0, with seeded noise on S. The truth is written here as netlists, independent of the composer's network code.
/// </summary>
public static class SyntheticSwitchFamily
{
    public static readonly DeviceSize Base = new(4, 50e-6);

    /// <summary>The seven measured sizes, base among them.</summary>
    public static readonly DeviceSize[] Sizes =
    [
        new(2, 25e-6), new(2, 50e-6), new(4, 25e-6), Base, new(4, 75e-6), new(4, 100e-6), new(8, 100e-6),
    ];

    /// <summary>The free elements' truth at the base and their rules. Ld follows Ls and Rd follows Rs (ties, 1:1): at
    /// Vds = 0 a symmetric switch sees only their sums.</summary>
    public static readonly Dictionary<string, (double Value, string Rule)> Truth = new(StringComparer.Ordinal)
    {
        ["Cpg"] = (8e-15, PeripheryScaling.Fixed),
        ["Cpd"] = (6e-15, PeripheryScaling.PerFinger),
        ["Cpgd"] = (3e-15, PeripheryScaling.Fixed),
        ["Ls"] = (20e-12, PeripheryScaling.PerFingerInverse),
        ["Rs"] = (1.5, PeripheryScaling.PerPeripheryInverse),
    };

    /// <summary>The locked elements: the gate's, which sit behind the bias resistor and the data cannot see.</summary>
    public static readonly Dictionary<string, double> Locked = new(StringComparer.Ordinal)
    {
        ["Lg"] = 40e-12, ["Rg"] = 5, ["Rgb"] = 15e3,
    };

    /// <summary>The cold cores at the base: the pinched-off junctions (a switch's off state is mostly C_DS) and the
    /// forward-collapsed node's three resistances; all scale with N·W.</summary>
    public const double Cgs = 60e-15, Cgd = 60e-15, Cds = 40e-15, Rfwd = 0.05;

    public static readonly double[] Freqs = [0.5e9, .. Enumerable.Range(1, 50).Select(i => i * 1e9)];

    private static string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>A truth value at <paramref name="size"/>.</summary>
    public static double At(string name, DeviceSize size) =>
        Truth[name].Value * DeviceSizes.Factor(Truth[name].Rule, size, Base);

    /// <summary>The network at <paramref name="size"/> as a define block, in the stock network's pin order (P1 g, P2 d,
    /// P3 s; P4–P6 the intrinsic g, d, s), its values given or the truth's.</summary>
    public static string Network(DeviceSize size, IReadOnlyDictionary<string, double>? values = null)
    {
        double V(string n) => values?.GetValueOrDefault(n, double.NaN) is { } v && double.IsFinite(v) ? v
                            : Locked.TryGetValue(n, out var l) ? l : At(n, size);
        double ld = values?.GetValueOrDefault("Ld", double.NaN) is { } x && double.IsFinite(x) ? x : V("Ls");
        double rd = values?.GetValueOrDefault("Rd", double.NaN) is { } y && double.IsFinite(y) ? y : V("Rs");
        return "define swnet (P1 P2 P3 P4 P5 P6)\n" +
               $"C:C1 P1 P3 C={R(V("Cpg"))}\nC:C2 P2 P3 C={R(V("Cpd"))}\nC:C3 P1 P2 C={R(V("Cpgd"))}\n" +
               $"R:RB P1 nb R={R(V("Rgb"))}\nL:L1 nb n1 L={R(V("Lg"))}\nL:L2 P2 n2 L={R(ld)}\nL:L3 P3 n3 L={R(V("Ls"))}\n" +
               $"R:R1 n1 P4 R={R(V("Rg"))}\nR:R2 n2 P5 R={R(rd)}\nR:R3 n3 P6 R={R(V("Rs"))}\nend\n";
    }

    /// <summary>The pinched-off core at <paramref name="size"/>.</summary>
    public static string PinchCore(DeviceSize size)
    {
        double k = DeviceSizes.Ratio(size, Base);
        return $"define dut (g d s)\nC:CGS g s C={R(Cgs * k)}\nC:CGD g d C={R(Cgd * k)}\nC:CDS d s C={R(Cds * k)}\nend\n";
    }

    /// <summary>The forward-collapsed core at <paramref name="size"/>.</summary>
    public static string ForwardCore(DeviceSize size)
    {
        double r = Rfwd / DeviceSizes.Ratio(size, Base);
        return $"define dut (g d s)\nR:RG g x R={R(r)}\nR:RD d x R={R(r)}\nR:RS s x R={R(r)}\nend\n";
    }

    /// <summary>S as measured common gate (port 1 the source, port 2 the drain) of <paramref name="core"/> inside the network
    /// at <paramref name="size"/>, at every frequency, plus seeded noise.</summary>
    public static Complex[] CommonGateS(DeviceSize size, string core, double noise, SplitMix64 rng,
                                        IReadOnlyDictionary<string, double>? values = null, double[]? freqs = null)
    {
        freqs ??= Freqs;
        string cnl = Network(size, values) + core + "swnet:XN 0 b a gi di si\ndut:XC gi di si\n" +
                     "Port:P1 a 0 Num=1 Z=50 Ohm\nPort:P2 b 0 Num=2 Z=50 Ohm\n";
        var (lib, tb) = new CnlReader().Read(cnl);
        using var nl = new Elaborator(lib).Elaborate(tb);
        var s = SParameterEngine.Run(nl, freqs)["S"];
        var flat = new Complex[freqs.Length * 4];
        for (int k = 0; k < freqs.Length; k++)
            for (int i = 0; i < 2; i++)
                for (int j = 0; j < 2; j++)
                    flat[k * 4 + i * 2 + j] = (Complex)s[k, i, j] + new Complex(noise * rng.NextGaussian(), noise * rng.NextGaussian());
        return flat;
    }

    /// <summary>One size's data: the pinched-off point and the forward point (gate current flowing in, as a converted point's
    /// forward state is found), as measured common gate.</summary>
    public static NormalisedData Data(DeviceSize size, double noise, SplitMix64 rng, double[]? freqs = null,
                                      IReadOnlyDictionary<string, double>? values = null)
    {
        freqs ??= Freqs;
        double k = DeviceSizes.Ratio(size, Base);
        var pinch = CommonGateS(size, PinchCore(size), noise, rng, values, freqs);
        var forward = CommonGateS(size, ForwardCore(size), noise, rng, values, freqs);
        return new NormalisedData
        {
            Points = [new BiasPoint("pinch", -4, 0, -1e-9 * k, 0), new BiasPoint("forward", 0.8, 0, 5e-5 * k, 0)],
            Ports = 2, FrequenciesHz = freqs, S = [.. pinch, .. forward], Z0 = 50,
        };
    }

    public static string SetName(DeviceSize size) => $"sw{size.Fingers}x{(size.UnitWidth * 1e6).ToString("G6", CultureInfo.InvariantCulture)}";

    /// <summary>
    /// A <c>.cmc</c> over <paramref name="sizes"/> (base 4 × 50 µm), one common-gate set per size, the switch stock network with
    /// the gate locked at the truth, Ld and Rd tied to Ls and Rs under the truth's rules, and every free element starting
    /// <paramref name="startFactor"/> off its truth, under the rule <c>fixed</c>. Returns the document and its data.
    /// </summary>
    public static (string Cmc, CmcDocument Doc, Dictionary<string, NormalisedData> Data) Document(
        IReadOnlyList<DeviceSize> sizes, NetworkFitSettings fit, double noise = 1e-4, double startFactor = 1.3, string? heldOut = null,
        double[]? freqs = null, Func<DeviceSize, IReadOnlyDictionary<string, double>>? values = null)
    {
        string dir = Directory.CreateTempSubdirectory("crf-mcfam-").FullName;
        string cmc = Path.Combine(dir, "sw.cmc");
        var sets = sizes.Select(z => new CmcDataSet
        {
            Name = SetName(z), Kind = DataSetKind.SParams, Sources = [SetName(z) + ".s2p"],
            Conditions = new DataConditions
            {
                ReferencePlane = ReferencePlane.Device, Configuration = MeasuredConfiguration.CommonGate,
                Fingers = z.Same(Base) ? null : z.Fingers, UnitWidth = z.Same(Base) ? null : z.UnitWidth,
            },
            Import = new ImportSettings { Format = ImportSettings.Touchstone, Pattern = "{vgs}_{vds}", PatternSource = "name" },
        }).ToList();
        var doc = StockNetworks.Choose(new CmcDocument
        {
            Kind = CmcKind.Active, BasePeriphery = new BasePeriphery(Base.Fingers, "50 um"), DataSets = sets,
            Family = new CmcFamily { HeldOut = heldOut },
        }, cmc, "switch-gate-bias");
        var n = CmcExtrinsic.Network(doc);
        var vars = n.Variables.ToDictionary(kv => kv.Key, kv => kv.Key switch
        {
            "Ld" => kv.Value with { Tie = new VariableTie("Ls"), Scaling = Truth["Ls"].Rule },
            "Rd" => kv.Value with { Tie = new VariableTie("Rs"), Scaling = Truth["Rs"].Rule },
            _ when Locked.TryGetValue(kv.Key, out double l) => kv.Value with { Lock = true, Value = l, Scaling = PeripheryScaling.Fixed },
            _ => kv.Value with { Value = Truth[kv.Key].Value * startFactor, Scaling = PeripheryScaling.Fixed, Min = Truth[kv.Key].Value / 20, Max = Truth[kv.Key].Value * 20 },
        }, StringComparer.Ordinal);
        doc = CmcExtrinsic.With(doc, n with { Variables = vars, Fit = fit });
        var rng = new SplitMix64(20261205);
        var data = sizes.ToDictionary(SetName, z => Data(z, noise, rng, freqs, values?.Invoke(z)), StringComparer.Ordinal);
        return (cmc, doc, data);
    }
}
