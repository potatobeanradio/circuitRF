// A pin-numbered .csch solved by the linear engine (brief-modelcomposer-4 R-mc4-1, R-mc4-2, R-mc4-3, R-mc4-4).
//
// Two users: the six-pin extrinsic network of overview D5 (pins 1-3 extrinsic G/D/S, 4-6 intrinsic G/D/S), and a
// pad network (pins 1 probe side, 2 device side, its return the schematic's ground). Both are read the way the
// application reads any schematic — SchematicCircuit's extraction and .cnl round trip — and solved by the engine
// as it is: SParameterEngine for the multiport admittance, LinearDcEngine for the DC operating point. Nothing here
// stamps a matrix.
//
// THE SOURCE PIN IS GROUND. Data is measured common-source, so pin 3 of a six-pin network becomes node 0 of every
// bench built here, exactly as it is node 0 of the measurement and of a simulation that generated the data. The
// intrinsic ports (4-6 and 5-6) are ordinary engine ports with a floating reference.

using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Expressions;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Schematic;
using CircuitRF.Engine;
using CircuitRF.Engine.Modeling;
using NumFlat;
using RfCore;

namespace CircuitRF.Design.Modeling;

/// <summary>A de-embedding input the composer refuses, naming its source and why.</summary>
public sealed class ModelingException(string source, string sentence) : Exception($"{source}: {sentence}")
{
    public string Input { get; } = source;
}

/// <summary>Which element kind a network variable is the value of — what its default bounds follow (R-mc4-2).</summary>
public enum NetworkElementKind { Other, Resistance, Inductance, Capacitance, Mutual }

/// <summary>One variable of a network's VAR block: its expression as written, and its value in base SI.</summary>
public sealed record NetworkVariable(string Name, string Expression, string? Unit, double Value, NetworkElementKind Kind);

/// <summary>A variable the network computes from the device's size (<see cref="NetworkLaws"/>): as drawn, its value at the base
/// size in base SI, and the coefficients it names.</summary>
public sealed record NetworkLaw(string Name, string Expression, string? Unit, double Value, NetworkElementKind Kind,
                                IReadOnlyList<string> Coefficients)
{
    /// <summary><c>Lfix + Lf*N0/N</c>, with its unit when it states one.</summary>
    public string Text => string.IsNullOrEmpty(Unit) ? Expression : $"{Expression} {Unit}";
}

/// <summary>One mutual of a network: its two inductors' value expressions and its own, each with its site unit.</summary>
public sealed record NetworkMutual(string Inductor1, string Inductor2, string M, string? Unit1, string? Unit2, string? MUnit);

/// <summary>A schematic whose pins are numbered 1…N, solved by the linear engine.</summary>
public abstract class PinNetwork
{
    /// <summary>What reading a network produced: the netlist text a run consumes, and what it says about itself.</summary>
    protected sealed record Loaded(string Path, string Cnl, string? ReferenceBase, IReadOnlyList<string> PinNets,
                                   IReadOnlyList<NetworkVariable> Variables, IReadOnlyList<NetworkMutual> Mutuals,
                                   IReadOnlyDictionary<string, string?> StandInUnits)
    {
        public DeviceSize? Base { get; init; }
        public IReadOnlyList<string> SizeParameters { get; init; } = [];
        public NetworkLaws Sizing { get; init; } = NetworkLaws.None;
        public IReadOnlyList<NetworkLaw> Laws { get; init; } = [];
        public IReadOnlyDictionary<string, double> CellDefaults { get; init; } = new Dictionary<string, double>();
        public IReadOnlyDictionary<string, double> SizeBase { get; init; } = new Dictionary<string, double>();
    }

    private readonly IReadOnlyDictionary<string, double> _sizeBase;
    private readonly string _cnl;
    private readonly string? _referenceBase;
    private readonly IReadOnlyDictionary<string, string?> _standInUnits;

