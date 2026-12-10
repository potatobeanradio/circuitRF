// Right-click ▸ Plot Field and ▸ Plot Temperature on whatever is selected, in the view and on the object tree's rows: an object
// takes the field on every face it has, saved as ONE entry (object/*) so it still covers the object after an edit changes its
// faces; a face takes it alone. Several selected are one gesture and one undo entry: it adds what is not shown yet, or, when
// everything picked is already shown, takes it all off. A single face keeps its own items (Fields.cs, Thermal.cs), the sheet's
// side choice among them, and they come here too.
//
// Plot Temperature reads the active setup when it is thermal. With an EM setup active it reads a thermal setup that has a result —
// the one a drawn temperature plot reads, else the one run last — and pins the plot to it, so the temperatures are a right-click
// away without switching setups; the active setup is left as it is.
//
// A bond wire's temperature is the run's T(s) along it, not a mesh face's: a temperature plot that names a wire colours the
// wires it names and no other (FieldSurfacePlot.Temperature), so picking wires and Plot Temperature shows those wires alone.

using CircuitRF.Design.Thermal;
using CircuitRF.Design.ThreeD;
using CircuitRF.Render.Scene3D;
using CircuitRF.Render.Scene3D.Edit;
using CircuitRF.Ui.Viewer3D;

namespace CircuitRF.Ui.ThreeD;

/// <summary>What a plot gesture names: face <see cref="Face"/> of scene object <see cref="Object"/>, or (Face −1) every face of
/// it; on a sheet the side, +1 top, −1 bottom, 0 none.</summary>
public readonly record struct PlotTarget(uint Object, int Face, int Side = 0);

public sealed partial class C3dEditorViewModel
{
    /// <summary>An object a field can be shown on: not a port, a boundary's tint, an excitation or the air box; a temperature also
    /// not the air, which the thermal run does not solve.</summary>
    private static bool Plottable(Scene3DObject o, bool temperature)
        => o.Kind is not (Scene3DKind.Port or Scene3DKind.Boundary or Scene3DKind.Excitation) && BoxFaceOf(o) is null &&
           !(temperature && o.Kind == Scene3DKind.Air);

    /// <summary>The drawn Faces plot a gesture of this kind extends: the focused one when it takes it, else the first that does. A
    /// temperature joins a plot only when that plot reads <paramref name="setup"/>'s run (<see cref="TemperaturePlotSetup"/>): a
    /// face added to a plot pinned to another setup would paint that setup's result.</summary>
    private C3dFieldPlot? FacesPlotFor(bool temperature, string? setup = null)
    {
        bool Takes(C3dFieldPlot t) => t is { On: C3dFieldPlotOn.Faces } && t.IsTemperature == temperature &&
                                      (!temperature || (t.Setup ?? ActiveSetupDisplayName) == setup);
        return VisibleFieldPlot is { } focused && Takes(focused) ? focused : VisibleFieldPlots.FirstOrDefault(Takes);
    }

    /// <summary>
    /// The thermal setup a right-click Plot Temperature reads, and why it cannot add (null when it can): the active setup when it
    /// is thermal; otherwise the thermal setup a drawn temperature plot reads, else the one whose run left a temperature field
    /// last. Setup is null only when no thermal setup has a run to read or a plot drawn.
    /// </summary>
    internal (string? Setup, string? Refusal) TemperaturePlotSetup()
    {
        if (ActiveSetup is { IsThermal: true }) return (ActiveSetupDisplayName, PlotTemperatureRefusal());
        var thermal = C3dSetups.Read(Document).Where(s => s.Setup is { IsThermal: true }).ToList();
        var drawn = thermal.FirstOrDefault(s => VisibleFieldPlots.Any(p => p.IsTemperature && p.Setup == s.Name));
        var chosen = drawn ?? thermal.Where(s => TemperatureWritten(s.Setup!) is not null).MaxBy(s => TemperatureWritten(s.Setup!)!.Value);
        if (chosen is null)
            return (null, thermal.Count == 0 ? "Plot Temperature reads a thermal run: this view has no thermal setup."
                                             : "There is no thermal result: run a thermal setup first (Simulate ▸ Run).");
        if (TemperatureWritten(chosen.Setup!) is null) return (chosen.Name, $"There is no thermal result for '{chosen.Name}': run it first (Simulate ▸ Run).");
        return (chosen.Name, StaleText(C3dSetups.ForRun(chosen.Setup!, RunPath), chosen.Name) is null ? null
            : $"The thermal result of '{chosen.Name}' is stale — the model has changed since it was run. Run it again to plot it.");
    }

