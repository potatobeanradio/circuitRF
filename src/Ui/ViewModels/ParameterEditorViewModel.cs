using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RfCore;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Devices.External;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Design.Modeling;
using CircuitRF.Core.Expressions;
using CircuitRF.Ui.Commands;
using CircuitRF.Ui.Commands.Schematic;
using CircuitRF.Ui.Schematic;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// Reusable VM for the parameter editor — hosted both in the Properties inspector
/// (via SetContext, tracks selection) and in the double-click dialog (via SetTargetDirect,
/// targets one specific component).
/// </summary>
public sealed partial class ParameterEditorViewModel : ObservableObject
{
    private SchematicViewModel? _schematicVm;
    private EditableComponent?  _target;
    private bool                _isRefreshing;
    private bool                _isApplyingSort;

    // ── Undo/Redo — delegate to the target schematic's own stack ─────────────
    // The Parameter Editor has NO independent stack.  These commands act on
    // _schematicVm.UndoRedo so that parameter edits are undoable via the owning
    // schematic (whether the editor is embedded or open as a dialog).

    public IRelayCommand UndoCommand { get; }
    public IRelayCommand RedoCommand { get; }

    private UndoRedoStack? _hookedStack;

    // ── Add / Remove group commands (user-extensible component types only) ────

    public IRelayCommand AddGroupCommand       { get; }
    public IRelayCommand RemoveTopGroupCommand { get; }

    private bool _canRemoveTopGroup;
    public  bool  CanRemoveTopGroup => _canRemoveTopGroup;
    /// <summary>False when the part's count allows no more rows: every strip of an MCLINN has its own width and gap.</summary>
    public  bool  CanAddGroup { get; private set; }
    /// <summary>What the "+" adds, in its tooltip.</summary>
    public  string AddGroupTip => _target?.Symbol switch
    {
        SymbolKind.MCLineN or SymbolKind.Mcla => "Give the next strip its own width and gap",
        SymbolKind.Combiner                   => "Give the next path its own loss and phase",
        _                                     => "Add parameter group",
    };

    // ── MKlopf entry-mode switch (Z1/Z2 <-> W1/W2, L <-> F3db) ────────────────

    public IRelayCommand ToggleMklopfImpedanceEntryCommand { get; }
    public IRelayCommand ToggleMklopfLengthEntryCommand    { get; }

    public ParameterEditorViewModel()
    {
        // A library cell's estimates follow what is TYPED, before the row commits (ParameterEditorViewModel.MmicReadout.cs).
        Rows.CollectionChanged += (_, e) =>
        {
            foreach (var row in e.NewItems?.OfType<ParameterRowViewModel>() ?? []) row.PropertyChanged += OnRowStagedForEstimates;
            foreach (var row in e.OldItems?.OfType<ParameterRowViewModel>() ?? []) row.PropertyChanged -= OnRowStagedForEstimates;
        };
        UndoCommand = new RelayCommand(
            () => _schematicVm?.UndoRedo.Undo(),
            () => _schematicVm?.UndoRedo.CanUndo ?? false);
        RedoCommand = new RelayCommand(
            () => _schematicVm?.UndoRedo.Redo(),
            () => _schematicVm?.UndoRedo.CanRedo ?? false);

        AddGroupCommand       = new RelayCommand(AddGroup);
        RemoveTopGroupCommand = new RelayCommand(RemoveTopGroup, () => _canRemoveTopGroup);
        PickSnpFileCommand    = new AsyncRelayCommand(PickFileAsync);
        ShowSnpFileCommand    = new AsyncRelayCommand(RevealSnpFileAsync,
            () => !string.IsNullOrWhiteSpace(SnpFilePath));
        // Preview opens the file in the S-Parameter Viewer. Enabled once the chosen file is there.
        PreviewSnpFileCommand = new RelayCommand(PreviewSnpFile, () => ResolvedSnpFile() is not null);
        OpenCvEditorCommand   = new AsyncRelayCommand(OpenCvEditorAsync);
        PickSpiceModelFileCommand = new AsyncRelayCommand(PickSpiceModelFileAsync);
        ShowSpiceModelFileCommand = new AsyncRelayCommand(RevealSpiceModelFileAsync,
            () => !string.IsNullOrWhiteSpace(SpiceModelFilePath));

        EditMicrostripTechnologyCommand = new RelayCommand(
            () => { if (SelectedMicrostripTechnology is { } t) OpenTechnologyFile?.Invoke(t.Path); },
            () => CanEditMicrostripTechnology);

        ToggleMklopfImpedanceEntryCommand = new RelayCommand(ToggleMklopfImpedanceEntry, () => IsMklopfTarget);
        ToggleMklopfLengthEntryCommand    = new RelayCommand(ToggleMklopfLengthEntry,    () => IsMklopfTarget);
        InitVendorPartCommands();
    }