    protected PinNetwork(Loaded l)
    {
        SchematicPath = l.Path;
        _cnl = l.Cnl;
        _referenceBase = l.ReferenceBase;
        PinNets = l.PinNets;
        Variables = l.Variables;
        Mutuals = l.Mutuals;
        _standInUnits = l.StandInUnits;
        Base = l.Base;
        SizeParameters = l.SizeParameters;
        Sizing = l.Sizing;
        Laws = l.Laws;
        CellDefaults = l.CellDefaults;
        _sizeBase = l.SizeBase;
    }

    /// <summary>The base size the network was read at, or null when its document states none (the cell's defaults then
    /// stand).</summary>
    public DeviceSize? Base { get; }

    /// <summary>The size parameters the network's cell declares; empty for a network sized by rules alone.</summary>
    public IReadOnlyList<string> SizeParameters { get; }

    /// <summary>The variables computed from the size, each after those it names. None of them is in <see cref="Variables"/>.</summary>
    public IReadOnlyList<NetworkLaw> Laws { get; }

    /// <summary>Which variables are laws and which their coefficients.</summary>
    public NetworkLaws Sizing { get; }

    /// <summary>What the cell itself gives each size parameter, base SI.</summary>
    public IReadOnlyDictionary<string, double> CellDefaults { get; }

    public string SchematicPath { get; }

    /// <summary>The net each pin is on, pin 1 first.</summary>
    public IReadOnlyList<string> PinNets { get; }

    /// <summary>The VAR block, in the order written: every value that is a number. Neither a size parameter nor a law is one.</summary>
    public IReadOnlyList<NetworkVariable> Variables { get; }

    /// <summary>Each mutual: its two inductors' value expressions and its own (for the coupling constraint).</summary>
    public IReadOnlyList<NetworkMutual> Mutuals { get; }

    /// <summary>
    /// The unit a base-SI number standing in for variable <paramref name="name"/> states (<see
    /// cref="Evaluator.BaseUnitStandIn"/>): the scale-1 base of the variable's own unit, so it stays unit-bearing and an
    /// element field that names it is not scaled by its site unit a second time; null for a unit-less variable.
    /// </summary>
    public string? StandInUnit(string name) => _standInUnits.GetValueOrDefault(name);

