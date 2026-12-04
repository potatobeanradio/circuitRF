using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Schematic;

namespace CircuitRF.Ui.Commands.Schematic;

/// <summary>
/// Pastes a set of schematic objects (components, wires, canvas objects).
/// Name collisions are resolved at construction time: any pasted component whose instance
/// name already exists in the model is renamed to the next available name for its type prefix.
/// When <paramref name="sourceGridSize"/> differs from the model's GridSize, connection points
/// are snapped to the destination P and a warning is posted via <paramref name="messageSink"/>.
/// Undo removes them; Redo re-adds them with the same (already-resolved, already-snapped) positions.
/// </summary>
internal sealed class SchematicPasteCommand : IUiCommand
{
    private readonly SchematicEditModel               _model;
    private readonly List<EditableComponent>          _comps;
    private readonly List<EditableWire>               _wires;
    private readonly List<EditableCanvasObject>       _cobjs;
    private readonly List<EditableNetLabel>           _netLabels;
    private readonly Action<IEnumerable<string>>?     _reselect;

    public string Description => "Paste";

    /// <param name="sourceGridSize">
    /// The connection grid P of the source design. Pass 0 (default) to skip cross-grid handling.
    /// When non-zero and different from <paramref name="model"/>.GridSize, connection points are
    /// snapped to the destination P and a warning is posted.
    /// </param>
    /// <param name="netLabels">Net labels anchored to <paramref name="wires"/> — a pasted drawing keeps
    /// its net names (RFin, VDD…) rather than arriving as anonymous wires — and free-standing ones, which name the pin
    /// they sit on.</param>
    public SchematicPasteCommand(
        SchematicEditModel model,
        IEnumerable<EditableComponent>    comps,
        IEnumerable<EditableWire>         wires,
        IEnumerable<EditableCanvasObject> cobjs,
        Action<IEnumerable<string>>?      reselect = null,
        double sourceGridSize = 0,
        IMessageSink? messageSink = null,
        IEnumerable<EditableNetLabel>? netLabels = null)
    {
        _model    = model;
        _comps    = ResolveNums(model, ResolveNames(model, comps.ToList()));
        _wires    = wires.ToList();
        _cobjs    = cobjs.ToList();
        _reselect = reselect;

        // A label anchored to a wire comes only with its wire: a name with no wire under it names nothing. A free-standing
        // one names the pin it sits on, and comes as it is.
        var pastedWireIds = _wires.Select(w => w.Id).ToHashSet();
        _netLabels = (netLabels ?? []).Where(n => !n.IsAnchored || pastedWireIds.Contains(n.OwnerWireId)).ToList();

        if (sourceGridSize > 0 && Math.Abs(sourceGridSize - model.GridSize) > 1e-9)
            SnapToDestGrid(model.GridSize, model.AuthorGridSize, sourceGridSize, messageSink);
    }

    public void Execute()
    {
        _model.Components.AddRange(_comps);
        _model.Wires.AddRange(_wires);
        _model.CanvasObjects.AddRange(_cobjs);
        _model.NetLabels.AddRange(_netLabels);
        _model.NotifyChanged();

        var ids = _comps.Select(c => c.Id)
            .Concat(_wires.Select(w => w.Id))
            .Concat(_cobjs.Select(o => o.Id));
        _reselect?.Invoke(ids);
    }

    public void Undo()
    {
        foreach (var c in _comps) _model.Components.Remove(c);
        foreach (var w in _wires) _model.Wires.Remove(w);
        foreach (var o in _cobjs) _model.CanvasObjects.Remove(o);
        foreach (var n in _netLabels) _model.NetLabels.Remove(n);
        _model.NotifyChanged();
    }

    // ── Cross-grid snap (§5) ─────────────────────────────────────────────────

