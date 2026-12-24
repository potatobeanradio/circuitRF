using System.Globalization;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Expressions;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Design.Schematic;
using CircuitRF.Text;

namespace CircuitRF.Design.Layout.Em;

/// <summary>The parts the Line Calculator and a schematic have in common, and what each calls the same dimension.</summary>
public static class LineCalcParts
{
    public static IReadOnlyDictionary<LineCalcPart, SymbolKind> Symbols { get; } = new Dictionary<LineCalcPart, SymbolKind>
    {
        [LineCalcPart.Microstrip] = SymbolKind.Mlin, [LineCalcPart.CoupledMicrostrip] = SymbolKind.MCLine, [LineCalcPart.BroadsideMicrostrip] = SymbolKind.MBCLine,
        [LineCalcPart.CoupledArray] = SymbolKind.MCLineN, [LineCalcPart.Curve] = SymbolKind.MCurve, [LineCalcPart.Taper] = SymbolKind.Mtaper,
        [LineCalcPart.RadialStub] = SymbolKind.MRadial, [LineCalcPart.Gap] = SymbolKind.MGap, [LineCalcPart.GroundedCoplanar] = SymbolKind.Cpwg,
        [LineCalcPart.Stripline] = SymbolKind.Slin, [LineCalcPart.OffsetStripline] = SymbolKind.Slin, [LineCalcPart.BroadsideStripline] = SymbolKind.BCLine,
        [LineCalcPart.Coplanar] = SymbolKind.Cpw, [LineCalcPart.Coaxial] = SymbolKind.Coax, [LineCalcPart.CoupledStripline] = SymbolKind.Sclin,
        [LineCalcPart.GroundedStripline] = SymbolKind.Gslin, [LineCalcPart.CoupledGroundedStripline] = SymbolKind.Gsclin,
        [LineCalcPart.CoupledGroundedCoplanar] = SymbolKind.Cpwgclin, [LineCalcPart.CoupledCoplanar] = SymbolKind.Cpwclin,
    };

    private static readonly HashSet<SymbolKind> Kinds = [.. Symbols.Values];

    /// <summary>The calculator has this part.</summary>
    public static bool Has(SymbolKind kind) => Kinds.Contains(kind);

    /// <summary>The calculator's box for a part's parameter.</summary>
    public static string Box(string parameter) => parameter switch { "Radius" => "R", "Di" => "W", "Do" => "D", _ => parameter };

    /// <summary>The part's parameter for a box, its dimensions and its substrate alike.</summary>
    public static string Parameter(SymbolKind kind, string box) => (box, kind) switch
    {
        ("R", SymbolKind.MCurve) => "Radius",
        ("W", SymbolKind.Coax) => "Di",
        ("D", SymbolKind.Coax) => "Do",
        ("Ha", _) when PlanarLineSubstrateInjection.IsStripline(kind) => "H1",
        ("Hb", _) when PlanarLineSubstrateInjection.IsStripline(kind) => "H2",
        _ => box,
    };
}

/// <summary>What a placed part is, in the calculator's boxes. Base SI, and degrees for an angle.</summary>
/// <param name="Own">The board boxes the instance sets for itself; the others are its technology's.</param>
/// <param name="Details">What is over its metal, and its roughness, etch and cut-out.</param>
/// <param name="Under">What is on the far side of its plane; null where the plane cannot be cut.</param>
/// <param name="Units">The unit each dimension is stated in.</param>
/// <param name="Dielectric">The material a cable names, and <paramref name="Conductor"/> its metal; empty where numbers are typed.</param>
/// <param name="FrequencyHz">Where an electrical length is stated; null for a part stated by its length.</param>
public sealed record LineInstanceReading(LineCalcPart Part, IReadOnlyDictionary<string, double> Physical, IReadOnlyDictionary<string, double> Board,
    IReadOnlySet<string> Own, LineBoardDetails Details, (double HMeters, double Er, double TanD, bool Plane, StackupLayer? Next)? Under,
    IReadOnlyDictionary<string, string> Units, bool FieldSolved, double? FrequencyHz, string Dielectric = "", string Conductor = "")
{
    public double? this[string box] => Physical.TryGetValue(box, out double p) ? p : Board.TryGetValue(box, out double b) ? b : null;
}

