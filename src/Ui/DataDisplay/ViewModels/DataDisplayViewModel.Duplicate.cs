// ================================================================
//  DataDisplayViewModel.Duplicate.cs  —  Alt-drag duplicates, as in the schematic
//
//  Alt held during a drag of plots or controls leaves them where they are and lands a copy where
//  they are dropped. The copy is made by the paste path — the same JSON a Copy writes, pasted at
//  the drag's offset — so a duplicate takes new marker names, new control names and new ids
//  exactly as a Copy then Paste would, in one undo step, without touching the clipboard.
// ================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using CircuitRF.Ui.DataDisplay;

namespace CircuitRF.Ui.DataDisplay.ViewModels;

public partial class DataDisplayViewModel
{
    /// <summary>True while the drag in progress is a duplicate: Alt is down, the selection is back where it started,
    /// and <see cref="DuplicateGhostRects"/> shows where the copy will land.</summary>
    public bool DuplicateDragArmed { get; private set; }

    /// <summary>Where the copy lands, as an offset from the originals in logical units.</summary>
    internal (double DX, double DY) DuplicateDragOffset { get; private set; }

    /// <summary>Is there anything an Alt drag would copy: a selected plot or control.</summary>
    internal bool HasDuplicableSelection => _plots.Any(p => p.IsSelected) || _controls.Any(c => c.IsSelected);

    /// <summary>The duplicate a drag made, once its copy is on the canvas — for a caller that has to wait for it.</summary>
    internal Task? LastDuplicate { get; private set; }

    private void SetDuplicateDragArmed(bool armed, double dx, double dy)
    {
        var offset = armed ? (dx, dy) : (0, 0);
        if (armed == DuplicateDragArmed && offset == DuplicateDragOffset) return;
        DuplicateDragOffset = offset;
        DuplicateDragArmed = armed;
        OnPropertyChanged(nameof(DuplicateDragArmed));
    }

    /// <summary>Where each copy would land, on screen: the selected plots' cards and controls, moved by the offset.</summary>
    internal IEnumerable<Rect> DuplicateGhostRects()
    {
        if (!DuplicateDragArmed) yield break;
        double zoom = ZoomLevel > 0 ? ZoomLevel : 1.0;
        var shift = new Vector(DuplicateDragOffset.DX * zoom, DuplicateDragOffset.DY * zoom);
        foreach (var p in _plots.Where(p => p.IsSelected)) yield return PlotHitRect(p).Translate(shift);
        foreach (var c in _controls.Where(c => c.IsSelected))
            yield return new Rect(c.ViewLeft, c.ViewTop, c.ViewWidth, c.ViewHeight).Translate(shift);
    }

    /// <summary>Ends an armed duplicate: the selected plots and controls are copied as Copy writes them and pasted at the
    /// drag's offset. A drop back where it started copies nothing.</summary>
    private void CommitDuplicateDrag()
    {
        if (!DuplicateDragArmed) return;
        var (dx, dy) = DuplicateDragOffset;
        SetDuplicateDragArmed(false, 0, 0);
        if (dx == 0 && dy == 0) return;

        var plots = _plots.Where(p => p.IsSelected).ToList();
        var controls = _controls.Where(c => c.IsSelected).Select(c => c.Model).ToList();
        if (plots.Count == 0 && controls.Count == 0) return;
        // Taken now, before anything changes: the paste below is asynchronous.
        var json = PlotExporter.BuildContainersJson(plots, null, controls);
        var config = JsonSerializer.Deserialize<DataDisplayConfig>(json, JsonOpts);
        if (config is null) return;
        Gesture.Note("display.duplicate", $"{plots.Count} plot(s), {controls.Count} control(s)");
        LastDuplicate = PasteWithUndoAsync(config, useDisplaySource: false, dx, dy);
    }

    /// <summary>
    /// Puts <paramref name="config"/>'s plots, annotations and controls on this display, moved by
    /// (<paramref name="offsetX"/>, <paramref name="offsetY"/>), as one undo step: new marker and control names where theirs
    /// are taken, new ids. What was pasted is selected. Paste, a template's tab and an Alt-drag duplicate all come here.
    /// </summary>
    internal async Task PasteWithUndoAsync(DataDisplayConfig config, bool useDisplaySource, double offsetX, double offsetY)
    {
        var added = await PasteFromConfigAsync(config, useDisplaySource, offsetX, offsetY);
        var commands = new List<IUndoableCommand>();
        if (added.Count > 0) commands.Add(new PasteCommand(added, this));
        if (config.Annotations is { } annotations)
            foreach (var annotation in annotations)
            {
                var command = new AddAnnotationCommand(this, Annotations.Count, AnnotationRenderer.Translate(annotation, offsetX, offsetY));
                command.Execute();
                commands.Add(command);
            }
        // Pasted controls are new controls: a fresh id each, a name of their own where theirs is taken — across every tab of
        // the document, since a control's name is the document's — and the lock they were copied with (brief-ddl-5 R-ddl5-9).
        var pastedControls = new List<ControlContainerViewModel>();
        if (config.Controls is { } controls)
        {
            var taken = (DocumentDisplaysProvider?.Invoke() ?? [this]).SelectMany(d => d.Controls).Select(c => c.Model).ToList();
            foreach (var model in controls)
            {
                var copy = model.Clone();
                copy.Id = Guid.NewGuid().ToString("D");
                if (taken.Any(c => c.Name == copy.Name)) copy.Name = DisplayControl.NextName(copy.KindName, taken);
                copy.Left += offsetX; copy.Top += offsetY;
                taken.Add(copy);
                var vm = new ControlContainerViewModel(copy, this);
                var command = new AddControlCommand(this, Controls.Count, vm);
                command.Execute();
                commands.Add(command);
                pastedControls.Add(vm);
            }
        }
        if (commands.Count > 0) UndoRedo.Push(new CompositeCommand(commands));
        // What was pasted is what is selected, on top — as a pasted plot is — so the next drag moves the copy, not the
        // original under it.
        if (pastedControls.Count > 0)
        {
            if (added.Count == 0) SelectOnly(pastedControls[0]);
            else                  ToggleSelect(pastedControls[0]);
            foreach (var vm in pastedControls.Skip(1)) ToggleSelect(vm);
        }
    }
}
