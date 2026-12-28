// brief-port-width-planar-and-c3d R-pw1-4/5 — a .c3d keeps up with its placed layouts' ports.
//
// A .c3d's ports are its own records (a placed cell's port shapes are never read), made once when the view was created
// from the layout. A Width or "Use edge width" edit on the layout afterwards changes what a 3D run of the layout builds and
// not what the .c3d has. So: on open and whenever a placed layout changes, every port label is translated again in
// memory (C3dHierarchy.PortsFromLayouts, the creation path's own translation) and a record out of step with its label is
// REPORTED, once per difference — never rewritten, since a .c3d port may have been edited by hand on purpose. Update
// Ports from Layout is the one undoable write.

using CircuitRF.Design.Layout;
using CircuitRF.Design.ThreeD;
using CircuitRF.Ui.Viewer3D;

namespace CircuitRF.Ui.ThreeD;

public sealed partial class C3dEditorViewModel
{
    /// <summary>The placed layouts' stamps when their ports were last checked; a check runs again only when one moves.</summary>
    private string? _layoutPortStamp;

    /// <summary>The stale-port messages already posted, so one is said once while it stands.</summary>
    private HashSet<string> _postedStalePorts = new(StringComparer.Ordinal);

    /// <summary>R-pw1-4 — the stale ports found by the last check (for the menu state and the tests).</summary>
    public IReadOnlyList<C3dStalePort> StaleLayoutPorts { get; private set; } = [];

    /// <summary>Raised when a check has finished (tests wait on it).</summary>
    public event Action? LayoutPortsChecked;

    /// <summary>The open EM setups naming a layout this view places that have unsaved edits, by file name. Set by the workspace.</summary>
    public Func<IReadOnlyList<string>>? UnsavedSetupFiles { get; set; }

    private string LayoutPortStamp()
    {
        string baseDir = Path.GetDirectoryName(FilePath)!;
        var parts = new List<string>();
        foreach (var inst in Document.Instances.Where(i => i.View == C3dInstanceView.Layout))
            if (CircuitRF.Design.Workspace.ExternalCellRef.ResolveCellDir(inst.CellRef, baseDir) is { } dir &&
                C3dHierarchy.ViewFile(dir, C3dInstanceView.Layout) is { } clay)
                parts.Add($"{inst.Name}@{inst.Placement.Origin}:{clay}={Stamp(clay) ?? "-"}");
        return string.Join("|", parts);
    }

    /// <summary>R-pw1-4 — translate every placed layout's port labels again, off the UI thread, when a layout has changed
    /// since the last check; then report each record that no longer matches.</summary>
    private void CheckLayoutPorts()
    {
        if (CanPopOut || Document.Ports.Count == 0) return;
        string stamp = LayoutPortStamp();
        if (stamp.Length == 0 || stamp == _layoutPortStamp) return;
        _layoutPortStamp = stamp;
        var shallow = new C3dDocument { DbuPerMicron = Document.DbuPerMicron, Instances = [.. Document.Instances], Ports = [.. Document.Ports] };
        string path = FilePath;
        string? cws = _workspaceCws();
        // A cache of its own: this runs off the UI thread, beside the elaborator's.
        Task.Run(() =>
        {
            try { return C3dHierarchy.PortsFromLayouts(shallow, path, cws, null); }
            catch (Exception) { return null; }
        }).ContinueWith(t => _post(() => ReportStalePorts(t.Result)), TaskScheduler.Default);
    }