    /// <summary>When thermal setup <paramref name="s"/>'s run wrote its temperature field, or null when it has none.</summary>
    private DateTime? TemperatureWritten(EmSetup s)
        => RunDirectoriesOf(C3dSetups.ForRun(s, RunPath)).FirstOrDefault() is { } dir && Path.Combine(ThermalFieldFiles.Folder(dir), ThermalFieldFiles.Problem + ".pvd") is var pvd
           && File.Exists(pvd) ? File.GetLastWriteTimeUtc(pvd) : null;

    /// <summary>" from 'T1'" when a temperature gesture reads a setup other than the active one, else "".</summary>
    private string FromSetup(string? setup) => setup is not null && setup != ActiveSetupDisplayName ? $" from '{setup}'" : "";

    private static C3dFieldSide SideOf(int side) => side switch { 1 => C3dFieldSide.Top, -1 => C3dFieldSide.Bottom, _ => C3dFieldSide.None };

    /// <summary>Every face name <paramref name="o"/> has now.</summary>
    private static List<string> FaceNamesOf(Scene3DObject o) => [.. Enumerable.Range(0, Math.Max(o.FaceNames.Count, 1)).Select(o.FaceName)];

    /// <summary>Whether <paramref name="p"/> already shows <paramref name="t"/>: the face on the side asked, or every face of the
    /// object (by its own entry, or each face listed).</summary>
    private static bool Shows(C3dFieldPlot? p, Scene3DObject o, PlotTarget t)
    {
        if (p is null) return false;
        if (p.Faces.Any(f => f.IsWholeObject && f.Parts.Object == o.Name)) return true;
        if (t.Face < 0) return FaceNamesOf(o).All(n => p.Faces.Any(f => f.Face == $"{o.Name}/{n}"));
        string key = FaceKey(o, t.Face);
        return p.Faces.Any(f => f.Face == key && f.Side == SideOf(t.Side));
    }

    /// <summary>
    /// Plot Field (<paramref name="temperature"/> false) or Plot Temperature on <paramref name="targets"/>: what is not shown yet
    /// is added to the drawn Faces plot of that kind, or, when every target is already shown, all of them are taken off it; with
    /// no such plot drawn a new Faces plot is made with them. One undo entry. Taking off is always allowed: a stale result must not
    /// pin its paint on.
    /// </summary>
    public string? PlotOn(IReadOnlyList<PlotTarget> targets, bool temperature)
    {
        var picked = targets.Distinct()
            .Select(t => (T: t, O: Viewer.Scene.Object(t.Object)))
            .Where(x => x.O is { } o && Plottable(o, temperature))
            .Select(x => (x.T, O: x.O!)).ToList();
        if (picked.Count == 0) return targets.Count == 1 && targets[0].Face >= 0 ? "There is no face under the cursor." : "Nothing selected can show a field.";
        var (setup, why) = temperature ? TemperaturePlotSetup() : (null, PlotFieldRefusal());
        var plot = FacesPlotFor(temperature, setup);
        bool off = picked.All(x => Shows(plot, x.O, x.T));
        if (!off && why is not null) return why;
        string what = PlotTargetsText(picked.Select(x => (x.O, x.T)).ToList());
        if (plot is null)
        {
            AddFieldPlot(temperature, p =>
            {
                p.On = C3dFieldPlotOn.Faces;
                p.Faces = [];
                Add(p);
            }, select: false, setup: setup);
            return null;
        }
        SetFieldPlot(plot.Name, off ? $"Take {what} off {plot.Name}" : $"Plot on {what}", p => { if (off) Remove(p); else Add(p); });
        return null;

        void Add(C3dFieldPlot p)
        {
            foreach (var (t, o) in picked)
            {
                if (t.Face < 0)
                {
                    p.Faces.RemoveAll(f => f.Parts.Object == o.Name);
                    p.Faces.Add(C3dFieldPlotFace.Whole(o.Name));
                    continue;
                }
                if (p.Faces.Any(f => f.IsWholeObject && f.Parts.Object == o.Name)) continue;
                var entry = new C3dFieldPlotFace { Face = FaceKey(o, t.Face), Side = SideOf(t.Side) };
                int at = p.Faces.FindIndex(f => f.Face == entry.Face);
                if (at >= 0) p.Faces[at] = entry;                       // the other side of a sheet
                else p.Faces.Add(entry);
            }
        }

        void Remove(C3dFieldPlot p)
        {
            foreach (var (t, o) in picked)
            {
                if (t.Face < 0) { p.Faces.RemoveAll(f => f.Parts.Object == o.Name); continue; }
                string key = FaceKey(o, t.Face);
                int at = p.Faces.FindIndex(f => f.Face == key);
                if (at >= 0) { p.Faces.RemoveAt(at); continue; }
                // one face off an object shown whole: every other face of it stays
                int whole = p.Faces.FindIndex(f => f.IsWholeObject && f.Parts.Object == o.Name);
                if (whole < 0) continue;
                p.Faces.RemoveAt(whole);
                p.Faces.InsertRange(whole, FaceNamesOf(o).Where(n => $"{o.Name}/{n}" != key).Select(n => new C3dFieldPlotFace { Face = $"{o.Name}/{n}" }));
            }
        }
    }

