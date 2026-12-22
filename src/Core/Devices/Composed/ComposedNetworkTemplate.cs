using System.Globalization;
using CircuitRF.Diagnostics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Expressions;
using CircuitRF.Core.Netlist;

namespace CircuitRF.Core.Devices.Composed;

/// <summary>
/// A <c>.cmodel</c>'s extrinsic network, read and checked once, ready to be turned into the cell a
/// <c>ComposedFET</c> elaborates as (D3, R-mc1-5) at any finger count.
///
/// <para><b>The values the cell holds are NUMBERS, already scaled.</b> Every variable is resolved
/// once here, multiplied by its rule's factor in <see cref="Synthesize"/>, and every element
/// parameter that evaluates to a real number is written into the synthesised instance as that
/// number — so the netlist, <c>explain</c> and the Data Display show the values simulated, not an
/// expression over variables nobody can see (R-mc1-7).</para>
///
/// <para><b>A value follows the size one of two ways.</b> An ordinary variable is its number times its named rule's factor. A
/// LAW (<see cref="NetworkLaws"/>) is its own expression, evaluated at each placed size over the size parameters and the
/// other variables. The multiplier applies after either.</para>
/// </summary>
public sealed class ComposedNetworkTemplate
{
    /// <summary>What pins 4, 5 and 6 — the intrinsic gate, drain and source — are called inside the
    /// synthesised cell, so <c>V(X1.gi)</c> probes an intrinsic voltage whatever the network named
    /// them.</summary>
    public static readonly IReadOnlyList<string> IntrinsicNets = ["gi", "di", "si"];

    /// <summary>The instance name of the nonlinear core inside the synthesised cell.</summary>
    public const string CoreInstanceName = "core";

    /// <summary>The thermal node of a self-heating model (MC-9): its voltage is the temperature rise ΔT, K. It is the
    /// cell's fourth port when the instance binds a fourth net, so <c>V(X1.t)</c> probes ΔT either way.</summary>
    public const string ThermalNet = "t";

    private readonly Cell _cell;
    private readonly IReadOnlyList<(string Name, double Value, string Rule)> _variables;
    private readonly IReadOnlyDictionary<string, string?> _standInUnits;
    private readonly double _w0;

    /// <summary>The size parameters the network declares, in the order stated; empty for a network sized by rules alone.</summary>
    public IReadOnlyList<string> SizeParameters { get; }

    /// <summary>The network's laws and their coefficients.</summary>
    public NetworkLaws Laws { get; }

    /// <summary>The network's six pins, in order.</summary>
    public IReadOnlyList<string> Pins => _cell.Ports;

    /// <summary>Every network variable that is a number, its value and its rule: neither a size parameter nor a law.</summary>
    public IReadOnlyList<(string Name, double Value, string Rule)> Variables => _variables;

    /// <summary>The unit a value or a law is stated in, a law without one taking its coefficients'; null when there is none, or they differ.</summary>
    public string? UnitOf(string name) =>
        Laws.IsLaw(name) && Laws.Laws.First(l => l.Name == name) is var law
            ? !string.IsNullOrEmpty(law.Unit) ? law.Unit
              : Laws.Coefficients.Where(c => c.Value.Contains(name)).Select(c => UnitOf(c.Key)).Where(u => u is not null).Distinct().ToList() is [var one] ? one : null
            : _standInUnits.GetValueOrDefault(name);

    /// <summary>Whether the network has an element of this name.</summary>
    public bool HasElement(string name) => _cell.Instances.Any(i => i.InstanceName == name);

    /// <summary>Whether a network element is bound to a net of this name.</summary>
    public bool HasNet(string net) => _cell.Instances.Any(i => i.NetBindings.Contains(net));

    /// <summary>The elements the thermal network adds: <c>Rth</c>, <c>Cth</c> for one pole, <c>Rth1</c>, <c>Cth1</c>, … for a
    /// ladder.</summary>
    public static IEnumerable<string> ThermalElementNames(ModelThermal thermal)
    {
        int n = thermal.Poles.Count;
        for (int k = 1; k <= n; k++)
        {
            yield return n == 1 ? "Rth" : $"Rth{k}";
            yield return n == 1 ? "Cth" : $"Cth{k}";
        }
    }

    /// <summary>The nets the thermal network adds: <c>t</c>, and a ladder's inner nodes <c>t_1</c> … <c>t_(n−1)</c>.</summary>
    public static IEnumerable<string> ThermalNetNames(ModelThermal thermal)
    {
        yield return ThermalNet;
        for (int k = 1; k < thermal.Poles.Count; k++) yield return $"{ThermalNet}_{k}";
    }

