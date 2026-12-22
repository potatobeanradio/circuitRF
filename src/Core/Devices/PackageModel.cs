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
/// ground. Neighbouring leads couple through a mutual inductance between their L and a capacitance between them, half at each
/// end (DOH-8). No bond wire: those are the designer's, drawn inside.</para>
///
/// <para>The small R is what keeps a lead and a pad that are tied together at both ends, every ground lead there is, a
/// solvable loop at DC rather than two ideal shorts in parallel.</para>
/// </summary>
public sealed class PackageModel : ComponentModel, ILumpedNetwork, IReportsWarnings
{
    public const string TypeName = "Package";

    /// <summary>The parameter naming the package type, and the density its land pattern is drawn at (artwork only).</summary>
    public const string PackageParameter = "Package", DensityParameter = "Density";

    /// <summary>The parameter naming a DFN's or QFN's frame thickness (<see cref="PackageFlange"/>); any other package ignores it.</summary>
    public const string FlangeParameter = "Flange";

    /// <summary>The parameter saying whether the bias leads are bent or straight (<see cref="PackageBiasLeads"/>): artwork only.</summary>
    public const string BiasLeadsParameter = "BiasLeads";

    public const double LeadOhms = 1e-3, PadOhms = 1e-4;

    private readonly double[] _l, _c;
    private readonly PackageCoupling[] _coupling;

    public PackageType Package { get; }

    /// <summary>How a warning names this part.</summary>
    public string InstanceName { get; init; } = TypeName;

    private readonly List<(string Key, string Message)> _warnings = [];
    private bool _warnedAbove;

    /// <summary>The coupled pairs this part stamps, with their values after any override.</summary>
    public IReadOnlyList<PackageCoupling> Couplings => _coupling;

    /// <param name="package">Its type.</param>
    /// <param name="inductance">One per outside pin, the pad's last.</param>
    /// <param name="capacitance">One per lead.</param>
    /// <param name="coupling">Pairs of leads and their mutual inductance and capacitance; none when null.</param>
    public PackageModel(PackageType package, IReadOnlyList<double> inductance, IReadOnlyList<double> capacitance,
                        IReadOnlyList<PackageCoupling>? coupling = null)
    {
        Package = package;
        _l = [.. inductance];
        _c = [.. capacitance];
        _coupling = [.. (coupling ?? []).Where(p => p.Mutual != 0 || p.Capacitance != 0)];
    }

    /// <summary>The model a part's parameters state: <c>L</c> and <c>C</c> for every lead that does not state its own
    /// <c>L[k]</c> or <c>C[k]</c>, and the package's estimate where neither is given. <c>L[k]</c> of the pad's number is the
    /// pad's own inductance, 0 unless stated. <c>M[j,k]</c> and <c>Cm[j,k]</c> set the coupling of leads j and k (any two,
    /// neighbours or not; 0 removes it); the estimate is used where they are not given. There is no blanket <c>M</c>: on an
    /// instance line that name is a multiplier.</summary>
    public static PackageModel Create(string? packageName, Func<string, double?> real, string? flange = null, string? instanceName = null)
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