    /// <summary>The targets as a sentence names them: <c>'w3'</c>, <c>'w3/top'</c>, <c>3 objects</c>, <c>2 faces</c>.</summary>
    private static string PlotTargetsText(IReadOnlyList<(Scene3DObject O, PlotTarget T)> picked)
    {
        if (picked.Count == 1) return picked[0].T.Face < 0 ? $"'{picked[0].O.Name}'" : $"'{FaceKey(picked[0].O, picked[0].T.Face)}'";
        int objects = picked.Count(x => x.T.Face < 0), faces = picked.Count - objects;
        return string.Join(" and ", new[] { Count(objects, "object"), Count(faces, "face") }.Where(s => s.Length > 0));
        static string Count(int n, string noun) => n == 0 ? "" : $"{n} {noun}{(n == 1 ? "" : "s")}";
    }

    /// <summary>The selection as plot targets: each selected face in face mode, otherwise each selected object, whole.</summary>
    private List<PlotTarget> SelectionPlotTargets()
    {
        bool faces = Viewer.SelectMode == Scene3DSelectMode.Face;
        return [.. Viewer.Selection.Select(s => new PlotTarget(s.Object, faces && s.Face >= 0 ? s.Face : -1)).Distinct()];
    }

    /// <summary>The view's menu on a selection: Plot Field and Plot Temperature for every selected object or face. A single face
    /// is left to its own items, which also choose a sheet's side.</summary>
    private IEnumerable<Viewer3DMenuItem> SelectionPlotMenuItems()
    {
        if (Viewer.SelectMode == Scene3DSelectMode.Face && Viewer.Selection is [{ Face: >= 0 }]) return [];
        return PlotMenuItems(SelectionPlotTargets());
    }

    /// <summary>The object tree's row: its objects, whole.</summary>
    private IEnumerable<Viewer3DMenuItem> TreePlotMenuItems(C3dTreeItem item)
    {
        if (item.IsAirBox || item.Kind is FieldPlotKind or FaceImageKind or PlaneWaveKind or LumpedElementKind or HeatSourceKind or ProbeKind
            or MeshRegionKind or ThermalBoundaryKindName or EffectiveBlockKind or SymmetryPlaneKind or PhantomLayerKind
            or "Port" or TerminalKind or "Boundary")
            return [];
        return PlotMenuItems([.. SceneObjectsOfNode(item).Select(o => new PlotTarget(o.Id, -1))]);
    }

    private List<Viewer3DMenuItem> PlotMenuItems(IReadOnlyList<PlotTarget> targets)
    {
        var items = new List<Viewer3DMenuItem>();
        foreach (bool temperature in (bool[])[false, true])
        {
            var picked = targets.Select(t => (T: t, O: Viewer.Scene.Object(t.Object)))
                .Where(x => x.O is { } o && Plottable(o, temperature)).Select(x => (O: x.O!, x.T)).ToList();
            if (picked.Count == 0) continue;
            var (setup, why) = temperature ? TemperaturePlotSetup() : (null, PlotFieldRefusal());
            var plot = FacesPlotFor(temperature, setup);
            bool shown = picked.All(x => Shows(plot, x.O, x.T));
            string what = PlotTargetsText(picked), field = temperature ? "temperature" + FromSetup(setup) : "field shown";
            var list = picked.Select(x => x.T).ToList();
            items.Add(new Viewer3DMenuItem((shown ? "✓ " : "") + (temperature ? "Plot Temperature" : "Plot Field"),
                () => Report(PlotOn(list, temperature)), Enabled: why is null || shown,
                Tip: shown ? $"Take the {(temperature ? "temperature" : "field")} off {what}."
                           : why ?? $"The {field} on {what}{(picked.Any(x => x.T.Face < 0) ? ", every face" : "")}; again to take it off."));
        }
        return items;
    }
}