    private ComposedNetworkTemplate(Cell cell, IReadOnlyList<(string, double, string)> variables,
                                    IReadOnlyDictionary<string, string?> standInUnits,
                                    IReadOnlyList<string> sizeParameters, NetworkLaws laws, double w0)
    {
        SizeParameters = sizeParameters;
        Laws          = laws;
        _w0           = w0;
        _cell         = cell;
        _variables    = variables;
        _standInUnits = standInUnits;
    }

    /// <summary>A model's network, read and checked, sized from the model's own base periphery.</summary>
    public static ComposedNetworkTemplate Build(ComposedModel model) =>
        Build(model.Network, CmodelFile.UnitWidthMetres(model.BasePeriphery.UnitWidth));

    /// <summary>Reads and checks a network, refusing with a <see cref="CmodelFormatException"/> that
    /// names the field. <paramref name="w0"/> is the base unit width, metres, which a network whose laws read the width
    /// needs; without it the network's own <c>W0</c>, else its <c>W</c>, stands.</summary>
    public static ComposedNetworkTemplate Build(ExtrinsicNetwork network, double? w0 = null)
    {
        const string field = "Network.Netlist";

        Library   lib;
        TestBench tb;
        try { (lib, tb) = new CnlReader().Read(network.Netlist, "network"); }
        catch (Exception ex) { throw new CmodelFormatException(field, $"the netlist does not read: {ex.Message}"); }

        if (tb.ReadWarnings.Count > 0)
            throw new CmodelFormatException(field, tb.ReadWarnings[0]);
        if (lib.Cells.Count != 1)
            throw new CmodelFormatException(field,
                $"it holds {lib.Cells.Count} define blocks; an extrinsic network is exactly one.");
        if (tb.Instances.Count > 0)
            throw new CmodelFormatException(field,
                $"'{tb.Instances[0].InstanceName}' is outside the define block.");

        var cell = lib.Cells[0];
        if (cell.Ports.Count != 6)
            throw new CmodelFormatException(field,
                $"the network has {cell.Ports.Count} pins; an extrinsic network has exactly six — " +
                "extrinsic gate, drain and source, then intrinsic gate, drain and source.");
        if (cell.Ports.Distinct(StringComparer.Ordinal).Count() != 6)
            throw new CmodelFormatException(field, "two of its six pins have the same name.");
        if (cell.Ports.Contains("0"))
            throw new CmodelFormatException(field, "a pin is named 0, which is ground.");

        // The names the synthesised cell gives pins 4-6, and the core's own instance name, must not
        // already mean something else inside the network.
        var nets = cell.Instances.SelectMany(i => i.NetBindings).ToHashSet(StringComparer.Ordinal);
        for (int k = 0; k < 6; k++)
        {
            string pin = cell.Ports[k];
            if (k < 3 && IntrinsicNets.Contains(pin))
                throw new CmodelFormatException(field,
                    $"extrinsic pin {k + 1} is named '{pin}', which names an intrinsic net.");
        }
        foreach (string reserved in IntrinsicNets)
            if (nets.Contains(reserved) && !cell.Ports.Skip(3).Contains(reserved))
                throw new CmodelFormatException(field,
                    $"an internal net is named '{reserved}', which names an intrinsic pin.");
        if (cell.Instances.Any(i => i.InstanceName == CoreInstanceName))
            throw new CmodelFormatException(field,
                $"an element is named '{CoreInstanceName}', which names the nonlinear core.");

        // Variables: globals, then the define block's own parameters and variables.
        var global = new Scope("network");
        foreach (var v in tb.GlobalVariables) global.Bind(v.Name, v.Expression, v.Unit);
        var local = new Scope("network-cell", global);
        foreach (var p in cell.Parameters) local.Bind(p.Name, p.DefaultExpression, p.Unit);
        foreach (var v in cell.Variables)  local.Bind(v.Name, v.Expression, v.Unit);

        var names = tb.GlobalVariables.Select(v => v.Name)
            .Concat(cell.Parameters.Select(p => p.Name))
            .Concat(cell.Variables.Select(v => v.Name))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        const string sizeField = "Network.SizeParameters";
        foreach (string size in network.SizeParameters)
        {
            if (!NetworkSize.IsName(size))
                throw new CmodelFormatException(sizeField, $"'{size}' is not a size parameter; they are {string.Join(", ", NetworkSize.Names)}.");
            if (cell.Parameters.All(p => p.Name != size))
                throw new CmodelFormatException(sizeField, $"the network declares no parameter '{size}'.");
        }
        if (network.SizeParameters.Distinct(StringComparer.Ordinal).Count() != network.SizeParameters.Count)
            throw new CmodelFormatException(sizeField, "a name is listed twice.");
        var laws = NetworkLaws.Of(network.SizeParameters,
            [.. tb.GlobalVariables, .. cell.Parameters.Where(p => !network.SizeParameters.Contains(p.Name)).Select(p => new Variable(p.Name, p.DefaultExpression, p.Unit)),
             .. cell.Variables], cell.Instances);

        var rules = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var r in network.Scaling)
        {
            if (!names.Contains(r.Variable, StringComparer.Ordinal))
                throw new CmodelFormatException($"Network.Scaling.{r.Variable}",
                    $"the network has no variable '{r.Variable}'.");
            if (network.SizeParameters.Contains(r.Variable, StringComparer.Ordinal))
                throw new CmodelFormatException($"Network.Scaling.{r.Variable}", "it is the device's size, which takes no rule.");
            if (laws.IsLaw(r.Variable))
                throw new CmodelFormatException($"Network.Scaling.{r.Variable}", "the network computes it from the size, so it takes no rule.");
            if (r.Rule != PeripheryScaling.Fixed && laws.Coefficients.TryGetValue(r.Variable, out var by))
                throw new CmodelFormatException($"Network.Scaling.{r.Variable}",
                    $"it is a coefficient of {by[0]}, which already scales it with the size; a rule would apply the size twice.");
            rules[r.Variable] = r.Rule;
        }