        double? Pair(string name, int j, int k) => real($"{name}[{j},{k}]") ?? real($"{name}[{k},{j}]");
        var coupling = new List<PackageCoupling>();
        for (int j = 0; j < n; j++)
            for (int k = j + 1; k < n; k++)
            {
                var est = package.Couplings.FirstOrDefault(p => p.A == j && p.B == k);
                double? m = Pair("M", j + 1, k + 1), cm = Pair("Cm", j + 1, k + 1);
                if (est is null && m is null && cm is null) continue;
                if (m < 0 || cm < 0)
                    throw new ParameterRefusalException(Diagnostic.Create("package.value.negative", DiagnosticSeverity.Error,
                        "Package: {name} must not be negative.", ("name", $"{(m < 0 ? "M" : "Cm")}[{j + 1},{k + 1}]")));
                double mv = m ?? est?.Mutual ?? 0.0, cv = cm ?? est?.Capacitance ?? 0.0;
                if (mv > 0 && mv * mv >= l[j] * l[k])
                    throw new ParameterRefusalException(Diagnostic.Create("package.coupling.k", DiagnosticSeverity.Error,
                        "Package: M[{j},{k}] must be less than the square root of the two leads' L.",
                        ("j", (j + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                        ("k", (k + 1).ToString(System.Globalization.CultureInfo.InvariantCulture))));
                coupling.Add(new PackageCoupling(j, k, mv, cv));
            }
        return new PackageModel(package, l, c, coupling) { InstanceName = instanceName ?? TypeName };
    }

    public override int PortCount => Package.PinCount;
    public override ModelKind Kind => ModelKind.Linear;
    public override string[] TerminalNames => [.. Package.PinNames];

    private double OhmsOf(int pin) => Package.PadName is not null && pin == Package.Leads.Count ? PadOhms : LeadOhms;

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        // The 3D correction was found to its MaxGHz: above it the lumped leads are past what was checked (DOH-8 R-doh8-2).
        if (!_warnedAbove && PackageCorrections.Find(Package.Name) is { } fix && omega > 2 * Math.PI * fix.MaxGHz * 1e9 * 1.0001)
        {
            _warnedAbove = true;
            _warnings.Add(($"package.correction.range|{InstanceName}", string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{InstanceName}: {Package.Name}'s leads are checked against 3D EM to {fix.MaxGHz:0.#} GHz; above it they are an estimate.")));
        }
        int outer = Package.OuterPinCount, pad = Package.PadName is null ? -1 : Package.Leads.Count;
        var branch = new int[outer];
        for (int k = 0; k < outer; k++)
        {
            int a = c.Nodes[k], b = c.Nodes[outer + k];
            int br = branch[k] = mna.AddBranch();
            mna.AddBranchCurrent(br, a, b);
            mna.AddConstraint(br, a, Complex.One);
            mna.AddConstraint(br, b, -Complex.One);
            mna.AddBranchConstraint(br, br, new Complex(-OhmsOf(k), -omega * _l[k]));
            if (k >= _c.Length || _c[k] == 0.0) continue;
            var half = new Complex(0.0, omega * _c[k] / 2);
            mna.AddAdmittance(a, pad < 0 ? 0 : c.Nodes[pad], half);
            mna.AddAdmittance(b, pad < 0 ? 0 : c.Nodes[outer + pad], half);
        }
        foreach (var p in _coupling)
        {
            if (p.Mutual != 0)
            {
                var z = new Complex(0.0, -omega * p.Mutual);
                mna.AddBranchConstraint(branch[p.A], branch[p.B], z);
                mna.AddBranchConstraint(branch[p.B], branch[p.A], z);
            }
            if (p.Capacitance == 0) continue;
            var half = new Complex(0.0, omega * p.Capacitance / 2);
            mna.AddAdmittance(c.Nodes[p.A], c.Nodes[p.B], half);
            mna.AddAdmittance(c.Nodes[outer + p.A], c.Nodes[outer + p.B], half);
        }
    }

    public LumpedNetwork Lumped
    {
        get
        {
            int outer = Package.OuterPinCount, pad = Package.PadName is null ? -1 : Package.Leads.Count, inside = 0;
            var elements = new List<LumpedElement>();
            var inductor = new int[outer];
            for (int k = 0; k < outer; k++)
            {
                inductor[k] = -1;
                if (_l[k] > 0)
                {
                    int mid = PortCount + inside++;
                    elements.Add(new('R', k, mid, OhmsOf(k)));
                    inductor[k] = elements.Count;
                    elements.Add(new('L', mid, outer + k, _l[k]));
                }
                else elements.Add(new('R', k, outer + k, OhmsOf(k)));
                if (k >= _c.Length || _c[k] == 0.0) continue;
                elements.Add(new('C', k, pad < 0 ? LumpedNetwork.Ground : pad, _c[k] / 2));
                elements.Add(new('C', outer + k, pad < 0 ? LumpedNetwork.Ground : outer + pad, _c[k] / 2));
            }
            foreach (var p in _coupling)
            {
                if (p.Mutual != 0 && inductor[p.A] >= 0 && inductor[p.B] >= 0)
                    elements.Add(new('K', inductor[p.A], inductor[p.B], p.Mutual / Math.Sqrt(_l[p.A] * _l[p.B])));
                if (p.Capacitance == 0) continue;
                elements.Add(new('C', p.A, p.B, p.Capacitance / 2));
                elements.Add(new('C', outer + p.A, outer + p.B, p.Capacitance / 2));
            }
            return new LumpedNetwork(PortCount, inside, elements);
        }
    }

    LumpedNetwork? ILumpedNetwork.Lumped => Lumped;

    public IReadOnlyList<(string Key, string Message)> DrainWarnings()
    {
        var taken = _warnings.ToArray();
        _warnings.Clear();
        return taken;
    }
}
