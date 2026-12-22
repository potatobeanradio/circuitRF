using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CircuitRF.Core.Design;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CircuitRF.Ui.ViewModels;

/// <summary>One choice of the Solver row: the key the directive carries, what the box shows, and whether it can be picked.</summary>
public sealed partial class SolverChoice(string key, string label, string tooltip, bool enabled) : ObservableObject
{
    public string Key { get; } = key;
    [ObservableProperty] private string _label = label;
    [ObservableProperty] private string _tooltip = tooltip;
    [ObservableProperty] private bool _isEnabled = enabled;
    public override string ToString() => Label;
}

/// <summary>
/// The Solver row of an analysis card (brief VCK-3 R-vck3-2; docs/design/vacask-and-snp2le.md V-4).
///
/// <para><b>The row appears only where it can mean something:</b> when at least one external solver that runs this analysis type
/// is discovered, <b>or</b> the bench already names one. With neither there is no row and no space reserved for one — the card is
/// exactly what it was before external solvers. Its choices are circuitRF (the key <c>native</c>) and each discovered solver that runs the type, labelled with
/// its version, the tooltip naming its program's path; it follows discovery live. A bench that names a solver that is not found
/// keeps <c>transient.md</c> D2's behaviour: the row shown, the value kept (never rewritten to native) and greyed, the note beneath
/// saying where to install it, and its run refused.</para>
///
/// <para>The choices list is changed in place when discovery answers, and the selection re-assigned after it in the same code path: the
/// box clears a selection its items no longer contain, and writes <c>null</c> back, which is ignored here.</para>
/// </summary>
public sealed partial class SolverRowViewModel : ObservableObject
{
    private readonly string[] _external;
    private readonly Dictionary<string, SolverChoice> _choices = new(StringComparer.Ordinal);
    private readonly Action _changed;

    /// <param name="external">The external solvers this analysis type can use, in the order they are listed.</param>
    public SolverRowViewModel(params string[] external)
    {
        _external = external;
        _choices[Analysis.SolverNative] = new SolverChoice(Analysis.SolverNative, Name(Analysis.SolverNative), "circuitRF's own engine", true);
        foreach (var s in external) _choices[s] = new SolverChoice(s, s, "", false);
        _changed = Refresh;
        if (external.Contains(Analysis.SolverNgspice)) NgspiceAvailability.Subscribe(_changed);
        if (external.Contains(Analysis.SolverVacask)) VacaskAvailability.Subscribe(_changed);
        Rebuild();
    }

    /// <summary>The choices the box lists: circuitRF, each discovered solver, and a solver the bench names that is not found.</summary>
    public ObservableCollection<SolverChoice> Choices { get; } = [];

    /// <summary>The bench's value, kept verbatim: <c>native</c>, <c>ngspice</c> or <c>vacask</c> (anything else is shown as it is).</summary>
    [ObservableProperty] private string _selected = Analysis.SolverNative;

    private SolverChoice? _selectedChoice;
    /// <summary>The box's selected item.</summary>
    public SolverChoice? SelectedChoice
    {
        get => _selectedChoice;
        set
        {
            if (value is null) return;   // the box clearing itself while its items are replaced
            if (!SetProperty(ref _selectedChoice, value)) return;
            _preferred = null;           // the user has chosen: a late discovery answer no longer decides
            Selected = value.Key;
        }
    }

    /// <summary>Which of the solvers this row can name is discovered right now.</summary>
    public bool Available(string solver) => solver switch
    {
        Analysis.SolverNgspice => NgspiceAvailability.Current is not null,
        Analysis.SolverVacask => VacaskAvailability.Current is not null,
        _ => true,
    };

    private bool Known(string solver) => solver switch
    {
        Analysis.SolverNgspice => NgspiceAvailability.Known,
        Analysis.SolverVacask => VacaskAvailability.Known,
        _ => true,
    };

    private string Path(string solver) => solver switch
    {
        Analysis.SolverNgspice => NgspiceAvailability.Current?.Path ?? "",
        Analysis.SolverVacask => VacaskAvailability.Current?.Path ?? "",
        _ => "",
    };

    private string Version(string solver) => solver switch
    {
        Analysis.SolverNgspice => NgspiceAvailability.Current?.Version ?? "",
        Analysis.SolverVacask => VacaskAvailability.Current?.Version ?? "",
        _ => "",
    };

