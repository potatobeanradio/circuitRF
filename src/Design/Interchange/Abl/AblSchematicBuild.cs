// One ABL schematic view as a circuitRF schematic (R-abl-11…18).
//
// THE FILE'S NETS ARE THE TRUTH (D3). Every instance pin names its net, so the netlist is made from those names and drawn
// with NetlistSchematic's exact placement: the file's wires are only where a net is drawn. Import Schematic's own build
// is not used, because it derives nets from geometry and an ABL file gives no pin positions to derive them from.
//
// Whatever the geometry gets wrong, a pin is joined to its net by a net label rather than left off it. The result is then
// extracted, as Simulate extracts it, and compared with the nets the file names; a drawing that disagrees is made again
// with every net joined by label alone.

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using CircuitRF.Core.Design;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Schematic.Import;

namespace CircuitRF.Design.Interchange.Abl;

public enum AblBecomes { Native, Cell, SymbolCell }

/// <summary>What one instance became: the component's name, or why it has none, and what of the part was not carried.</summary>
public sealed record AblPartOutcome(string InCell, string Instance, string SourceLibrary, string SourceCell, AblBecomes Becomes, string Detail, IReadOnlyList<string> Lost);

/// <summary>A cell an instance is drawn as: its reference, its symbol's pins, and the terminal number each of them is.</summary>
internal sealed record AblDrawnCell(string CellRef, IReadOnlyList<(float X, float Y)> Pins, IReadOnlyList<int> Terminals);

internal sealed record AblBuilt(SchematicEditModel? Model, IReadOnlyList<AblPartOutcome> Parts, IReadOnlyList<string> Notes,
                                ConnectivityComparison? Connectivity, string? Refusal);

