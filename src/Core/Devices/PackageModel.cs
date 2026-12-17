using System.Numerics;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Packages;
using CircuitRF.Diagnostics;

namespace CircuitRF.Core.Devices;

/// <summary>
/// Package — a device package's leads, from the board to where the bond wires land (docs/design/package-library.md). Two nets
/// per pin: the outside ones first, in the package's pin order, then the inside ones in the same order.
///
/// <para>Each lead is a series R and L from its outside net to its inside net, with its C to the exposed pad or flange, half at
/// each end. The pad itself is a short (its own R, and an L only when one is stated). A package with no pad has its C to
/// ground. No coupling between leads, and no bond wire: those are the designer's, drawn inside.</para>
///
/// <para>The small R is what keeps a lead and a pad that are tied together at both ends, every ground lead there is, a
/// solvable loop at DC rather than two ideal shorts in parallel.</para>
/// </summary>
public sealed class PackageModel : ComponentModel, ILumpedNetwork
{
    public const string TypeName = "Package";

    /// <summary>The parameter naming the package type, and the density its land pattern is drawn at (artwork only).</summary>
    public const string PackageParameter = "Package", DensityParameter = "Density";

    /// <summary>The parameter naming a DFN's or QFN's frame thickness (<see cref="PackageFlange"/>); any other package ignores it.</summary>
    public const string FlangeParameter = "Flange";

    public const double LeadOhms = 1e-3, PadOhms = 1e-4;

    private readonly double[] _l, _c;

    public PackageType Package { get; }

    /// <param name="package">Its type.</param>
    /// <param name="inductance">One per outside pin, the pad's last.</param>
    /// <param name="capacitance">One per lead.</param>
    public PackageModel(PackageType package, IReadOnlyList<double> inductance, IReadOnlyList<double> capacitance)
    {
        Package = package;
        _l = [.. inductance];
        _c = [.. capacitance];
    }

    /// <summary>The model a part's parameters state: <c>L</c> and <c>C</c> for every lead that does not state its own
    /// <c>L[k]</c> or <c>C[k]</c>, and the package's estimate where neither is given. <c>L[k]</c> of the pad's number is the
    /// pad's own inductance, 0 unless stated.</summary>
    public static PackageModel Create(string? packageName, Func<string, double?> real, string? flange = null)
    {
        var package = PackageTypes.Find(string.IsNullOrWhiteSpace(packageName) ? PackageTypes.DefaultName : packageName)
            ?? throw new ParameterRefusalException(Diagnostic.Create("package.type.unknown", DiagnosticSeverity.Error,
                "Package: there is no package type '{type}'. The types are {types}.",
                ("type", packageName ?? ""), ("types", string.Join(", ", PackageTypes.Names))));

        if (!PackageFlange.TryParse(flange, out int? mil))
            throw new ParameterRefusalException(Diagnostic.Create("package.flange.unknown", DiagnosticSeverity.Error,
                "Package: there is no flange thickness '{flange}'. The choices are {choices}.",
                ("flange", flange!), ("choices", string.Join(", ", PackageFlange.Names))));
        package = PackageTypes.WithFlange(package, mil);

        double Value(string name, int k, double estimate)
        {
            string own = $"{name}[{k}]";
            double v = real(own) ?? real(name) ?? estimate;
            return v >= 0 ? v : throw new ParameterRefusalException(Diagnostic.Create("package.value.negative",
                DiagnosticSeverity.Error, "Package: {name} must not be negative.", ("name", real(own) is null ? name : own)));
        }

        int n = package.Leads.Count;
        var l = new List<double>(package.OuterPinCount);
        var c = new List<double>(n);
        for (int k = 0; k < n; k++)
        {
            l.Add(Value("L", k + 1, package.Leads[k].Inductance));
            c.Add(Value("C", k + 1, package.Leads[k].Capacitance));
        }
        if (package.PadName is not null)
            l.Add(real($"L[{n + 1}]") is { } pad ? Value("L", n + 1, pad) : 0.0);
        return new PackageModel(package, l, c);
    }

    public override int PortCount => Package.PinCount;
    public override ModelKind Kind => ModelKind.Linear;
    public override string[] TerminalNames => [.. Package.PinNames];

    private double OhmsOf(int pin) => Package.PadName is not null && pin == Package.Leads.Count ? PadOhms : LeadOhms;

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        int outer = Package.OuterPinCount, pad = Package.PadName is null ? -1 : Package.Leads.Count;
        for (int k = 0; k < outer; k++)
        {
            int a = c.Nodes[k], b = c.Nodes[outer + k];
            int br = mna.AddBranch();
            mna.AddBranchCurrent(br, a, b);
            mna.AddConstraint(br, a, Complex.One);
            mna.AddConstraint(br, b, -Complex.One);
            mna.AddBranchConstraint(br, br, new Complex(-OhmsOf(k), -omega * _l[k]));
            if (k >= _c.Length || _c[k] == 0.0) continue;
            var half = new Complex(0.0, omega * _c[k] / 2);
            mna.AddAdmittance(a, pad < 0 ? 0 : c.Nodes[pad], half);
            mna.AddAdmittance(b, pad < 0 ? 0 : c.Nodes[outer + pad], half);
        }
    }

    public LumpedNetwork Lumped
    {
        get
        {
            int outer = Package.OuterPinCount, pad = Package.PadName is null ? -1 : Package.Leads.Count, inside = 0;
            var elements = new List<LumpedElement>();
            for (int k = 0; k < outer; k++)
            {
                if (_l[k] > 0)
                {
                    int mid = PortCount + inside++;
                    elements.Add(new('R', k, mid, OhmsOf(k)));
                    elements.Add(new('L', mid, outer + k, _l[k]));
                }
                else elements.Add(new('R', k, outer + k, OhmsOf(k)));
                if (k >= _c.Length || _c[k] == 0.0) continue;
                elements.Add(new('C', k, pad < 0 ? LumpedNetwork.Ground : pad, _c[k] / 2));
                elements.Add(new('C', outer + k, pad < 0 ? LumpedNetwork.Ground : outer + pad, _c[k] / 2));
            }
            return new LumpedNetwork(PortCount, inside, elements);
        }
    }

    LumpedNetwork? ILumpedNetwork.Lumped => Lumped;
}