    /// <summary>What a solver is called on screen. The key a file carries for circuitRF's own engine stays <c>native</c>.</summary>
    public static string Name(string solver) => solver switch
    {
        Analysis.SolverNative => "circuitRF",
        Analysis.SolverVacask => "VACASK",
        _ => solver,
    };

    /// <summary>The row is shown: some solver is discovered, or the bench names one.</summary>
    public bool IsVisible => Selected != Analysis.SolverNative || _external.Any(Available);

    /// <summary>The bench names a solver that is not found: the box shows that value greyed.</summary>
    public bool Greyed => Selected != Analysis.SolverNative && _external.Contains(Selected) && !Available(Selected) && Known(Selected);

    /// <summary>The line under the box: empty unless the bench names a solver that is not found (its space kept, so nothing below
    /// moves).</summary>
    public string Note => Greyed ? $"No usable {Name(Selected)} was found: install it, or name yours, in Settings ▸ Solvers." : "";

    /// <summary>The note's tooltip: the whole sentence with the install verb, or none.</summary>
    public string? NoteTip => Greyed
        ? $"No usable {Name(Selected)} was found. Install it, or name the one you have, in Settings ▸ Solvers; headless: circuitrf solver install {Selected}. "
          + $"Until then a run with Solver={Selected} is refused, never run by circuitRF."
        : null;