    // Subscribe/unsubscribe PropertyChanged on the target schematic's stack so
    // that UndoCommand.CanExecute stays in sync as edits are made.
    private void HookSchematicStack(SchematicViewModel? vm)
    {
        if (_hookedStack is not null)
            _hookedStack.PropertyChanged -= OnSchematicStackChanged;

        _hookedStack = vm?.UndoRedo;

        if (_hookedStack is not null)
            _hookedStack.PropertyChanged += OnSchematicStackChanged;

        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    private void OnSchematicStackChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(UndoRedoStack.CanUndo)) UndoCommand.NotifyCanExecuteChanged();
        if (e.PropertyName is nameof(UndoRedoStack.CanRedo)) RedoCommand.NotifyCanExecuteChanged();
    }

    // ── Empty / non-empty state ────────────────────────────────────────────────

    [ObservableProperty] private bool   _isEmptyState = true;
    [ObservableProperty] private string _emptyMessage = "Select a component to edit its parameters.";

    public bool IsNotEmptyState => !IsEmptyState;
    partial void OnIsEmptyStateChanged(bool oldValue, bool newValue)
    {
        OnPropertyChanged(nameof(IsNotEmptyState));
        OnPropertyChanged(nameof(ShowFootprintRow));
        OnPropertyChanged(nameof(ShowNoiseRow));
        OnPropertyChanged(nameof(ShowStepRow));
        OnPropertyChanged(nameof(ShowOpenEndRow));
        OnPropertyChanged(nameof(ShowFieldSolveRow));
    }

    // ── Noise switch (brief NZ-1) ─────────────────────────────────────────────

    /// <summary>The Noise row: a check box in the part's own parameter list, on the kinds the noise analysis can make
    /// noisy (<see cref="ComponentTypeRegistry.HasNoiseSwitch"/>).</summary>
    public bool ShowNoiseRow => IsNotEmptyState && _target is not null && HasNoiseRow(_target);

    /// <summary>Whether a part gets the Noise row: a kind the registry names, or an instance of a cell, which the switch quiets
    /// whole (a kit's native part around an external model, or any subcircuit).</summary>
    private static bool HasNoiseRow(EditableComponent comp) =>
        ComponentTypeRegistry.HasNoiseSwitch(comp.Symbol) || comp.CellRef is { Length: > 0 };

    /// <summary>The row's default when the part says nothing (<see cref="ComponentTypeRegistry.NoiseSwitchDefault"/>): ticked
    /// on a part, unticked on a source with an impedance.</summary>
    private bool NoiseDefault => _target is null || ComponentTypeRegistry.NoiseSwitchDefault(_target.Symbol);

    /// <summary>What the box does, for this kind: a part's noise switched off, or a source's impedance switched on.</summary>
    public string NoiseRowTip => NoiseDefault
        ? "Ticked: the part is as noisy as its model (thermal at its own temperature when passive). Unticked: Noise=no, and the noise analysis gives it no noise."
        : "Ticked: Noise=yes, and an envelope run with thermal noise makes this source's impedance thermal at its own temperature (Temp, else the ambient). Unticked: the source is noiseless, as the noise analyses take it.";

    /// <summary>
    /// Ticked: the part is as noisy as its model, which is the default. Unticked: <c>Noise=no</c>. A control rather than a
    /// text row for <c>OpVars</c>' reason: two states, and no expression usefully written in it.
    /// </summary>
    [ObservableProperty] private bool _partNoise = true;

    /// <summary>The row's display box: draw <c>Noise = …</c> on the symbol. Off by default, as on any row.</summary>
    [ObservableProperty] private bool _showNoiseLabel;

    partial void OnPartNoiseChanged(bool oldValue, bool newValue) => WriteNoiseParameter();
    partial void OnShowNoiseLabelChanged(bool oldValue, bool newValue) => WriteNoiseParameter();

    /// <summary>
    /// The two boxes as the instance's <c>Noise</c> parameter. The kind's default (<see cref="NoiseDefault"/>) not displayed
    /// writes nothing, so a part nobody touched carries no key; anything else is <c>Noise=yes|no</c> with the display box
    /// as its show-on-schematic flag.
    /// </summary>
    private void WriteNoiseParameter()
    {
        if (_isRefreshing || _target is null || _schematicVm is null) return;
        var updated = _target.Parameters.Select(p => p.Clone())
                             .Where(p => !p.Name.Equals(ComponentTypeRegistry.NoiseParameter, StringComparison.OrdinalIgnoreCase))
                             .ToList();
        if (PartNoise != NoiseDefault || ShowNoiseLabel)
            updated.Add(new EditableParameter
            {
                Name = ComponentTypeRegistry.NoiseParameter, Expression = PartNoise ? "yes" : "no", ShowOnSchematic = ShowNoiseLabel,
            });
        _schematicVm.Execute(new SetParametersCommand(_schematicVm.EditModel, _target, updated));
    }

    /// <summary>The box from the instance, the elaborator's own reading: on a part unticked only on a recognisable no, on a
    /// source ticked only on a recognisable yes.</summary>
    private void RefreshNoiseRow()
    {
        OnPropertyChanged(nameof(ShowNoiseRow));
        if (_target is null) return;
        var param = _target.Parameters
                           .FirstOrDefault(p => p.Name.Equals(ComponentTypeRegistry.NoiseParameter, StringComparison.OrdinalIgnoreCase));
        string raw = (param?.Expression ?? "").Trim().Trim('"');
        bool off = raw.Equals("no", StringComparison.OrdinalIgnoreCase) || raw.Equals("false", StringComparison.OrdinalIgnoreCase)
                || raw.Equals("off", StringComparison.OrdinalIgnoreCase) || raw == "0";
        bool on = raw.Equals("yes", StringComparison.OrdinalIgnoreCase) || raw.Equals("true", StringComparison.OrdinalIgnoreCase)
               || raw.Equals("on", StringComparison.OrdinalIgnoreCase) || raw == "1";
        OnPropertyChanged(nameof(NoiseRowTip));
        bool was = _isRefreshing;
        _isRefreshing = true;
        PartNoise = NoiseDefault ? !off : on;
        ShowNoiseLabel = param?.ShowOnSchematic ?? false;
        _isRefreshing = was;
    }

    // ── Width-step switch ─────────────────────────────────────────────────────

    /// <summary>The Step row: a check box on the microstrip parts the elaborator puts width steps between
    /// (<see cref="ComponentTypeRegistry.HasStepSwitch"/>).</summary>
    public bool ShowStepRow => IsNotEmptyState && _target is not null && ComponentTypeRegistry.HasStepSwitch(_target.Symbol);

    /// <summary>Ticked: the default, a step where this part meets a microstrip part of another width that leaves its own
    /// ticked too. Unticked: <c>Step=no</c>.</summary>
    [ObservableProperty] private bool _partStep = true;

    /// <summary>The row's display box: draw <c>Step = no</c> on the symbol. Off by default, as on any row.</summary>
    [ObservableProperty] private bool _showStepLabel;

    partial void OnPartStepChanged(bool oldValue, bool newValue) => WriteStepParameter();
    partial void OnShowStepLabelChanged(bool oldValue, bool newValue) => WriteStepParameter();

    /// <summary>The Open end row: a check box on the microstrip parts whose free ends take an open end
    /// (<see cref="ComponentTypeRegistry.HasOpenEndSwitch"/>).</summary>
    public bool ShowOpenEndRow => IsNotEmptyState && _target is not null && ComponentTypeRegistry.HasOpenEndSwitch(_target.Symbol);

    /// <summary>Ticked: the default, an open end on each of this part's unconnected pins. Unticked: <c>OpenEnd=no</c>.</summary>
    [ObservableProperty] private bool _partOpenEnd = true;

    /// <summary>The row's display box: draw <c>OpenEnd = no</c> on the symbol.</summary>
    [ObservableProperty] private bool _showOpenEndLabel;

    partial void OnPartOpenEndChanged(bool oldValue, bool newValue)
        => WriteMicrostripSwitch(ComponentTypeRegistry.OpenEndParameter, PartOpenEnd, ShowOpenEndLabel);
    partial void OnShowOpenEndLabelChanged(bool oldValue, bool newValue)
        => WriteMicrostripSwitch(ComponentTypeRegistry.OpenEndParameter, PartOpenEnd, ShowOpenEndLabel);

    /// <summary>The Field solver row: a check box on the lines whose cross-section can be solved
    /// (<see cref="ComponentTypeRegistry.HasFieldSwitch"/>).</summary>
    public bool ShowFieldSolveRow => IsNotEmptyState && _target is not null && ComponentTypeRegistry.HasFieldSwitch(_target.Symbol);

    /// <summary>Ticked: <c>FieldSolve=yes</c>, and <c>Etch</c> and <c>Cutout</c> rows to fill in. Unticked, the default: the part's formula, with none of them.</summary>
    [ObservableProperty] private bool _partFieldSolve;

    /// <summary>The row's display box: draw <c>FieldSolve = yes</c> on the symbol.</summary>
    [ObservableProperty] private bool _showFieldSolveLabel;

    partial void OnPartFieldSolveChanged(bool oldValue, bool newValue) => WriteFieldSolve();
    partial void OnShowFieldSolveLabelChanged(bool oldValue, bool newValue) => WriteFieldSolve();

    private void WriteFieldSolve()
    {
        if (_isRefreshing || _target is null || _schematicVm is null) return;
        var updated = _target.Parameters.Select(p => p.Clone())
                             .Where(p => !p.Name.Equals(ComponentTypeRegistry.FieldSolveParameter, StringComparison.OrdinalIgnoreCase)
                                         && (PartFieldSolve || p.Name is not (LineFields.EtchParameter or LineFields.CutoutParameter))).ToList();
        if (PartFieldSolve || ShowFieldSolveLabel)
            updated.Add(new EditableParameter { Name = ComponentTypeRegistry.FieldSolveParameter, Expression = PartFieldSolve ? "yes" : "no", ShowOnSchematic = ShowFieldSolveLabel });
        if (PartFieldSolve)
            foreach (string name in LineFieldInjection.HasCutout(_target.Symbol) ? [LineFields.EtchParameter, LineFields.CutoutParameter] : new[] { LineFields.EtchParameter })
                if (updated.All(p => p.Name != name))
                    updated.Add(new EditableParameter
                    {
                        Name = name, Expression = "0", Dimension = UnitDimension.Length,
                        Unit = updated.FirstOrDefault(p => p.Name == "W")?.Unit is { Length: > 0 } u ? u : "mm",
                    });
        _schematicVm.Execute(new SetParametersCommand(_schematicVm.EditModel, _target, updated));
    }

    /// <summary>The two boxes as the instance's <c>Step</c> parameter: nothing while ticked and not displayed, so a part
    /// nobody touched carries no key; otherwise <c>Step=yes|no</c> with the display box as its show-on-schematic flag.</summary>
    private void WriteStepParameter() => WriteMicrostripSwitch(ComponentTypeRegistry.StepParameter, PartStep, ShowStepLabel);

    /// <summary>A yes/no switch row as the instance's parameter <paramref name="name"/>: nothing while on and not displayed,
    /// otherwise <c>name=yes|no</c> with the display box as its show-on-schematic flag.</summary>
    private void WriteMicrostripSwitch(string name, bool on, bool show)
    {
        if (_isRefreshing || _target is null || _schematicVm is null) return;
        var updated = _target.Parameters.Select(p => p.Clone())
                             .Where(p => !p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                             .ToList();
        if (!on || show)
            updated.Add(new EditableParameter { Name = name, Expression = on ? "yes" : "no", ShowOnSchematic = show });
        _schematicVm.Execute(new SetParametersCommand(_schematicVm.EditModel, _target, updated));
    }

    /// <summary>The box from the instance, the elaborator's own reading: unticked only on a recognisable no.</summary>
    private void RefreshStepRow()
    {
        OnPropertyChanged(nameof(ShowStepRow));
        OnPropertyChanged(nameof(ShowOpenEndRow));
        OnPropertyChanged(nameof(ShowFieldSolveRow));
        if (_target is null) return;
        bool was = _isRefreshing;
        _isRefreshing = true;
        (PartStep, ShowStepLabel) = ReadMicrostripSwitch(ComponentTypeRegistry.StepParameter);
        (PartOpenEnd, ShowOpenEndLabel) = ReadMicrostripSwitch(ComponentTypeRegistry.OpenEndParameter);
        var solve = _target.Parameters.FirstOrDefault(p => p.Name.Equals(ComponentTypeRegistry.FieldSolveParameter, StringComparison.OrdinalIgnoreCase));
        (PartFieldSolve, ShowFieldSolveLabel) = (LineFieldInjection.IsOn(_target.Symbol, solve?.Expression), solve?.ShowOnSchematic ?? false);
        _isRefreshing = was;
    }

    private (bool On, bool Show) ReadMicrostripSwitch(string name)
    {
        var param = _target!.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        string raw = (param?.Expression ?? "").Trim().Trim('"');
        return (!BooleanParameter.FalseSpellings.Contains(raw, StringComparer.OrdinalIgnoreCase), param?.ShowOnSchematic ?? false);
    }

    // ── Header ────────────────────────────────────────────────────────────────

    [ObservableProperty] private string _typeDisplayName  = "";
    [ObservableProperty] private string _stagedInstanceName = "";

    // ── Label-visibility flags ────────────────────────────────────────────────
    // Backing fields so we can set without triggering Execute during refresh.

    [ObservableProperty] private bool _showTypeLabel;
    [ObservableProperty] private bool _showInstanceName;

    partial void OnShowTypeLabelChanged(bool oldValue, bool newValue)
    {
        if (_isRefreshing || _target is null || _schematicVm is null) return;
        _schematicVm.Execute(new SetLabelVisibilityCommand(_schematicVm.EditModel, _target, isTypeLabel: true, newValue));
    }

    partial void OnShowInstanceNameChanged(bool oldValue, bool newValue)
    {
        if (_isRefreshing || _target is null || _schematicVm is null) return;
        _schematicVm.Execute(new SetLabelVisibilityCommand(_schematicVm.EditModel, _target, isTypeLabel: false, newValue));
    }

    // ── Models existing artwork (brief-artsch-8 R-as8-5, overview D5) ─────────────────────────────

    /// <summary>The component's <c>FromArtwork</c> flag: it models copper that already exists, so layout sync
    /// neither creates, updates nor deletes artwork for it. Clearing it is one undo step.</summary>
    [ObservableProperty] private bool _modelsExistingArtwork;

    /// <summary>Shown for a component Create Schematic from Artwork made — flagged, or carrying the anchor it was
    /// made with, so the box stays to be ticked again after it is cleared.</summary>
    public bool ShowModelsExistingArtwork => _target is { } t && (t.FromArtwork || t.ArtworkAnchor.Count > 0);

    partial void OnModelsExistingArtworkChanged(bool oldValue, bool newValue)
    {
        if (_isRefreshing || _target is null || _schematicVm is null || _target.FromArtwork == newValue) return;
        _schematicVm.Execute(new SetFromArtworkCommand(_schematicVm.EditModel, _target, newValue));
    }

    // ── NonlinearC C–V editor ──────────────────────────────────────────────────

    public bool ShowCvEditorButton => _target?.Symbol == SymbolKind.NonlinearC;

    /// <summary>Callback set by the view to open the C-V editor dialog.</summary>
    public Func<Task>? OpenCvEditorDialogAsync { get; set; }

    public IAsyncRelayCommand OpenCvEditorCommand { get; private set; } = null!;

    private async Task OpenCvEditorAsync()
    {
        if (OpenCvEditorDialogAsync is not null)
            await OpenCvEditorDialogAsync();
    }

    // ── VerilogA panel ────────────────────────────────────────────────────────

    public bool IsVerilogA => _target?.Symbol == SymbolKind.VerilogA;

    /// <summary>
    /// Whether this instance publishes the operating-point variables its model computes.
    ///
    /// <para><b>A control rather than a text row</b>, because it is a setting with two states and
    /// no expression can usefully be written in it. It sits in the VerilogA panel for the same
    /// reason the SnP panel owns <c>RefNode</c>, and the generic row for <c>OpVars</c> is skipped so
    /// the same fact is not offered twice in two places that could disagree.</para>
    ///
    /// <para><b>Absent means on</b>, so a schematic saved before this parameter existed shows the
    /// box ticked and behaves exactly as it did.</para>
    /// </summary>
    [ObservableProperty] private bool _verilogAOpVars = true;

    partial void OnVerilogAOpVarsChanged(bool oldValue, bool newValue)
    {
        if (_isRefreshing || _target is null || _schematicVm is null) return;
        if (_target.Symbol != SymbolKind.VerilogA) return;
        SetOrAddParameter(ComponentModelFactory.VerilogAOpVarsParam, newValue ? "true" : "false");
    }

    private void RefreshVerilogAPanel()
    {
        if (_target?.Symbol != SymbolKind.VerilogA) return;

        string raw = (_target.Parameters
                             .FirstOrDefault(p => p.Name.Equals(ComponentModelFactory.VerilogAOpVarsParam,
                                                                StringComparison.OrdinalIgnoreCase))
                             ?.Expression ?? "").Trim();

        // Only an explicit, recognisable "no" clears it — the same reading the factory applies, so
        // the box and the run never disagree about what an unreadable value means.
        bool on = !(raw.Equals("0",     StringComparison.Ordinal)           ||
                    raw.Equals("false", StringComparison.OrdinalIgnoreCase) ||
                    raw.Equals("no",    StringComparison.OrdinalIgnoreCase) ||
                    raw.Equals("off",   StringComparison.OrdinalIgnoreCase));

        _isRefreshing = true;
        VerilogAOpVars = on;
        _isRefreshing = false;
        RefreshVerilogASymbolPicker();
    }

    /// <summary>
    /// Writes a parameter, ADDING it when the component does not carry one — which
    /// <see cref="ApplySnpParam"/> deliberately does not do.
    ///
    /// <para>It is needed here because a schematic saved before <c>OpVars</c> existed has no such
    /// parameter, and its absence is a legitimate state meaning "on". Unticking the box on one of
    /// those must record the choice rather than silently do nothing.</para>
    /// </summary>
    private void SetOrAddParameter(string name, string value)
    {
        var updated = _target!.Parameters.Select(p => p.Clone()).ToList();
        var existing = updated.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) existing.Expression = value;
        else updated.Add(new EditableParameter { Name = name, Expression = value, ShowOnSchematic = false });

        _schematicVm!.Execute(new SetParametersCommand(_schematicVm.EditModel, _target, updated));
    }

    // ── Footprint (brief-footprint-2 R-fp2-4) ─────────────────────────────────
    //
    // A first-class row on EVERY component, in the same shape as SnP's PinConfig and Pitch: a
    // declared option list, an [ObservableProperty] int index, and an On…IndexChanged partial that
    // writes the parameter through the ordinary Apply…Param path. There is no second write path, so
    // it undoes, redoes, dirties and persists with everything else (R-fp2-1a).
    //
    // R-fp2-2: no allow-list of component kinds. An S2P standing in for a capacitor, an SRLC and an
    // S4P standing in for a hybrid coupler all have a layout view to place. What is GATED is the
    // DEFAULT (FootprintDefaults) and, from brief 4, what is OFFERED.

    /// <summary>
    /// Whether the Footprint row is shown: on every component but a <b>wBond</b> and the line kinds.
    /// A wirebond has no land pattern — a bonding machine places it, not a pick-and-place one, and
    /// Update Layout writes its wires as the cell's <c>.wBond</c> sidecar rather than as an instance
    /// that could carry one. A transmission line or microstrip part has no land pattern either: its
    /// artwork is its own geometry (<see cref="FootprintDefaults.IsOffered"/>). Both exclusions are
    /// by what the part physically is, not a list of kinds that happen to have no default (R-fp2-2
    /// still holds for everything else).
    /// </summary>
    public bool ShowFootprintRow => IsNotEmptyState && !IsWBond && _target?.Symbol != SymbolKind.Package   // its Package row names it
        && !TargetDrawsKitArtwork
        && (_target is null || FootprintDefaults.IsOffered(_target.Symbol) || IsSiteFootprintTarget);

    /// <summary>A process kit's device whose kit draws its artwork (its Devices entry names a layout generator): Update
    /// Layout places that artwork, so there is no footprint to choose. Asked once per reference — it reads the kit's technology.</summary>
    private bool TargetDrawsKitArtwork
    {
        get
        {
            string? cellRef = _target?.CellRef, root = _schematicVm?.KitWorkspaceRoot;
            string key = cellRef + "|" + root;
            if (!string.Equals(key, _kitArtworkRef, StringComparison.Ordinal))
            {
                _kitArtworkRef = key;
                _kitArtwork = cellRef is { Length: > 0 }
                    && CircuitRF.Design.ProcessKits.ProcessKits.DeviceOf(cellRef, root) is { Layout.Length: > 0 };
            }
            return _kitArtwork;
        }
    }
    private string? _kitArtworkRef;
    private bool _kitArtwork;

    /// <summary>A planned passive whose <c>Footprint</c> names the part on its sites and sets their span
    /// (<see cref="MicrostripSubstrateInjection.HasSiteFootprint"/>): the row offers two-pad lands, and None keeps Gap.</summary>
    private bool IsSiteFootprintTarget => _target is not null && MicrostripSubstrateInjection.HasSiteFootprint(_target.Symbol);

    /// <summary>The <b>None</b> row — index 0, always.</summary>
    public const string FootprintNoneRow = "None";

    /// <summary>The <b>Custom…</b> row — always LAST, so brief 4's workspace cells can be inserted
    /// before it without moving it.</summary>
    public const string FootprintCustomRow = "Custom…";

    /// <summary>
    /// The rows of the footprint combobox, in order: None, the built-in case sizes, <b>every layout
    /// view of every cell in this workspace whose pad count matches this component's port count</b>,
    /// an extra row for a stored value that is not in the list (R-fp2-4e), then Custom….
    ///
    /// <para>Every case row reads its metric twin and its millimetres — <c>SmtCase.Display</c>, the
    /// overview's §1e spelling. That is not decoration: <c>0201</c> imperial and <c>0201</c> metric
    /// are two real case sizes differing by 2.4x, and a row reading only <c>0402</c> is the
    /// defect.</para>
    ///
    /// <para><b>The middle section is brief 4, and it is the whole answer to "how does this meet
    /// Component Import?"</b> — it does not meet it, because they are not two things. An imported
    /// part appears here because it IS a cell with a layout view (<c>FootprintCatalog</c>), with no
    /// extra step and no second index.</para>
    /// </summary>
    public ObservableCollection<string> FootprintOptions { get; } = [];

    /// <summary>The choice behind each row of <see cref="FootprintOptions"/>, same index — so a
    /// selection is READ rather than re-derived from arithmetic over a list whose middle section
    /// changes length with the workspace.</summary>
    private readonly List<FootprintChoice> _footprintRows = [];

    /// <summary>Non-null when the catalog's walk stopped at its depth bound (R-fp4-1c). Shown on the
    /// row's tooltip: a listing that quietly gave up is a listing a user reads as complete.</summary>
    [ObservableProperty] private string? _footprintCatalogNote;

    /// <summary>IPC-7351B density levels, in the order a picker reads them. Nominal is the default
    /// and is pre-selected.</summary>
    public static string[] FootprintDensityOptions { get; } = ["Nominal", "Most", "Least"];

    [ObservableProperty] private int  _footprintIndex;
    [ObservableProperty] private int  _footprintDensityIndex;
    [ObservableProperty] private bool _isFootprintDensityEnabled;

    /// <summary>What the picker's own row is describing right now — the stored reference itself,
    /// blank when there is none. Shown as the row's tooltip, so the machine spelling is available
    /// without putting it on the schematic (R-fp2-5b).</summary>
    [ObservableProperty] private string _footprintTooltip = "";

    /// <summary>Set by the view so the Custom… row can open a picker over <c>.clay</c> files. A
    /// separate seam from the Touchstone and SPICE ones for the same reason those are separate: the
    /// FILTER differs.</summary>
    public Func<Task<string?>>? PickFootprintFileAsync { get; set; }

    /// <summary>The value stored on the target when the panel was last refreshed. The Custom… row
    /// restores it when the picker is cancelled (R-fp2-4a), and the unresolved row writes it back
    /// unchanged (R-fp2-4e).</summary>
    private string? _footprintStored;

    /// <summary>The index of the extra row that shows a stored value the list cannot otherwise
    /// display, or -1 when there is none.</summary>
    private int _footprintExtraRow = -1;

    /// <summary>Whether this instance draws its footprint as a third schematic label. Default
    /// false; nothing is drawn when the footprint is None whatever this says (R-fp2-5d).</summary>
    [ObservableProperty] private bool _showFootprintLabel;

    partial void OnShowFootprintLabelChanged(bool oldValue, bool newValue)
    {
        if (_isRefreshing || _target is null || _schematicVm is null) return;
        _schematicVm.Execute(new SetFootprintLabelVisibilityCommand(_schematicVm.EditModel, _target, newValue));
    }

    partial void OnFootprintIndexChanged(int oldValue, int newValue)
    {
        if (_isRefreshing || _target is null || _schematicVm is null) return;
        if ((uint)newValue >= (uint)_footprintRows.Count) return;

        // The extra row IS the stored value. Selecting it writes back what is already there, which
        // is the one thing a picker showing an unresolvable choice must not turn into a reset.
        if (newValue == _footprintExtraRow) { ApplyFootprint(_footprintStored); return; }

        var choice = _footprintRows[newValue];
        switch (choice.Section)
        {
            case FootprintSection.None:
                ApplyFootprint(null);
                return;

            // Custom… is a gesture, not a value: it opens a picker and either writes what was chosen
            // or leaves the previous value exactly as it was.
            case FootprintSection.Custom:
                _ = PickFootprintFileAndApplyAsync(oldValue);
                return;

            case FootprintSection.BuiltIn when choice.BuiltIn is { } builtIn:
                ApplyFootprint((builtIn with { Density = DensityAt(FootprintDensityIndex) }).WithChoicesOf(StoredFootprint).ToString());
                return;

            // A workspace cell's density is the VIEW it is, not a control — an imported part's three
            // density variants are three rows, so choosing one is choosing the density (R-fp4-1d).
            case FootprintSection.Workspace when choice.Reference is { Length: > 0 } reference:
                ApplyFootprint(reference);
                return;
        }
    }

    partial void OnFootprintDensityIndexChanged(int oldValue, int newValue)
    {
        if (_isRefreshing || _target is null || _schematicVm is null) return;
        // R-fp2-4c: the density writes the '@' suffix of the SAME parameter. There is no second one.
        if ((uint)FootprintIndex >= (uint)_footprintRows.Count) return;
        if (_footprintRows[FootprintIndex] is not { Section: FootprintSection.BuiltIn, BuiltIn: { } builtIn }) return;
        ApplyFootprint((builtIn with { Density = DensityAt(newValue) }).WithChoicesOf(StoredFootprint).ToString());
    }

    // ── Which pads are which port ─────────────────────────────────────────────

    /// <summary>The Pads row: for a package. A two-pad chip has one pad for each port and nothing to say.</summary>
    [ObservableProperty] private bool _showFootprintPads;

    /// <summary>The assignment as stored, <c>4/5-9/1-3</c>; blank is one pad for each port, in order.</summary>
    [ObservableProperty] private string _footprintPadsText = "";

    /// <summary>What the assignment says in words, or what is missing or wrong with it.</summary>
    [ObservableProperty] private string _footprintPadsNote = "";

    private FootprintRef? StoredFootprint => FootprintRef.TryParse(_footprintStored, out var parsed, out _) ? parsed : null;

    /// <summary>Writes the Pads box. Text that does not read stays in the box with the reason under it, and nothing is stored.</summary>
    public void CommitFootprintPads(string? text)
    {
        if (_isRefreshing || _target is null || _schematicVm is null || StoredFootprint is not { Package: not null } stored) return;
        if (stored.WithPads(text, out string? refusal) is not { } next) { FootprintPadsNote = char.ToUpperInvariant(refusal![0]) + refusal[1..]; return; }
        if (next.Pads == stored.Pads) { RefreshFootprintPads(stored); return; }
        ApplyFootprint(next.ToString());
    }

    private void RefreshFootprintPads(FootprintRef? stored)
    {
        ShowFootprintPads = stored?.Package is not null && _target?.Symbol != SymbolKind.Package;   // a package's pads are its pins
        FootprintPadsText = stored?.Pads ?? "";
        ShowFootprintFlange = ShowFootprintPads && stored!.HasFlangeChoice;
        FootprintFlangeIndex = FlangeIndexOf(stored);
        FootprintPadsNote = stored?.Package is null || _target is null ? "" : PadsNote(stored, PortNamesOf(_target));
    }

    // ── A DFN's or QFN's frame thickness, for the body in 3D ──────────────────

    /// <summary>The Flange row: for a footprint that is a DFN or a QFN.</summary>
    [ObservableProperty] private bool _showFootprintFlange;
    [ObservableProperty] private int _footprintFlangeIndex;

    public static string[] FootprintFlangeOptions { get; } = [.. PackageFlange.Names];

    /// <summary>The thickness at a row of <see cref="FootprintFlangeOptions"/>; null for the type's own.</summary>
    internal static int? FlangeAt(int index) => index > 0 && index <= PackageFlange.Mils.Count ? PackageFlange.Mils[index - 1] : null;

    internal static int FlangeIndexOf(FootprintRef? reference)
        => reference?.FlangeMil is { } mil ? PackageFlange.Mils.ToList().IndexOf(mil) + 1 : 0;

    partial void OnFootprintFlangeIndexChanged(int value)
    {
        if (_isRefreshing || _target is null || _schematicVm is null || StoredFootprint is not { HasFlangeChoice: true } stored) return;
        ApplyFootprint(stored.WithFlange(FlangeAt(value)).ToString());
    }

    /// <summary>A Package part's Flange and BiasLeads rows, greyed for a type that has no such choice.</summary>
    private void ConfigurePackageRows()
    {
        if (_target?.PackageType() is not { } type) return;
        foreach (var row in Rows.Where(r => r.Name == CircuitRF.Core.Devices.PackageModel.FlangeParameter))
        {
            string? reason = PackageBodies.Find(type.Name)?.FlangeMil is null ? "DFN and QFN only." : null;
            row.SetDisabledByMode(reason is not null, reason);
        }
        foreach (var row in Rows.Where(r => r.Name == CircuitRF.Core.Devices.PackageModel.BiasLeadsParameter))
        {
            string? reason = PackageBodies.Find(type.Name)?.HasBiasLeads == true ? null : "Packages with bias leads only.";
            row.SetDisabledByMode(reason is not null, reason);
        }
    }

    private IReadOnlyList<string> PortNamesOf(EditableComponent comp)
    {
        var symbol = comp.ExternalSymbolRef is { } symRef
            ? CellSymbolResolver.Resolve(symRef, _schematicVm?.EditModel.SchematicDirectory) : null;
        return [.. comp.ToRenderComponent(null, symbol).Ports.Select(p => p.Name ?? "")];
    }

    /// <summary>The line under the Pads box: each port's pads and the unused ones, or the two counts when they differ.</summary>
    internal static string PadsNote(FootprintRef reference, IReadOnlyList<string> portNames)
    {
        int ports = portNames.Count;
        if (reference.PortCount != ports)
            return $"{reference.PadCount} pads, {ports} ports. " + (ports == 3 ? "Example: 4/5-8/1-3" : "List each port's pads: 1/2-4/…");
        if (reference.PadsByPort is not { } assigned) return "";
        string Port(int i) => portNames[i].Length == 0 ? (i + 1).ToString() : portNames[i];
        var left = Enumerable.Range(1, reference.PadCount).Except(assigned.SelectMany(p => p)).ToList();
        return string.Join("   ", assigned.Select((pads, i) => $"{Port(i)}: {PadAssignment.Pads(pads)}"))
             + (left.Count == 0 ? "" : $"   Unused: {PadAssignment.Pads(left)}");
    }

    private static DensityLevel DensityAt(int index) => index switch
    {
        1 => DensityLevel.Most,
        2 => DensityLevel.Least,
        _ => DensityLevel.Nominal,
    };

    private async Task PickFootprintFileAndApplyAsync(int previousIndex)
    {
        string? path = PickFootprintFileAsync is null ? null : await PickFootprintFileAsync();
        if (path is null)
        {
            // Cancelled: the previous value is untouched, and so is the combobox.
            _isRefreshing = true;
            FootprintIndex = previousIndex;
            _isRefreshing = false;
            return;
        }

        // DOCUMENT-relative, not workspace-relative — FootprintCatalog.StoredReferenceForPath.
        //
        // This was SnpPathPolicy.ToStored, which spells a path relative to the WORKSPACE ROOT, and
        // that is the right rule for an `SnP`'s File (the elaborator resolves it against the root).
        // A footprint is not resolved that way: brief 3 hands the stored value to
        // ExternalCellRef.ResolveCellDir against the SCHEMATIC's own directory, exactly as a CellRef
        // is resolved. So a Custom choice stored root-relative resolved to a path under the
        // schematic folder and was reported as not found — for every schematic that is not at the
        // workspace root, which is every schematic.
        ApplyFootprint(FootprintCatalog.StoredReferenceForPath(
            _schematicVm?.EditModel.SchematicDirectory, path));
    }

    /// <summary>
    /// Writes (or clears) the target's <c>Footprint</c> through the ordinary parameter command.
    ///
    /// <para><b>None REMOVES the parameter rather than blanking it.</b> A blank expression would be
    /// emitted into the <c>.cnl</c> as <c>Footprint=</c> with nothing after it, and that reader
    /// glues the next token on as the value and silently eats the parameters behind it — the
    /// empty-parameter-value trap already recorded in <c>src/Core/CLAUDE.md</c>. Absent is also what
    /// None already MEANS on load (R-fp2-1b), so the two spellings of None stay one spelling.</para>
    /// </summary>
    private void ApplyFootprint(string? value)
    {
        var updated = _target!.Parameters.Select(p => p.Clone()).ToList();
        updated.RemoveAll(p => p.Name.Equals(ArtworkParameters.FootprintName, StringComparison.OrdinalIgnoreCase));
        if (value is { Length: > 0 })
            updated.Add(new EditableParameter
            {
                Name            = ArtworkParameters.FootprintName,
                Expression      = value,
                ShowOnSchematic = false,
            });

        _schematicVm!.Execute(new SetParametersCommand(_schematicVm.EditModel, _target, updated));
    }

    /// <summary>
    /// Rebuilds the rows and then sets the selection — in that order, once (R-fp2-4d).
    ///
    /// <para>The wBond round-6 defect is exactly this control shape: a <c>ComboBox</c> whose
    /// selection was assigned before its <c>ItemsSource</c> binding attached silently dropped it and
    /// read blank. Here the collection is mutated first and the index second, and the XAML declares
    /// <c>ItemsSource</c> before <c>SelectedIndex</c> so the same order holds on the view side.</para>
    /// </summary>
    private void RefreshFootprintPanel()
    {
        RefreshNoiseRow();
        RefreshStepRow();
        if (_target is null) return;
        OnPropertyChanged(nameof(ShowFootprintRow));   // a type change can move a part into or out of the line kinds

        // A planned passive's own Footprint is its sites' part's, so it is read from the row (the accessor answers null for
        // a line kind, which draws its own geometry) and offered the lands of a two-pad part.
        string? stored = IsSiteFootprintTarget ? PassiveSites.FootprintOf(_target) : _target.Footprint;
        _footprintStored = stored;

        bool wasRefreshing = _isRefreshing;
        _isRefreshing = true;

        // R-fp4-1: ONE list over all three sections, built by FootprintCatalog — which is below the
        // firewall, so `check` and `explain` offer and judge exactly what this offers. The
        // Custom… row it ends with is dropped and re-added below, after the extra row, so an
        // unresolvable stored value still sorts before it (R-fp2-4a's "Custom… last").
        var catalog = FootprintCatalog.Build(
            _schematicVm?.KitWorkspaceRoot,
            _schematicVm?.EditModel.SchematicDirectory,
            IsSiteFootprintTarget ? 2 : _target.BoardPortCount,
            sharedPads: !IsSiteFootprintTarget && !FootprintDefaults.IsDiscreteRlc(_target.Symbol));

        FootprintOptions.Clear();
        _footprintRows.Clear();
        foreach (var choice in catalog.Choices)
        {
            if (choice.Section == FootprintSection.Custom) continue;
            FootprintOptions.Add(choice.Display);
            _footprintRows.Add(choice);
        }

        int index = 0;
        var density = FootprintRef.DefaultDensity;
        bool isBuiltIn = false;
        _footprintExtraRow = -1;

        if (stored is { Length: > 0 })
        {
            if (FootprintRef.TryParse(stored, out var parsed, out _))
            {
                int caseIndex = IndexOfRow(c =>
                    c.Section == FootprintSection.BuiltIn && c.BuiltIn is { } b &&
                    string.Equals(b.Code, parsed!.Code, StringComparison.OrdinalIgnoreCase));
                if (caseIndex >= 0) { index = caseIndex; density = parsed!.Density; isBuiltIn = true; }
            }
            else
            {
                // A workspace cell the catalog already lists: select THAT row rather than adding a
                // second one reading the same thing.
                int cellIndex = IndexOfRow(c =>
                    c.Section == FootprintSection.Workspace &&
                    string.Equals(c.Reference, stored, StringComparison.OrdinalIgnoreCase));
                if (cellIndex >= 0) index = cellIndex;
            }

            if (index == 0)
            {
                // R-fp2-4e: shown AS ITSELF, as an extra row, marked unresolved when it claimed to be
                // a built-in and is not. Never silently reset to None — a design's stored choice is
                // the design's, and a picker that erases what it cannot display is a picker that
                // loses work.
                FootprintOptions.Add(FootprintRef.IsBuiltInReference(stored)
                    ? $"{stored}   (unresolved)"
                    : stored);
                _footprintRows.Add(new FootprintChoice(
                    FootprintSection.Workspace, stored, FootprintOptions[^1], -1));
                _footprintExtraRow = FootprintOptions.Count - 1;
                index = _footprintExtraRow;
            }
        }

        FootprintOptions.Add(FootprintCustomRow);
        _footprintRows.Add(new FootprintChoice(FootprintSection.Custom, null, FootprintCustomRow, -1));

        FootprintCatalogNote       = catalog.Note;
        FootprintIndex             = index;
        FootprintDensityIndex      = density switch
        {
            DensityLevel.Most  => 1,
            DensityLevel.Least => 2,
            _ => 0,
        };
        // R-fp2-4c: the density is meaningless for None, a workspace cell and Custom, so it is
        // disabled there rather than reading a value that writes nothing.
        IsFootprintDensityEnabled = isBuiltIn;
        RefreshFootprintPads(isBuiltIn ? StoredFootprint : null);

        // The machine spelling, plus anything the row itself has to say: a view that is not its
        // cell's primary cannot be placed as it stands, and a walk that stopped at its depth bound
        // has cells it did not list. Both are said here rather than left for Update Layout to
        // discover — R-fp4-1c and the R-fp4-1d note in FootprintCatalog.WorkspaceViews.
        var tooltip = new List<string>(3);
        if (stored is { Length: > 0 }) tooltip.Add(stored);
        if ((uint)index < (uint)_footprintRows.Count &&
            _footprintRows[index].NotPlaceable is { Length: > 0 } why) tooltip.Add(why);
        if (catalog.Note is { Length: > 0 } note) tooltip.Add(note);
        FootprintTooltip          = string.Join("  ", tooltip);
        ShowFootprintLabel        = _target.ShowFootprintLabel;

        _isRefreshing = wasRefreshing;
    }

    private int IndexOfRow(Func<FootprintChoice, bool> match)
    {
        for (int i = 0; i < _footprintRows.Count; i++)
            if (match(_footprintRows[i])) return i;
        return -1;
    }

    // ── SnP panel ─────────────────────────────────────────────────────────────

    /// <summary>The Touchstone panel: an SnP's, and a Deembed's (brief-de-3), which reads its file the same way.</summary>
    public bool IsSnp => _target?.Symbol is SymbolKind.Snp or SymbolKind.Deembed;

    /// <summary>The symbol picker, an SnP's alone: a Deembed is always its own box, marked S⁻¹.</summary>
    public bool IsSnpSymbolPicker => _target?.Symbol == SymbolKind.Snp;

    /// <summary>A block whose File is the point of it, so its file label has the two checkboxes.</summary>
    public bool IsDataFileBlock => IsSnp || IsEmFieldData;

    /// <summary>Whether the <c>File = …</c> label is drawn — the <c>File</c> parameter's own
    /// <c>ShowOnSchematic</c>, so it is the same flag a generic row's checkbox would set (issue #31).</summary>
    [ObservableProperty] private bool _showFileLabel;

    /// <summary>Whether that label reads the file name alone rather than the stored path (issue #31).</summary>
    [ObservableProperty] private bool _showFileNameOnly;

    partial void OnShowFileLabelChanged(bool oldValue, bool newValue)
    {
        if (_isRefreshing || _target is null || _schematicVm is null) return;
        var newParams = _target.Parameters.Select(p => p.Clone()).ToList();
        if (newParams.FirstOrDefault(p => p.Name == "File") is not { } file) return;
        file.ShowOnSchematic = newValue;
        _schematicVm.Execute(new SetParametersCommand(_schematicVm.EditModel, _target, newParams));
    }

    partial void OnShowFileNameOnlyChanged(bool oldValue, bool newValue)
    {
        if (_isRefreshing || _target is null || _schematicVm is null || _target.ShowFileNameOnly == newValue) return;
        _schematicVm.Execute(new SetFileNameOnlyCommand(_schematicVm.EditModel, _target, newValue));
    }

    /// <summary>Callback set by the view so the VM can open a native file picker.</summary>
    public Func<Task<string?>>? PickSnpFileAsync { get; set; }

    /// <summary>Callback set by the view so a file-valued parameter can offer a Browse… picker.
    /// Falls back to the Touchstone picker's own seam when the host supplies only that one.
    ///
    /// <para>The setter pushes the picker onto rows that already exist. The view can only supply it
    /// once its DataContext is set, which is after <see cref="BuildRows"/> has run — assigning a
    /// plain field here leaves every already-built row holding null and no Browse… button.</para>
    /// </summary>
    public Func<Task<string?>>? PickModelFileAsync
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            foreach (var row in Rows)
                if (row.IsFilePathParam && !IsArrayRecordRow(row))
                    row.PickFileAsync = value;
        }
    }

    /// <summary>Callback set by the view to reveal a file in the OS file manager.</summary>
    public Func<string, Task>? RevealFileAsync { get; set; }

    /// <summary>Callback set by the view so a SpiceModel can offer a Browse… picker over SPICE
    /// files. A separate seam from <see cref="PickSnpFileAsync"/> only because the FILTER differs —
    /// the reveal side is shared, as it should be: revealing a file is the same act either way.</summary>
    public Func<Task<string?>>? PickSpiceFileAsync { get; set; }

    public static string[] SnpPinConfigOptions   { get; } = ["Standard", "SplitLR", "DualRow"];
    public static string[] SnpPitchOptions       { get; } = ["Tight",    "Loose"];

    // Interpolation method used to evaluate the stored S-parameters at a simulation frequency that
    // falls between the file's own sample points. Cubic spline is the default (smoothest fit for a
    // typically-sparse measured/simulated sweep); Makima is a local-support alternative that avoids
    // overshoot near a sharp resonance; Linear is the plain fallback. See RfCore.InterpolationMethod.
    public static string[] SnpInterpModeOptions   { get; } = ["Linear", "CubicSpline", "Makima"];

    // Which components are interpolated: RI (real/imaginary) or MA (magnitude/angle, default). See
    // RfCore.InterpolationFormat.
    public static string[] SnpInterpDomainOptions { get; } = ["RI", "MA"];

    public IAsyncRelayCommand PickSnpFileCommand    { get; private set; } = null!;
    public IAsyncRelayCommand ShowSnpFileCommand    { get; private set; } = null!;
    public IRelayCommand PreviewSnpFileCommand      { get; private set; } = null!;

    /// <summary>Raised by <see cref="PreviewSnpFileCommand"/> with the file's absolute path; the view opens the
    /// S-Parameter Viewer, since only it knows the window that owns this panel. The second argument makes a
    /// Touchstone file dropped on that viewer the previewed component's File (see <see cref="SetSnpFile"/>):
    /// it is bound to THIS component and schematic when Preview is pressed, so a later change of selection
    /// cannot redirect it to a different part.</summary>
    public event Action<string, Func<string, string?>>? OpenSnpViewerRequested;

    [ObservableProperty] private string _snpFilePath         = "";
    [ObservableProperty] private bool   _snpRefNode          = false;
    [ObservableProperty] private int    _snpPinConfigIndex   = 0;
    [ObservableProperty] private int    _snpPitchIndex       = 1;
    [ObservableProperty] private int    _snpInterpModeIndex  = 1; // CubicSpline
    [ObservableProperty] private int    _snpInterpDomainIndex = 1; // MA
    [ObservableProperty] private string _snpPortCountText    = "";

    partial void OnSnpFilePathChanged(string value)
    {
        ShowSnpFileCommand.NotifyCanExecuteChanged();
        PreviewSnpFileCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The File parameter as the engine will open it — the one resolver Preview uses — or null when none is
    /// chosen or it is not there.</summary>
    private string? ResolvedSnpFile()
        => !string.IsNullOrWhiteSpace(SnpFilePath)
           && SnpPathPolicy.Resolve(SnpFilePath, _schematicVm?.WorkspaceRoot, _schematicVm?.EditModel.SchematicDirectory) is { } path
           && System.IO.File.Exists(path)
            ? path : null;

    /// <summary>Preview: the S-Parameter Viewer on the chosen file.</summary>
    private void PreviewSnpFile()
    {
        if (ResolvedSnpFile() is not { } path || _schematicVm is not { } schematic || _target is not { } target) return;
        OpenSnpViewerRequested?.Invoke(path, file => SetSnpFile(schematic, target, file));
    }

    private async Task RevealSnpFileAsync()
    {
        if (RevealFileAsync is null) return;
        // One resolver, so Show reveals exactly the file the port-count sniff read and the engine will open.
        if (SnpPathPolicy.Resolve(SnpFilePath, _schematicVm?.WorkspaceRoot,
                                  _schematicVm?.EditModel.SchematicDirectory) is not { } path) return;
        await RevealFileAsync(path);
    }

    partial void OnSnpRefNodeChanged(bool oldValue, bool newValue)
    {
        if (_isRefreshing || _target is null || _schematicVm is null) return;
        ApplySnpParam("RefNode", newValue ? "true" : "false");
    }

    partial void OnSnpPinConfigIndexChanged(int oldValue, int newValue)
    {
        if (_isRefreshing || _target is null || _schematicVm is null) return;
        string val = (uint)newValue < (uint)SnpPinConfigOptions.Length ? SnpPinConfigOptions[newValue] : "Standard";
        ApplySnpParam("PinConfig", val);
    }

    partial void OnSnpPitchIndexChanged(int oldValue, int newValue)
    {
        if (_isRefreshing || _target is null || _schematicVm is null) return;
        string val = (uint)newValue < (uint)SnpPitchOptions.Length ? SnpPitchOptions[newValue] : "Loose";
        ApplySnpParam("Pitch", val);
    }

    partial void OnSnpInterpModeIndexChanged(int oldValue, int newValue)
    {
        if (_isRefreshing || _target is null || _schematicVm is null) return;
        string val = (uint)newValue < (uint)SnpInterpModeOptions.Length
            ? SnpInterpModeOptions[newValue] : "CubicSpline";
        ApplySnpParam("InterpMode", val);
    }

    partial void OnSnpInterpDomainIndexChanged(int oldValue, int newValue)
    {
        if (_isRefreshing || _target is null || _schematicVm is null) return;
        string val = (uint)newValue < (uint)SnpInterpDomainOptions.Length
            ? SnpInterpDomainOptions[newValue] : "MA";
        ApplySnpParam("InterpDomain", val);
    }

    private async Task PickFileAsync()
    {
        if (_target is null || _schematicVm is null || PickSnpFileAsync is null) return;
        string? path = await PickSnpFileAsync();
        if (path is null) return;
        SetSnpFile(_schematicVm, _target, path);
    }

    /// <summary>
    /// Points a placed SnP at <paramref name="path"/> — its File, stored workspace-relative when it can be, and
    /// its NumPorts from the file — as ONE undoable edit on the schematic's own stack. Browse… and a file
    /// dropped on the component's Preview viewer both come here, so either is undone the same way, and the
    /// viewer's edit stays undoable after that window has closed.
    /// </summary>
    /// <returns>The sentence saying what changed, or null when nothing did: the component is no longer on
    /// the schematic, or already names that file.</returns>
    internal static string? SetSnpFile(SchematicViewModel schematic, EditableComponent target, string path)
    {
        if (!schematic.EditModel.Components.Contains(target)) return null;
        var newParams = target.Parameters.Select(p => p.Clone()).ToList();
        // Prefer a workspace-relative path (portable); falls back to absolute per SnpPathPolicy.
        string stored = SnpPathPolicy.ToStored(path, schematic.WorkspaceRoot, schematic.EditModel.SchematicDirectory);
        var fileParam = newParams.FirstOrDefault(p => p.Name == "File");
        if (fileParam is null) return null;
        fileParam.Expression = stored;

        if (CircuitRF.Core.Devices.EmFieldDataRecord.ReadPortNames(path)?.Count is int fromRecord && target.Symbol == SymbolKind.EmFieldData)
        {
            var numPorts = newParams.FirstOrDefault(p => p.Name == "NumPorts");
            if (numPorts is not null) numPorts.Expression = fromRecord.ToString();
        }
        else if (TouchstoneIO.TryGetPortCount(path, out int n, out _))
        {
            // brief-de-3 — a Deembed takes an even port count or nothing: its pins are not redrawn for a file it cannot use.
            if (target.Symbol == SymbolKind.Deembed && DeembedFile.OddPortsRefusal(path, n) is { } odd)
            {
                schematic.MessageSink?.Post(Messages.MessageLevel.Warning, $"{target.InstanceName}: {odd}");
                return odd;
            }
            var numPorts = newParams.FirstOrDefault(p => p.Name == "NumPorts");
            if (numPorts is not null) numPorts.Expression = n.ToString();
        }
        if (newParams.Zip(target.Parameters).All(pair => pair.First.Expression == pair.Second.Expression)) return null;

        schematic.Execute(new SetParametersCommand(schematic.EditModel, target, newParams));
        return $"{target.InstanceName} now uses {System.IO.Path.GetFileName(path)}. Undo in the schematic restores the previous file.";
    }

    private void ApplySnpParam(string name, string value)
    {
        var newParams = _target!.Parameters.Select(p => p.Clone()).ToList();
        var param = newParams.FirstOrDefault(p => p.Name == name);
        if (param is not null) param.Expression = value;
        _schematicVm!.Execute(new SetParametersCommand(_schematicVm.EditModel, _target, newParams));
    }

    private void RefreshSnpProperties()
    {
        if (_target?.Symbol is not (SymbolKind.Snp or SymbolKind.Deembed)) return;
        string file = _target.Parameters.FirstOrDefault(p => p.Name == "File")?.Expression ?? "";
        bool refNode = (_target.Parameters.FirstOrDefault(p => p.Name == "RefNode")?.Expression ?? "false")
            .Equals("true", StringComparison.OrdinalIgnoreCase);
        string cfgStr    = _target.Parameters.FirstOrDefault(p => p.Name == "PinConfig")?.Expression
                           ?? (_target.Symbol == SymbolKind.Deembed ? "SplitLR" : "Standard");
        string pitchStr  = _target.Parameters.FirstOrDefault(p => p.Name == "Pitch")?.Expression ?? "Loose";
        // "Cubic" is the pre-2026-08-13 stored value (kept working by ComponentModelFactory's
        // fallback-to-cubic-spline default); treat it the same as "CubicSpline" here too.
        string interpModeStr = _target.Parameters.FirstOrDefault(p => p.Name == "InterpMode")?.Expression
            ?? "CubicSpline";
        string interpDomainStr = _target.Parameters.FirstOrDefault(p => p.Name == "InterpDomain")?.Expression
            ?? "MA";
        int cfgIdx    = Array.IndexOf(SnpPinConfigOptions, cfgStr);       if (cfgIdx < 0)    cfgIdx    = 0;
        int pitchIdx  = Array.IndexOf(SnpPitchOptions,     pitchStr);     if (pitchIdx < 0)  pitchIdx  = 1;
        int interpModeIdx = Array.IndexOf(SnpInterpModeOptions, interpModeStr);
        if (interpModeIdx < 0) interpModeIdx = Array.IndexOf(SnpInterpModeOptions, "CubicSpline");
        int interpDomainIdx = Array.IndexOf(SnpInterpDomainOptions, interpDomainStr);
        if (interpDomainIdx < 0) interpDomainIdx = Array.IndexOf(SnpInterpDomainOptions, "MA");
        int portCount = _target.PortCount;

        // Set _isRefreshing so the partial callbacks don't call ApplySnpParam.
        _isRefreshing = true;
        SnpFilePath           = file;
        SnpRefNode            = refNode;
        SnpPinConfigIndex     = cfgIdx;
        SnpPitchIndex         = pitchIdx;
        SnpInterpModeIndex    = interpModeIdx;
        SnpInterpDomainIndex  = interpDomainIdx;
        SnpPortCountText      = portCount >= 1 ? $"{portCount}-port" : "Unknown";
        ShowFileLabel         = _target.Parameters.FirstOrDefault(p => p.Name == "File")?.ShowOnSchematic ?? false;
        ShowFileNameOnly      = _target.ShowFileNameOnly;
        _isRefreshing = false;
        RefreshSnpSymbolPicker();
    }

    // ── Internal surface for view (C-V editor dialog) ────────────────────────

    internal SchematicViewModel? SchematicVm => _schematicVm;
    internal EditableComponent?  Target      => _target;

    // ── Close button (dialog host shows; embedded host hides) ─────────────────

    [ObservableProperty] private bool _showClose;

    // ── Extensible parameter types ─────────────────────────────────────────────

    /// <summary>True when the current target type supports the generic "+"/"−" indexed groups
    /// (P1Tone, VTone, ITone, PnTone, Tuner, NonlinearC, VAR, MEAS). ZPort and SDD are both absent
    /// and for different reasons — see <see cref="ComponentTypeRegistry.AllowsIndexedParamAdd"/>.</summary>
    public bool AllowsAddParameter
        => ComponentTypeRegistry.AllowsIndexedParamAdd(_target?.Symbol ?? SymbolKind.Ground);

    /// <summary>True for an SDD — the one type whose additions come from a picker over the slots
    /// its port count and its existing equations leave available.</summary>
    public bool ShowAddSddEquation => _target?.Symbol == SymbolKind.Sdd;

    /// <summary>Supplied by the view: shows the SDD equation picker and returns the chosen slot,
    /// or null on cancel. Null in contexts with no UI.</summary>
    public Func<string, int, IReadOnlyList<SddEquationSlot>, IReadOnlyList<string>,
                Task<SddEquationSlot?>>? PickSddEquationAsync { get; set; }

    /// <summary>The slots this SDD can still take — the picker's contents, and the gate tests' too.</summary>
    public IReadOnlyList<SddEquationSlot> AvailableSddSlots()
        => _target is null || _target.Symbol != SymbolKind.Sdd
            ? []
            : SddEquationSlots.Available(
                _target.PortCount,
                _target.Parameters.Select(p => (p.Name, p.Expression)));

    /// <summary>
    /// Adds one equation slot the user chose, seeded at a value that RUNS.
    ///
    /// <para>Replaces the generic "+" for the SDD (owner report, 2026-09-02): that button offered
    /// <c>I[n]</c> for an ever-increasing n, which duplicated a seeded <c>I[n,0]</c> on a port that
    /// had one and named a port that does not exist on the rest. Every entry the picker offers is a
    /// slot this SDD can use, at the value it is created with — see
    /// <see cref="SddEquationSlots"/>.</para>
    /// </summary>
    [RelayCommand]
    private async Task AddSddEquation()
    {
        if (_target is null || _schematicVm is null || PickSddEquationAsync is null) return;
        if (_target.Symbol != SymbolKind.Sdd) return;

        var slots = AvailableSddSlots();
        if (slots.Count == 0) return;

        var notes  = SddEquationSlots.Notes(
            _target.PortCount, _target.Parameters.Select(p => (p.Name, p.Expression)));
        var picked = await PickSddEquationAsync(_target.InstanceName, _target.PortCount, slots, notes);
        if (picked is null) return;

        var updated = _target.Parameters.Select(p => p.Clone()).ToList();
        updated.Add(new EditableParameter
        {
            Name = picked.Name, Expression = picked.DefaultExpression,
            Unit = "", ShowOnSchematic = false, Dimension = UnitDimension.None,
        });
        // The companion is added in the same command, so one undo takes both back — a weighted
        // current and its weighting are one edit, and the run refuses either one alone.
        if (picked.CompanionName.Length > 0)
            updated.Add(new EditableParameter
            {
                Name = picked.CompanionName, Expression = picked.CompanionExpression,
                Unit = "", ShowOnSchematic = false, Dimension = UnitDimension.None,
            });

        _schematicVm.Execute(new SetParametersCommand(_schematicVm.EditModel, _target, updated));
    }

    // ── MKlopf entry-mode switch (brief-cell-first-and-ui-fixes.md follow-up: R-klp-3a/R-klp-3's
    // Z1/Z2<->W1/W2 and L<->F3db alternate entry routes had no UI to actually reach them — the
    // factory's own ContainsKey resolution was already correct; only the "how does the user get
    // there" affordance was missing.) ─────────────────────────────────────────────────────────────

    /// <summary>True only for a placed MKlopf instance — gates the toggle buttons in the view.</summary>
    public bool IsMklopfTarget => _target?.Symbol == SymbolKind.Mklopf;

    /// <summary>True when W1/W2 is the currently-authoritative impedance-entry route (Z1/Z2
    /// otherwise) — the two are mutually exclusive by construction (the toggle always removes one
    /// pair and adds the other), so checking for either name's presence is sufficient.</summary>
    public bool MklopfUsesWidthEntry => _target?.Parameters.Any(p => p.Name == "W1") == true;

    /// <summary>True when F3db is the currently-authoritative length-entry route (L otherwise).</summary>
    public bool MklopfUsesF3dbEntry => _target?.Parameters.Any(p => p.Name == "F3db") == true;

    /// <summary>Button label names the route it switches TO, not the one currently showing — a
    /// static "Entry mode" label with no indication of the destination would leave the user
    /// guessing what clicking it does.</summary>
    public string MklopfImpedanceToggleLabel => MklopfUsesWidthEntry ? "Use Z1/Z2" : "Use W1/W2";
    public string MklopfLengthToggleLabel     => MklopfUsesF3dbEntry  ? "Use L"     : "Use F3db";

    // ── Parameter rows ─────────────────────────────────────────────────────────

    public ObservableCollection<ParameterRowViewModel> Rows { get; } = [];

    /// <summary>
    /// brief-pch-6 R-pch6-11 — a component whose parameters fall into groups (a Propagation Channel's, design note §5.5): its rows in
    /// group order, each group's order kept, the first row of each carrying the group's heading. Nothing for any other component.
    /// </summary>
    private void GroupRows(SymbolKind kind)
    {
        string[] order = ["Geometry", "Large scale", "Small scale", "Ends", "Beam", "Realization"];
        if (Rows.Count == 0 || ComponentTypeRegistry.ParameterGroup(kind, Rows[0].Name) is null) return;
        int Index(ParameterRowViewModel r) => Array.IndexOf(order, ComponentTypeRegistry.ParameterGroup(kind, r.Name)) is var i and >= 0 ? i : order.Length;
        var sorted = Rows.OrderBy(Index).ToList();
        Rows.Clear();
        string? last = null;
        foreach (var r in sorted)
        {
            string group = ComponentTypeRegistry.ParameterGroup(kind, r.Name) ?? "";
            r.GroupHeading = group != last ? group : "";
            last = group;
            Rows.Add(r);
        }
    }

    /// <summary>A composed FET's instance switches (brief-modelcomposer-21), in their own collapsible group under the
    /// ordinary rows — the same row view models, so each commits exactly as any other row does.</summary>
    public ObservableCollection<ParameterRowViewModel> SwitchRows { get; } = [];

    public bool ShowModelSwitches => SwitchRows.Count > 0;

    /// <summary>brief-sdl-6 D7 — a cell instance's Variables group: one row per VAR of the cell. A blank row is the cell's
    /// own value (shown as the placeholder); a value typed there overrides that variable for this instance only.</summary>
    public ObservableCollection<ParameterRowViewModel> VariableRows { get; } = [];

    public bool ShowVariables => VariableRows.Count > 0;

    /// <summary>brief-sdl-10 D1 — for an instance of an EM component, the line saying which kind it is (what its geometry
    /// follows); null for anything else.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmKind))]
    private string? _emKindLine;

    public bool ShowEmKind => EmKindLine is not null;

    /// <summary>brief-sdl-10 D7 — the cell folder of the instance shown, when it is a placed cell; what Make These the
    /// Cell's Own Values acts on.</summary>
    private string? _instanceCellDir;

    /// <summary>brief-sdl-10 D7 — whether this instance states any of its cell's values of its own.</summary>
    public bool CanMakeCellOwnValues => _instanceCellDir is { } dir && _target is { } t
        && CircuitRF.Design.Layout.Em.ParametricEm.EmCapability.CellValueNames(dir) is var names
        && t.Parameters.Any(p => names.Contains(p.Name) && !string.IsNullOrWhiteSpace(p.Expression)
                                 && p.Name is not (ParametricModelRegistry.ModelParameter or ParametricModelRegistry.SetupParameter));

    /// <summary>The schematic this panel's instance is in, as a file — its cell folder's primary schematic.</summary>
    private string? SchematicPathForCommand()
    {
        if (_schematicVm?.EditModel.SchematicDirectory is not { Length: > 0 } dir) return null;
        string? cell = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(dir));
        if (cell is null) return null;
        var primary = CellFolder.ResolvePrimary(cell, ViewType.Schematic);
        return primary.ResolvedName is { } name ? Path.Combine(dir, name) : null;
    }

    /// <summary>brief-sdl-10 D7 — the workspace's sessions, through which a cell's VAR rows are written; the workspace
    /// itself unless set (a test sets it). Null when the schematic has no workspace host: the cell is then written on disk.</summary>
    internal ICellSchematicSessions? CellSessions
    {
        get => _cellSessions ?? _schematicVm?.CellResolver as ICellSchematicSessions;
        set => _cellSessions = value;
    }
    private ICellSchematicSessions? _cellSessions;

    /// <summary>The cell's schematic, when the plan moves a VAR of it and the workspace holds a session for it.</summary>
    private (string Csch, SchematicViewModel Session)? CellVarSession(CircuitRF.Design.Optimization.CellOwnValuesPlan plan)
    {
        if (plan.Refusal is not null || !plan.Values.Any(v => !v.IsParameter) || CellSessions is not { } sessions) return null;
        if (CircuitRF.Design.Layout.Em.ParametricEm.EmComponentKinds.Primary(plan.CellDir, ViewType.Schematic) is not { } csch) return null;
        return (csch, sessions.CellSession(csch));
    }

    private static string UnsavedCellRefusal(string cellName) =>
        $"Nothing was changed: {cellName}'s schematic has edits that are not saved. Save or undo them, then make these the " +
        "cell's own values.";

    /// <summary>brief-sdl-10 D7 — what Make These the Cell's Own Values would do for the instance shown; nothing written.
    /// Refused when the cell's schematic is open with unsaved edits, since the command saves it.</summary>
    public CircuitRF.Design.Optimization.CellOwnValuesPlan? PlanCellOwnValues()
    {
        if (_target is not { } t || SchematicPathForCommand() is not { } path) return null;
        var plan = CircuitRF.Design.Optimization.CellOwnValues.Plan(path, t.InstanceName, _schematicVm?.EditModel);
        return CellVarSession(plan) is { } cell && cell.Session.UndoRedo.IsModified
            ? plan with { Refusal = UnsavedCellRefusal(plan.CellName) } : plan;
    }

    /// <summary>
    /// brief-sdl-10 D7 — confirmed: the values written into the cell, then cleared from this instance as one undo step in
    /// this schematic. A VAR is written through the workspace's session for the cell's schematic, as one undo step there,
    /// and that session saved — the workspace resolves the cell through it, so the next Simulate reads the new value and a
    /// later save cannot put the old one back. A parameter default is written to the <c>.ccell</c>, which has no undo.
    /// Returns the status sentence, which says what Undo here does and does not restore.
    /// </summary>
    public string ApplyCellOwnValues(CircuitRF.Design.Optimization.CellOwnValuesPlan plan)
    {
        if (plan.Refusal is { } why || _target is not { } comp || _schematicVm is null) return plan.Refusal ?? "Nothing to do.";
        var written = new List<string>();
        bool varsInSession = false;
        if (CellVarSession(plan) is { } cell)
        {
            if (cell.Session.UndoRedo.IsModified) return UnsavedCellRefusal(plan.CellName);
            var (changes, names) = CircuitRF.Design.Optimization.CellOwnValues.VarChanges(cell.Session.EditModel, plan);
            IUiCommand? command = null;
            foreach (var (row, after) in changes)
            {
                IUiCommand one = new SetParametersCommand(cell.Session.EditModel, row, after);
                command = command is null ? one : new CompositeCommand(command, one);
            }
            if (command is not null)
            {
                cell.Session.Execute(command);
                CellSessions!.SaveCellSession(cell.Csch);
                varsInSession = true;
            }
            written.AddRange(names);
            written.AddRange(CircuitRF.Design.Optimization.CellOwnValues.WriteCellParameters(plan));
        }
        else written.AddRange(CircuitRF.Design.Optimization.CellOwnValues.WriteCell(plan));

        var moved = plan.Values.Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        var cleared = comp.Parameters.Select(p => moved.Contains(p.Name) ? new EditableParameter
        {
            Name = p.Name, Expression = "", Unit = "", ShowOnSchematic = p.ShowOnSchematic, Dimension = p.Dimension,
        } : p.Clone()).ToList();
        _schematicVm.Execute(new SetParametersCommand(_schematicVm.EditModel, comp, cleared));
        CellSymbolResolver.Invalidate(plan.CellDir);
        SetTarget(comp);
        written = written.Distinct(StringComparer.Ordinal).ToList();
        string undo = $" Undo here restores {comp.InstanceName}'s values only" +
                      (varsInSession ? $"; the VAR change is undone in {plan.CellName}'s schematic" : "") +
                      (plan.Values.Any(v => v.IsParameter) ? $"; a parameter default written to {plan.CellName}'s .ccell is not undone" : "") +
                      ".";
        return $"{string.Join(", ", written)} {(written.Count == 1 ? "is" : "are")} now {plan.CellName}'s own " +
               $"value{(written.Count == 1 ? "" : "s")}; {comp.InstanceName} no longer states {(written.Count == 1 ? "it" : "them")}." + undo;
    }

    /// <summary>Whether the Model switches group is open. Collapsed by default: the switches are a debugging view, and an
    /// instance with one off says so on the schematic either way.</summary>
    [ObservableProperty] private bool _modelSwitchesExpanded;

    // ── Embedded host: bind to selection ──────────────────────────────────────

    /// <summary>
    /// Bind this VM to an active schematic's selection (Properties-region embedded mode).
    /// Pass null to clear (no open schematic).
    /// </summary>
    public void SetContext(SchematicViewModel? vm)
    {
        if (_schematicVm is not null)
        {
            _schematicVm.Selection.Changed   -= OnSelectionChanged;
            _schematicVm.EditModel.Changed   -= OnModelChanged;
        }

        _schematicVm = vm;
        HookSchematicStack(vm);

        if (_schematicVm is not null)
        {
            _schematicVm.Selection.Changed += OnSelectionChanged;
            _schematicVm.EditModel.Changed += OnModelChanged;
            UpdateFromSelection();
        }
        else
        {
            SetTarget(null);
        }
    }

    // ── Dialog host: target one specific component ────────────────────────────

    /// <summary>
    /// Bind this VM to one specific component (dialog mode).
    /// The caller is responsible for calling Dispose when the dialog closes.
    /// </summary>
    public void SetTargetDirect(SchematicViewModel vm, EditableComponent comp, bool showClose = true)
    {
        if (_schematicVm is not null)
            _schematicVm.EditModel.Changed -= OnModelChanged;

        _schematicVm = vm;
        HookSchematicStack(vm);
        ShowClose = showClose;
        _schematicVm.EditModel.Changed += OnModelChanged;
        SetTarget(comp);
    }

    // ── Core SetTarget (single Ground/null guard point) ───────────────────────

    private void SetTarget(EditableComponent? comp)
    {
        bool targetChanged = !ReferenceEquals(_target, comp);
        // Ground / null / empty → empty state (single guard point per spec)
        if (comp is null || comp.Symbol == SymbolKind.Ground)
        {
            _target = null;
            IsEmptyState = true;
            Rows.Clear();
            SwitchRows.Clear();
            OnPropertyChanged(nameof(ShowModelSwitches));
            OnPropertyChanged(nameof(AllowsAddParameter));
            OnPropertyChanged(nameof(ShowAddSddEquation));
            NotifyMklopfState();
            NotifyTlinState(targetChanged);
            RefreshMicrostripSubstrate();
            UpdateCanRemoveTopGroup();
            return;
        }

        _target = comp;
        _isRefreshing = true;

        IsEmptyState      = false;
        TypeDisplayName   = TypeDisplayNameFor(comp);
        // SL3 R-sl3-9: the third surface. This is the instance's own Properties inspector, so it says
        // what changed about the cell THIS instance references, and offers the one explicit gesture
        // that accepts it (R-sl3-10).
        InterfaceChangedNoticeText = _schematicVm?.InterfaceChangeFor(comp.CellRef)?.InstanceNotice ?? "";
        // TM2 R-tm2-12: the second of SL3's three surfaces, reused rather than added to. It says where
        // the cell went, and offers the one explicit gesture that adopts it (R-tm2-13).
        MovedNoticeText            = _schematicVm?.MovedCellFor(comp.CellRef)?.InstanceNotice ?? "";
        StagedInstanceName = comp.InstanceName;
        ShowTypeLabel     = comp.ShowTypeLabel;
        ShowInstanceName  = comp.ShowInstanceName;
        ModelsExistingArtwork = comp.FromArtwork;
        OnPropertyChanged(nameof(ShowModelsExistingArtwork));

        // Build rows — NumPorts, NumFreqs, blank-name params, and SnP-specific params omitted.
        // SnP components use a custom panel instead of generic rows.
        //
        // (See AdoptCellDeclaredParameters below for why a cell-ref component is topped up first.)
        Rows.Clear();
        SwitchRows.Clear();
        VariableRows.Clear();
        if (_schematicVm is not null && comp.Symbol is not (SymbolKind.Snp or SymbolKind.EmFieldData or SymbolKind.Deembed))
        {
            AdoptCellDeclaredParameters(comp);
            var (cellVars, emSetups) = AdoptCellVariablesAndModel(comp);
            if (comp.Symbol == SymbolKind.SpiceModel) AdoptSpiceModelDeclaredParameters(comp);
            if (comp.Symbol == SymbolKind.ComposedFET) AdoptComposedFetSwitches(comp);
            if (comp.Symbol == SymbolKind.Tfr) AdoptTfrFilm(comp);
            AdoptInitialCondition(comp);

            var built = new List<ParameterRowViewModel>();
            foreach (var param in comp.Symbol == SymbolKind.Filter ? FilterRowParameters(comp) : comp.Parameters)
            {
                if (param.Name is "NumPorts" or "NumFreqs" or "CvData" || string.IsNullOrEmpty(param.Name)) continue;

                // The footprint row below owns `Footprint`, for the same reason the VerilogA panel
                // owns `OpVars`: it is a choice from a closed list, not a value, and a text box for
                // it is a box where `smt:0403` can be typed. Offered in one place so the two cannot
                // disagree — and a generic row would also be a SECOND write path, which R-fp2-1a
                // says there is not.
                if (ArtworkParameters.IsArtworkOnly(param.Name)) continue;

                // A wBond's own panel owns the parameters that are not text — see
                // IsWBondPanelParameter for the list and the reason each is on it. `Temp` and the
                // unsuffixed `LoopHeight`/`Diameter` are ordinary expression values and stay as
                // generic rows, which is what makes a VAR reference typable in them (WB44 property
                // 4). `GroundPlane` left them on 2026-08-17: it is read as a BOOLEAN, so a picker
                // states the three values that work instead of a box that accepts anything.
                if (comp.Symbol == SymbolKind.WBond && IsWBondPanelParameter(param.Name)) continue;

                // A Match's `Design` is the WHOLE design, base64 of its JSON (match.md §7.2) — the
                // same "gibberish row" wBond's own `Design` was, and hidden for the same reason. The
                // ECHO parameters (F1/F2/Bands/F3-F6/Order/Response/Form/R1/R2) went with it on
                // 2026-08-28: the Designer writes them and nothing reads them back, so a row is an
                // edit box that changes a label and not the circuit — see IsMatchPanelParameter for
                // the reasoning. A name the registry does not declare still gets its row.
                if (comp.Symbol == SymbolKind.Match && IsMatchPanelParameter(param.Name)) continue;

                // A VerilogA's own panel owns `OpVars`: it is a two-state setting, not a value, and
                // a text row for it would be a box where "maybe" can be typed. Offered in one place
                // so the two cannot disagree.
                if (comp.Symbol == SymbolKind.VerilogA &&
                    param.Name.Equals(ComponentModelFactory.VerilogAOpVarsParam,
                                      StringComparison.OrdinalIgnoreCase)) continue;
                // The Noise row owns `Noise` (brief NZ-1), on every kind that has one.
                if (HasNoiseRow(comp) &&
                    param.Name.Equals(ComponentTypeRegistry.NoiseParameter, StringComparison.OrdinalIgnoreCase)) continue;
                // The Step row owns `Step` on the microstrip parts.
                if (ComponentTypeRegistry.HasStepSwitch(comp.Symbol) &&
                    param.Name.Equals(ComponentTypeRegistry.StepParameter, StringComparison.OrdinalIgnoreCase)) continue;
                if (ComponentTypeRegistry.HasFieldSwitch(comp.Symbol) &&
                    param.Name.Equals(ComponentTypeRegistry.FieldSolveParameter, StringComparison.OrdinalIgnoreCase)) continue;
                if (ComponentTypeRegistry.HasOpenEndSwitch(comp.Symbol) &&
                    param.Name.Equals(ComponentTypeRegistry.OpenEndParameter, StringComparison.OrdinalIgnoreCase)) continue;
                // …and its symbol picker owns `Symbol` and `Terminals` (brief-vendorlib-7).
                if (comp.Symbol == SymbolKind.VerilogA && IsVerilogASymbolPanelParameter(param.Name)) continue;

                // A SpiceModel's own panel owns File, Name, PinConfig and Pitch — the file it runs
                // and how the box is drawn. What is left as a generic row is exactly the chosen
                // .subckt's declared parameters, which is what a row is FOR.
                if (comp.Symbol == SymbolKind.SpiceModel
                    && SpiceModelSymbolProvider.IsPanelParameter(param.Name)) continue;
                // A placed library model's Glyph is its symbol's, carried for a missing library (brief vendorlib-9).
                if (IsVendorModelComponent(comp) && param.Name == VendorModelRefs.GlyphParameter) continue;
                // …and its Corner, a choice from the model's corners, offered in the part panel (brief vendorlib-13).
                if (IsVendorModelComponent(comp) && param.Name == CellCorner.SelectorParameter) continue;

                var row = new ParameterRowViewModel(param, _schematicVm, comp.Symbol, comp);
                if (comp.Symbol == SymbolKind.Package && param.Name[0] is 'L' or 'C') row.ExpressionPlaceholder = "estimated";
                row.OfferCoaxMaterials();
                if (row.IsFilePathParam) row.PickFileAsync = IsArrayRecordRow(row) ? PickArrayRecordAsync : PickModelFileAsync;
                if (comp.Symbol == SymbolKind.WBond)
                {
                    row.ExpressionPlaceholder = WBondPlaceholderFor(param.Name);
                    ConfigureWBondTemperatureRow(row);
                }
                if (comp.Symbol == SymbolKind.ComposedFET && ComposedSwitches.IsSwitch(param.Name))
                {
                    SwitchRows.Add(row);
                    continue;
                }
                if (cellVars.FirstOrDefault(v => v.Name == param.Name) is { } cellVar)
                {
                    row.ExpressionPlaceholder = $"cell: {cellVar.Expression} {cellVar.Unit}".TrimEnd();
                    VariableRows.Add(row);
                    continue;
                }
                if (emSetups is not null && param.Name == ParametricModelRegistry.ModelParameter)
                    row.SetRuntimeChoices([ParametricModelRegistry.CircuitValue, ParametricModelRegistry.EmValue]);
                if (emSetups is { Count: > 1 } setups && param.Name == ParametricModelRegistry.SetupParameter)
                    row.SetRuntimeChoices([.. setups], "(choose a setup)");
                built.Add(row);
            }

            // WHICH FILE the part is modelled from comes first, then WHICH FORMULATION of it, then the
            // values. That is the order the questions actually arrive in — the later answers only mean
            // anything once the earlier ones are settled — and it puts the two a user of an imported kit
            // reaches for at the top instead of buried among a dozen numbers. Stable within each group,
            // so the kit's own ordering survives.
            //
            // ModelLibrary is the exception, and it goes LAST (owner-reported). It is file-valued, so
            // the rule above put it first on EVERY kit part — the very top of the dialog, on all 110 of
            // them — while being an override almost nobody ever sets and one that does nothing at all
            // on a part the kit defines with its own netlist. A row that leads every part and applies
            // to few reads as a required first step, which is precisely how it came to be filled in
            // with a path that then failed to parse. The rule it is an exception to is about a file the
            // KIT asked for; this one is circuitRF's own.
            bool IsOwnOverride(ParameterRowViewModel r) =>
                r.Name.Equals(PdkPartInstaller.ModelLibraryParameter, StringComparison.Ordinal);

            // A REGISTRY-declared picker (a Filter's Response, an Amp's IP3Ref) is not floated: the
            // reordering above is about a kit part, whose file and formulation genuinely come first,
            // and a built-in's parameters already arrive in the order they read in.
            bool IsFloatedChoice(ParameterRowViewModel r) => r.IsChoiceParam && !r.IsRegistryChoiceParam;

            foreach (var row in built.Where(r => r.IsFilePathParam && !IsOwnOverride(r))) Rows.Add(row);
            foreach (var row in built.Where(r => !r.IsFilePathParam && IsFloatedChoice(r))) Rows.Add(row);
            foreach (var row in built.Where(r => !r.IsFilePathParam && !IsFloatedChoice(r))) Rows.Add(row);
            foreach (var row in built.Where(IsOwnOverride)) Rows.Add(row);
            ConfigureTestPadRows();
            ConfigurePackageRows();
            ConfigureFilterRows();
            GroupRows(comp.Symbol);
        }

        if (comp.Symbol is SymbolKind.Snp or SymbolKind.Deembed) AdoptDefaultSnpParameters(comp);

        _isRefreshing = false;

        OnPropertyChanged(nameof(ShowModelSwitches));
        OnPropertyChanged(nameof(ShowVariables));
        OnPropertyChanged(nameof(IsSnp));
        OnPropertyChanged(nameof(IsSnpSymbolPicker));
        OnPropertyChanged(nameof(IsEmFieldData));
        OnPropertyChanged(nameof(IsDataFileBlock));
        OnPropertyChanged(nameof(IsSpiceModel));
        if (comp.Symbol != SymbolKind.SpiceModel && !IsVendorModelComponent(comp)) IsVendorPart = false;
        OnPropertyChanged(nameof(IsVendorModel));
        OnPropertyChanged(nameof(IsFileSpiceModel));
        OnPropertyChanged(nameof(ShowVendorPartPanel));
        OnPropertyChanged(nameof(IsWBond));
        NotifyModSourceState();
        OnPropertyChanged(nameof(ShowFootprintRow));
        OnPropertyChanged(nameof(IsVerilogA));
        OnPropertyChanged(nameof(ShowCvEditorButton));
        OnPropertyChanged(nameof(ShowAddModelParameter));
        OnPropertyChanged(nameof(ShowAddChannelParameter));
        OnPropertyChanged(nameof(AllowsAddParameter));
        OnPropertyChanged(nameof(ShowAddSddEquation));
        NotifyMklopfState();
        NotifyTlinState(targetChanged);
        RefreshMicrostripSubstrate();
        UpdateCanRemoveTopGroup();
        RefreshFootprintPanel();
        if (comp.Symbol is SymbolKind.Snp or SymbolKind.Deembed) RefreshSnpProperties();
        if (comp.Symbol == SymbolKind.EmFieldData) RefreshEmFieldDataProperties();
        if (comp.Symbol == SymbolKind.SpiceModel) RefreshSpiceModelProperties();
        if (IsVendorModelComponent(comp)) RefreshVendorModel();
        if (comp.Symbol == SymbolKind.WBond) RefreshWBondProperties();
        RefreshMatchProperties();
        OnPropertyChanged(nameof(IsFilter));
        RefreshVerilogAPanel();
        SyncVerilogAFromModelFile();
        SyncComposedFetSymbol();
        RefreshComposedFetSymbolChoices();
    }

    /// <summary>
    /// Gives a placed SnP instance any FIXED param it is missing (e.g. <c>InterpDomain</c>, added
    /// after some instances were already placed/saved), seeded at its registry default.
    ///
    /// <para><b>Why an instance can be missing one at all.</b> Unlike the generic parameter rows,
    /// the SnP panel's combos (<see cref="SnpInterpModeIndex"/>, <see cref="SnpInterpDomainIndex"/>,
    /// …) write through <see cref="ApplySnpParam"/>, which only ever SETS an existing row's
    /// expression — it does not add a missing one. Without this top-up, selecting "MA" on an
    /// instance saved before <c>InterpDomain</c> existed silently no-ops (nothing to find and set),
    /// so the combo appears to change while nothing is actually written — reported as "the setting
    /// reverts to RI every time the dialog is reopened". Mirrors
    /// <see cref="AdoptCellDeclaredParameters"/>'s same shape of bug for cell-ref instances.</para>
    ///
    /// <para><b>No undo entry, and never a value change.</b> Same rule as
    /// <see cref="AdoptCellDeclaredParameters"/>: opening a dialog is not an edit, and an existing
    /// value — however it got there — is never touched.</para>
    /// </summary>
    private static void AdoptDefaultSnpParameters(EditableComponent comp)
    {
        var defaults = ComponentTypeRegistry.DefaultParameters(comp.Symbol, comp.PortCount);
        foreach (var d in defaults)
        {
            if (comp.Parameters.Any(p => p.Name.Equals(d.Name, StringComparison.Ordinal))) continue;
            comp.Parameters.Add(new EditableParameter
            {
                Name            = d.Name,
                Expression      = d.Expression,
                Unit            = d.Unit,
                Dimension       = d.Dimension,
                ShowOnSchematic = d.ShowOnSchematic,
            });
        }
    }

    /// <summary>
    /// Gives a composed FET placed before its switches existed (brief-modelcomposer-21) the switch rows, at their
    /// defaults — the instance it already is — and the blank Rth, Cth and Temp rows. Same rule as <see cref="AdoptDefaultSnpParameters"/>: no undo entry, and an
    /// existing value is never touched.
    /// </summary>
    private static void AdoptComposedFetSwitches(EditableComponent comp)
    {
        foreach (var d in ComponentTypeRegistry.DefaultParameters(SymbolKind.ComposedFET, comp.PortCount))
        {
            // The switches and the thermal pair arrived after the first composed FETs were placed.
            if (!ComposedSwitches.IsSwitch(d.Name) && d.Name is not ("Rth" or "Cth" or "Temp")) continue;
            if (comp.Parameters.Any(p => p.Name.Equals(d.Name, StringComparison.Ordinal))) continue;
            comp.Parameters.Add(new EditableParameter
            {
                Name            = d.Name,
                Expression      = d.Expression,
                Unit            = d.Unit,
                Dimension       = d.Dimension,
                ShowOnSchematic = d.ShowOnSchematic,
            });
        }
    }

    /// <summary>
    /// Gives a TFR placed before its film could be chosen the empty Film row, which is the first film: the instance it already
    /// is. Same rule as <see cref="AdoptDefaultSnpParameters"/>.
    /// </summary>
    private static void AdoptTfrFilm(EditableComponent comp)
    {
        if (comp.Parameters.Any(p => p.Name.Equals(MmicPassiveInjection.FilmParam, StringComparison.Ordinal))) return;
        var d = ComponentTypeRegistry.DefaultParameters(SymbolKind.Tfr, comp.PortCount).Single(x => x.Name == MmicPassiveInjection.FilmParam);
        comp.Parameters.Add(new EditableParameter
        {
            Name            = d.Name,
            Expression      = d.Expression,
            Unit            = d.Unit,
            Dimension       = d.Dimension,
            ShowOnSchematic = d.ShowOnSchematic,
        });
    }

    /// <summary>Offers a capacitor's starting voltage or an inductor's starting current as a blank row, which is the part as it
    /// is. Same rule as <see cref="AdoptDefaultSnpParameters"/>: no undo entry, and an existing value is never touched.</summary>
    private static void AdoptInitialCondition(EditableComponent comp)
    {
        if (ComponentTypeRegistry.InitialConditionParameter(comp.Symbol) is not { } d || !string.IsNullOrEmpty(comp.CellRef)) return;
        if (comp.Parameters.Any(p => p.Name.Equals(d.Name, StringComparison.OrdinalIgnoreCase))) return;
        comp.Parameters.Add(new EditableParameter
        {
            Name = d.Name, Expression = d.Expression, Unit = d.Unit, Dimension = d.Dimension, ShowOnSchematic = d.ShowOnSchematic,
        });
    }

    /// <summary>
    /// Gives a placed cell reference any parameter its cell declares but the instance does not yet
    /// carry, seeded at the cell's own default.
    ///
    /// <para><b>Why an instance can be missing one at all.</b> An instance's parameter list is
    /// seeded from the cell's published interface at placement — so a cell that GAINS a parameter
    /// afterwards leaves every instance placed before then without it. For an imported kit that is
    /// the ordinary case, not an edge one: the declarations a kit needs are picked up from the
    /// workspace's own kit folder at every open, precisely so a user can add them without
    /// re-importing, and parts placed before that must not be left behind.</para>
    ///
    /// <para><b>No undo entry, and never a value change.</b> This adds only what is absent, at the
    /// cell's declared default — the same value extraction would have used for a missing parameter
    /// anyway. Opening a dialog is not an edit, so it must not land on the undo stack; and an
    /// existing value is never touched, because it may well have been set deliberately.</para>
    /// </summary>
    /// <summary>
    /// brief-sdl-6 — tops a cell instance up, as <see cref="AdoptCellDeclaredParameters"/> does (no undo entry: opening a
    /// dialog is not an edit), with a BLANK row per cell VAR it does not override — blank is the cell's own value, and the
    /// extraction drops it — and, for an EM-capable cell, with <c>Model = Circuit</c> and, when the layout has several EM
    /// setups, an <c>EmSetup</c> row to pick one. Returns the cell's VARs and the setup names (null when not EM-capable).
    /// </summary>
    private (IReadOnlyList<CellVariable> Vars, IReadOnlyList<string>? Setups) AdoptCellVariablesAndModel(EditableComponent comp)
    {
        _instanceCellDir = null;
        EmKindLine = null;
        if (comp.CellRef is not { Length: > 0 } cellRef || _schematicVm is null || PdkKitRegistry.IsKitRef(cellRef)
            || VendorModelRefs.IsRef(cellRef))
            return ([], null);
        string dir = _schematicVm.EditModel.SchematicDirectory ?? "";
        if (dir.Length == 0) return ([], null);
        string? cellDir;
        try { cellDir = ExternalCellRef.ResolveCellDir(cellRef, dir, _schematicVm.KitWorkspaceRoot, out _, out _); }
        catch (Exception) { return ([], null); }
        if (cellDir is null) return ([], null);

        var ccellParams = CellSymbolResolver.ResolveCcell(cellRef, dir, _schematicVm.KitWorkspaceRoot)?.Parameters ?? [];
        var vars = CellVariables.Of(cellDir).Where(v => !ccellParams.Any(p => p.Name == v.Name)).ToList();
        foreach (var v in vars)
            if (!comp.Parameters.Any(p => p.Name == v.Name))
                comp.Parameters.Add(new EditableParameter { Name = v.Name, Expression = "", Unit = "", ShowOnSchematic = false });

        _instanceCellDir = cellDir;
        // brief-sdl-10 D1 — an EM component's instance states its kind.
        var kind = CircuitRF.Design.Layout.Em.ParametricEm.EmComponentKinds.Of(cellDir);
        EmKindLine = kind.Kind == CircuitRF.Design.Layout.Em.ParametricEm.EmComponentKind.None ? null : kind.Sentence;
        OnPropertyChanged(nameof(CanMakeCellOwnValues));
        if (!CircuitRF.Design.Layout.Em.ParametricEm.EmCapability.IsCapable(cellDir)) return (vars, null);
        var setups = CircuitRF.Design.Layout.Em.ParametricEm.EmCapability.SetupsFor(cellDir)
                         .Select(CircuitRF.Design.Layout.Em.ParametricEm.EmCapability.SetupLabel).ToList();
        if (!comp.Parameters.Any(p => p.Name == ParametricModelRegistry.ModelParameter))
            comp.Parameters.Insert(0, new EditableParameter
            {
                Name = ParametricModelRegistry.ModelParameter, Expression = ParametricModelRegistry.CircuitValue, Unit = "",
                ShowOnSchematic = false,
            });
        if (setups.Count > 1 && !comp.Parameters.Any(p => p.Name == ParametricModelRegistry.SetupParameter))
            comp.Parameters.Insert(1, new EditableParameter
            {
                Name = ParametricModelRegistry.SetupParameter, Expression = "", Unit = "", ShowOnSchematic = false,
            });
        return (vars, setups);
    }

    private void AdoptCellDeclaredParameters(EditableComponent comp)
    {
        if (comp.CellRef is not { Length: > 0 } cellRef) return;
        if (_schematicVm is null) return;

        // One accessor for both reference forms — a kit part resolves from memory and needs no
        // schematic directory, a cell folder resolves from disk and does.
        string dir = _schematicVm.EditModel.SchematicDirectory ?? "";
        if (dir.Length == 0 && !PdkKitRegistry.IsKitRef(cellRef) && !VendorModelRefs.IsRef(cellRef)) return;

        try
        {
            if (CellSymbolResolver.ResolveCcell(cellRef, dir, _schematicVm.KitWorkspaceRoot) is not { } cell) return;

            var declared = cell.Parameters;
            for (int i = 0; i < declared.Count; i++)
            {
                var d = declared[i];
                if (string.IsNullOrWhiteSpace(d.Name)) continue;
                if (comp.Parameters.Any(p => p.Name.Equals(d.Name, StringComparison.Ordinal))) continue;

                comp.Parameters.Insert(Math.Min(i, comp.Parameters.Count), new EditableParameter
                {
                    Name            = d.Name,
                    Expression      = d.DefaultExpression,
                    Unit            = d.Unit,
                    Dimension       = d.Dimension,
                    ShowOnSchematic = d.ShowOnSchematic,
                });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // An unreadable .ccell leaves the instance exactly as it was.
        }
    }


    // ── VerilogA: the model file answers Model and Pins ───────────────────────

    /// <summary>Non-empty when the chosen model file could not be read — shown under the rows so a
    /// bad pick says so at the moment it is made, not at Run.</summary>
    [ObservableProperty] private string _verilogAFileNote = "";

    public bool HasVerilogAFileNote => VerilogAFileNote.Length > 0;
    partial void OnVerilogAFileNoteChanged(string value) => OnPropertyChanged(nameof(HasVerilogAFileNote));

    /// <summary>Guards the one place this makes an edit of its own, so committing Model/Pins cannot
    /// re-enter through <c>EditModel.Changed</c>.</summary>
    private bool _syncingVerilogA;

    /// <summary>
    /// Reads the component's chosen <c>.osdi</c> and lets it answer the two questions a user
    /// otherwise has to answer from memory: which device type is in there (<c>Model</c>), and how
    /// many terminals it has (<c>Pins</c>).
    ///
    /// <para><b>Autofill only fills in what the file settles, and never overrules the user.</b>
    /// <c>Pins</c> is set from the selected model because the model states it and a wrong value
    /// draws the wrong symbol; <c>Model</c> is filled in only when the file declares exactly ONE
    /// type — with several, the choice is genuinely the user's and the row becomes a picker rather
    /// than being decided for them.</para>
    ///
    /// <para>One <see cref="SetParametersCommand"/> so the autofill is a single undo entry, and only
    /// when something actually differs — otherwise merely opening the dialog would dirty the
    /// schematic.</para>
    /// </summary>
    private void SyncVerilogAFromModelFile()
    {
        if (_syncingVerilogA) return;
        if (_target is null || _schematicVm is null || _target.Symbol != SymbolKind.VerilogA)
        {
            VerilogAFileNote = "";
            VerilogAUnknownParamsNote = "";
            VerilogAThermalNote = "";
            return;
        }

        string file = VerilogAModelFile();

        // Describing starts the model-hosting worker; VerilogAModelIntrospection caches by path and
        // mtime, so this is one launch per distinct file rather than one per model change.
        var declared = VerilogAModelIntrospection.Describe(file, out string? error);
        VerilogAFileNote = file.Trim().Length == 0 || error is null ? "" : error;

        // What the compile step said, when the chosen file was Verilog-A SOURCE. It goes to the
        // MESSAGES PANEL, not into this dialog: it is ordinary progress rather than a problem with
        // the component, it can run to several lines naming a compiler path and an artefact path,
        // and the dialog has no room reserved for it. Posted through the owning schematic's own
        // sink, so it lands in the window the user is working in.
        //
        // Describe clears the note on entry, so this is one post per compile — a cache hit says
        // nothing, and re-opening the dialog on an unchanged file stays silent.
        if (VerilogAModelIntrospection.LastCompileNote is { Length: > 0 } compileNote)
            _schematicVm.MessageSink?.Info(compileNote, file.Trim().Length == 0 ? null : file.Trim());

        var modelRow = Rows.FirstOrDefault(r => r.Name.Equals(ComponentModelFactory.VerilogAModelParam, StringComparison.Ordinal));
        // Offered whenever the file declares ANYTHING, one type included. A one-entry picker was
        // previously suppressed as a control that cannot do anything, which was true of the control
        // and false of the dialog: with the choices hidden, the row was a bare text box holding a
        // name the user had never typed, and nothing on screen said it had come from the file or
        // that it was the only thing the file offered. The combo box IS that statement.
        modelRow?.SetRuntimeChoices([.. declared.Select(m => m.TypeId)]);

        string modelValue = ParamValue(_target, ComponentModelFactory.VerilogAModelParam);

        // What the component would run as: its own Model when that names a type this file actually
        // declares, and otherwise the file's default. "Otherwise" covers BOTH a component that has
        // never been set and one whose File was just re-pointed at a different model — in the second
        // case the old name is not a choice the user is still making, it is a leftover that Run
        // refuses by name.
        var fallback = VerilogAModelIntrospection.Default(declared);
        string effectiveModel =
            VerilogAModelIntrospection.Select(declared, modelValue) is not null ? modelValue
            : fallback?.TypeId ?? modelValue;

        var selectedOrNull = VerilogAModelIntrospection.Select(declared, effectiveModel);

        // Pins stops taking edits the moment a model is settled: the terminal count is the model's
        // own statement about itself, so typing a different one only draws a symbol with leads the
        // device does not have. It stays editable while no model is settled — a component whose file
        // has not been chosen yet still has to be placeable and wireable.
        Rows.FirstOrDefault(r => r.Name.Equals(ComponentModelFactory.VerilogAPinsParam, StringComparison.Ordinal))
            ?.SetExpressionReadOnly(selectedOrNull is not null);

        if (selectedOrNull is not { } selected)
        {
            VerilogAUnknownParamsNote = "";
            VerilogAThermalNote = "";
            return;
        }

        FlagUndeclaredParameters();
        NoteOmittedThermalTerminal(selected);

        // Written onto the component rather than merely shown, because a blank Model is not a
        // neutral state: CreateVerilogAModel refuses one outright the moment a file declares more
        // than one type. Leaving it blank stores a component that cannot run.
        string desiredModel = selected.TypeId;
        string desiredPins  = selected.PinCount.ToString(CultureInfo.InvariantCulture);
        // The model's terminal names, STORED — the symbol binds its pins to them, and a binding read from a per-user
        // cache would wire one way here and another in a headless run (brief-vendorlib-7). Written only when the
        // model names its terminals; an unnamed model has nothing to bind.
        string desiredTerminals = selected.TerminalLabels.Count == 0 ? ""
            : VerilogASymbolProvider.FormatTerminals(selected.TerminalLabels, selected.ThermalTerminals);

        bool modelDiffers = !modelValue.Equals(desiredModel, StringComparison.Ordinal);
        bool pinsDiffers  = !ParamValue(_target, ComponentModelFactory.VerilogAPinsParam)
                                .Equals(desiredPins, StringComparison.Ordinal);
        bool terminalsDiffers = desiredTerminals.Length > 0
            && !ParamValue(_target, ComponentModelFactory.VerilogATerminalsParam).Equals(desiredTerminals, StringComparison.Ordinal);
        if (!modelDiffers && !pinsDiffers && !terminalsDiffers) return;

        var updated = _target.Parameters.Select(p => p.Clone()).ToList();
        foreach (var p in updated)
        {
            if (modelDiffers && p.Name.Equals(ComponentModelFactory.VerilogAModelParam, StringComparison.Ordinal))
                p.Expression = desiredModel;
            else if (pinsDiffers && p.Name.Equals(ComponentModelFactory.VerilogAPinsParam, StringComparison.Ordinal))
                p.Expression = desiredPins;
            else if (terminalsDiffers && p.Name.Equals(ComponentModelFactory.VerilogATerminalsParam, StringComparison.Ordinal))
            {
                p.Expression = desiredTerminals;
                terminalsDiffers = false;
            }
        }
        if (terminalsDiffers)
            updated.Add(new EditableParameter
                { Name = ComponentModelFactory.VerilogATerminalsParam, Expression = desiredTerminals, ShowOnSchematic = false });

        // The rows this replaces are rebuilt by OnModelChanged's own stale-binding check — see there
        // for why a same-name SetParametersCommand needs one. The guard below only stops THIS method
        // re-entering; it deliberately does not stop the rebuild.
        _syncingVerilogA = true;
        try { _schematicVm.Execute(new SetParametersCommand(_schematicVm.EditModel, _target, updated)); }
        finally { _syncingVerilogA = false; }

        // The rows that were on screen a moment ago are gone — the command replaced every parameter,
        // so OnModelChanged's stale-binding check rebuilt them. Run once more against the fresh ones
        // to re-apply the Pins read-only state that went with them. This cannot loop: nothing differs
        // now, so it reaches the "no change" return above without executing anything.
        SyncVerilogAFromModelFile();
    }

    // ── ComposedFET: the model's symbol follows its File (brief-modelcomposer-1 R-mc1-9) ──────────

    /// <summary>The File this composed FET carried when last looked at; null until the target is
    /// first seen, so opening the dialog is never mistaken for an edit.</summary>
    private string? _composedFetFile;
    private EditableComponent? _composedFetTarget;
    private bool _syncingComposedFet;

    /// <summary>
    /// Copies the model's own <c>Symbol</c> into a composed FET when its <c>File</c> changes — what
    /// placing one does — unless the instance carries a symbol of its own choosing (one that is not
    /// the previous model's). One <see cref="SetParametersCommand"/>, so it is one undo step with the
    /// File edit's own.
    /// </summary>
    private void SyncComposedFetSymbol()
    {
        if (_syncingComposedFet) return;
        // Per COMPONENT, not per SetTarget: a parameter command rebuilds the rows through SetTarget
        // on the same component, and that must not forget the File it carried before the edit.
        if (!ReferenceEquals(_target, _composedFetTarget))
        {
            _composedFetTarget = _target;
            _composedFetFile   = null;
        }
        if (_target is null || _schematicVm is null || _target.Symbol != SymbolKind.ComposedFET) return;

        string  file     = ParamValue(_target, ComposedFetSymbolProvider.FileParameter);
        string? previous = _composedFetFile;
        _composedFetFile = file;
        if (previous is null || previous.Equals(file, StringComparison.Ordinal)) return;

        string? dir      = _schematicVm.EditModel.SchematicDirectory;
        string  current  = ParamValue(_target, ComposedFetSymbolProvider.SymbolParameter);
        if (current.Length > 0 && current != (ComposedFetSymbolProvider.ModelSymbol(previous, dir) ?? "")) return;

        string desired = ComposedFetSymbolProvider.ModelSymbol(file, dir) ?? "";
        if (desired.Equals(current, StringComparison.Ordinal)) return;

        var updated = _target.Parameters.Select(p => p.Clone()).ToList();
        if (updated.FirstOrDefault(p => p.Name == ComposedFetSymbolProvider.SymbolParameter) is { } row)
            row.Expression = desired;
        else
            updated.Add(new EditableParameter { Name = ComposedFetSymbolProvider.SymbolParameter, Expression = desired, ShowOnSchematic = false });

        _syncingComposedFet = true;
        try { _schematicVm.Execute(new SetParametersCommand(_schematicVm.EditModel, _target, updated)); }
        finally { _syncingComposedFet = false; }
    }

    /// <summary>The symbols the last-listed model could take, keyed by what decides them; listing walks the workspace's
    /// <c>.csym</c> files, so it is not repeated on every parameter edit.</summary>
    private (string Key, IReadOnlyList<string> Values)? _composedFetSymbolChoices;

    /// <summary>
    /// Makes a composed FET's <c>Symbol</c> row a picker over the symbols its model can take — the standard FET, the
    /// library FET symbols, and each workspace <c>.csym</c> whose pins fit (<see cref="ModelSymbols.Candidates"/>, the
    /// list the Model Composer's Export step offers). Blank, the model's own symbol, is the first entry.
    /// </summary>
    private void RefreshComposedFetSymbolChoices()
    {
        if (_target is null || _target.Symbol != SymbolKind.ComposedFET) return;
        var row = Rows.FirstOrDefault(r => r.Name.Equals(ComposedFetSymbolProvider.SymbolParameter, StringComparison.Ordinal));
        if (row is null) return;

        string? dir     = _schematicVm?.EditModel.SchematicDirectory;
        string  file    = ParamValue(_target, ComposedFetSymbolProvider.FileParameter);
        string? path    = ComposedFetSymbolProvider.ResolvePath(file, dir);
        string? baseDir = path is not null ? System.IO.Path.GetDirectoryName(path) : dir;
        string? ws      = WBondSymbolProvider.WorkspaceRootOf(dir);
        bool    thermal = ComposedFetSymbolProvider.ModelSelfHeats(file, dir);

        string key = $"{ws}|{baseDir}|{thermal}";
        if (_composedFetSymbolChoices is not { } cached || cached.Key != key)
        {
            IReadOnlyList<string> values = baseDir is null
                ? [.. ModelSymbols.LibraryNames]
                : [.. ModelSymbols.Candidates(ws, baseDir, thermal).Select(c => c.Value).Where(v => v.Length > 0)];
            _composedFetSymbolChoices = cached = (key, values);
        }

        string modelSymbol = (ComposedFetSymbolProvider.ModelSymbol(file, dir) ?? "").Trim();
        string standard    = thermal ? "FET (standard, with T pin)" : "FET (standard)";
        row.SetRuntimeChoices(cached.Values, modelSymbol.Length == 0 ? standard : $"{modelSymbol} (model default)");
    }

    /// <summary>True for a VerilogA component — the only one whose parameters come from a file.</summary>
    public bool ShowAddModelParameter => _target?.Symbol == SymbolKind.VerilogA;

    /// <summary>True for a Propagation Channel: placed with a dozen rows, everything else is added from its picker.</summary>
    public bool ShowAddChannelParameter => _target?.Symbol == SymbolKind.PropagationChannel;

    /// <summary>
    /// Adds one parameter to a Propagation Channel, chosen from what its path-loss model, the channel itself and the
    /// added losses take (<see cref="ComponentTypeRegistry.ChannelAddableParameters"/>). Seeded at the model's own
    /// default where it states one, otherwise blank, which is no override.
    /// </summary>
    /// <remarks>
    /// Without it a placed channel could only ever carry the rows it was placed with: Environment, Floors, Fading,
    /// Drop and the rest were reachable by copying a channel that already had them or by editing the file.
    /// </remarks>
    [RelayCommand]
    private async Task AddChannelParameter()
    {
        if (_target is null || _schematicVm is null || PickModelParameterAsync is null) return;
        if (_target.Symbol != SymbolKind.PropagationChannel) return;

        string pathLoss = ParamValue(_target, "PathLoss");
        var choices = ComponentTypeRegistry.ChannelAddableParameters(pathLoss)
            .Select(c => new VerilogAParameterInfo(c.Name, c.Group, c.Unit, $"{c.Group}: {c.Description}",
                                                   c.Default.Length > 0 ? c.Default : null))
            .ToList();

        var present = _target.Parameters.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var picked  = await PickModelParameterAsync(
            pathLoss.Length > 0 ? $"{_target.InstanceName} (PathLoss={pathLoss})" : _target.InstanceName, choices, present);
        if (picked is null) return;

        var updated = _target.Parameters.Select(p => p.Clone()).ToList();
        updated.Add(new EditableParameter
        {
            Name            = picked.Name,
            Expression      = picked.DefaultText ?? "",
            Unit            = "",      // a bare number is the parameter's own SI unit, as the picker shows it
            Dimension       = UnitDimension.None,
            ShowOnSchematic = false,
        });
        _schematicVm.Execute(new SetParametersCommand(_schematicVm.EditModel, _target, updated));
    }

    /// <summary>
    /// Names on the component that the chosen model does not declare.
    ///
    /// <para>The worker refuses an unknown name outright rather than ignoring it — a model matches
    /// by keyword and drops what it does not recognise, so a typo would otherwise present as a
    /// device quietly running on a default, which converges and is wrong. That refusal is correct,
    /// but it lands at Run; saying it here means it is seen while it can still be fixed.</para>
    ///
    /// <para>Reads the declared set, which stands a probe model up — so it runs only once the file
    /// AND the model have both resolved, which is exactly where the caller invokes it.</para>
    /// </summary>
    private void FlagUndeclaredParameters()
    {
        if (_target is null) { VerilogAUnknownParamsNote = ""; return; }

        var declaredNames = DeclaredModelParameters()
            .Select(p => p.Name)
            .ToHashSet(StringComparer.Ordinal);
        if (declaredNames.Count == 0) { VerilogAUnknownParamsNote = ""; return; }

        var unknown = _target.Parameters
            .Select(p => p.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            // circuitRF's own, plus the reserved temperature pair — none is forwarded to the model,
            // so none of them being undeclared means anything. Asked of the factory rather than
            // listed here: this copy of the list is the one that went stale when `OpVars` was added,
            // and the note then accused circuitRF's own switch of being a name the model would
            // refuse.
            .Where(n => !ComponentModelFactory.IsVerilogAHostParameter(n))
            .Where(n => !n.Equals(Temperature.AbsoluteParamName, StringComparison.Ordinal)
                     && !n.Equals(Temperature.DeltaParamName,    StringComparison.Ordinal))
            .Where(n => !declaredNames.Contains(n))
            .ToArray();

        VerilogAUnknownParamsNote = unknown.Length == 0
            ? ""
            : $"Not declared by this model: {string.Join(", ", unknown)} — these will be refused at Run.";
    }

    /// <summary>
    /// Says so when this component deliberately leaves a THERMAL terminal off.
    ///
    /// <para><b>Because it is the ordinary configuration, not a mistake.</b> A five-terminal model
    /// with self-heating is routinely placed as a four-pin part: the model is told only four
    /// terminals are connected, reads that through <c>$port_connected</c>, and grounds its own
    /// thermal node internally. Without a word here that reads as a symbol drawn with one lead too
    /// few — and the user's fix would be to add the pin, which floats the thermal node and leaves
    /// the DC solve with no solution at all.</para>
    ///
    /// <para><b>Scoped to exactly one omitted terminal, and only when that terminal is thermal.</b>
    /// Two missing pins, or one missing ELECTRICAL pin, is not this case and gets no reassurance —
    /// saying "that is fine" about a genuine mis-wiring is worse than saying nothing.</para>
    ///
    /// <para>Only expressible since the worker began reporting a node's discipline; before that
    /// every OSDI node was read as electrical and there was no thermal terminal to recognise.</para>
    /// </summary>
    private void NoteOmittedThermalTerminal(VerilogAModelInfo selected)
        => VerilogAThermalNote = _target is null
            ? "" : OmittedThermalTerminalNote(_target.PortCount, selected);

    /// <summary>
    /// The note itself, as a pure function of the drawn pin count and what the model declares —
    /// separated from the view-model so it can be asserted BY TEXT rather than through a dialog.
    /// Empty when this is not the case described above.
    /// </summary>
    public static string OmittedThermalTerminalNote(int statedPins, VerilogAModelInfo selected)
    {
        ArgumentNullException.ThrowIfNull(selected);

        if (statedPins != selected.PinCount - 1) return "";

        // The omitted terminal is the one past the end of what was drawn — the model declares them
        // in order and `Pins` connects a prefix of that order.
        int omitted = selected.PinCount - 1;
        if (!selected.ThermalTerminals.Contains(omitted)) return "";

        string name = omitted < selected.TerminalLabels.Count
                      && !string.IsNullOrWhiteSpace(selected.TerminalLabels[omitted])
                    ? $"'{selected.TerminalLabels[omitted].Trim()}'"
                    : $"terminal {omitted + 1}";

        return $"This model declares {selected.PinCount} terminals and {statedPins} are drawn: the "
             + $"thermal terminal {name} is left unconnected, and the model handles its own "
             + "self-heating internally. That is the ordinary way to place this part. Draw the extra "
             + "pin only if you intend to build the thermal network yourself.";
    }

    /// <summary>Non-empty when a thermal terminal is deliberately left off — see
    /// <see cref="NoteOmittedThermalTerminal"/>. Shown in its own right, NOT as a warning: it
    /// confirms a correct configuration rather than reporting a problem.</summary>
    [ObservableProperty] private string _verilogAThermalNote = "";

    public bool HasVerilogAThermalNote => VerilogAThermalNote.Length > 0;
    partial void OnVerilogAThermalNoteChanged(string value)
        => OnPropertyChanged(nameof(HasVerilogAThermalNote));

    /// <summary>Non-empty when the component carries parameter names the chosen model does not
    /// declare. The worker refuses an unknown name at Run, by name — saying so here means it is seen
    /// while it can still be corrected rather than at the end of a simulation.</summary>
    [ObservableProperty] private string _verilogAUnknownParamsNote = "";

    public bool HasVerilogAUnknownParamsNote => VerilogAUnknownParamsNote.Length > 0;
    partial void OnVerilogAUnknownParamsNoteChanged(string value)
        => OnPropertyChanged(nameof(HasVerilogAUnknownParamsNote));

    /// <summary>Supplied by the view: shows the picker over the model's declared parameters and
    /// returns the chosen one, or null on cancel. Null in contexts with no UI.</summary>
    public Func<string, IReadOnlyList<VerilogAParameterInfo>, IReadOnlyCollection<string>,
                Task<VerilogAParameterInfo?>>? PickModelParameterAsync
    { get; set; }

    /// <summary>The model file as the run reads it: a relative path against the schematic's owning root
    /// (<see cref="SnpPathPolicy.Resolve"/>, brief vendorlib-8), the base extraction rebases it from.</summary>
    private string VerilogAModelFile()
    {
        string stored = ParamValue(_target!, ComponentModelFactory.VerilogAFileParam);
        return SnpPathPolicy.Resolve(stored, _schematicVm?.WorkspaceRoot, _schematicVm?.EditModel.SchematicDirectory) ?? stored;
    }

    /// <summary>The parameters the currently chosen model declares. Read on demand — this stands a
    /// probe model up inside the worker, so it is the picker's own cost, not the dialog's.</summary>
    public IReadOnlyList<VerilogAParameterInfo> DeclaredModelParameters()
    {
        if (_target is null || _target.Symbol != SymbolKind.VerilogA) return [];
        return VerilogAModelIntrospection.DescribeParameters(
            VerilogAModelFile(),
            ParamValue(_target, ComponentModelFactory.VerilogAModelParam),
            out _);
    }

    /// <summary>
    /// Adds one of the model's own parameters to the component, seeded at the model's own default.
    ///
    /// <para>Seeded rather than left blank because the point of adding one is to change it from the
    /// default, and starting from the value the model actually uses is what makes the edit
    /// meaningful — a blank box gives the user nothing to adjust away from. A parameter that is not
    /// added stays absent, which already means "the model's own default".</para>
    /// </summary>
    [RelayCommand]
    private async Task AddModelParameter()
    {
        if (_target is null || _schematicVm is null || PickModelParameterAsync is null) return;
        if (_target.Symbol != SymbolKind.VerilogA) return;

        var declared = DeclaredModelParameters();
        if (declared.Count == 0)
        {
            VerilogAFileNote = "Choose a compiled model file first — its parameters come from the file.";
            return;
        }

        string modelName = ParamValue(_target, ComponentModelFactory.VerilogAModelParam);
        if (modelName.Length == 0) modelName = "This model";

        var present = _target.Parameters.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var picked  = await PickModelParameterAsync(modelName, declared, present);
        if (picked is null) return;

        var updated = _target.Parameters.Select(p => p.Clone()).ToList();
        updated.Add(new EditableParameter
        {
            Name            = picked.Name,
            Expression      = picked.DefaultText ?? "",
            Unit            = "",   // the model's units are its own text, not one of circuitRF's
                                    // dimensioned unit options — shown as the row's tooltip instead
            Dimension       = UnitDimension.None,
            ShowOnSchematic = false,   // a compact model has hundreds; none of them belong on the page
        });

        _schematicVm.Execute(new SetParametersCommand(_schematicVm.EditModel, _target, updated));
    }

    // ── VerilogA: loading a whole fitted parameter set from a file ────────────

    /// <summary>Supplied by the view: picks a parameter-set file, or null on cancel. Null in
    /// contexts with no UI, which is what keeps this view-model headless-testable.</summary>
    public Func<Task<string?>>? PickParameterSetFileAsync { get; set; }

    /// <summary>
    /// Loads a fitted parameter set written in Verilog-A declaration syntax
    /// (<c>parameter real vxo = 1.3e7;</c>) onto this component.
    ///
    /// <para><b>Why this is worth a button.</b> Both published physics-based model families ship
    /// their fitted sets in that form rather than as SPICE model cards, and without a reader one set
    /// is 50-200 individual picker gestures per placed device.</para>
    ///
    /// <para><b>Only names the model DECLARES are written, and the rest are REPORTED.</b> A set
    /// written for a different version of the same family is the common case, not the exotic one,
    /// and a silent drop is a wrong answer that converges — the device runs, on the model's own
    /// defaults for everything that went missing, and looks perfectly healthy.</para>
    ///
    /// <para>One <see cref="SetParametersCommand"/>, so a whole set is a single undo entry rather
    /// than two hundred.</para>
    /// </summary>
    [RelayCommand]
    private async Task LoadModelParameters()
    {
        if (_target is null || _schematicVm is null || PickParameterSetFileAsync is null) return;
        if (_target.Symbol != SymbolKind.VerilogA) return;

        var declared = DeclaredModelParameters();
        if (declared.Count == 0)
        {
            VerilogAFileNote = "Choose a model file first — a parameter set can only be matched "
                             + "against the parameters a model declares.";
            return;
        }

        string? path = await PickParameterSetFileAsync();
        if (string.IsNullOrWhiteSpace(path)) return;

        var parsed = VerilogAParameterSetReader.ParseFile(path, out string? readError);
        if (readError is not null)
        {
            VerilogAFileNote = $"'{path}' could not be read: {readError}";
            return;
        }
        if (parsed.Count == 0)
        {
            VerilogAFileNote = $"'{Path.GetFileName(path)}' declares no parameters. This reads "
                             + "Verilog-A parameter declarations — 'parameter real vxo = 1.3e7;'.";
            return;
        }

        var set = VerilogAParameterSetReader.MatchToModel(
            parsed, [.. declared.Select(d => d.Name)]);

        if (set.Applied.Count == 0)
        {
            VerilogAFileNote = VerilogAParameterSetReader.DescribeOutcome(set, Path.GetFileName(path));
            return;
        }

        var updated = _target.Parameters.Select(p => p.Clone()).ToList();
        foreach (var a in set.Applied)
        {
            var existing = updated.FirstOrDefault(p => p.Name.Equals(a.Name, StringComparison.Ordinal));
            if (existing is not null)
            {
                // An overwrite, not a duplicate row: loading a set onto a component that already
                // carries some of its names is re-fitting it, which is the ordinary reason to do it
                // twice.
                existing.Expression = a.ValueText;
                continue;
            }

            updated.Add(new EditableParameter
            {
                Name            = a.Name,
                Expression      = a.ValueText,
                Unit            = "",   // the model's units are its own text, not one of circuitRF's
                Dimension       = UnitDimension.None,
                ShowOnSchematic = false,   // a fitted set is hundreds of names; none belong on the page
            });
        }

        _schematicVm.Execute(new SetParametersCommand(_schematicVm.EditModel, _target, updated));

        // Said whether or not anything was dropped: "loaded 137 parameters" is the confirmation, and
        // the dropped names ride on the same sentence precisely so they cannot be missed.
        VerilogAFileNote = VerilogAParameterSetReader.DescribeOutcome(set, Path.GetFileName(path));
    }

    private static string ParamValue(EditableComponent comp, string name)
        => comp.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.Ordinal))?.Expression?.Trim() ?? "";

    private void NotifyMklopfState()
    {
        OnPropertyChanged(nameof(IsMklopfTarget));
        OnPropertyChanged(nameof(MklopfUsesWidthEntry));
        OnPropertyChanged(nameof(MklopfUsesF3dbEntry));
        OnPropertyChanged(nameof(MklopfImpedanceToggleLabel));
        OnPropertyChanged(nameof(MklopfLengthToggleLabel));
        ToggleMklopfImpedanceEntryCommand.NotifyCanExecuteChanged();
        ToggleMklopfLengthEntryCommand.NotifyCanExecuteChanged();
    }

    // ── Commit helpers called by the view ─────────────────────────────────────

    /// <summary>Commit a staged instance name (no-op when unchanged or blank).</summary>
    public void CommitInstanceName()
    {
        if (_target is null || _schematicVm is null) return;
        string newName = StagedInstanceName.Trim();
        if (newName.Length == 0 || newName == _target.InstanceName) return;
        _schematicVm.Execute(new RenameComponentCommand(_schematicVm.EditModel, _target, newName));
    }

    /// <summary>
    /// Re-sort indexed params into canonical order, if order has changed.
    /// Called from the view code-behind after expression/name commit, and from Dispose.
    /// No-op for types that don't have a template, or when already sorted.
    /// </summary>
    public void TriggerResort()
    {
        if (_isApplyingSort || _target is null || _schematicVm is null) return;
        var template = ComponentTypeRegistry.UserParamTemplate(_target.Symbol);
        if (template is null) return;

        var sorted = CanonicalSort(template, _target.Parameters);
        if (ParamNameOrderEquals(_target.Parameters, sorted)) return;

        _isApplyingSort = true;
        _schematicVm.Execute(new SetParametersCommand(_schematicVm.EditModel, _target, sorted));
        _isApplyingSort = false;
    }

    // ── Add / Remove group implementations ────────────────────────────────────

    private void AddGroup()
    {
        if (_target is null || _schematicVm is null) return;
        var template = ComponentTypeRegistry.UserParamTemplate(_target.Symbol);
        if (template is null) return;

        var existing = _target.Parameters.ToList();

        // Tone source (voltage or current): migrate scalar V/I + Freq → indexed V[1]/I[1] + Freq[1]
        // on first add.
        if (_target.Symbol is SymbolKind.ToneSource or SymbolKind.CurrentToneSource)
            existing = MigrateToneSourceToIndexed(existing);

        if (template.CountParameter is not null)
        {
            foreach (var (fi, name) in template.NextRows(existing))
            {
                var from = template.CopyFrom is { } c && fi < c.Length ? existing.FirstOrDefault(p => p.Name == c[fi]) : null;
                existing.Add(new EditableParameter
                {
                    Name = name, Expression = from?.Expression ?? template.DefaultExpression(fi), Unit = from?.Unit ?? template.DefaultUnits[fi],
                    ShowOnSchematic = template.ShowOnSchematic[fi], Dimension = from?.Dimension ?? template.Dimensions[fi],
                });
            }
            if (existing.Count > _target.Parameters.Count)
                _schematicVm.Execute(new SetParametersCommand(_schematicVm.EditModel, _target, existing));
            return;
        }

        int nextIdx = ComputeNextIndex(template, existing);

        // Append one group (one param per NameFormat)
        var newParams = new List<EditableParameter>(existing);
        for (int fi = 0; fi < template.NameFormats.Length; fi++)
        {
            string name = string.Format(template.NameFormats[fi], nextIdx);
            string unit = fi < template.DefaultUnits.Length     ? template.DefaultUnits[fi]     : "";
            bool   show = fi < template.ShowOnSchematic.Length  ? template.ShowOnSchematic[fi]  : false;
            var    dim  = fi < template.Dimensions.Length       ? template.Dimensions[fi]       : UnitDimension.None;
            // The template's own default, not "" — a blank expression renders no schematic label
            // whatever ShowOnSchematic says, so a blank new group reads as "the checkbox is broken".
            // See IndexedParamGroup.DefaultExpressions.
            string expr = template.DefaultExpression(fi);
            newParams.Add(new EditableParameter { Name = name, Expression = expr, Unit = unit, ShowOnSchematic = show, Dimension = dim });
        }

        // Tone source (voltage or current): keep NumFreqs in sync
        if (_target.Symbol is SymbolKind.ToneSource or SymbolKind.CurrentToneSource)
            UpdateHiddenParam(newParams, "NumFreqs", CountToneGroups(newParams).ToString());

        _schematicVm.Execute(new SetParametersCommand(_schematicVm.EditModel, _target, newParams));
    }

    private void RemoveTopGroup()
    {
        if (_target is null || _schematicVm is null) return;
        var template = ComponentTypeRegistry.UserParamTemplate(_target.Symbol);
        if (template is null) return;

        int topIdx = FindTopGroupIndex(template, _target.Parameters);
        if (topIdx < 0) return;

        var toRemove = new HashSet<string>(
            template.NameFormats.Select(f => string.Format(f, topIdx)));

        var newParams = _target.Parameters.Where(p => !toRemove.Contains(p.Name)).ToList();

        // Tone source (voltage or current): keep NumFreqs in sync
        if (_target.Symbol is SymbolKind.ToneSource or SymbolKind.CurrentToneSource)
            UpdateHiddenParam(newParams, "NumFreqs", CountToneGroups(newParams).ToString());

        _schematicVm.Execute(new SetParametersCommand(_schematicVm.EditModel, _target, newParams));
    }

    private void UpdateCanRemoveTopGroup()
    {
        bool canAdd = _target is not null
            && ComponentTypeRegistry.UserParamTemplate(_target.Symbol) is { } group
            && (group.CountParameter is null || group.NextRows([.. _target.Parameters]).Count > 0);
        if (canAdd != CanAddGroup)
        {
            CanAddGroup = canAdd;
            OnPropertyChanged(nameof(CanAddGroup));
        }
        OnPropertyChanged(nameof(AddGroupTip));

        bool value = _target is not null
            && ComponentTypeRegistry.UserParamTemplate(_target.Symbol) is { } tpl
            && FindTopGroupIndex(tpl, _target.Parameters) >= 0;

        if (value == _canRemoveTopGroup) return;
        _canRemoveTopGroup = value;
        OnPropertyChanged(nameof(CanRemoveTopGroup));
        RemoveTopGroupCommand.NotifyCanExecuteChanged();
    }

    // ── MKlopf entry-mode switch implementation ───────────────────────────────

    /// <summary>Z1/Z2 ⇄ W1/W2 — converts the CURRENT design (whichever route is active) to the
    /// other route's equivalent values on the resolved substrate, so switching never silently
    /// changes what the taper actually simulates as.</summary>
    private void ToggleMklopfImpedanceEntry()
    {
        if (_target is null || _schematicVm is null || !IsMklopfTarget) return;

        var (h, t, er, lengthUnit) = ResolveMklopfSubstrate();
        var reporter = new MicrostripValidityReporter($"{_target.InstanceName} (entry-mode switch)");
        var newParams = _target.Parameters.Select(p => p.Clone()).ToList();

        if (MklopfUsesWidthEntry)
        {
            double w1 = ReadMklopfSiValue(newParams, "W1", 1e-3);
            double w2 = ReadMklopfSiValue(newParams, "W2", 1e-3);
            var (z1, z2) = MicrostripKlopfEntryConversion.WidthToImpedance(w1, w2, h, t, er, reporter);
            ReplacePair(newParams, "W1", "W2",
                MklopfParam("Z1", FormatOhm(z1), "Ω", UnitDimension.Resistance),
                MklopfParam("Z2", FormatOhm(z2), "Ω", UnitDimension.Resistance));
        }
        else
        {
            double z1 = ReadMklopfSiValue(newParams, "Z1", 50.0);
            double z2 = ReadMklopfSiValue(newParams, "Z2", 50.0);
            var (w1, w2) = MicrostripKlopfEntryConversion.ImpedanceToWidth(z1, z2, h, t, er, reporter);
            ReplacePair(newParams, "Z1", "Z2",
                MklopfParam("W1", FormatLengthInUnit(w1, lengthUnit), lengthUnit, UnitDimension.Length),
                MklopfParam("W2", FormatLengthInUnit(w2, lengthUnit), lengthUnit, UnitDimension.Length));
        }

        _schematicVm.Execute(new SetParametersCommand(_schematicVm.EditModel, _target, newParams));
    }

    /// <summary>L ⇄ F3db — same "convert the current design, don't reset it" rule as
    /// <see cref="ToggleMklopfImpedanceEntry"/>, using whichever impedance route is currently active
    /// (via <see cref="ResolveMklopfZ1Z2"/>) to compute the length↔cutoff duality.</summary>
    private void ToggleMklopfLengthEntry()
    {
        if (_target is null || _schematicVm is null || !IsMklopfTarget) return;

        var (h, t, er, lengthUnit) = ResolveMklopfSubstrate();
        var reporter = new MicrostripValidityReporter($"{_target.InstanceName} (entry-mode switch)");
        var newParams = _target.Parameters.Select(p => p.Clone()).ToList();
        var (z1, z2) = ResolveMklopfZ1Z2(newParams, h, t, er, reporter);
        double gammaMax = ReadMklopfSiValue(newParams, "GammaMax", 0.05);

        if (MklopfUsesF3dbEntry)
        {
            double f3db = ReadMklopfSiValue(newParams, "F3db", 1e9);
            double l = MicrostripKlopfEntryConversion.F3dbToLength(z1, z2, gammaMax, f3db, h, t, er, reporter);
            ReplaceSingle(newParams, "F3db", MklopfParam("L", FormatLengthInUnit(l, lengthUnit), lengthUnit, UnitDimension.Length));
        }
        else
        {
            double l = ReadMklopfSiValue(newParams, "L", 0.02);
            double f3db = MicrostripKlopfEntryConversion.LengthToF3db(z1, z2, gammaMax, l, h, t, er, reporter);
            // F3db has no workspace-technology unit convention of its own (DefaultDisplayUnit only
            // governs LENGTH) — GHz is a fixed, reasonable RF default regardless of PCB vs. MMIC.
            ReplaceSingle(newParams, "L", MklopfParam("F3db", FormatFrequencyGHz(f3db), "GHz", UnitDimension.Frequency));
        }

        _schematicVm.Execute(new SetParametersCommand(_schematicVm.EditModel, _target, newParams));
    }

    /// <summary>Resolves Z1/Z2 from whichever route is CURRENTLY active in <paramref name="parms"/> —
    /// used by the length toggle, which needs Z1/Z2 regardless of which impedance-entry route is
    /// active (it never changes that route itself).</summary>
    private static (double Z1, double Z2) ResolveMklopfZ1Z2(
        List<EditableParameter> parms, double h, double t, double er, MicrostripValidityReporter reporter)
    {
        if (parms.Any(p => p.Name == "W1"))
        {
            double w1 = ReadMklopfSiValue(parms, "W1", 1e-3);
            double w2 = ReadMklopfSiValue(parms, "W2", 1e-3);
            return MicrostripKlopfEntryConversion.WidthToImpedance(w1, w2, h, t, er, reporter);
        }
        return (ReadMklopfSiValue(parms, "Z1", 50.0), ReadMklopfSiValue(parms, "Z2", 50.0));
    }

    /// <summary>
    /// The substrate this instance will actually simulate against: the schematic's own workspace
    /// technology (the SAME resolution <c>NetExtractor</c> uses at run time), or — when no
    /// technology resolves — the SAME hardcoded fallback <see cref="ComponentModelFactory"/> uses.
    /// One set of default numbers, read from one place (<see cref="ComponentModelFactory"/>'s own
    /// public constants), not re-guessed here. Also resolves the workspace's own LENGTH display
    /// unit (mil on a PCB board, µm on an MMIC die, mm otherwise — <see cref="MicrostripSubstrateInjection.
    /// LengthUnitFor"/>, the SAME mapping a freshly-placed component's own W/L defaults already use)
    /// so a converted W1/W2/L value is written in the workspace's own convention rather than always
    /// "mm" (owner-reported: the entry-mode switch ignored the workspace's own unit convention).
    /// </summary>
    private (double H, double T, double Er, string LengthUnit) ResolveMklopfSubstrate()
    {
        var tech = (_schematicVm is { } svmTech ? SchematicTechnology.Of(svmTech.EditModel) : null);
        var overrides = MicrostripSubstrateInjection.BuildOverrides(tech, out _);

        double h = ComponentModelFactory.DefaultSubstrateHMeters;
        double t = ComponentModelFactory.DefaultSubstrateTMeters;
        double er = ComponentModelFactory.DefaultSubstrateEpsR;
        foreach (var o in overrides)
        {
            if (!NumericText.TryParseDouble(o.Expression, out double v)) continue;
            switch (o.Name)
            {
                case "H":  h = v;  break;
                case "T":  t = v;  break;
                case "Er": er = v; break;
            }
        }
        string lengthUnit = MicrostripSubstrateInjection.LengthUnitFor(tech);
        return (h, t, er, lengthUnit);
    }

    /// <summary>Reads a named parameter's value in SI base units (metres/ohms/hertz/dimensionless),
    /// applying its own displayed unit (via <see cref="UnitNormalizer"/> so a "Ω"/"µm"-style glyph
    /// resolves the same way <c>NetExtractor</c> resolves it at extraction time). Falls back to
    /// <paramref name="fallbackSi"/> — never throws — when the parameter is absent or its expression
    /// isn't a plain number (e.g. it references a variable); switching entry mode on a
    /// variable-driven field is therefore a best-effort conversion, not an exact one, which is
    /// stated here rather than silently assumed away.</summary>
    private static double ReadMklopfSiValue(List<EditableParameter> parms, string name, double fallbackSi)
    {
        var p = parms.FirstOrDefault(x => x.Name == name);
        if (p is null) return fallbackSi;
        if (!NumericText.TryParseDouble(p.Expression, out double raw))
            return fallbackSi;
        double scale = Units.Scale(UnitNormalizer.ToEngineUnit(p.Unit)) ?? 1.0;
        return raw * scale;
    }

    private static EditableParameter MklopfParam(string name, string expression, string unit, UnitDimension dim)
        => new() { Name = name, Expression = expression, Unit = unit, ShowOnSchematic = true, Dimension = dim };

    /// <summary>Removes the pair named <paramref name="oldA"/>/<paramref name="oldB"/> (adjacent by
    /// construction — every MKlopf entry route is always added/removed as a pair) and inserts the
    /// two replacements at the same position, preserving row order.</summary>
    private static void ReplacePair(List<EditableParameter> parms, string oldA, string oldB,
        EditableParameter newA, EditableParameter newB)
    {
        int idxA = parms.FindIndex(p => p.Name == oldA);
        int idxB = parms.FindIndex(p => p.Name == oldB);
        int insertAt = idxA >= 0 ? idxA : idxB;
        parms.RemoveAll(p => p.Name == oldA || p.Name == oldB);
        insertAt = Math.Clamp(insertAt < 0 ? parms.Count : insertAt, 0, parms.Count);
        parms.Insert(insertAt, newA);
        parms.Insert(insertAt + 1, newB);
    }

    private static void ReplaceSingle(List<EditableParameter> parms, string oldName, EditableParameter newParam)
    {
        int idx = parms.FindIndex(p => p.Name == oldName);
        parms.RemoveAll(p => p.Name == oldName);
        insertClamped(parms, idx, newParam);

        static void insertClamped(List<EditableParameter> list, int idx, EditableParameter p)
            => list.Insert(Math.Clamp(idx < 0 ? list.Count : idx, 0, list.Count), p);
    }

    private static string FormatOhm(double z) => Math.Round(z, 4).ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>Formats a length in SI metres as a number in the given display unit (the SAME
    /// <see cref="Units.Scale"/>/<see cref="UnitNormalizer"/> resolution <see cref="ReadMklopfSiValue"/>
    /// uses in reverse — one shared meters-per-unit table, not a second hand-rolled conversion).</summary>
    private static string FormatLengthInUnit(double meters, string unit)
    {
        double scale = Units.Scale(UnitNormalizer.ToEngineUnit(unit)) ?? 1e-3; // metres per unit; "mm" itself if unrecognized
        return Math.Round(meters / scale, 4).ToString("0.####", CultureInfo.InvariantCulture);
    }

    private static string FormatFrequencyGHz(double hz)=> Math.Round(hz / 1e9, 6).ToString("0.######", CultureInfo.InvariantCulture);

    // ── Model / selection change handlers ─────────────────────────────────────

    private void OnSelectionChanged(object? sender, System.EventArgs e) => UpdateFromSelection();

    private void OnModelChanged(object? sender, System.EventArgs e)
    {
        if (_target is null) return;
        if (IsVendorPart) NotifyVendorPartFlags();
        // Component deleted? → empty state
        if (_schematicVm is not null && _schematicVm.EditModel.FindComponent(_target.Id) is null)
        {
            SetTarget(null);
            return;
        }

        if (_isApplyingSort)
        {
            // Re-sort command completed — just update rows from the new model state
            SetTarget(_target);
            return;
        }

        // Rebuild rows entirely whenever the visible parameter NAME SET changed — not just the
        // count. A same-count swap (the MKlopf entry-mode toggle replaces Z1/Z2 with W1/W2, or L
        // with F3db — 2-for-2 or 1-for-1) would otherwise pass a count-only check and fall through
        // to RefreshFromModel, which only refreshes EXISTING rows' STAGED values — every existing
        // row's own EditableParameter reference is already stale at that point regardless
        // (SetParametersCommand always clones fresh objects into comp.Parameters, even for
        // untouched params), so a same-count rename would silently leave a row's label AND value
        // bound to an object no longer in the model at all.
        var visible = VisibleParams(_target);
        var rows    = Rows.Concat(SwitchRows).Concat(VariableRows).ToList();   // switches and cell variables are rows too, in their own groups
        if (rows.Count != visible.Count ||
            !rows.Select(r => r.Name).SequenceEqual(visible.Select(p => p.Name)))
        {
            SetTarget(_target);
            return;
        }

        // Same names is NOT the same thing as the same objects. SetParametersCommand always writes
        // fresh clones — even for parameters it did not touch — so a same-NAME edit made that way
        // leaves every row bound to an EditableParameter no longer in the component, and
        // RefreshFromModel below then re-reads each row from its own orphan and puts the OLD values
        // back on screen. That is what made browsing for a VerilogA model file appear to do nothing:
        // Model and Pins were written correctly and the dialog went on showing what was there before.
        // By MEMBERSHIP, not position: SetTarget groups rows (file-valued, then choice-valued, then
        // the rest), so row order and model order legitimately differ and pairing them up by index
        // would rebuild on every change for any component whose rows get reordered.
        var live = new HashSet<EditableParameter>(visible, ReferenceEqualityComparer.Instance
                                                           as IEqualityComparer<EditableParameter>);
        foreach (var row in rows)
            if (!live.Contains(row.BoundParameter))
            {
                SetTarget(_target);
                return;
            }

        // A switch that became an expression (or stopped being one) changes between picker and text box.
        if (SwitchRows.Any(r => r.IsChoiceParam != (string.IsNullOrWhiteSpace(r.BoundParameter.Expression)
                                                    || ComposedSwitches.Spelling(r.BoundParameter.Expression) is not null)))
        {
            SetTarget(_target);
            return;
        }

        RefreshFromModel();
        UpdateCanRemoveTopGroup();
        SyncVerilogAFromModelFile();
        SyncComposedFetSymbol();
        RefreshComposedFetSymbolChoices();
    }

    private void UpdateFromSelection()
    {
        if (_schematicVm is null) { SetTarget(null); return; }
        var ids = _schematicVm.Selection.Ids;
        if (ids.Count == 1)
        {
            string id = ids.First();
            SetTarget(_schematicVm.EditModel.FindComponent(id));
        }
        else
        {
            SetTarget(null);
        }
    }

    private void RefreshFromModel()
    {
        if (_target is null) return;
        _isRefreshing = true;
        TypeDisplayName    = TypeDisplayNameFor(_target);
        StagedInstanceName = _target.InstanceName;
        ShowTypeLabel      = _target.ShowTypeLabel;
        ShowInstanceName   = _target.ShowInstanceName;
        ModelsExistingArtwork = _target.FromArtwork;
        OnPropertyChanged(nameof(ShowModelsExistingArtwork));
        foreach (var row in Rows.Concat(SwitchRows).Concat(VariableRows))
            row.RefreshFromModel();
        ConfigureTestPadRows();
        ConfigurePackageRows();
        ConfigureFilterRows();
        _isRefreshing = false;
        // A READOUT of the instance, so it follows every change to it — including an undo of a
        // footprint change, and including the Custom… picker's own write.
        RefreshFootprintPanel();
        if (_target.Symbol is SymbolKind.Snp or SymbolKind.Deembed) RefreshSnpProperties();
        if (_target.Symbol == SymbolKind.EmFieldData) RefreshEmFieldDataProperties();
        if (_target.Symbol == SymbolKind.VerilogA) RefreshVerilogAPanel();
        // The Match panel is a READOUT of the design, so it has to follow every change to it —
        // including the ones the Designer window makes, and including an undo of one.
        if (_target.Symbol == SymbolKind.Match) RefreshMatchProperties();
        // The SpiceModel panel is a readout of the FILE, and this is the path a card-backed one
        // takes: its panel parameters are not rows (see VisibleParams), so an instance with no
        // .subckt parameters has an EMPTY row set, which matches the empty row set after a Pitch
        // change or an undo of a File change — nothing looks different and nothing rebuilds.
        // Without this the panel goes on describing the file that was chosen before.
        if (_target.Symbol == SymbolKind.SpiceModel) RefreshSpiceModelProperties();
        // A READOUT of the technology, so it follows the model for the same reason the Match panel
        // does — including a SignalLayer/GroundReference change on this very instance, which moves
        // which conductors the substrate is measured between.
        if (IsMicrostripTarget || ShowsModelReadout || IsMmicReadoutTarget) RefreshMicrostripSubstrate();
        // A library cell's own estimates (a kit passive's R, L, C) follow its geometry the same way, live as it is edited.
        else if (_target.CellRef is { Length: > 0 }) RefreshCellEstimates();
    }

    // ── Cleanup ───────────────────────────────────────────────────────────────

    public void Dispose()
    {
        TriggerResort();
        if (_schematicVm is null) return;
        _schematicVm.Selection.Changed -= OnSelectionChanged;
        _schematicVm.EditModel.Changed -= OnModelChanged;
        HookSchematicStack(null);
    }

    // ── Static helpers — pure functions, fully testable ───────────────────────

    /// <summary>
    /// Parses a parameter name against each format in the template.
    /// Returns (index, formatIndex) if it matches any format, else null.
    /// </summary>
    public static (int Index, int FormatIndex)? TryParseTemplateIndex(IndexedParamGroup template, string paramName)
    {
        for (int fi = 0; fi < template.NameFormats.Length; fi++)
        {
            string format = template.NameFormats[fi];
            int placeholder = format.IndexOf("{0}", System.StringComparison.Ordinal);
            if (placeholder < 0) continue;

            string prefix = format[..placeholder];
            string suffix = format[(placeholder + 3)..];

            if (!paramName.StartsWith(prefix, System.StringComparison.Ordinal)) continue;
            if (!paramName.EndsWith(suffix, System.StringComparison.Ordinal))   continue;

            int startIdx = prefix.Length;
            int endIdx   = paramName.Length - suffix.Length;
            if (endIdx < startIdx) continue;

            string indexStr = paramName[startIdx..endIdx];
            if (indexStr.Length == 0) continue;
            if (int.TryParse(indexStr, out int idx) && idx >= 0)
                return (idx, fi);
        }
        return null;
    }

    /// <summary>
    /// Returns the next index to use when the user presses "+":
    /// the smallest i ≥ FirstAddIndex not in SkipIndices that isn't already a parameter.
    /// </summary>
    public static int ComputeNextIndex(IndexedParamGroup template, IEnumerable<EditableParameter> existing)
    {
        var usedIndices = new HashSet<int>();
        foreach (var p in existing)
        {
            var parsed = TryParseTemplateIndex(template, p.Name);
            if (parsed.HasValue)
                usedIndices.Add(parsed.Value.Index);
        }

        int i = template.FirstAddIndex;
        while (i <= 10000)
        {
            if (!template.IsSkipped(i) && !usedIndices.Contains(i))
                return i;
            i++;
        }
        return i;
    }

    /// <summary>
    /// Returns the highest index i ≥ FirstAddIndex (not in SkipIndices) for which the primary
    /// format (NameFormats[0]) matches an existing parameter. Returns −1 if none found.
    /// </summary>
    public static int FindTopGroupIndex(IndexedParamGroup template, IEnumerable<EditableParameter> parameters)
    {
        int topIdx = -1;
        foreach (var p in parameters)
        {
            var parsed = TryParseTemplateIndex(template, p.Name);
            if (parsed is { FormatIndex: 0 } &&
                parsed.Value.Index >= template.FirstAddIndex &&
                !template.IsSkipped(parsed.Value.Index) &&
                parsed.Value.Index > topIdx)
            {
                topIdx = parsed.Value.Index;
            }
        }
        return topIdx;
    }

    /// <summary>
    /// Sorts parameters into canonical order:
    /// 1. Non-indexed params (not matching any template format) — preserved in original order.
    /// 2. Indexed params sorted by (Index ASC, FormatIndex ASC).
    /// Returns the same parameter objects in a new list (no cloning).
    /// </summary>
    public static IReadOnlyList<EditableParameter> CanonicalSort(
        IndexedParamGroup template, IEnumerable<EditableParameter> parameters)
    {
        var paramList = parameters.ToList();
        var leading  = new List<EditableParameter>();
        var indexed  = new List<(int Index, int FormatIndex, EditableParameter Param)>();

        foreach (var p in paramList)
        {
            var parsed = TryParseTemplateIndex(template, p.Name);
            if (parsed.HasValue)
                indexed.Add((parsed.Value.Index, parsed.Value.FormatIndex, p));
            else
                leading.Add(p);
        }

        indexed.Sort((a, b) =>
        {
            int c = a.Index.CompareTo(b.Index);
            return c != 0 ? c : a.FormatIndex.CompareTo(b.FormatIndex);
        });

        var result = new List<EditableParameter>(paramList.Count);
        result.AddRange(leading);
        result.AddRange(indexed.Select(x => x.Param));
        return result;
    }

    // ── Tone-source migration helpers (VTone and ITone alike) ─────────────────

    /// <summary>
    /// Converts a tone source with scalar amplitude/Freq params to the indexed form plus
    /// NumFreqs=1 — V/Freq/Phase → V[1]/Freq[1]/Phase[1] for a VTone, I/Freq/Phase →
    /// I[1]/Freq[1]/Phase[1] for an ITone. No-op if already in indexed form.
    ///
    /// <para>One function serves both because the two amplitude spellings cannot collide: a VTone
    /// never carries an <c>I</c> parameter and an ITone never carries a <c>V</c> one, so renaming
    /// whichever is present needs no knowledge of which kind it was called for.</para>
    /// </summary>
    public static List<EditableParameter> MigrateToneSourceToIndexed(List<EditableParameter> existing)
    {
        bool alreadyIndexed = existing.Any(p =>
            p.Name.StartsWith("Freq[", System.StringComparison.Ordinal) ||
            p.Name.StartsWith("V[", System.StringComparison.Ordinal) ||
            p.Name.StartsWith("I[", System.StringComparison.Ordinal));
        if (alreadyIndexed) return existing;

        var result = new List<EditableParameter>(existing.Count + 1);
        foreach (var p in existing)
        {
            var clone = p.Clone();
            if      (p.Name == "V")     clone.Name = "V[1]";
            else if (p.Name == "I")     clone.Name = "I[1]";
            else if (p.Name == "Freq")  clone.Name = "Freq[1]";
            // `Phase` has to travel with them. The multi-tone factory branch reads Phase[i] and
            // nothing else, so a scalar Phase left behind by the migration would be silently
            // dropped the moment a second tone was added — tone 1 would quietly lose its angle.
            else if (p.Name == "Phase") clone.Name = "Phase[1]";
            result.Add(clone);
        }

        if (!result.Any(p => p.Name == "NumFreqs"))
            result.Add(new EditableParameter { Name = "NumFreqs", Expression = "1", Unit = "", ShowOnSchematic = false });

        return result;
    }

    /// <summary>Counts the number of Freq[i] params (i ≥ 1) — the number of indexed tone groups.</summary>
    public static int CountToneGroups(IEnumerable<EditableParameter> parameters)
        => parameters.Count(p =>
        {
            if (!p.Name.StartsWith("Freq[", System.StringComparison.Ordinal) ||
                !p.Name.EndsWith("]")) return false;
            return int.TryParse(p.Name[5..^1], out _);
        });

    // ── Private utilities ─────────────────────────────────────────────────────

    private static void UpdateHiddenParam(List<EditableParameter> parameters, string name, string expression)
    {
        var existing = parameters.FirstOrDefault(p => p.Name == name);
        if (existing is not null)
            existing.Expression = expression;
        else
            parameters.Add(new EditableParameter { Name = name, Expression = expression, Unit = "", ShowOnSchematic = false });
    }

    private static List<string> VisibleParamNames(EditableComponent comp)
        => VisibleParams(comp).Select(p => p.Name).ToList();

    /// <summary>The parameters that get a row, in row order — the objects, not just their names, so
    /// a caller can check a row is still bound to the live one.</summary>
    private static List<EditableParameter> VisibleParams(EditableComponent comp)
    {
        // SnP uses a custom panel; generic rows are always empty.
        if (comp.Symbol is SymbolKind.Snp or SymbolKind.EmFieldData or SymbolKind.Deembed) return [];
        return (comp.Symbol == SymbolKind.Filter ? FilterRowParameters(comp) : comp.Parameters)
            .Where(p => p.Name is not "NumPorts" and not "NumFreqs" and not "CvData" && !string.IsNullOrEmpty(p.Name))
            // A SpiceModel's panel owns File/Name/PinConfig/Pitch, so they are not rows and must not
            // be counted as ones here — this list IS the comparison OnModelChanged rebuilds on, and
            // a set that can never match the row set makes that comparison say "rebuild" to
            // everything, which is not an answer.
            .Where(p => comp.Symbol != SymbolKind.SpiceModel
                        || !SpiceModelSymbolProvider.IsPanelParameter(p.Name))
            .Where(p => !IsVendorModelComponent(comp) || p.Name != VendorModelRefs.GlyphParameter)
            .ToList();
    }

    // ── SL3: the referenced cell's interface changed under this instance ──────

    /// <summary>Non-empty when the cell this instance references no longer publishes the interface it
    /// was placed against (SL3 R-sl3-9). Empty for every other component, which is the overwhelmingly
    /// common case and renders exactly as it did before (R-sl3-5).</summary>
    [ObservableProperty] private string _interfaceChangedNoticeText = "";

    public bool HasInterfaceChanged => InterfaceChangedNoticeText.Length > 0;

    partial void OnInterfaceChangedNoticeTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasInterfaceChanged));
        AcceptNewInterfaceCommand.NotifyCanExecuteChanged();
        AcceptNewInterfaceEverywhereCommand.NotifyCanExecuteChanged();
    }

    /// <summary>R-sl3-10 — accept for THIS instance. Never automatic; never on open or save.</summary>
    [RelayCommand(CanExecute = nameof(HasInterfaceChanged))]
    private void AcceptNewInterface() => AcceptInterface(everyInstance: false);

    /// <summary>R-sl3-10 — accept for every instance of this cell in this document. Forty instances of
    /// one changed cell is one problem, so it can be answered once.</summary>
    [RelayCommand(CanExecute = nameof(HasInterfaceChanged))]
    private void AcceptNewInterfaceEverywhere() => AcceptInterface(everyInstance: true);

    private void AcceptInterface(bool everyInstance)
    {
        if (_schematicVm is null || _target is null) return;
        _schematicVm.AcceptNewInterfaceFor([_target], everyInstance);
        InterfaceChangedNoticeText = _schematicVm.InterfaceChangeFor(_target.CellRef)?.InstanceNotice ?? "";
    }

    // ── TM2: the referenced cell MOVED, and this instance still spells the old place ──

    /// <summary>Non-empty when this instance's reference only resolved through a forwarding record
    /// (TM2 R-tm2-12). Empty for every other component, which is the overwhelmingly common case and
    /// renders exactly as it did before.</summary>
    [ObservableProperty] private string _movedNoticeText = "";

    public bool HasMovedCell => MovedNoticeText.Length > 0;

    partial void OnMovedNoticeTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasMovedCell));
        UpdateReferencesCommand.NotifyCanExecuteChanged();
        UpdateReferencesEverywhereCommand.NotifyCanExecuteChanged();
    }

    /// <summary>R-tm2-13 — adopt for THIS instance. Never automatic; never on open or save.</summary>
    [RelayCommand(CanExecute = nameof(HasMovedCell))]
    private void UpdateReferences() => AdoptMove(everyInstance: false);

    /// <summary>R-tm2-13 — adopt for every instance of this cell in this document.</summary>
    [RelayCommand(CanExecute = nameof(HasMovedCell))]
    private void UpdateReferencesEverywhere() => AdoptMove(everyInstance: true);

    private void AdoptMove(bool everyInstance)
    {
        if (_schematicVm is null || _target is null) return;
        _schematicVm.UpdateReferencesFor([_target], everyInstance);
        MovedNoticeText = _schematicVm.MovedCellFor(_target.CellRef)?.InstanceNotice ?? "";
    }

    private static bool ParamNameOrderEquals(IEnumerable<EditableParameter> a, IReadOnlyList<EditableParameter> b)
    {
        var aList = a.ToList();
        if (aList.Count != b.Count) return false;
        for (int i = 0; i < aList.Count; i++)
            if (aList[i].Name != b[i].Name) return false;
        return true;
    }

    /// <summary>
    /// The type shown for a component. A cell-reference component's type is the CELL it references —
    /// its placeholder <see cref="SymbolKind.Generic"/> renders as "X", which says nothing about what
    /// was actually placed. Derived from CellRef so it can never drift from what the canvas draws.
    /// </summary>
    private static string TypeDisplayNameFor(EditableComponent comp)
    {
        // A vendor library part's type is the PART — what the user chose — as a cell reference's is
        // the cell. How circuitRF simulates it (a SPICE subcircuit) is nothing the user needs told.
        if (comp.Symbol == SymbolKind.SpiceModel
            && VendorLibraryRefs.IsVendorRef(ParamValue(comp, SpiceModelSymbolProvider.FileParameter)))
            return ParamValue(comp, SpiceModelSymbolProvider.NameParameter) is { Length: > 0 } part ? part : "Part";

        if (comp.CellRef is not { Length: > 0 } cr)
            return ComponentTypeRegistry.DisplayName(comp.Symbol, comp.PortCount);

        // MW2 R-mw2-13: a cell from ANOTHER workspace names its source here, in the convention
        // brief-foreign-documents.md R-fgn-7 set for title bars — "Amp — [RfFrontEnd]". The alias is
        // taken from the reference itself rather than resolved, so this stays a string operation on
        // a dialog's header and says the same thing whether or not the reference currently resolves.
        string name = System.IO.Path.GetFileName(cr.TrimEnd('/', '\\'));
        return ExternalCellRef.TryParse(cr, out string alias, out _) ? $"{name} — [{alias}]" : name;
    }
}