/// <summary>What a technology gives a line on one of its layers, in the calculator's boxes. Base SI.</summary>
/// <param name="Layer">The conductor the line's metal is on.</param>
public sealed record LineTechnologyBoard(string Layer, IReadOnlyDictionary<string, double> Board, LineBoardDetails Details);

/// <summary>The boxes to write back, as <see cref="LineInstanceReading"/> has them.</summary>
/// <param name="Units">The unit chosen for each dimension, for a row that has none yet.</param>
public sealed record LineInstanceEdit(LineCalcPart Part, IReadOnlyDictionary<string, double> Physical, IReadOnlyDictionary<string, double> Board,
    LineBoardDetails Details, bool FieldSolved, IReadOnlyDictionary<string, string> Units, string Dielectric = "", string Conductor = "");

/// <summary>
/// A placed line to the Line Calculator's boxes and back. The board read is the one a run gives the instance: its layer rows on its
/// technology, through the injections the extraction uses. Writing changes the rows whose boxes were changed and no others, and is
/// refused for a board that is not the instance's own.
/// </summary>
public static class LineInstance
{
    private const double Same = 1e-6;

    /// <summary>The board <paramref name="technology"/> gives a <paramref name="part"/> on <paramref name="layer"/>, as a run gives it to one
    /// placed there; null where it has no place for that line.</summary>
    /// <param name="layer">Null for the layer a new part takes.</param>
    public static LineTechnologyBoard? OnTechnology(Technology? technology, LineCalcPart part, string? layer = null)
    {
        var kind = LineCalcParts.Symbols[part];
        if (technology is null || kind == SymbolKind.Coax || LineFieldInjection.SignalOf(technology, kind, layer, null) is not { } signal
            || layer is not null && !signal.Equals(layer, StringComparison.OrdinalIgnoreCase)) return null;
        var probe = new EditableComponent { Symbol = kind, InstanceName = "X" };
        if (layer is not null) probe.Parameters.Add(new EditableParameter { Name = LineFieldInjection.LayerRows(kind).Signal, Expression = layer });
        var nominal = SchematicNominal.Of([]);
        if (BoardOf(probe, technology, nominal, null).Board is not { Count: > 0 } board) return null;
        bool planes = PlanarLineSubstrateInjection.IsStripline(kind);
        if (part == LineCalcPart.Stripline && !Near(board["H1"], board["H2"])) return null;   // the one off centre has it
        return new(signal, LineCalcElements.Of(part).Substrate.Where(b => b.Key != "F").ToDictionary(b => b.Key, b => b.Key switch
        {
            "T" when BroadsideSubstrateInjection.IsBroadsideKind(kind) => board["Ta"],
            "H" when planes => board["H1"] + board["H2"] + board["T"],
            "Offset" => 0,
            _ => board[LineCalcParts.Parameter(kind, b.Key)],
        }), DetailsOf(probe, technology, nominal, layer, null));
    }