    partial void OnSelectedChanged(string? oldValue, string newValue)
    {
        Rebuild();
        // Auto Convert Touchstone is about converting: where the solver reads the file itself there is nothing to convert, and nothing to refuse
        bool wasRead = ReadsTouchstone && oldValue == Analysis.SolverNgspice;
        if (IsNew && (oldValue == Analysis.SolverNative || FileIsRead || wasRead))
            SnpAs = !IsExternal || FileIsRead || AutoConvertTouchstone() ? "" : Analysis.SnpAsRefuse;
        else if (!FileIsRead && SnpAs.Trim().Equals(Analysis.SnpAsFile, StringComparison.OrdinalIgnoreCase)) SnpAs = "";
        TouchstoneOffered();
        OnPropertyChanged(nameof(IsExternal));
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(Greyed));
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(NoteTip));
    }

    // ── Touchstone (brief VCK-7) ─────────────────────────────────────────

    /// <summary>What Settings ▸ Solvers ▸ Auto Convert Touchstone says. A test gives its own.</summary>
    public Func<bool> AutoConvertTouchstone { get; set; } = () => Theming.AppPreferencesIo.Load().AutoConvertTouchstone;

    /// <summary>A card being added, not one opened from a bench: only then does Auto Convert Touchstone decide what it starts with.</summary>
    public bool IsNew { get; set; }

    /// <summary>The preferred solver a new card is still waiting to take: discovery has not said yet whether it is installed.</summary>
    private string? _preferred;

    /// <summary>Makes this the row of a card being added, starting on <paramref name="preferred"/> (<see cref="CircuitSolverPreference"/>)
    /// when this analysis type can use it and it is installed, else on circuitRF. Discovery answers off the UI thread, so the first card of
    /// a session may take it a moment after it opens, unless the user has picked a solver by then.</summary>
    public void StartNew(string preferred)
    {
        IsNew = true;
        _preferred = _external.Contains(preferred) ? preferred : null;
        TakePreferred();
    }

    private void TakePreferred()
    {
        if (_preferred is not { } preferred || !Known(preferred)) return;
        _preferred = null;
        if (Available(preferred)) Selected = preferred;
    }

    /// <summary>An external solver is chosen: the Touchstone row applies.</summary>
    public bool IsExternal => Selected != Analysis.SolverNative;

    /// <summary>The analysis type is one ngspice reads a Touchstone file itself in (<see cref="Analysis.ReadsTouchstone"/>): any but a transient.</summary>
    public bool ReadsTouchstone { get; init; }

    private bool FileIsRead => ReadsTouchstone && Selected == Analysis.SolverNgspice;

    /// <summary>The values <c>SnpAs</c> takes with the solver chosen, in the row's order. Changed in place, and the selection said again after it.</summary>
    public ObservableCollection<string> TouchstoneChoices { get; } = [Analysis.SnpAsSnp2le, Analysis.SnpAsFit, Analysis.SnpAsRefuse];

    private void TouchstoneOffered()
    {
        bool has = TouchstoneChoices[0] == Analysis.SnpAsFile;
        if (FileIsRead && !has) TouchstoneChoices.Insert(0, Analysis.SnpAsFile);
        else if (!FileIsRead && has) TouchstoneChoices.RemoveAt(0);
        TouchstoneChanged();
    }

    /// <summary>The bench's <c>SnpAs</c>, verbatim; blank when it does not state one.</summary>
    [ObservableProperty] private string _snpAs = "";

    /// <summary>What an unstated <c>SnpAs</c> means here: fit on a transient whose Fit is yes, else snp2le; where the solver reads the file
    /// itself, the file.</summary>
    [ObservableProperty] private string _snpAsUnstated = Analysis.SnpAsSnp2le;

    /// <summary>The <c>SnpAs</c> the card writes: none with the native solver, which refuses one.</summary>
    public string SnpAsKey => IsExternal ? SnpAs.Trim() : "";

    /// <summary>The row's value: the one stated, else what unstated means.</summary>
    public string? Touchstone
    {
        get => SnpAs.Trim() is { Length: > 0 } stated ? TouchstoneChoices.FirstOrDefault(v => v.Equals(stated, StringComparison.OrdinalIgnoreCase)) : Unstated;
        set { if (value is not null && value != Touchstone) SnpAs = value == Unstated ? "" : value; }
    }

    private string Unstated => FileIsRead ? Analysis.SnpAsFile : SnpAsUnstated;

    public string TouchstoneNote => Touchstone switch
    {
        Analysis.SnpAsFile => "ngspice reads each file itself. It makes no noise.",
        Analysis.SnpAsSnp2le => "A lumped model of each file, noise included. Needs the snp2le plugin.",
        Analysis.SnpAsFit => "circuitRF's own fit of each file. It makes no noise.",
        Analysis.SnpAsRefuse => "The run stops and names the S-parameter blocks.",
        _ => $"'{SnpAs}' is not a value the run takes.",
    };

    partial void OnSnpAsChanged(string value) => TouchstoneChanged();
    partial void OnSnpAsUnstatedChanged(string value) => TouchstoneChanged();
    private void TouchstoneChanged()
    {
        OnPropertyChanged(nameof(Touchstone));
        OnPropertyChanged(nameof(TouchstoneNote));
    }

    private void Refresh()
    {
        Rebuild();
        TakePreferred();
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(Greyed));
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(NoteTip));
    }

    private void Rebuild()
    {
        foreach (var s in _external)
        {
            var c = _choices[s];
            bool found = Available(s);
            c.IsEnabled = found;
            c.Label = found ? $"{Name(s)} {Version(s)}" : Name(s);
            c.Tooltip = found
                ? $"{Name(s)} {Version(s)}, at {Path(s)}: the bench is written as a deck and solved by {Name(s)}"
                : $"No usable {Name(s)} was found. Install it, or name the one you have, in Settings ▸ Solvers. Until then a run with Solver={s} is refused.";
        }
        var want = new List<SolverChoice> { _choices[Analysis.SolverNative] };
        foreach (var s in _external) if (Available(s) || Selected == s) want.Add(_choices[s]);
        // a value the card does not know (hand-written) is shown as written, so saving the card does not rewrite it
        if (!_choices.ContainsKey(Selected)) want.Add(_choices[Selected] = new SolverChoice(Selected, Selected, "", false));
        // in place: the box loses its selection when the selected item is taken out, and putting the same one back does not restore it
        for (int i = Choices.Count - 1; i >= 0; i--) if (!want.Contains(Choices[i])) Choices.RemoveAt(i);
        for (int i = 0; i < want.Count; i++) if (i >= Choices.Count || !ReferenceEquals(Choices[i], want[i])) Choices.Insert(i, want[i]);
        // the selection goes in AFTER the items, in this same code path
        var pick = _choices.TryGetValue(Selected, out var sel) ? sel : _choices[Analysis.SolverNative];
        if (!ReferenceEquals(_selectedChoice, pick)) { _selectedChoice = pick; OnPropertyChanged(nameof(SelectedChoice)); }
    }
}