    private void ReportStalePorts(C3dLayoutPorts? translated)
    {
        StaleLayoutPorts = translated is null ? [] : C3dHierarchy.StalePorts(Document, translated);
        var now = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in StaleLayoutPorts)
        {
            string text = StalePortSentence(s);
            now.Add(text);
            if (!_postedStalePorts.Contains(text)) PostMessage?.Invoke(text, true);
        }
        _postedStalePorts = now;
        // A refused port's row says when it is out of step, which is usually why it is refused.
        if (_recordsView is not null) RebuildRecordsTree();
        LayoutPortsChecked?.Invoke();
    }

    private string StalePortSentence(C3dStalePort s)
    {
        string Len(long dbu) => LayoutUnits.Format(dbu, DisplayUnit, Document.DbuPerMicron) + " " + LayoutUnits.Suffix(DisplayUnit);
        string By(int sign)
        {
            string Num(long dbu) => LayoutUnits.Format(sign * dbu, DisplayUnit, Document.DbuPerMicron);
            var axes = new[] { ("X", s.Moved.X), ("Y", s.Moved.Y), ("Z", s.Moved.Z) }.Where(a => a.Item2 != 0).Select(a => $"{a.Item1} {Num(a.Item2)}");
            return string.Join(", ", axes) + " " + LayoutUnits.Suffix(DisplayUnit);
        }
        if (s.DeembedUm is { } d)
        {
            string Um(double um) => Len((long)Math.Round(um * Document.DbuPerMicron));
            return $"Port {s.Number} of '{Path.GetFileName(FilePath)}' has a De-embed distance of {Um(d.Here)}, and the layout gives it {Um(d.Layout)} now. " +
                   "Right-click the port's row in the object tree ▸ Update Ports from Layout to take it; nothing is changed until then.";
        }
        bool moved = s.Moved != default;
        // Moving the port is no cure when the whole layout slid away from what this view draws round it: the instance is what to move.
        string back = moved ? $"If all of {s.Translated.Instance} moved, move it by {By(-1)} to line it up with this view again. Otherwise right-click" : "Right-click";
        string widths = s.SinceTaken
            ? (s.OldWidthDbu == s.NewWidthDbu
                ? (moved ? $"the label has moved by {By(1)} since the port was taken from it"
                         : "the label's sheet has changed since the port was taken from it")
                : $"the label was {Len(s.OldWidthDbu)} wide when the port was taken from it and is {Len(s.NewWidthDbu)} now")
            : s.OldWidthDbu == s.NewWidthDbu
                ? $"both {Len(s.OldWidthDbu)} wide, in a different place"
                : $"{Len(s.OldWidthDbu)} wide here and {Len(s.NewWidthDbu)} as the layout builds it now";
        return $"Port {s.Number} of '{Path.GetFileName(FilePath)}' no longer matches its layout's {(s.Translated.Pin is { } pin ? $"pad {pin}" : "port label")}: {(s.Translated.Pin is null ? widths : widths.Replace("the label", "the pad"))}. " +
               $"{back} the port's row in the object tree, its instance, or the view ▸ Update Ports from Layout to update the port; " +
               "nothing is changed until then.";
    }

    /// <summary>
    /// Update Ports from Layout as a menu item — on a placed layout's instance, on a port taken from a layout, and on the view's
    /// menu while a port is out of step. A port out of step is often refused (its sheet no longer lies on the conductors the
    /// layout moved) and then has nothing in the view to click: the item must be reachable without selecting it.
    /// </summary>
    private Viewer3DMenuItem UpdatePortsFromLayoutItem()
        => new("Update Ports from Layout", () => UpdatePortsFromLayout(),
               Tip: (StaleLayoutPorts.Count > 0
                        ? $"{(StaleLayoutPorts.Count == 1 ? "Port " + StaleLayoutPorts[0].Number + " no longer matches" : $"Ports {string.Join(", ", StaleLayoutPorts.Select(p => p.Number))} no longer match")} the layout. "
                        : "") +
                    "Move this view's ports with the placed layouts' port labels, and add any label that has no port. A size or type you set here is kept. Undoable.");

    /// <summary>
    /// R-pw1-5 — Update Ports from Layout (<see cref="C3dHierarchy.UpdatePorts"/>), as one undo entry: each record that
    /// stands for a placed layout's label takes its sheet; a label nothing stands for is added, at the next free number when
    /// its own is taken (a second placed layout's port 1), and the renumbering is said in the Messages panel. Records no
    /// label stands for are left alone. A layout no 3D setup names is translated with a default driven setup (R-pw1-6).
    /// </summary>
    public string UpdatePortsFromLayout()
    {
        // Designer round 36 — the ports are translated with each .cem as saved, so an unsaved Return would silently not count.
        if (UnsavedSetupFiles?.Invoke() is { Count: > 0 } unsaved)
            PostMessage?.Invoke($"Ports were taken from {string.Join(", ", unsaved)} as saved; it has unsaved changes. " +
                                "Save it and update the ports again to use them.", true);
        var translated = C3dHierarchy.PortsFromLayouts(Document, FilePath, _workspaceCws(), _technologies);
        C3dPortUpdate? update = null;
        ChangeRecords("Update ports from layout", d => update = C3dHierarchy.UpdatePorts(d, translated));
        // The notes say what a label's own sheet is, which is news only when a port took one.
        if (update!.Added.Count > 0 || update.Updated.Count > update.Kept.Count)
            foreach (string note in translated.Notes) PostMessage?.Invoke(note, false);
        if (translated.LeftOut.Count > 0)
            PostMessage?.Invoke(C3dHierarchy.PortsLeftOutSentence(translated.LeftOut), true);
        _layoutPortStamp = null;
        _postedStalePorts.Clear();
        StaleLayoutPorts = [];
        string said = update.Describe();
        if (update.Added.Any(a => a.Number != a.From.LayoutNumber)) PostMessage?.Invoke(said, false);
        StatusMessage = said;
        return said;
    }
}