        var evaluator = new Evaluator();
        var variables = new List<(string, double, string)>(names.Count);
        var standIn = new Dictionary<string, string?>(StringComparer.Ordinal);
        double? ownW0 = null;
        foreach (string name in names)
        {
            Value v;
            try { v = evaluator.Resolve(name, local); }
            catch (Exception ex)
            {
                throw new CmodelFormatException(field, $"variable '{name}' does not resolve: {ex.Message}");
            }
            if (v.Kind != ValueKind.Real || !double.IsFinite(v.AsReal()))
                throw new CmodelFormatException(field, $"variable '{name}' is not a finite real number.");
            standIn[name] = Evaluator.BaseUnitStandIn(name, local);
            if (network.SizeParameters.Contains(name, StringComparer.Ordinal))
            {
                if (name == NetworkSize.W0 || (name == NetworkSize.W && ownW0 is null)) ownW0 = v.AsReal();
                continue;
            }
            if (!laws.IsLaw(name)) variables.Add((name, v.AsReal(), rules.GetValueOrDefault(name, PeripheryScaling.Fixed)));
        }

        return new ComposedNetworkTemplate(cell, variables, standIn, network.SizeParameters, laws, w0 ?? ownW0 ?? double.NaN);
    }

    /// <summary>
    /// Every variable at a size of <paramref name="n"/> fingers of <paramref name="widthRatio"/> × W0: the numbers times their
    /// rules' factors, then the size parameters, then the laws from their expressions, each base SI in its stand-in unit.
    /// A law that is not a finite number there is refused, by name. <paramref name="values"/> takes each law's value.
    /// </summary>
    private Scope ScopeAt(int n, int n0, double widthRatio, double offsetRatio, Dictionary<string, double>? values = null)
    {
        // Each scaled value is base SI, stated in its stand-in unit so a unit-bearing variable stays one: an element field
        // typed in pF that names it is not scaled by its site unit a second time (var-unit-wins), as it was not when the
        // network was read.
        var scaled = new Scope("network-scaled");
        foreach (var (name, value, rule) in _variables)
            scaled.Bind(name, Literal(value * PeripheryScaling.Factor(rule, n, n0, widthRatio, offsetRatio)), _standInUnits[name]);
        if (SizeParameters.Count == 0) return scaled;

        double w = widthRatio * _w0;
        foreach (var (name, value) in NetworkSize.Values(SizeParameters, n, w, n0, _w0))
            scaled.Bind(name, Literal(value), _standInUnits[name]);
        var evaluator = new Evaluator();
        // Evaluated as written first, every one of them, so that a law over a law reads the expression and not a rounding of it.
        foreach (var law in Laws.Laws) scaled.Bind(law.Name, law.Expression, law.Unit);
        var found = new List<(string Name, double Value)>();
        foreach (var law in Laws.Laws)
        {
            double x;
            string? why = null;
            try { x = evaluator.Resolve(law.Name, scaled) is { Kind: ValueKind.Real } v ? v.AsReal() : double.NaN; }
            catch (ExpressionException ex) { (x, why) = (double.NaN, ex.Message); }
            if (!double.IsFinite(x))
                throw new ParameterRefusalException(Diagnostic.Create("composed.network.law", DiagnosticSeverity.Error,
                    "the network's {law} = {expression} is {what} at {size}{why}.", ("law", law.Name), ("expression", law.Expression),
                    ("what", double.IsNaN(x) ? "not a number" : x > 0 ? "infinite" : "minus infinity"), ("size", SizeText(n, w)),
                    ("why", why is null ? "" : $" ({why.TrimEnd('.')})")));
            found.Add((law.Name, x));
            if (values is not null) values[law.Name] = x;
        }
        foreach (var (name, x) in found) scaled.Bind(name, Literal(x), _standInUnits[name]);
        return scaled;
    }

    /// <summary>The laws' values at a size, base SI.</summary>
    public IReadOnlyDictionary<string, double> LawValues(int n, int n0, double widthRatio = 1.0)
    {
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        if (Laws.Laws.Count > 0) ScopeAt(n, n0, widthRatio, 0.0, values);
        return values;
    }

    /// <summary>The laws whose value changes sign between the base size and this one, one sentence each: a law drawn for the
    /// sizes measured, read far outside them.</summary>
    public IReadOnlyList<string> SignChanges(int n, int n0, double widthRatio = 1.0)
    {
        if (Laws.Laws.Count == 0 || (n == n0 && widthRatio == 1.0)) return [];
        var there = LawValues(n, n0, widthRatio);
        return [.. LawValues(n0, n0).Where(b => b.Value * there[b.Key] < 0).Select(b =>
            $"the network's {b.Key} = {Laws.Laws.First(l => l.Name == b.Key).Expression} changes sign, from " +
            $"{b.Value.ToString("G4", CultureInfo.InvariantCulture)} at the model's own size to {there[b.Key].ToString("G4", CultureInfo.InvariantCulture)} at {SizeText(n, widthRatio * _w0)}")];
    }

    private static string SizeText(int n, double w) =>
        double.IsFinite(w) ? $"N = {n}, W = {(w * 1e6).ToString("G6", CultureInfo.InvariantCulture)} um" : $"N = {n}";

    /// <summary>
    /// The cell one (<c>.cmodel</c>, <paramref name="n"/>, <paramref name="multiplicity"/>) elaborates
    /// as: the network's elements with their values scaled to <paramref name="n"/> fingers, pins 4-6
    /// renamed <c>gi</c>/<c>di</c>/<c>si</c>, and <paramref name="core"/> on them. Its three ports are
    /// the network's pins 1-3.
    ///
    /// <para><b>The multiplier.</b> <paramref name="multiplicity"/> identical devices in parallel is
    /// every admittance times it. An inductor and a mutual are branch elements, which the device
    /// multiplier refuses (two inductors in parallel cannot be stamped as one branch twice), so their
    /// values are divided instead; every other element carries it as its <c>m</c>, where the engine's
    /// own multiplier applies it — and refuses it, by name, on any other branch element.</para>
    ///
    /// <para><b>The thermal network</b> (MC-9 R-mc9-2), when <paramref name="thermal"/> is given: ordinary R and C from
    /// the thermal node <see cref="ThermalNet"/> to ground — one pole <c>Rth ∥ Cth</c> ([P1] Fig. 6.32), or a Foster
    /// ladder of parallel RC sections in series — so <c>Rth</c> takes <c>N0·W0/(N·W)</c>, <c>Cth</c> <c>N·W/(N0·W0)</c>, and
    /// both the multiplier. A resistance varying with the ambient is taken at <paramref name="ambientC"/>. With
    /// <paramref name="thermalPin"/> the thermal node is the cell's fourth port: whatever the instance attaches there sits
    /// in parallel with the model's own network, as on a compact model's exposed thermal node.</para>
    ///
    /// <para><paramref name="widthRatio"/> is the instance's unit width over the model's, <c>W/W0</c> (PK-6 R-pk6-1), and
    /// <paramref name="offsetRatio"/> the model's width offset over its unit width, <c>ΔW/W0</c>, which the effective-periphery
    /// rules read.</para>
    ///
    /// <para><paramref name="rth"/> and <paramref name="cth"/>, when finite, are the placed device's own DC thermal
    /// resistance and total thermal capacitance at <paramref name="n"/> fingers — an instance's <c>Rth</c> and
    /// <c>Cth</c>. Every section of a ladder scales by the one factor that makes its sum that value, so the ladder keeps
    /// its shape; the multiplier still applies on top, as it does to the model's own values.</para>
    /// </summary>
    public Cell Synthesize(string cellName, int n, int n0, double multiplicity, Instance core,
                           ModelThermal? thermal = null, double ambientC = 25, bool thermalPin = false,
                           double rth = double.NaN, double cth = double.NaN, double widthRatio = 1.0, double offsetRatio = 0.0)
    {
        var scaled = ScopeAt(n, n0, widthRatio, offsetRatio);

        var evaluator = new Evaluator();
        var cell = new Cell(cellName);
        cell.Ports.AddRange(_cell.Ports.Take(3));

        foreach (var inst in _cell.Instances)
        {
            var nets = inst.NetBindings.Select(MapNet).ToArray();
            var overrides = new List<ParameterAssignment>(inst.Overrides.Count + 1);
            bool sawM = false;
            foreach (var ov in inst.Overrides)
            {
                Value? v = null;
                try { v = evaluator.Eval(ov.Expression, scaled, ov.Unit); }
                catch (Exception) { /* not a value this cell can fold — kept as written */ }

                if (v is { Kind: ValueKind.Real } real)
                {
                    double x = real.AsReal();
                    if (multiplicity != 1.0)
                    {
                        if (IsBranchValue(inst.Reference, ov.Name)) x /= multiplicity;
                        else if (ov.Name == Elaboration.Elaborator.MultiplierParamName) { x *= multiplicity; sawM = true; }
                    }
                    overrides.Add(new ParameterAssignment(ov.Name, Literal(x)));
                }
                else
                    overrides.Add(ov);
            }
            if (multiplicity != 1.0 && !sawM && !IsBranchElement(inst.Reference))
                overrides.Add(new ParameterAssignment(Elaboration.Elaborator.MultiplierParamName, Literal(multiplicity)));

            cell.Instances.Add(new Instance(inst.InstanceName, inst.Reference, nets, overrides)
                               { RefNetBinding = inst.RefNetBinding is { } r ? MapNet(r) : null });
        }

        if (thermal is not null)
        {
            if (thermalPin) cell.Ports.Add(ThermalNet);
            double rFactor = thermal.RthAt(ambientC) / thermal.Rth * PeripheryScaling.Factor(PeripheryScaling.PerPeripheryInverse, n, n0, widthRatio);
            double cFactor = PeripheryScaling.Factor(PeripheryScaling.PerPeriphery, n, n0, widthRatio);
            if (double.IsFinite(rth)) rFactor = rth / thermal.Rth;
            double cTotal = thermal.Poles.Sum(p => p.Cth);
            if (double.IsFinite(cth)) cFactor = cTotal > 0 ? cth / cTotal : 0;
            var names = ThermalElementNames(thermal).ToList();
            int poles = thermal.Poles.Count;
            for (int k = 0; k < poles; k++)
            {
                string a = k == 0 ? ThermalNet : $"{ThermalNet}_{k}";
                string b = k == poles - 1 ? "0" : $"{ThermalNet}_{k + 1}";
                cell.Instances.Add(Element(names[2 * k], "R", a, b, "R", thermal.Poles[k].Rth * rFactor));
                // A model with no thermal capacitance at all takes a typed Cth in proportion to each section's resistance.
                double c = double.IsFinite(cth) && cTotal <= 0 ? cth * thermal.Poles[k].Rth / thermal.Rth : thermal.Poles[k].Cth * cFactor;
                cell.Instances.Add(Element(names[2 * k + 1], "C", a, b, "C", c));
            }

            Instance Element(string name, string type, string a, string b, string parameter, double value)
            {
                var overrides = new List<ParameterAssignment> { new(parameter, Literal(value)) };
                if (multiplicity != 1.0) overrides.Add(new(Elaboration.Elaborator.MultiplierParamName, Literal(multiplicity)));
                return new Instance(name, type, [a, b], overrides);
            }
        }

        cell.Instances.Add(core);
        return cell;
    }

    private string MapNet(string net)
    {
        for (int k = 3; k < 6; k++)
            if (string.Equals(net, _cell.Ports[k], StringComparison.Ordinal))
                return IntrinsicNets[k - 3];
        return net;
    }

    private static bool IsBranchElement(string reference)
        => reference.Equals("L", StringComparison.OrdinalIgnoreCase)
        || reference.Equals("Mutual", StringComparison.OrdinalIgnoreCase);

    private static bool IsBranchValue(string reference, string parameter)
        => (reference.Equals("L", StringComparison.OrdinalIgnoreCase) && parameter == "L")
        || (reference.Equals("Mutual", StringComparison.OrdinalIgnoreCase) && parameter == "M");

    /// <summary>A double as expression text that reads back as the same double.</summary>
    public static string Literal(double x) => x.ToString("R", CultureInfo.InvariantCulture);
}