internal static partial class AblSchematicBuild
{
    /// <summary>A net the source named by itself: shown only when the drawing needs the name.</summary>
    [GeneratedRegex(@"^N__\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex Unnamed();

    public static bool IsGround(AblInstance i) =>
        i.Pins.Count == 1 && (i.IsGround || i.Cell == AblPartMap.GroundCell && AblPartMap.IsStandardLibrary(i.Library));

    /// <summary>A part circuitRF wrote, under its own name.</summary>
    public static bool IsOwn(AblInstance i) => i.Library == AblParts.Library;

    /// <summary>Whether an instance becomes a component, rather than a ground, a variable block or a block that is read for
    /// what it says.</summary>
    public static bool IsPart(AblInstance i) =>
        IsOwn(i) ? i.Cell is not (AblParts.ParametersCell or AblParts.AnalysisCell)
        : i.Pins.Count > 0 ? !i.IsVariables && !IsGround(i)
        : i.Cell == nameof(SymbolKind.Mutual) && AblPartMap.IsStandardLibrary(i.Library);

    private static bool IsLive(AblInstance i) => !(i.Deactivated || i.DeactivatedShort) || IsPart(i);

    /// <summary>The nets the view's grounds are on.</summary>
    public static HashSet<string> GroundNets(AblSchematicView view) =>
        view.Instances.Where(i => IsLive(i) && IsGround(i)).Select(i => i.Pins[0].Net).Where(n => n.Length > 0).ToHashSet(StringComparer.Ordinal);

    /// <summary>The variables a view's blocks state: "name=value" in one parameter, or a parameter named as the variable.</summary>
    public static IEnumerable<(string Name, string Text)> Variables(AblSchematicView view) =>
        view.Instances.Where(i => IsLive(i) && i.IsVariables && !IsOwn(i)).SelectMany(i => i.Parameters).Where(p => p.Value.Length > 0).Select(p =>
        {
            int eq = p.Value.IndexOf('=');
            return eq > 0 && eq + 1 < p.Value.Length && p.Value[eq + 1] != '=' && p.Value[eq - 1] is not ('<' or '>' or '!')
                ? (SchematicImportMap.Identifier(p.Value[..eq].Trim()), p.Value[(eq + 1)..].Trim()) : (SchematicImportMap.Identifier(p.Name), p.Value);
        });

    /// <param name="ports">The cell's own ports, when another cell in the file places it and it holds no Pin of its own.</param>
    /// <param name="decide">What a part that is not a cell of the file becomes. Its component is named and placed here.</param>
    /// <param name="cellOf">The cell a part is drawn as, already on disk: a cell of the file, or a symbol cell.</param>
    public static AblBuilt Build(AblSchematicView view, string cellName, string schematicDirectory, IReadOnlyList<AblPin> ports,
                                 Func<AblInstance, AblDecision> decide, Func<AblInstance, AblDrawnCell> cellOf, Func<AblInstance, bool> inFile, bool ours)
    {
        var notes = new List<string>();
        var decisions = new List<AblPartOutcome>();
        var tb = new TestBench(cellName);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var variables = new HashSet<string>(StringComparer.Ordinal);

        // ── nets ──────────────────────────────────────────────────────────────────────────────
        var live = view.Instances.Where(IsLive).ToList();
        int left = view.Instances.Count - live.Count;
        if (left > 0) notes.Add($"{left} deactivated ground, variable or analysis block(s) were left out.");
        var grounded = GroundNets(view);
        var netNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var taken = new HashSet<string>(StringComparer.Ordinal) { "0" };
        string Net(string theirs)
        {
            if (grounded.Contains(theirs)) return "0";
            if (netNames.TryGetValue(theirs, out var ours)) return ours;
            return netNames[theirs] = Unique(SchematicImportBuild.NetName(theirs), taken);
        }
        foreach (string n in ports.Select(p => p.TermName).Concat(view.Wires.Select(w => w.Net)).Concat(live.SelectMany(i => i.Pins.Select(p => p.Net))))
            if (n.Length > 0) Net(n);
        var quiet = netNames.Where(kv => Unnamed().IsMatch(kv.Key)).Select(kv => kv.Value).ToHashSet(StringComparer.Ordinal);

        // ── variables ─────────────────────────────────────────────────────────────────────────
        void Variable(string id, string text, string of)
        {
            if (!variables.Add(id)) { notes.Add($"{of} states {id} a second time; the first is kept."); return; }
            if (AblValue.Parse(text) is { } v) { tb.GlobalVariables.Add(new Variable(id, v.Expression, v.Unit.Length > 0 ? v.Unit : null)); return; }
            // Left undefined: a run then stops and names it, where a stand-in value would give a wrong answer quietly.
            notes.Add($"{id} is not defined: {(text.Length == 0 ? $"{of} states no value for it" : $"circuitRF cannot read '{text}' ({of})")}. Add the variable before running.");
        }
        foreach (var (name, text) in Variables(view)) Variable(name, text, "a variable block");

        // ── parts ─────────────────────────────────────────────────────────────────────────────
        var drawn = new Dictionary<string, ExactPart>(StringComparer.Ordinal);
        var instances = new Dictionary<string, ExactInstance>(StringComparer.Ordinal);
        var loose = new List<EditableComponent>();
        var pinOf = new Dictionary<(string, int), ForeignPinRef>();
        var excluded = new HashSet<ForeignPinRef>();
        var disabled = new Dictionary<string, DisableState>(StringComparer.Ordinal);
        var ourName = new Dictionary<string, string>(StringComparer.Ordinal);
        var turned = new List<string>();
        var wiresOf = view.Wires.GroupBy(w => w.Net, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(Run).ToList(), StringComparer.Ordinal);
        int noConnect = 0;
        foreach (var part in live)
        {
            if (!IsPart(part))
            {
                if (part.IsVariables && !IsOwn(part) || IsGround(part) || part.Cell is AblPartMap.SubstrateCell or AblParts.ParametersCell) continue;
                string why = "it is not a circuit element";
                if (IsOwn(part) && Analysis(part) is { } own) tb.Analyses.Add(own);
                else if (part.Cell == AblPartMap.SweepCell && AblPartMap.IsStandardLibrary(part.Library) && AblPartMap.Sweep(part, out why) is { } sweep)
                {
                    tb.Analyses.Add(new SParameterAnalysis(Unique(SchematicImportMap.Identifier(part.Name), names), sweep));
                    notes.Add($"{part.Name}: its frequency sweep became an S-parameter analysis. Its other settings were not carried.");
                }
                else notes.Add($"{part.Name} ({part.Cell}) was not imported: {why}.");
                continue;
            }

            string name = Unique(SchematicImportMap.Identifier(part.Name.Length > 0 ? part.Name : part.Cell), names);
            if (name[0] == '_' || char.IsAsciiDigit(name[0])) { names.Remove(name); name = Unique("X" + name, names); }
            ourName.TryAdd(part.Name, name);
            var pins = part.PinsInOrder;
            string NoConnect() { string n = Unique($"NC_{++noConnect}", taken); quiet.Add(n); return n; }
            string NetOf(int terminal) => terminal == AblPartRow.Ground ? "0"
                : pins.FirstOrDefault(p => p.Number == terminal) is { Net.Length: > 0 } p ? Net(p.Net) : NoConnect();
            if (!AblGeometry.IsExact(part)) turned.Add(part.Name);

            bool isCell = inFile(part);
            var decision = isCell ? AblDecision.Symbol("a cell of this file") : decide(part);
            var component = decision.Part;
            var terminals = decision.Terminals;
            IReadOnlyList<(float X, float Y)> local;
            if (component is null)
            {
                var cell = cellOf(part);
                component = new EditableComponent { Symbol = SymbolKind.Generic, CellRef = cell.CellRef, ShowTypeLabel = true, ShowInstanceName = true };
                foreach (var p in part.Parameters.Where(p => p.Value.Length > 0))
                {
                    var (expression, unit) = ours && isCell ? AblParts.Verbatim(p.Value) : AblValue.Parse(p.Value) is { } v ? (v.Expression, v.Unit)
                        : AblParts.Verbatim(p.Value) is { Unit.Length: > 0 } own ? own : ($"\"{p.Value.Trim('"').Replace('"', '\'')}\"", "");
                    component.Parameters.Add(new EditableParameter { Name = p.Name, Expression = expression, Unit = unit, ShowOnSchematic = p.Visible });
                }
                (terminals, local) = (cell.Terminals, cell.Pins);
            }
            else
            {
                foreach (var (parameter, text) in decision.Unread)
                {
                    string variable = $"{name}_{parameter}";
                    Variable(variable, text, part.Name);
                    AblParts.Put(component, parameter, variable, "");
                }
                local = AblParts.PinsOf(component, schematicDirectory);
            }
            component.InstanceName = name;
            foreach (int t in pins.Select(p => p.Number).Except(terminals)) excluded.Add(Ref(part, t));

            var (x, y) = AblGeometry.ToSchematic(part.X, part.Y);
            var (rotation, mirror) = AblGeometry.Orientation(part);
            if (terminals.Count == 0)
            {
                (component.X, component.Y, component.Rotation, component.MirrorX) = (x, y, rotation, mirror);
                loose.Add(component);
            }
            else
            {
                tb.Instances.Add(new Instance(name, part.Cell, terminals.Select(NetOf), []));
                drawn[name] = new ExactPart(component, local);
                instances[name] = decision.Part is null || IsOwn(part) ? new ExactInstance(x, y, rotation, mirror) : Fit(local, part, terminals, wiresOf);
                for (int k = 0; k < terminals.Count; k++)
                    if (terminals[k] > 0 && pins.Any(p => p.Number == terminals[k])) pinOf[(name, k)] = Ref(part, terminals[k]);
            }
            decisions.Add(new AblPartOutcome(cellName, part.Name, part.Library, part.Cell, isCell ? AblBecomes.Cell : decision.Part is null ? AblBecomes.SymbolCell : AblBecomes.Native,
                                             decision.Part is null ? decision.Reason : AblParts.NameOf(decision.Part.Symbol), decision.Lost));
            if (part.DeactivatedShort) disabled[name] = DisableState.Short;
            else if (part.Deactivated) disabled[name] = DisableState.Open;
        }
        if (turned.Count > 0)
            notes.Add($"{string.Join(", ", turned)}: drawn at the nearest quarter turn and at normal size.");
        Couplings(live, loose, drawn, ourName, notes);

        // ── drawn, and checked against the nets the file names ───────────────────────────────────
        var declared = Declared(live, grounded, ports);
        var portNets = ports.Where(p => netNames.ContainsKey(p.TermName) && HasNet(view, p.TermName) && !grounded.Contains(p.TermName)).ToList();
        if (portNets.Count < ports.Count)
            notes.Add($"{cellName}: no net is named after its port(s) {string.Join(", ", ports.Except(portNets).Select(p => p.TermName))}, so they are not connected inside the cell.");

        AblBuilt? best = null;
        foreach (bool wired in new[] { true, false })
        {
            var attempt = Draw(wired);
            if (attempt.Connectivity is { Matched: true } || attempt.Refusal is not null) return attempt;
            best = attempt;
        }
        return best!;

        AblBuilt Draw(bool wired)
        {
            var said = new List<string>(notes);
            var bench = new TestBench(cellName);
            bench.GlobalVariables.AddRange(tb.GlobalVariables);
            bench.Analyses.AddRange(tb.Analyses);
            bench.Instances.AddRange(tb.Instances);

            var routes = new Dictionary<string, IReadOnlyList<IReadOnlyList<(double X, double Y)>>>(StringComparer.Ordinal);
            var shown = new HashSet<string>(quiet, StringComparer.Ordinal);
            var symbols = new List<(double X, double Y)>();
            if (wired)
            {
                foreach (var g in view.Wires.Where(w => w.Net.Length > 0 && !grounded.Contains(w.Net)).GroupBy(w => Net(w.Net), StringComparer.Ordinal))
                    routes[g.Key] = [.. g.Select(Run)];
                Grounds(bench, routes, shown, symbols);
            }
            var exact = new ExactPlacement
            {
                Instances = instances, Routes = routes, Parts = drawn, QuietNets = shown, SnapToGrid = false, KeepOverlappingGlyphs = true,
            };
            var result = NetlistSchematic.Build(new Library(cellName), bench, schematicDirectory, exact: exact);
            if (result.Schematic is not { } model) return new AblBuilt(null, decisions, said, null, string.Join(" ", result.Refusals));
            model.Components.AddRange(loose);
            if (result.PlacementFallbacks.Count > 0)
                said.Add($"{string.Join(", ", result.PlacementFallbacks)} could not be drawn where the file puts them and were placed beside the drawing.");
            if (!wired) said.Add("The wires could not be drawn as the file draws them, so every net is joined by net label.");
            else if (result.Notes.Count > 0) said.Add("Some nets are joined by net label where the file's wires do not meet the pins drawn here.");
            int n = model.Components.Count(c => c.Symbol == SymbolKind.Ground);
            foreach (var (x, y) in symbols) model.Components.Add(NetlistSchematic.NewGround(x, y, 0, 1, ++n));
            var placedPorts = PlacePorts(model, portNets, Net);
            model.GridSize = Grid(model);
            model.SchematicDirectory = schematicDirectory;

            var found = new Dictionary<string, HashSet<ForeignPinRef>>(StringComparer.Ordinal);
            foreach (var (instance, order, p) in AblParts.Ordered(NetExtractor.Extract(model, cellName, new ImportConnectivity.BlackBoxCells(model)).PinNets))
                if (pinOf.TryGetValue((instance, order), out var pin) || p.Instance.Length == 0 && placedPorts.TryGetValue((p.X, p.Y), out pin))
                    (found.TryGetValue(p.Net, out var set) ? set : found[p.Net] = []).Add(pin);
            var differences = ImportConnectivity.Differences(declared, [.. found.Values.Where(v => v.Count >= 2)], excluded);
            foreach (var c in model.Components)
                if (disabled.TryGetValue(c.InstanceName, out var state)) c.Disable = state;
            return new AblBuilt(model, decisions, said, new ConnectivityComparison("the nets the file names", differences.Count == 0, differences), null);
        }

        // A ground net's wires stay wires: each connected piece that reaches a ground in the file is wired as a net of its
        // own, with the file's ground symbols on it. A pin on a ground net that no such piece reaches keeps net 0, and
        // gets a ground symbol of its own.
        void Grounds(TestBench bench, Dictionary<string, IReadOnlyList<IReadOnlyList<(double X, double Y)>>> routes, HashSet<string> shown,
                     List<(double X, double Y)> symbols)
        {
            var runs = view.Wires.Where(w => grounded.Contains(w.Net)).Select(Run).ToList();
            var marks = live.Where(IsGround).Select(i => AblGeometry.ToSchematic(i.X, i.Y)).ToList();
            int[] group = [.. Enumerable.Range(0, runs.Count)];
            int Find(int i) { while (group[i] != i) i = group[i] = group[group[i]]; return i; }
            for (int i = 0; i < runs.Count; i++)
                for (int k = 0; k < runs.Count; k++)
                    if (i != k && runs[i].Any(p => On(runs[k], p))) group[Find(i)] = Find(k);
            int made = 0;
            foreach (var piece in Enumerable.Range(0, runs.Count).GroupBy(Find).OrderBy(g => g.Key))
            {
                var mine = piece.Select(i => runs[i]).ToList();
                var on = marks.Where(m => mine.Any(r => On(r, m))).Distinct().ToList();
                if (on.Count == 0) continue;
                string net = Unique($"GND_{++made}", taken);
                bool used = false;
                for (int i = 0; i < bench.Instances.Count; i++)
                {
                    var inst = bench.Instances[i];
                    var at = instances[inst.InstanceName];
                    var pins = drawn[inst.InstanceName].Pins;
                    var nets = inst.NetBindings.ToList();
                    for (int k = 0; k < nets.Count; k++)
                        if (nets[k] == "0" && mine.Any(r => On(r, SchematicGeometry.LocalToWorld(pins[k].X, pins[k].Y, at.X, at.Y, at.Rotation, at.MirrorX))))
                        { nets[k] = net; used = true; }
                    bench.Instances[i] = new Instance(inst.InstanceName, inst.Reference, nets, inst.Overrides);
                }
                if (!used) continue;
                routes[net] = mine;
                shown.Add(net);
                symbols.AddRange(on);
            }
        }
    }

    private static ForeignPinRef Ref(AblInstance part, int terminal) => new(part.Name, terminal.ToString(CultureInfo.InvariantCulture));

    private static bool HasNet(AblSchematicView view, string net) =>
        view.Wires.Any(w => w.Net == net) || view.Instances.Any(i => i.Pins.Any(p => p.Net == net));

    /// <summary>The nets the file names, as sets of pins: every ground net one net, a port on the net of its name.</summary>
    private static List<IReadOnlySet<ForeignPinRef>> Declared(IReadOnlyList<AblInstance> live, HashSet<string> grounded, IReadOnlyList<AblPin> ports)
    {
        var sets = new Dictionary<string, HashSet<ForeignPinRef>>(StringComparer.Ordinal);
        foreach (var part in live.Where(IsPart))
            foreach (var pin in part.Pins.Where(p => p.Net.Length > 0))
            {
                string net = grounded.Contains(pin.Net) ? "" : pin.Net;
                if (!sets.TryGetValue(net, out var set)) sets[net] = set = [];
                set.Add(Ref(part, pin.Number));
            }
        foreach (var port in ports)
            if (sets.TryGetValue(port.TermName, out var set)) set.Add(ImportConnectivity.PortReference(SchematicImportBuild.NetName(port.TermName)));
        return [.. sets.Values.Where(s => s.Count >= 2)];
    }

    private static List<(double X, double Y)> Run(AblWire w) => [.. w.Points.Select(p => AblGeometry.ToSchematic(p.X, p.Y))];

    private static bool On(IReadOnlyList<(double X, double Y)> run, (double X, double Y) p)
    {
        for (int i = 0; i + 1 < run.Count; i++)
            if (SchematicGeometry.PointOnSegment(p.X, p.Y, run[i].X, run[i].Y, run[i + 1].X, run[i + 1].Y, 1.0)) return true;
        return false;
    }

    /// <summary>An analysis block circuitRF wrote.</summary>
    private static Analysis? Analysis(AblInstance block)
    {
        if (block.Cell != AblParts.AnalysisCell || block.Parameters.FirstOrDefault(p => p.Name == AblParts.AnalysisCell)?.Value is not { } text) return null;
        try { return AnalysisSerialization.Deserialize(text).Analyses.FirstOrDefault(); }
        catch (JsonException) { return null; }
    }

    /// <summary>Gives each Mutual the names its inductors have here, and its inductance where the file states a coefficient.</summary>
    private static void Couplings(IReadOnlyList<AblInstance> live, List<EditableComponent> loose, Dictionary<string, ExactPart> drawn, Dictionary<string, string> ourName, List<string> notes)
    {
        foreach (var m in loose.Where(c => c.Symbol == SymbolKind.Mutual))
        {
            var l = new List<string?>();
            foreach (string which in new[] { "Inductor1", "Inductor2" })
                if (m.Parameters.FirstOrDefault(p => p.Name == which) is { } p)
                {
                    string theirs = p.Expression.Trim('"'), ours = ourName.GetValueOrDefault(theirs, theirs);
                    p.Expression = $"\"{ours}\"";
                    l.Add(drawn.GetValueOrDefault(ours)?.Component.Parameters.FirstOrDefault(x => x.Name == "L") is { Expression.Length: > 0 } value
                        ? new AblValues(new AblInstance("", "", "", "", [new AblParameter("L", AblValue.Format(value.Expression, value.Unit), false)], [], 0, 0)).Si("L") : null);
                }
            if (m.Parameters.FirstOrDefault(p => p.Name == "M") is not { Unit: AblPartMap.CouplingUnit } inductance) continue;
            string k = inductance.Expression;
            if (l.Count == 2 && k.Length > 0 && AblValues.Combine(n => n[0] * Math.Sqrt(n[1] * n[2]), t => $"({t[0]})*sqrt({t[1]}*{t[2]})", k, l[0], l[1]) is { } value2)
            { (inductance.Expression, inductance.Unit) = (value2, "H"); continue; }
            (inductance.Expression, inductance.Unit) = ($"{m.InstanceName}_M", "");
            notes.Add($"{m.InstanceName}_M is not defined: the inductors {m.InstanceName} couples were not found. Add the variable before running.");
        }
    }

    /// <summary>
    /// The position and turn that put a native part's pins nearest the file's. The file says where terminal 1 is, at the
    /// instance's origin, and that a two-terminal part is one inch long; of any other it says only which net each terminal is
    /// on, so the turn chosen is the one that lands most of them on their nets' wires and none on another's.
    /// </summary>
    private static ExactInstance Fit(IReadOnlyList<(float X, float Y)> local, AblInstance part, IReadOnlyList<int> terminals,
                                     Dictionary<string, List<List<(double X, double Y)>>> wires)
    {
        var real = Enumerable.Range(0, terminals.Count).Where(k => terminals[k] > 0).ToList();
        if (real.Count == 0) real = [0];
        int first = real.MinBy(k => terminals[k]);
        bool two = part.Pins.Count == 2 && real.Count == 2;
        var (ox, oy) = AblGeometry.ToSchematic(part.X, part.Y);
        var (fx, fy) = AblGeometry.Place(part, 1, 0);
        var far = AblGeometry.ToSchematic(fx, fy);
        var own = AblGeometry.Orientation(part);
        ExactInstance best = default;
        double least = double.MaxValue;
        foreach (bool mirror in new[] { false, true })
            foreach (var rotation in Enum.GetValues<SymbolRotation>())
            {
                var offsets = local.Select(p => SchematicGeometry.LocalToWorld(p.X, p.Y, 0, 0, rotation, mirror)).ToList();
                double x = Math.Round(ox - offsets[first].X), y = Math.Round(oy - offsets[first].Y);
                double cost = (rotation, mirror) == own ? 0 : 1;
                foreach (int k in real.Where(k => k != first))
                {
                    (double X, double Y) at = (x + offsets[k].X, y + offsets[k].Y);
                    if (two) cost += Math.Abs(at.X - far.X) + Math.Abs(at.Y - far.Y);
                    string net = part.Pins.First(p => p.Number == terminals[k]).Net;
                    foreach (var (name, runs) in wires)
                        if (runs.Any(r => On(r, at))) cost += name == net ? -1000 : 3000;
                }
                if (cost < least - 1e-6) { least = cost; best = new ExactInstance(x, y, rotation, mirror); }
            }
        return best;
    }

    /// <summary>A Pin per port in a column left of the drawing, each joined to its net by a label.</summary>
    /// <returns>Each port by the point its pin is at.</returns>
    private static Dictionary<(double X, double Y), ForeignPinRef> PlacePorts(SchematicEditModel model, IReadOnlyList<AblPin> ports, Func<string, string> net)
    {
        if (ports.Count == 0) return [];
        double left = model.Components.Select(c => c.X).Concat(model.Wires.SelectMany(w => w.Points.Select(p => p.X))).DefaultIfEmpty(0).Min() - 800;
        double top = model.Components.Select(c => c.Y).Concat(model.Wires.SelectMany(w => w.Points.Select(p => p.Y))).DefaultIfEmpty(0).Min();
        (left, top) = (Math.Round(left / 100) * 100, Math.Round(top / 100) * 100);
        var placed = new Dictionary<(double X, double Y), ForeignPinRef>();
        foreach (var (port, row) in ports.OrderBy(p => p.Number).Select((p, i) => (p, i)))
        {
            string name = net(port.TermName);
            var pin = new EditableComponent { Symbol = SymbolKind.Pin, X = left, Y = top + row * 200 };
            pin.Parameters.Add(new EditableParameter { Name = "Num", Expression = port.Number.ToString(CultureInfo.InvariantCulture) });
            pin.Parameters.Add(new EditableParameter { Name = "Name", Expression = name, ShowOnSchematic = false });
            model.Components.Add(pin);
            var (_, dx, dy) = SymbolPortDefs.For(SymbolKind.Pin)[0];
            model.NetLabels.Add(new EditableNetLabel { X = left + dx, Y = top + row * 200 + dy, Name = name });
            placed[(left + dx, top + row * 200 + dy)] = ImportConnectivity.PortReference(SchematicImportBuild.NetName(port.TermName));
        }
        return placed;
    }

    /// <summary>The connection grid every point sits on: the largest divisor of 100 that divides them all.</summary>
    private static double Grid(SchematicEditModel model)
    {
        long g = 100;
        void Point(double v) { for (long a = Math.Abs((long)Math.Round(v)); a != 0;) (g, a) = (a, g % a); }
        foreach (var c in model.Components) { Point(c.X); Point(c.Y); }
        foreach (var (x, y) in model.Wires.SelectMany(w => w.Points)) { Point(x); Point(y); }
        return g;
    }

    internal static string Unique(string name, HashSet<string> taken)
    {
        string n = name;
        for (int k = 2; !taken.Add(n); k++) n = $"{name}_{k}";
        return n;
    }
}