    /// <summary>The layers of <paramref name="technology"/> a <paramref name="part"/> can be on, top first. One between two planes is a
    /// stripline's, and is offered to a line over one plane only where that is all there is.</summary>
    public static IReadOnlyList<string> LayersFor(Technology? technology, LineCalcPart part)
    {
        if (OnTechnology(technology, part) is not { } usual) return [];
        var kind = LineCalcParts.Symbols[part];
        bool onePlane = MicrostripSubstrateInjection.IsMicrostripKind(kind) || PlanarLineSubstrateInjection.TakesGroundReference(kind);
        return [.. technology!.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor && !l.IsGroundReference && OnTechnology(technology, part, l.Name) is not null
            && (l.Name == usual.Layer || !onePlane || SubstrateResolver.ResolveElectrical(technology, new(l.Name, null)).Substrate is { IsStripline: false }))
            .Select(l => l.Name).Distinct()];
    }

    /// <param name="part">The part to read it as; null for its own.</param>
    public static (LineInstanceReading? Reading, string? Refusal) Read(EditableComponent comp, SchematicEditModel model, LineCalcPart? part = null)
    {
        ArgumentNullException.ThrowIfNull(comp);
        ArgumentNullException.ThrowIfNull(model);
        string name = comp.InstanceName;
        var kind = comp.Symbol;
        if (!LineCalcParts.Has(kind)) return (null, $"{name} is not a part the Line Calculator has.");
        if (comp.Parameters.FirstOrDefault(p => p.Name.Contains('[') && p.Expression.Trim().Length > 0) is { } strip)
            return (null, $"{name} sets {strip.Name}. The Line Calculator has strips that are all alike.");

        var tech = SchematicTechnology.Of(model);
        var nominal = SchematicNominal.Of(model.Components);
        var (board, own, refusal) = BoardOf(comp, tech, nominal, model.SchematicDirectory);
        if (board is null) return (null, $"{name}: {refusal}.");

        double Of(string row) => board.TryGetValue(row, out double v) ? v : Fallback(kind, row);
        double t = kind is SymbolKind.BCLine or SymbolKind.MBCLine && board.TryGetValue("Ta", out double ta) ? ta : Of("T");
        bool planes = PlanarLineSubstrateInjection.IsStripline(kind);
        var chosen = part ?? (kind == SymbolKind.Slin
            ? Math.Abs(Of("H1") - Of("H2")) <= Same * Of("H1") ? LineCalcPart.Stripline : LineCalcPart.OffsetStripline
            : LineCalcParts.Symbols.First(s => s.Value == kind).Key);
        var element = LineCalcElements.Of(chosen);

        var shown = new Dictionary<string, double>();
        foreach (var box in element.Substrate.Where(b => b.Key != "F"))
            shown[box.Key] = box.Key switch
            {
                "T" => t,
                "H" when planes => Of("H1") + Of("H2") + t,
                "Offset" when planes => Math.Abs(Of("H1") - Of("H2")) <= Same * Of("H1") ? 0 : (Of("H2") - Of("H1")) / 2,
                _ => Of(LineCalcParts.Parameter(kind, box.Key)),
            };

        var physical = new Dictionary<string, double>();
        var units = new Dictionary<string, string>();
        double? stated = null;
        foreach (var box in element.Physical)
        {
            string row = LineCalcParts.Parameter(kind, box.Key);
            if (Row(comp, row) is { } p)
            {
                if (Value(p, nominal) is not { } v) return (null, $"{name}: {row} is {Said(p)}, which has no value here.");
                physical[box.Key] = box.Quantity == LineCalcQuantity.Angle ? v * 180 / Math.PI : v;
                units[box.Key] = p.Unit;
            }
            else if (row == "L" && LineEntryConversion.Applies(kind) && LineEntryConversion.IsElectrical(comp.Parameters))
            {
                var probe = Plain(comp, nominal, tech, model.SchematicDirectory);
                var (rows, why) = LineEntryConversion.Switch(probe, tech, 0);
                if (Row(rows, "L") is not { } l || Value(l, nominal) is not { } metres) return (null, why.Length > 0 ? why : $"{name}: E has no length here.");
                physical["L"] = metres;
                units["L"] = Row(comp, "W")?.Unit ?? "";
                stated = Row(comp, "F") is { } f ? Value(f, nominal) : 1e9;
            }
            else
            {
                var defaults = ComponentTypeRegistry.DefaultParameters(kind, 0).Where(x => x.Name == row).ToList();
                if (defaults.Count == 0) return (null, $"{name} has no {row}.");
                var d = defaults[0];
                if (nominal.Real(d.Expression, Unit(d.Unit)) is not { } v) return (null, $"{name} has no {row}.");
                physical[box.Key] = box.Quantity == LineCalcQuantity.Angle ? v * 180 / Math.PI : v;
                units[box.Key] = d.Unit;
            }
        }

        var (signalRow, groundRow) = LineFieldInjection.LayerRows(kind);
        string? signal = Layer(comp, signalRow), ground = Layer(comp, groundRow);
        return (new(chosen, physical, shown, own, DetailsOf(comp, tech, nominal, signal, ground),
            tech is not null && LineFieldInjection.HasCutout(kind) ? LineFieldInjection.UnderPlane(tech, signal, ground) : null,
            units, LineFieldInjection.IsOn(kind, Row(comp, LineFields.Parameter)?.Expression), stated,
            kind == SymbolKind.Coax ? CoaxMaterials.Named(comp, CoaxMaterials.Dielectric) ?? "" : "", kind == SymbolKind.Coax ? CoaxMaterials.Named(comp, CoaxMaterials.Conductor) ?? "" : ""), null);
    }

    /// <summary>
    /// <paramref name="live"/> with the edited boxes written into its rows: a new component, or why not. The component is null with no
    /// refusal when nothing was changed.
    /// </summary>
    /// <param name="opened">The instance as it was when <paramref name="loaded"/> was read from it: a row changed since then on both
    /// sides is refused.</param>
    /// <param name="loaded">What the boxes were filled from.</param>
    public static (EditableComponent? Component, string? Refusal) Write(EditableComponent live, EditableComponent opened, LineInstanceReading loaded,
        LineInstanceEdit edit, SchematicEditModel model)
    {
        ArgumentNullException.ThrowIfNull(edit);
        string name = live.InstanceName;
        var kind = LineCalcParts.Symbols[edit.Part];
        if (live.Symbol != opened.Symbol)
            return (null, $"{name} is now {ComponentTypeRegistry.DisplayName(live.Symbol)}. Open it again.");
        var tech = SchematicTechnology.Of(model);

        var result = live.Clone();
        foreach (var (k, v) in live.SwapRemembered) result.SwapRemembered[k] = v;
        bool changed = false;
        if (kind != live.Symbol)
        {
            if (!LineTypeSwap.IsSwappable(live) || !LineTypeSwap.KindsFor(live.Symbol).Contains(kind))
                return (null, $"{name} cannot become {ComponentTypeRegistry.DisplayName(kind)}: its pins differ.");
            var swap = LineTypeSwap.Swap(live, kind, SwapContext(model, edit.Physical.TryGetValue("G", out double gap) ? gap : null));
            if (swap.Component is not { } swapped) return (null, swap.Refusal);
            (result, changed) = (swapped, true);
        }

        var restated = new HashSet<string>();   // a material's numbers, now typed
        if (kind == SymbolKind.Coax)
            foreach (var (row, chosen, was) in new[] { (CoaxMaterials.Dielectric, edit.Dielectric, loaded.Dielectric), (CoaxMaterials.Conductor, edit.Conductor, loaded.Conductor) })
            {
                if (chosen == (CoaxMaterials.Named(result, row) ?? "") || loaded.Part == edit.Part && chosen == was) continue;
                result = CoaxMaterials.Choose(result, row, chosen);
                restated.UnionWith(CoaxMaterials.Replaces(row));
                changed = true;
            }

        var (now, why) = Read(result, model, edit.Part);
        if (now is null) return (null, why);
        var nominal = SchematicNominal.Of(model.Components);

        // The board first: a refusal there is about everything else in the window
        var strange = new List<string>();
        var element = LineCalcElements.Of(edit.Part);
        if (edit.Part == LineCalcPart.Stripline && Read(result, model, LineCalcPart.OffsetStripline).Reading is { } halves
            && Math.Abs(halves.Board["Ha"] - halves.Board["Hb"]) > Same * halves.Board["Ha"]
            && !Near(edit.Board.GetValueOrDefault("Offset"), now.Board["Offset"]))
            return (null, $"This schematic's strip is not centred. Choose {LineCalcElements.Of(LineCalcPart.OffsetStripline).Label}.");
        var ownBoard = new List<(string Box, double Value)>();
        foreach (var box in element.Substrate.Where(b => b.Key != "F" && edit.Board.ContainsKey(b.Key)))
        {
            // A named material's numbers are not the instance's rows
            if (now.Dielectric.Length > 0 && box.Key is "Er" or "TanD" || now.Conductor.Length > 0 && box.Key == "Sigma") continue;
            double typed = edit.Board[box.Key];
            if (Near(typed, now.Board[box.Key])) continue;
            if (now.Own.Contains(box.Key)) ownBoard.Add((box.Key, typed)); else strange.Add(box.Label.Split(',')[0]);
        }
        if (element.HasField && kind != SymbolKind.Coax) strange.AddRange(Differs(edit.Details, now.Details, now.Under));
        if (strange.Count > 0)
            return (null, $"{string.Join(", ", strange)}: not this schematic's substrate. Press Reset, or change the technology.");

        foreach (var (key, value) in edit.Physical.Where(p => p.Key != "L" || !LineEntryConversion.IsElectrical(result.Parameters)).Select(p => (p.Key, p.Value)).Concat(ownBoard))
        {
            if (Near(value, now[key] ?? double.NaN)) continue;
            // Moved on the schematic since, and left alone here
            if (kind == opened.Symbol && loaded.Part == edit.Part && !restated.Contains(key) && loaded[key] is { } was && Near(value, was)) continue;
            string row = LineCalcParts.Parameter(kind, key);
            if (key == "N") return (null, $"{name} cannot have another number of strips: its pins differ.");
            if (Set(row, value, element.Physical.Concat(element.Substrate).First(b => b.Key == key).Quantity) is { } refusal) return (null, refusal);
            changed = true;
        }

        if (kind == SymbolKind.Coax && !Near(edit.Details.Roughness, now.Details.Roughness))
        {
            if (edit.Details.RoughnessModel != LineBoardDetails.Bare.RoughnessModel) return (null, $"{name} takes an RMS roughness.");
            if (Row(result, MicrostripSubstrateInjection.RoughnessParameter) is null)
                result.Parameters.Add(new EditableParameter { Name = MicrostripSubstrateInjection.RoughnessParameter, Expression = "0", Unit = "um", Dimension = UnitDimension.Length });
            if (Set(MicrostripSubstrateInjection.RoughnessParameter, edit.Details.Roughness, LineCalcQuantity.Length) is { } refusal) return (null, refusal);
            changed = true;
        }

        if (ComponentTypeRegistry.HasFieldSwitch(kind))
        {
            // Switched on the schematic since, and left alone here
            bool solved = kind == opened.Symbol && edit.FieldSolved == loaded.FieldSolved ? now.FieldSolved : edit.FieldSolved;
            if (solved != now.FieldSolved)
            {
                result.Parameters.RemoveAll(p => p.Name == LineFields.Parameter || !solved && p.Name is LineFields.EtchParameter or LineFields.CutoutParameter);
                if (solved) result.Parameters.Add(new EditableParameter { Name = LineFields.Parameter, Expression = "yes" });
                changed = true;
            }
            if (solved)
                foreach (var (row, value, before, was) in new[]
                {
                    (LineFields.EtchParameter, edit.Details.Etch, now.Details.Etch, loaded.Details.Etch),
                    (LineFields.CutoutParameter, edit.Details.Cutout, now.Details.Cutout, loaded.Details.Cutout),
                })
                {
                    if (Near(value, before) || kind == opened.Symbol && Near(value, was) || row == LineFields.CutoutParameter && !LineFieldInjection.HasCutout(kind)) continue;
                    if (Set(row, value, LineCalcQuantity.Length) is { } refusal) return (null, refusal);
                    changed = true;
                }
        }

        // The copper is the line, and E at F is how its length is written: any change to the line restates it
        if (LineEntryConversion.Applies(kind) && LineEntryConversion.IsElectrical(result.Parameters) && edit.Physical.TryGetValue("L", out double length)
            && (changed || !Near(length, now.Physical["L"])))
        {
            var e = Row(result, "E")!;
            if (!IsPlain(e)) return (null, $"E is {Said(e)}. Change it in the schematic.");
            if (LineEntryConversion.AngleDegreesFor(Plain(result, nominal, tech, model.SchematicDirectory), tech, length) is not { } degrees)
                return (null, $"{name}: E cannot be worked out for this length.");
            (e.Expression, e.Unit) = (degrees, "deg");
            changed = true;
        }
        return (changed ? result : null, null);

        string? Set(string row, double value, LineCalcQuantity quantity)
        {
            var p = Row(result, row);
            if (p is not null && !IsPlain(p)) return $"{row} is {Said(p)}. Change it in the schematic.";
            // The schematic's row was changed too, to something else
            if (kind == opened.Symbol && Said(Row(live, row)) != Said(Row(opened, row)))
                return $"{row} was changed in the schematic too. Open {name} again.";
            if (p is null)
            {
                bool isLength = quantity == LineCalcQuantity.Length;
                string box = LineCalcParts.Box(row);
                p = new EditableParameter
                {
                    Name = row, Dimension = isLength ? UnitDimension.Length : UnitDimension.None,
                    Unit = isLength ? edit.Units.GetValueOrDefault(box) ?? Row(result, "W")?.Unit ?? "mm" : "",
                };
                result.Parameters.Add(p);
            }
            if (quantity == LineCalcQuantity.Angle) value *= Math.PI / 180;
            double scale = p.Unit.Length > 0 ? Core.Expressions.Units.Scale(UnitNormalizer.ToEngineUnit(p.Unit)) ?? 1 : 1;
            p.Expression = (value / scale).ToString("G6", CultureInfo.InvariantCulture);
            return null;
        }
    }

    public static LineTypeSwapContext SwapContext(SchematicEditModel model, double? gapMeters) =>
        new(SchematicTechnology.Of(model), LineTypeSwap.BenchTopFrequencyHz(model), GapMeters: gapMeters,
            AngleFrequencyHz: LineEntryConversion.ReferenceFrequencyHz(model));

    /// <summary>The board details that are the technology's and differ, as they are labelled.</summary>
    private static IEnumerable<string> Differs(LineBoardDetails a, LineBoardDetails b, (double HMeters, double Er, double TanD, bool Plane, StackupLayer? Next)? under)
    {
        if (a.Cover != b.Cover || a.Cover != LineCover.Air && !(Near(a.CoverH, b.CoverH) && Near(a.CoverEr, b.CoverEr) && Near(a.CoverTanD, b.CoverTanD)))
            yield return "Above the line";
        if (a.LowerH > 0 && !(a.Cutout > 0 && under is { } u && Near(a.LowerH, u.HMeters) && Near(a.LowerEr, u.Er) && Near(a.LowerTanD, u.TanD))) yield return "H2";
        if (a.Shield > 0) yield return "Shield";
        if (a.Plating.Count > 0) yield return "Finish";
        if (!Near(a.Roughness, b.Roughness) || a.Roughness > 0 && a.RoughnessModel != b.RoughnessModel) yield return "Roughness";
    }

    /// <summary>The substrate a run gives <paramref name="comp"/>, by the engine's names, and which of it is the instance's.</summary>
    private static (Dictionary<string, double>? Board, IReadOnlySet<string> Own, string? Refusal) BoardOf(EditableComponent comp, Technology? tech, SchematicNominal nominal, string? directory)
    {
        var kind = comp.Symbol;
        string? signal = Layer(comp, "SignalLayer"), ground = Layer(comp, "GroundReference");
        IReadOnlyList<Core.Design.ParameterAssignment> injected = [];
        if (BroadsideSubstrateInjection.IsBroadsideKind(kind)) injected = BroadsideSubstrateInjection.Build(tech, kind, comp.Parameters).Overrides;
        else if (MicrostripSubstrateInjection.IsMicrostripKind(kind)) injected = MicrostripSubstrateInjection.BuildOverrides(tech, out _, signal, ground);
        else if (PlanarLineSubstrateInjection.IsPlanarLineKind(kind))
        {
            var binding = PlanarLineSubstrateInjection.Build(tech, kind, signal, PlanarLineSubstrateInjection.TakesGroundReference(kind) ? ground : null);
            if (binding.Refusal is { } refusal) return (null, new HashSet<string>(), refusal);
            injected = binding.Overrides;
        }
        else if (kind == SymbolKind.Coax)
        {
            var (made, refusal) = CoaxMaterials.Build(comp, tech, directory);
            if (refusal is not null) return (null, new HashSet<string>(), refusal);
            injected = made;
        }

        var board = new Dictionary<string, double>();
        var own = new HashSet<string>();
        foreach (string row in new[] { "H", "H1", "H2", "Hs", "Ha", "Hb", "T", "Er", "TanD", "Sigma" })
            if (Row(comp, row) is { } p && p.Expression.Trim().Length > 0 && Value(p, nominal) is { } v)
            {
                board[row] = v;
                if (injected.All(i => i.Name != row)) own.Add(row switch { "H1" => "Ha", "H2" => "Hb", _ => row });
            }
        if (kind == SymbolKind.Coax) own.UnionWith(["Er", "TanD", "Sigma"]);
        foreach (var i in injected) board[i.Name] = double.Parse(i.Expression, CultureInfo.InvariantCulture);
        return (board, own, null);
    }

    /// <summary>What the model takes for a substrate nobody states.</summary>
    private static double Fallback(SymbolKind kind, string row) => (row, kind) switch
    {
        ("Er", SymbolKind.Coax) => CoaxialLineModel.DefaultEpsR,
        ("TanD", SymbolKind.Coax) => CoaxialLineModel.DefaultTanD,
        ("H", _) => ComponentModelFactory.DefaultSubstrateHMeters,
        ("H1" or "H2", _) => ComponentModelFactory.DefaultSubstrateHMeters / 2,
        ("T", SymbolKind.BCLine or SymbolKind.MBCLine) => ComponentModelFactory.DefaultBroadsideTMeters,
        ("T", _) => ComponentModelFactory.DefaultSubstrateTMeters,
        ("Er", _) => ComponentModelFactory.DefaultSubstrateEpsR,
        ("TanD", _) => ComponentModelFactory.DefaultSubstrateTanD,
        ("Sigma", _) => ComponentModelFactory.DefaultSubstrateSigmaSPerM,
        ("Hs", SymbolKind.BCLine) => ComponentModelFactory.DefaultBroadsideHsMeters,
        ("Hs", _) => ComponentModelFactory.DefaultMicrostripBroadsideHsMeters,
        ("Ha", _) => ComponentModelFactory.DefaultBroadsideHaMeters,
        ("Hb", SymbolKind.BCLine) => ComponentModelFactory.DefaultBroadsideHbMeters,
        _ => ComponentModelFactory.DefaultMicrostripBroadsideHbMeters,
    };

    private static LineBoardDetails DetailsOf(EditableComponent comp, Technology? tech, SchematicNominal nominal, string? signal, string? ground)
    {
        var kind = comp.Symbol;
        if (kind == SymbolKind.Coax)
            return LineBoardDetails.Bare with { Roughness = Row(comp, MicrostripSubstrateInjection.RoughnessParameter) is { } own ? Value(own, nominal) ?? 0 : 0 };
        var found = new Dictionary<string, double>();
        foreach (var p in comp.Parameters)
            if (Value(p, nominal) is { } v && (p.Name is MicrostripSubstrateInjection.RoughnessParameter || LineFieldInjection.IsFieldParameter(kind, p.Name)))
                found[p.Name] = v;
        foreach (var i in LineFieldInjection.Build(tech, kind, signal, ground, found.ContainsKey))
            found[i.Name] = double.Parse(i.Expression, CultureInfo.InvariantCulture);
        double Of(string key) => found.GetValueOrDefault(key);
        var d = LineBoardDetails.Bare with { Roughness = Of(MicrostripSubstrateInjection.RoughnessParameter), Etch = Of(LineFields.EtchParameter), Cutout = Of(LineFields.CutoutParameter) };
        return Of("MaskH") > 0 ? d with { Cover = LineCover.SolderMask, CoverH = Of("MaskH"), CoverEr = Of("MaskEr"), CoverTanD = Of("MaskTanD") }
            : Of("CoverH") > 0 ? d with { Cover = LineCover.Dielectric, CoverH = Of("CoverH"), CoverEr = Of("CoverEr"), CoverTanD = Of("CoverTanD") } : d;
    }

    // ── rows ────────────────────────────────────────────────────────────────────────────────────

    private static bool Near(double a, double b) => Math.Abs(a - b) <= Same * Math.Max(Math.Abs(a), Math.Abs(b));

    private static EditableParameter? Row(EditableComponent comp, string name) => Row(comp.Parameters, name);
    private static EditableParameter? Row(IEnumerable<EditableParameter>? rows, string name) => rows?.FirstOrDefault(p => p.Name == name);

    private static string? Unit(string unit) => UnitNormalizer.ToEngineUnit(unit) is { Length: > 0 } u ? u : null;
    private static double? Value(EditableParameter p, SchematicNominal nominal) => nominal.Real(p.Expression, Unit(p.Unit));
    private static bool IsPlain(EditableParameter p) => p.Expression.Trim().Length == 0 || NumericText.TryParseDouble(p.Expression.Trim(), out _);
    private static string Said(EditableParameter? p) => p is null ? "" : (p.Expression.Trim() + " " + p.Unit).Trim();
    private static string? Layer(EditableComponent comp, string name) => Row(comp, name)?.Expression.Trim().Trim('"') is { Length: > 0 } s ? s : null;

    /// <summary>A copy whose numbers are plain, for what reads no variables.</summary>
    private static EditableComponent Plain(EditableComponent comp, SchematicNominal nominal, Technology? tech, string? directory)
    {
        var plain = comp.Symbol == SymbolKind.Coax && CoaxMaterials.InNumbers(comp, tech, directory).Component is { } numbers ? numbers : comp.Clone();
        foreach (var p in plain.Parameters)
            if (!IsPlain(p) && p.Dimension != UnitDimension.None && Value(p, nominal) is { } v)
                (p.Expression, p.Unit) = (v.ToString("R", CultureInfo.InvariantCulture), "");
        return plain;
    }
}