    /// <summary>
    /// Reads <paramref name="cschPath"/> and checks it has exactly <paramref name="pins"/> pins numbered 1…N, each
    /// once — or, with <paramref name="pins"/> 0, as many as it has, numbered 1…N. A wrong count, or a duplicated or
    /// missing number, is a refusal that lists the pins found.
    /// </summary>
    /// <remarks>With <paramref name="sized"/> the size parameters the network's cell declares are read as such, at
    /// <paramref name="baseSize"/>; otherwise every variable is an ordinary one.</remarks>
    protected static Loaded Read(string cschPath, int pins, string role, bool sized = false, DeviceSize? baseSize = null)
    {
        string name = Path.GetFileName(cschPath);
        if (!File.Exists(cschPath)) throw new ModelingException(name, "the file does not exist.");
        SchematicEditModel model;
        try { model = SchematicPersistence.LoadFromFile(cschPath).model; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { throw new ModelingException(name, $"it is not a readable schematic ({ex.Message})."); }
        var sizes = sized ? NetworkCell.Declared(cschPath).Select(p => p.Name).Except(NetworkCell.Drawn(model)).ToList() : [];
        return Read(cschPath, model, SchematicCircuit.ReferenceBaseOf(cschPath), pins, role, sizes, baseSize);
    }

    /// <summary>
    /// <see cref="Read(string, int, string)"/> for a schematic held as text — an embedded resource, which has no
    /// folder of its own and so no references to resolve. <paramref name="name"/> stands in for its path.
    /// </summary>
    protected static Loaded ReadText(string name, string json, int pins, string role)
    {
        SchematicEditModel model;
        try { model = SchematicPersistence.Deserialize(json).model; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { throw new ModelingException(name, $"it is not a readable schematic ({ex.Message})."); }
        return Read(name, model, null, pins, role, [], null);
    }

    private static Loaded Read(string cschPath, SchematicEditModel model, string? refBase, int pins, string role,
                               IReadOnlyList<string> sizes, DeviceSize? baseSize)
    {
        string name = Path.GetFileName(cschPath);

        var found = new List<string>();
        var nums = new List<int>();
        foreach (var c in model.Components)
        {
            if (c.Symbol != SymbolKind.Pin) continue;
            string text = c.Parameters.FirstOrDefault(p => p.Name == "Num")?.Expression?.Trim() ?? "";
            found.Add(text.Length == 0 ? "(unnumbered)" : text);
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) nums.Add(n);
        }
        bool any = pins <= 0;
        if (any) pins = found.Count;
        bool exact = pins > 0 && found.Count == pins && nums.Count == pins && nums.Order().SequenceEqual(Enumerable.Range(1, pins));
        if (!exact)
        {
            string list = found.Count == 0 ? "none" : string.Join(", ", found.OrderBy(Key));
            throw new ModelingException(name, any ? $"{role} has its pins numbered 1 to N, each once; found {list}."
                                                  : $"{role} has exactly {pins} pins numbered 1 to {pins}; found {list}.");
        }

        string cell = Path.GetFileNameWithoutExtension(cschPath);
        var extracted = SchematicCircuit.Extract(model, cell);
        string cnl = SchematicCircuit.CnlTextOf(extracted, cell);
        var (lib, tb) = SchematicCircuit.RoundTrip(cnl, cell, refBase);

        // Two pins on one net leave the second pin's name on no element: the extraction names a net once.
        var used = tb.Instances.SelectMany(i => i.NetBindings).ToHashSet(StringComparer.Ordinal);
        for (int k = 0; k < pins; k++)
            if (!used.Contains(extracted.CellPorts[k]))
                throw new ModelingException(name, $"pin {k + 1} shares its net with another pin, or reaches no element; " +
                                                  "join two pins through an element (a Short), never directly.");

        var scope = new Scope("network");
        foreach (var v in tb.GlobalVariables) scope.Bind(v.Name, v.Expression, v.Unit);
        var standIn = tb.GlobalVariables.ToDictionary(v => v.Name, v => Evaluator.BaseUnitStandIn(v.Name, scope), StringComparer.Ordinal);
        if (sizes.Count == 0)
        {
            var (plain, coupled) = Describe(cschPath, lib, tb);
            return new Loaded(cschPath, cnl, refBase, extracted.CellPorts, plain, coupled, standIn) { Base = baseSize };
        }

        // The document's base size in place of the cell's own defaults, so every value read is the base device's.
        var defaults = ResolveGlobals(cschPath, lib, tb).Where(kv => sizes.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        if (sizes.FirstOrDefault(z => !defaults.ContainsKey(z)) is { } bad)
            throw new ModelingException(name, $"its cell's size parameter {bad} is not a real number.");
        var sizeBase = baseSize is { } b
            ? NetworkSize.Values(sizes, b.Fingers, b.UnitWidth, b.Fingers, b.UnitWidth).ToDictionary(x => x.Name, x => x.Value, StringComparer.Ordinal)
            : defaults;
        Override(tb, sizeBase, n => standIn.GetValueOrDefault(n));
        var sizing = NetworkLaws.Of(sizes, [.. tb.GlobalVariables.Where(v => !sizes.Contains(v.Name))], tb.Instances);
        var (all, mutuals) = Describe(cschPath, lib, tb, sizing);
        var byName = all.ToDictionary(v => v.Name, StringComparer.Ordinal);
        return new Loaded(cschPath, cnl, refBase, extracted.CellPorts,
                          [.. all.Where(v => !sizes.Contains(v.Name) && !sizing.IsLaw(v.Name))], mutuals, standIn)
        {
            Base = baseSize, SizeParameters = sizes, Sizing = sizing, CellDefaults = defaults, SizeBase = sizeBase,
            Laws = [.. sizing.Laws.Select(l => new NetworkLaw(l.Name, l.Expression, l.Unit, byName[l.Name].Value, byName[l.Name].Kind,
                                                              [.. sizing.Coefficients.Where(c => c.Value.Contains(l.Name)).Select(c => c.Key)]))],
        };

        static (int, string) Key(string s) => (int.TryParse(s, out int n) ? n : int.MaxValue, s);
    }

    // The lumped elements whose values have a kind, by parameter. The RLC family counts too: a mutual may couple any
    // member that carries an inductor (MutualInductanceModel), and its R, L and C take the same default bounds.
    private static readonly (string Param, NetworkElementKind Kind) R_ = ("R", NetworkElementKind.Resistance),
        L_ = ("L", NetworkElementKind.Inductance), C_ = ("C", NetworkElementKind.Capacitance);
    private static readonly Dictionary<string, (string Param, NetworkElementKind Kind)[]> ElementParams = new(StringComparer.OrdinalIgnoreCase)
    {
        ["R"] = [R_], ["L"] = [L_], ["C"] = [C_], ["Mutual"] = [("M", NetworkElementKind.Mutual)],
        ["SRLC"] = [R_, L_, C_], ["SRL"] = [R_, L_], ["SRC"] = [R_, C_], ["SLC"] = [L_, C_],
        ["PRLC"] = [R_, L_, C_], ["PRL"] = [R_, L_], ["PRC"] = [R_, C_], ["PLC"] = [L_, C_],
    };

    /// <summary>Each named variable replaced by its number, base SI, stated in its stand-in unit so a unit-bearing variable
    /// stays one (<see cref="StandInUnit"/>).</summary>
    private static void Override(TestBench tb, IReadOnlyDictionary<string, double> numbers, Func<string, string?> unit)
    {
        for (int i = 0; i < tb.GlobalVariables.Count; i++)
            if (numbers.TryGetValue(tb.GlobalVariables[i].Name, out double v))
                tb.GlobalVariables[i] = new Variable(tb.GlobalVariables[i].Name, v.ToString("R", CultureInfo.InvariantCulture),
                                                     unit(tb.GlobalVariables[i].Name));
    }

    private static NetworkElementKind KindOfUnit(string? unit) => string.IsNullOrEmpty(unit) ? NetworkElementKind.Other
        : Units.BaseUnit(unit) switch
        {
            "H" => NetworkElementKind.Inductance, "F" => NetworkElementKind.Capacitance, "Ohm" => NetworkElementKind.Resistance,
            _ => NetworkElementKind.Other,
        };

    private static (IReadOnlyList<NetworkVariable>, IReadOnlyList<NetworkMutual>) Describe(string path, Library lib, TestBench tb,
                                                                                          NetworkLaws? sizing = null)
    {
        // Which element each variable is the value of — by the identifiers in that element's own value.
        var kinds = new Dictionary<string, NetworkElementKind>(StringComparer.Ordinal);
        var lValue = new Dictionary<string, (string Expression, string? Unit)>(StringComparer.Ordinal);
        foreach (var inst in tb.Instances)
        {
            if (!ElementParams.TryGetValue(inst.Reference, out var eps)) continue;
            foreach (var ep in eps)
            {
                var a = inst.Overrides.FirstOrDefault(o => o.Name == ep.Param);
                if (a is null) continue;
                if (ep.Kind == NetworkElementKind.Inductance) lValue[inst.InstanceName] = (a.Expression, a.Unit);
                foreach (Match m in Regex.Matches(a.Expression, @"[A-Za-z_][A-Za-z0-9_]*"))
                    kinds.TryAdd(m.Value, ep.Kind);
            }
        }
        var mutuals = new List<NetworkMutual>();
        foreach (var inst in tb.Instances.Where(i => i.Reference.Equals("Mutual", StringComparison.OrdinalIgnoreCase)))
        {
            string L(string p) => inst.Overrides.FirstOrDefault(o => o.Name == p)?.Expression.Trim('"') ?? "";
            var m = inst.Overrides.FirstOrDefault(o => o.Name == "M");
            if (lValue.TryGetValue(L("Inductor1"), out var l1) && lValue.TryGetValue(L("Inductor2"), out var l2))
                mutuals.Add(new NetworkMutual(l1.Expression, l2.Expression, m?.Expression ?? "0", l1.Unit, l2.Unit, m?.Unit));
        }

        // A coefficient is the kind of its own unit, or else of the law it feeds. The last law first: a law over a law hands
        // its kind down before the one it names does.
        if (sizing is not null)
        {
            var units = tb.GlobalVariables.ToDictionary(v => v.Name, v => v.Unit, StringComparer.Ordinal);
            foreach (var law in sizing.Laws.Reverse())
                foreach (Match m in Regex.Matches(law.Expression, @"[A-Za-z_][A-Za-z0-9_]*"))
                {
                    if (!units.TryGetValue(m.Value, out string? unit) || NetworkSize.IsName(m.Value)) continue;
                    var own = KindOfUnit(unit);
                    var fed = kinds.GetValueOrDefault(law.Name);
                    kinds.TryAdd(m.Value, own == NetworkElementKind.Other || (own, fed) is (NetworkElementKind.Inductance, NetworkElementKind.Mutual) ? fed : own);
                }
        }

        var values = ResolveGlobals(path, lib, tb);
        var vars = tb.GlobalVariables
            .Select(v => new NetworkVariable(v.Name, v.Expression, v.Unit,
                                             values.TryGetValue(v.Name, out var x) ? x : double.NaN,
                                             kinds.GetValueOrDefault(v.Name)))
            .ToList();
        return (vars, mutuals);
    }

    private static Dictionary<string, double> ResolveGlobals(string path, Library lib, TestBench tb)
    {
        try
        {
            using var nl = new Elaborator(lib).Elaborate(tb);
            return nl.ResolvedGlobals.Where(kv => kv.Value.Kind == ValueKind.Real)
                     .ToDictionary(kv => kv.Key, kv => kv.Value.AsReal(), StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { throw new ModelingException(Path.GetFileName(path), $"it does not elaborate ({ex.Message})."); }
    }

    /// <summary>The variables' values, in base SI, with <paramref name="overrides"/> in place of the file's own. A law is not one:
    /// what a document still states for a variable since drawn as a law is not read.</summary>
    public IReadOnlyDictionary<string, double> Values(IReadOnlyDictionary<string, double>? overrides = null)
    {
        var d = Variables.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal);
        if (overrides is not null) foreach (var (k, v) in overrides)
                if (SizeParameters.Count == 0 || d.ContainsKey(k)) d[k] = v;
        return d;
    }

    /// <summary>
    /// The network at <paramref name="size"/>, every variable a number in base SI: each of <paramref name="values"/> (at the base
    /// size) times its rule's factor, the size parameters at that size, and the laws evaluated over them. THE one place that
    /// knows how a network follows the size, rules and laws together. At the base size, or with
    /// <paramref name="size"/> null, a network with no size parameter returns the values themselves.
    /// </summary>
    public IReadOnlyDictionary<string, double> AtSize(IReadOnlyDictionary<string, double> values, Func<string, string> rules, DeviceSize? size)
    {
        bool scaled = size is not null && Base is not null && !size.Same(Base);
        if (SizeParameters.Count == 0) return scaled ? DeviceSizes.Scaled(values, rules, size!, Base!) : values;
        var own = Values(values);
        return Complete(scaled ? DeviceSizes.Scaled(own, rules, size!, Base!) : own, size);
    }

    /// <summary><paramref name="values"/>, already those of <paramref name="size"/>, with that size's parameters and laws added.</summary>
    internal IReadOnlyDictionary<string, double> Complete(IReadOnlyDictionary<string, double> values, DeviceSize? size)
    {
        if (SizeParameters.Count == 0) return values;
        var all = new Dictionary<string, double>(values, StringComparer.Ordinal);
        foreach (var (name, v) in _sizeBase)
            all[name] = size is null ? v : name switch { NetworkSize.N => size.Fingers, NetworkSize.W => size.UnitWidth, _ => v };
        if (Laws.Count == 0) return all;

        var scope = new Scope("network");
        foreach (var (k, v) in all) scope.Bind(k, v.ToString("R", CultureInfo.InvariantCulture), StandInUnit(k));
        foreach (var law in Laws) scope.Bind(law.Name, law.Expression, law.Unit);
        var evaluator = new Evaluator();
        foreach (var law in Laws)
        {
            double x;
            try { x = evaluator.Resolve(law.Name, scope) is { Kind: ValueKind.Real } v ? v.AsReal() : double.NaN; }
            catch (ExpressionException) { x = double.NaN; }
            if (!double.IsFinite(x))
                throw new ModelingException(Path.GetFileName(SchematicPath), $"{law.Name} = {law.Text} is not a finite number at {size ?? Base}.");
            all[law.Name] = x;
        }
        return all;
    }

    /// <summary>Every element value that is a number, by <c>element.parameter</c>, at variables <paramref name="values"/> (each
    /// named, base SI), as the engine reads the fields.</summary>
    internal IReadOnlyDictionary<string, double> ElementValues(IReadOnlyDictionary<string, double> values)
    {
        var scope = new Scope("network");
        foreach (var (k, v) in values) scope.Bind(k, v.ToString("R", CultureInfo.InvariantCulture), StandInUnit(k));
        var evaluator = new Evaluator();
        var found = new Dictionary<string, double>(StringComparer.Ordinal);
        var (_, tb) = new CnlReader().Read(_cnl, "network", _referenceBase);
        foreach (var inst in tb.Instances)
            foreach (var ov in inst.Overrides)
                try
                {
                    if (evaluator.Eval(ov.Expression, scope, string.IsNullOrEmpty(ov.Unit) ? null : ov.Unit) is { Kind: ValueKind.Real } v)
                        found[$"{inst.InstanceName}.{ov.Name}"] = v.AsReal();
                }
                catch (ExpressionException) { }   // a name or a path, not a value
        return found;
    }

    /// <summary>The size the network is read at: the document's, else the cell's own defaults.</summary>
    public DeviceSize SizeNow => Base ?? new DeviceSize(
        (int)Math.Round(_sizeBase.TryGetValue(NetworkSize.N, out double n) || _sizeBase.TryGetValue(NetworkSize.N0, out n) ? n : 1),
        _sizeBase.TryGetValue(NetworkSize.W, out double w) || _sizeBase.TryGetValue(NetworkSize.W0, out w) ? w : 1e-4);

    /// <summary><c>Ld = Lfix + Lf*N0/N</c>: the law called <paramref name="name"/> in <see cref="NetworkLaws.Coefficients"/>.</summary>
    public string LawText(string name) => Laws.FirstOrDefault(l => l.Name == name) is { } law ? $"{name} = {law.Text}"
        : Sizing.OnElements.FirstOrDefault(e => $"{e.Element}.{e.Parameter}" == name) is { Element: not null } at ? $"{name} = {at.Expression}" : name;

    /// <summary>The laws as text, and the base size they are read at: what a step's record and the intrinsic cache depend on
    /// beside the values, since an edit to a law that changes nothing at the base size still changes every other size. Empty for
    /// a network with no law.</summary>
    public string SizingKey => Laws.Count == 0 && Sizing.OnElements.Count == 0 ? "" :
        string.Join("\n", [.. _sizeBase.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"size {kv.Key}={kv.Value.ToString("R", CultureInfo.InvariantCulture)}"),
                           .. Laws.Select(l => $"law {l.Name}={l.Text}"),
                           .. Sizing.OnElements.Select(e => $"law {e.Element}.{e.Parameter}={e.Expression}")]) + "\n";

    /// <summary>
    /// A fresh circuit of the network: every pin's net renamed through <paramref name="pinNet"/> (null keeps it), each
    /// overridden variable replaced by its number, and <paramref name="extra"/> instances added.
    /// </summary>
    protected ElaboratedNetlist Elaborate(IReadOnlyDictionary<string, double>? overrides, Func<int, string?> pinNet,
                                          IEnumerable<Instance> extra)
    {
        var (lib, tb) = SchematicCircuit.RoundTrip(_cnl, Path.GetFileNameWithoutExtension(SchematicPath), _referenceBase);
        var rename = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int k = 0; k < PinNets.Count; k++)
            if (pinNet(k + 1) is { } to) rename[PinNets[k]] = to;
        string R(string n) => rename.TryGetValue(n, out var to) ? to : n;

        var instances = tb.Instances
            .Select(i => new Instance(i.InstanceName, i.Reference, i.NetBindings.Select(R), i.Overrides)
                         { RefNetBinding = i.RefNetBinding is null ? null : R(i.RefNetBinding) })
            .ToList();
        tb.Instances.Clear();
        tb.Instances.AddRange(instances);
        tb.Instances.AddRange(extra);
        tb.Analyses.Clear();
        tb.Measurements.Clear();
        if (_sizeBase.Count > 0) Override(tb, _sizeBase, StandInUnit);
        if (overrides is { Count: > 0 }) Override(tb, overrides, StandInUnit);
        try { return new Elaborator(lib).Elaborate(tb); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { throw new ModelingException(Path.GetFileName(SchematicPath), $"it does not elaborate ({ex.Message})."); }
    }

    /// <summary>
    /// The network as one <c>define</c> block over its pins, every variable a <c>parameters</c> entry holding its number
    /// in base SI and its <see cref="StandInUnit"/> — <paramref name="values"/> in place of the file's own — and every
    /// element as the schematic extracts
    /// it: what a <c>.cmodel</c>'s <c>Network.Netlist</c> carries (MC-11 R-mc11-1). <c>\n</c> line ends on every system,
    /// so the same network writes the same model bytes.
    ///
    /// <para>A network with size parameters is written as drawn: they and the numbers on the <c>parameters</c> line, then each
    /// law as a variable line holding its expression.</para>
    /// </summary>
    public string DefineBlock(string name, IReadOnlyDictionary<string, double>? values = null)
    {
        var (_, tb) = SchematicCircuit.RoundTrip(_cnl, Path.GetFileNameWithoutExtension(SchematicPath), _referenceBase);
        var resolved = Values(values);
        var cell = new Cell(name);
        cell.Ports.AddRange(PinNets);
        foreach (string size in SizeParameters)
            cell.Parameters.Add(new ParameterDeclaration(size, _sizeBase[size].ToString("R", CultureInfo.InvariantCulture), StandInUnit(size)));
        foreach (var l in Laws) cell.Variables.Add(new Variable(l.Name, l.Expression, l.Unit));
        foreach (var v in Variables)
            cell.Parameters.Add(new ParameterDeclaration(v.Name, resolved[v.Name].ToString("R", CultureInfo.InvariantCulture),
                                                         StandInUnit(v.Name)));
        cell.Instances.AddRange(tb.Instances);
        var lib = new Library("network");
        lib.Cells.Add(cell);
        return CnlWriter.Write(new TestBench("network"), lib).Replace("\r\n", "\n").Trim() + "\n";
    }

    protected const double PortZ0 = 50;

    protected static Instance Port(string name, int num, string plus, string minus, double z0 = PortZ0) =>
        new(name, "Port", [plus, minus], [new ParameterAssignment("Num", num.ToString(CultureInfo.InvariantCulture)),
                                          new ParameterAssignment("Z", z0.ToString("R", CultureInfo.InvariantCulture))]);

    protected static Instance VoltageSource(string name, string plus, string minus, double v) =>
        new(name, "Vdc", [plus, minus], [new ParameterAssignment("V", v.ToString("R", CultureInfo.InvariantCulture))]);

    /// <summary>A DC current source drawing <paramref name="amps"/> out of <paramref name="from"/> and into <paramref name="to"/>.</summary>
    protected static Instance CurrentSource(string name, string from, string to, double amps) =>
        new(name, "I_1Tone", [to, from], [new ParameterAssignment("Idc", amps.ToString("R", CultureInfo.InvariantCulture)),
                                          new ParameterAssignment("I", "0"), new ParameterAssignment("Freq", "1e9")]);

    /// <summary>
    /// The multiport admittance between the given ports at every frequency: one S-parameter run of the network with
    /// a 50 Ω port on each pair, converted to Y. <c>Y[f][i, j]</c>, ports in the order given.
    /// </summary>
    protected Complex[][,] Admittance(double[] freqsHz, IReadOnlyDictionary<string, double>? overrides,
                                      Func<int, string?> pinNet, IReadOnlyList<(string Plus, string Minus)> ports, RunControl? rc)
    {
        var s = Scattering(freqsHz, overrides, pinNet, ports, PortZ0, rc);
        int n = ports.Count;
        var result = new Complex[freqsHz.Length][,];
        var m = new Mat<Complex>(n, n);
        for (int f = 0; f < freqsHz.Length; f++)
        {
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    m[i, j] = s[f][i, j];
            var y = RFNetwork.SToY(m, new Complex(PortZ0, 0));
            var a = new Complex[n, n];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    a[i, j] = y[i, j];
            result[f] = a;
        }
        return result;
    }

    /// <summary>
    /// The multiport scattering matrix between the given ports at every frequency, referenced to <paramref name="z0"/>
    /// on every port: one S-parameter run of the network. <c>S[f][i, j]</c>, ports in the order given.
    /// </summary>
    protected Complex[][,] Scattering(double[] freqsHz, IReadOnlyDictionary<string, double>? overrides, Func<int, string?> pinNet,
                                      IReadOnlyList<(string Plus, string Minus)> ports, double z0, RunControl? rc)
    {
        var portInstances = ports.Select((p, k) => Port($"__mc_port{k + 1}", k + 1, p.Plus, p.Minus, z0)).ToList();
        using var nl = Elaborate(overrides, pinNet, portInstances);
        var s = SParameterEngine.Run(nl, freqsHz, control: rc?.Child())["S"];
        int n = ports.Count;
        var result = new Complex[freqsHz.Length][,];
        for (int f = 0; f < freqsHz.Length; f++)
        {
            var a = new Complex[n, n];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    a[i, j] = (Complex)s[f, i, j];
            result[f] = a;
        }
        return result;
    }

    /// <summary>One DC solve with the sources given; the voltage of each net asked for.</summary>
    protected double[] DcVoltages(IReadOnlyDictionary<string, double>? overrides, Func<int, string?> pinNet,
                                  IEnumerable<Instance> sources, IReadOnlyList<string> nets)
    {
        using var nl = Elaborate(overrides, pinNet, sources);
        var r = LinearDcEngine.Run(nl, portsTerminate: false);
        if (r.Solution is not { } sol)
            throw new ModelingException(Path.GetFileName(SchematicPath), $"its DC solve failed ({r.Refusal}).");
        return [.. nets.Select(n => n == "0" ? 0.0 : sol.VoltageAt(nl.Nodes.IndexOf(n)))];
    }
}