    /// <summary>
    /// Snaps all pasted connection points (component origins, wire vertices) to P_dst so they land
    /// exactly on the destination connection grid. Canvas objects snap to the fine author grid p_dst.
    /// Preserves intra-group coincidence: independently rounding each point to P_dst keeps two points
    /// coincident iff they were in the same P_dst cell before snapping.
    /// </summary>
    private void SnapToDestGrid(double pDst, double pAuthor, double pSrc, IMessageSink? sink)
    {
        static double Snap(double v, double p) => Math.Round(v / p) * p;

        foreach (var c in _comps)
        {
            c.X = Snap(c.X, pDst);
            c.Y = Snap(c.Y, pDst);
        }
        foreach (var w in _wires)
            for (int i = 0; i < w.Points.Count; i++)
                w.Points[i] = (Snap(w.Points[i].X, pDst), Snap(w.Points[i].Y, pDst));
        foreach (var o in _cobjs) o.MoveTo(Snap(o.X, pAuthor), Snap(o.Y, pAuthor));
        foreach (var n in _netLabels.Where(n => !n.IsAnchored))
        {
            n.X = Snap(n.X, pDst);
            n.Y = Snap(n.Y, pDst);
        }

        // Post-snap R7 validation: all connection points must be on P_dst (should always pass).
        bool offGrid = false;
        double eps = 1e-6;
        foreach (var c in _comps)
        {
            if (Math.Abs(c.X / pDst - Math.Round(c.X / pDst)) > eps ||
                Math.Abs(c.Y / pDst - Math.Round(c.Y / pDst)) > eps) { offGrid = true; break; }
        }
        if (!offGrid)
            foreach (var w in _wires)
                foreach (var (px, py) in w.Points)
                    if (Math.Abs(px / pDst - Math.Round(px / pDst)) > eps ||
                        Math.Abs(py / pDst - Math.Round(py / pDst)) > eps) { offGrid = true; break; }

        if (offGrid)
            sink?.Warning($"Paste: some points could not be snapped exactly to grid {pDst} — verify connections.");
        else
            sink?.Warning($"Pasted content was created on a {pSrc}-unit grid; " +
                          $"this schematic uses {pDst}. Pins were snapped to this schematic's grid — verify connections.");
    }

    // ── Name-collision resolution ─────────────────────────────────────────────

    /// <summary>
    /// For each pasted component whose instance name already exists in the model, assigns
    /// the next available name for its type prefix. Components that don't collide keep their
    /// original names. The taken-name set is updated incrementally so components within the
    /// same paste batch don't collide with each other either.
    /// </summary>
    private static List<EditableComponent> ResolveNames(
        SchematicEditModel model, List<EditableComponent> comps)
    {
        var taken = new HashSet<string>(model.Components.Select(c => c.InstanceName));
        foreach (var comp in comps)
        {
            if (!taken.Contains(comp.InstanceName))
            {
                taken.Add(comp.InstanceName);
                continue;
            }
            // A cell instance is numbered from the library's own stated Reference prefix, exactly as
            // placing one is — a pasted U1 becomes U2, not the generic X2.
            string prefix = comp.CellRef is { Length: > 0 }
                ? CellReferenceDesignator.PrefixFor(comp)
                : ComponentTypeRegistry.InstancePrefix(comp.Symbol);
            comp.InstanceName = SchematicEditModel.NextAvailableName(taken, prefix);
            taken.Add(comp.InstanceName);
        }
        return comps;
    }

    /// <summary>
    /// For each pasted component that <see cref="ComponentTypeRegistry.OwnsUniquePortNum"/> (Term/
    /// TermG/P1Tone today) whose Num collides with an existing component, reassigns to the lowest
    /// unused positive integer. Pasted components in the same batch are checked against each other
    /// too so they stay unique. Routes through the shared registry predicate (docs/sonnet-briefs/
    /// brief-misc-termg-units-technologies.md §1) rather than a hand-maintained local list — a
    /// bare <c>SymbolKind.Term</c>-only test here was the exact bug: TermG paste never got renumbered.
    /// </summary>
    private static List<EditableComponent> ResolveNums(
        SchematicEditModel model, List<EditableComponent> comps)
    {
        var pastedIds = comps.Select(c => c.Id).ToHashSet();
        var usedNums  = new HashSet<int>(
            model.Components
                .Where(c => ComponentTypeRegistry.OwnsUniquePortNum(c.Symbol) && !pastedIds.Contains(c.Id))
                .Select(c => c.Parameters.FirstOrDefault(p => p.Name == "Num")?.Expression)
                .Where(e => e is not null && int.TryParse(e, out _))
                .Select(e => int.Parse(e!)));

        foreach (var comp in comps)
        {
            if (!ComponentTypeRegistry.OwnsUniquePortNum(comp.Symbol)) continue;
            var numParam = comp.Parameters.FirstOrDefault(p => p.Name == "Num");
            if (numParam is null || !int.TryParse(numParam.Expression, out int num)) continue;
            if (!usedNums.Contains(num)) { usedNums.Add(num); continue; }

            int next = 1;
            while (usedNums.Contains(next)) next++;
            numParam.Expression = next.ToString();
            usedNums.Add(next);
        }
        return comps;
    }
}
