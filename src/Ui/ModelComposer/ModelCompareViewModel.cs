// The Model Comparison dialog: the document's current fit (A) against a model the user picks (B) — a process kit's .cmodel or
// model part, found in the kits Settings names, or any .cmodel or model folder chosen with a picker — under the large-signal
// measurement's conditions or under conditions stated here, which offer the data's own values. Each field opens on the
// document's stored comparison (Steps.Compare); Apply writes it back as one undo step and Compare runs `model compare`'s function
// through the window's one background task. The dialog parses text into a CompareSettings and nothing else: every rule about
// a value is the document's own, applied when the edit is validated.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using CircuitRF.Design.Modeling;
using CircuitRF.Design.VendorLibraries.ModelLibrary;
using CircuitRF.Harmonica;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CircuitRF.Ui.ModelComposer;

/// <summary>One model the dialog offers to compare with.</summary>
/// <param name="Name">The model's name.</param>
/// <param name="Where">Where it is and what it is, the line under the name.</param>
/// <param name="Path">The <c>.cmodel</c> or the model folder.</param>
public sealed record CompareModelChoice(string Name, string Where, string Path);

public sealed partial class ModelCompareViewModel : ObservableObject
{
    public ModelComposerViewModel Owner { get; }

    public ModelCompareViewModel(ModelComposerViewModel owner)
    {
        Owner = owner;
        HasNoise = ModelValidationReport.HasNoiseMeasurements(owner.Document);
        ModelAName = owner.DocumentPath is { } p ? Path.GetFileNameWithoutExtension(p) : "Untitled";

        var c = owner.ReportChoicesNow();
        FrequencyChoices = [.. c.FrequenciesGHz.Select(N)];
        VgsChoices = [.. c.Vgs.Select(N)];
        VdsChoices = [.. c.Vds.Select(N)];
        SizeChoices = [.. DeviceSizes.All(owner.Document, owner.Loaded.Data).Select(z => z.ToString())];

        var s = ModelComparison.Settings(owner.Document);
        Load(s);
        if (s.Versus is { } v)
        {
            string full = owner.DocumentPath is { } dp ? s.VersusPath(dp)! : Path.GetFullPath(v);
            Models.Add(Chosen(full));
            SelectedModel = Models[0];
        }
        _loaded = true;
        LoadTask = LoadAsync();
    }

    // ── the models ───────────────────────────────────────────────────────────

    /// <summary>The document's name: model A is its current fit.</summary>
    public string ModelAName { get; }

    /// <summary>The models offered: the one stored or chosen, then every model the process kits hold.</summary>
    public ObservableCollection<CompareModelChoice> Models { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedPath), nameof(SelectedPathText), nameof(HasModel))]
    [NotifyCanExecuteChangedFor(nameof(CompareCommand))]
    private CompareModelChoice? _selectedModel;

    /// <summary>The chosen model's full path, the tooltip of the line under the picker.</summary>
    public string SelectedPath => SelectedModel?.Path ?? "";

    /// <summary>The chosen model's path as the document will store it: relative to the <c>.cmc</c>, unless on another volume.</summary>
    public string SelectedPathText => SelectedModel is { } m && Owner.DocumentPath is { } dp ? CompareSettings.VersusText(dp, m.Path) : SelectedPath;
    public bool HasModel => SelectedModel is not null;

    /// <summary>What the list holds, or how to add a model when it holds none: the line under it.</summary>
    [ObservableProperty] private string _modelsNote = "Looking in the process kits…";

    /// <summary>The kit listing and the measurement's conditions, read off the UI thread — what a test awaits.</summary>
    public Task LoadTask { get; }

    private async Task LoadAsync()
    {
        string? path = Owner.DocumentPath;
        var doc = Owner.Document;
        var (kits, models, measured) = await Task.Run(() =>
        {
            var kits = Owner.CompareKits();
            IReadOnlyList<ComparableModel> found;
            try { found = ModelComparison.KitModels(kits); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { found = []; }
            MeasuredCompareConditions? m = null;
            if (path is not null)
                try { m = ModelComparison.MeasuredConditions(path, doc); }
                catch (Exception ex) when (ex is ModelingException or IOException or InvalidDataException or FormatException) { }
            return (kits, found, m);
        });
        foreach (var m in models)
        {
            var choice = new CompareModelChoice(m.Name, m.Where, m.Path);
            int at = Models.ToList().FindIndex(x => SamePath(x.Path, m.Path));
            if (at < 0) { Models.Add(choice); continue; }
            // The stored model is in a kit: it is described as the kit describes it, not as merely chosen.
            bool selected = ReferenceEquals(SelectedModel, Models[at]);
            Models.RemoveAt(at);
            Models.Add(choice);
            if (selected) SelectedModel = choice;
        }
        ModelsNote = models.Count > 0 || kits.Count > 0
            ? $"{models.Count} model(s) in {kits.Count} process kit(s). Or choose a .cmodel (…) or a model folder."
            : "No process kit is added in Settings. Choose a .cmodel (…) or a model folder.";
        SetMeasured(measured);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('/', '\\'), Path.GetFullPath(b).TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase);

    private static CompareModelChoice Chosen(string path) =>
        new(ModelComposerViewModel.ModelName(path),
            Directory.Exists(path) ? "model part, chosen" : File.Exists(path) ? "composed model, chosen" : "not found",
            path);

    /// <summary>Selects <paramref name="path"/>, adding it to the list first when it is not there.</summary>
    public void Choose(string path)
    {
        var hit = Models.FirstOrDefault(m => SamePath(m.Path, path));
        if (hit is null) { hit = Chosen(Path.GetFullPath(path)); Models.Insert(0, hit); }
        SelectedModel = hit;
    }

    [RelayCommand]
    private async Task BrowseModel()
    {
        if (Owner.PickFile is { } pick && await pick("Composed model", ["*" + Core.Devices.Composed.CmodelFile.Extension]) is { } f)
            Choose(f);
    }

    [RelayCommand]
    private async Task BrowseFolder()
    {
        if (Owner.PickFolder is not { } pick || await pick("Choose a model folder") is not { } dir) return;
        if (!ModelFolder.Is(dir)) { Problem = $"'{Path.GetFileName(dir)}' is not a model folder: it holds no {ModelFolder.PartFileName}."; return; }
        Problem = "";
        Choose(dir);
    }

    // ── the conditions ───────────────────────────────────────────────────────
    //
    // Measured: the fields are greyed and empty, each showing the measurement's value as its placeholder. Stated: they hold
    // what was typed, and an empty one is still the measurement's value when there is one. Switching keeps what was typed.

    private bool _loaded;
    private MeasuredCompareConditions? _measured;
    private bool _measuredKnown;

    /// <summary>Whether the document has a large-signal measurement to take the conditions from.</summary>
    public bool HasMeasured => _measured is not null;

    public string MeasuredTip => HasMeasured ? "The large-signal measurement's frequency, bias and size"
                                             : "This document has no power sweep or loadpull that states a frequency and bias";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseStated))]
    private bool _useMeasured = true;

    public bool UseStated
    {
        get => !UseMeasured;
        set => UseMeasured = !value;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BiasByVgs), nameof(BiasKindIndex), nameof(BiasChoices), nameof(BiasPlaceholder))]
    private bool _biasByIdq;

    public bool BiasByVgs
    {
        get => !BiasByIdq;
        set => BiasByIdq = !value;
    }

    /// <summary>What the bias field states, the picker beside it: 0 a gate voltage, 1 a quiescent drain current.</summary>
    public IReadOnlyList<string> BiasKinds { get; } = ["Vgs (V)", "Idq (mA)"];

    public int BiasKindIndex
    {
        get => BiasByIdq ? 1 : 0;
        set => BiasByIdq = value == 1;
    }

    [ObservableProperty] private string _frequencyGHz = "", _vds = "", _bias = "", _size = "";
    [ObservableProperty] private string _ropt = "", _sourceZ = "";

    // What was typed while the fields show the measurement.
    private (string F, string Vds, string Bias, bool ByIdq, string Size) _stated;

    public IReadOnlyList<string> FrequencyChoices { get; }
    public IReadOnlyList<string> VgsChoices { get; }
    public IReadOnlyList<string> VdsChoices { get; }
    public IReadOnlyList<string> SizeChoices { get; }
    public IReadOnlyList<string> BiasChoices => BiasByIdq ? [] : VgsChoices;

    /// <summary>What the conditions are, under the two choices: the measurement's set, or what a stated run needs.</summary>
    [ObservableProperty] private string _conditionsNote = "Reading the measurement…";

    public string FrequencyPlaceholder => _measured is { } m ? $"{N(m.FrequencyHz / 1e9)} — as measured" : Required;
    public string VdsPlaceholder => _measured is { } m ? $"{N(m.Vds)} — as measured" : Required;
    public string BiasPlaceholder => _measured switch
    {
        { IdqA: { } i } when BiasByIdq => $"{N(i * 1e3)} — as measured",
        { IdqA: { } i } => $"each at its own Vgs for {N(i * 1e3)} mA",
        { Vgs: { } g } when !BiasByIdq => $"{N(g)} — as measured",
        { Vgs: not null } => "the measured Vgs",
        _ => Required,
    };
    public string SizePlaceholder => _measured?.Size is { } z ? $"{z} — as measured"
                                   : DeviceSizes.Base(Owner.Document) is { } b ? $"{b} — the base size" : "each model's own";

    private string Required => _measuredKnown ? "required" : "";

    private void SetMeasured(MeasuredCompareConditions? m)
    {
        _measured = m;
        _measuredKnown = true;
        OnPropertyChanged(nameof(HasMeasured));
        OnPropertyChanged(nameof(MeasuredTip));
        if (m is null && UseMeasured) UseMeasured = false;
        RefreshConditions();
    }

    partial void OnUseMeasuredChanged(bool value)
    {
        if (!_loaded) return;
        if (value)
        {
            _stated = (FrequencyGHz, Vds, Bias, BiasByIdq, Size);
            FrequencyGHz = Vds = Bias = Size = "";
            BiasByIdq = _measured?.IdqA is not null;
        }
        else
        {
            (FrequencyGHz, Vds, Bias, BiasByIdq, Size) = _stated;
        }
        RefreshConditions();
    }

    private void RefreshConditions()
    {
        foreach (string p in new[] { nameof(FrequencyPlaceholder), nameof(VdsPlaceholder), nameof(BiasPlaceholder), nameof(SizePlaceholder) })
            OnPropertyChanged(p);
        ConditionsNote = _measured is { } m
            ? $"From '{m.Set}'" + (m.IdqA is { } i ? $": each model is biased at its own Vgs to draw the measured {N(i * 1e3)} mA." : ".")
            : _measuredKnown ? "No large-signal measurement states a frequency and bias: state them." : "Reading the measurement…";
    }

    // ── the sections ─────────────────────────────────────────────────────────

    [ObservableProperty] private bool _dc, _sParams, _paModes, _noise;

    /// <summary>The class boxes' tooltip: none while the PA classes section is on, else why they are disabled.</summary>
    public string? PaClassesTip => PaModes ? null : ModelReportViewModel.PaClassesOffTip;

    partial void OnPaModesChanged(bool value) => OnPropertyChanged(nameof(PaClassesTip));
    [ObservableProperty] private bool _classB, _classJ, _classJStar, _classF, _classFInverse;

    /// <summary>Whether the document lists noise measurements: the Noise box is disabled without, and unticked.</summary>
    public bool HasNoise { get; }

    public string NoiseTip => HasNoise ? "Both models at every noise bias the Noise step lists, against the measurement"
                                       : "No noise measurements: the Noise step lists none";

    /// <summary>A text that is not a value, as one line; empty when every field reads.</summary>
    [ObservableProperty] private string _problem = "";

    private static string N(double v) => v.ToString("G6", CultureInfo.InvariantCulture);
    private static string N(double? v) => v is { } x ? N(x) : "";

    private void Load(CompareSettings s)
    {
        Dc = s.Dc; SParams = s.SParams; PaModes = s.PaModes; Noise = HasNoise && s.Noise;
        ClassB = s.Modes.Contains(PaClass.B); ClassJ = s.Modes.Contains(PaClass.J); ClassJStar = s.Modes.Contains(PaClass.JStar);
        ClassF = s.Modes.Contains(PaClass.F); ClassFInverse = s.Modes.Contains(PaClass.FInverse);
        _stated = (s.FrequencyHz is { } f ? N(f / 1e9) : "", N(s.Vds), s.Idq is { } i ? N(i * 1e3) : N(s.Vgs), s.Idq is not null,
                   s.Size is { } z && DeviceSizes.Parse(z) is { } size ? size.ToString() : "");
        UseMeasured = s.Conditions == CompareConditions.Measured;
        if (!UseMeasured) (FrequencyGHz, Vds, Bias, BiasByIdq, Size) = _stated;
        Ropt = N(s.RoptOhms);
        SourceZ = s.SourceZ is { } c ? $"{N(c.Real)}, {N(c.Imaginary)}" : "";
    }

    /// <summary>The settings the fields say, or null with <see cref="Problem"/> naming the first field that does not read.</summary>
    public CompareSettings? Settings()
    {
        Problem = "";
        try
        {
            var modes = new List<PaClass>();
            if (ClassB) modes.Add(PaClass.B);
            if (ClassJ) modes.Add(PaClass.J);
            if (ClassJStar) modes.Add(PaClass.JStar);
            if (ClassF) modes.Add(PaClass.F);
            if (ClassFInverse) modes.Add(PaClass.FInverse);
            var (f, vds, bias, byIdq, size) = UseMeasured ? _stated : (FrequencyGHz, Vds, Bias, BiasByIdq, Size);
            bool stated = !UseMeasured;
            if (stated && _measured is null && _measuredKnown)
            {
                // Nothing to fall back on: what the run needs is asked for here, not by a refusal from the run.
                if (f.Trim().Length == 0) throw new FormatException("State the frequency: no large-signal measurement gives one.");
                if (vds.Trim().Length == 0) throw new FormatException("State Vds: no large-signal measurement gives one.");
                if (bias.Trim().Length == 0) throw new FormatException($"State {(byIdq ? "Idq" : "Vgs")}: no large-signal measurement gives a bias.");
            }
            double? idq = byIdq ? Opt(bias, "Idq") is { } mA ? mA / 1e3 : null : null;
            if (idq is <= 0) throw new FormatException("Idq is a drain current above zero, in mA.");
            double? freq = Opt(f, "frequency") is { } ghz ? ghz * 1e9 : null;
            if (freq is <= 0) throw new FormatException("The frequency is above zero.");
            string? sizeKey = null;
            if (size.Trim().Length > 0)
                sizeKey = (DeviceSizes.Parse(size) ?? throw new FormatException($"'{size}' is not a size: fingers × unit width, 4x75um.")).Key;
            double? ropt = Opt(Ropt, "R_opt");
            if (ropt is <= 0) throw new FormatException("R_opt is above zero.");
            string? versus = SelectedModel is { } m
                ? Owner.DocumentPath is { } dp ? CompareSettings.VersusText(dp, m.Path) : Path.GetFullPath(m.Path)
                : null;
            return new CompareSettings
            {
                Versus = versus,
                Conditions = stated ? CompareConditions.Stated : CompareConditions.Measured,
                FrequencyHz = freq, Vds = Opt(vds, "Vds"), Vgs = byIdq ? null : Opt(bias, "Vgs"), Idq = idq, Size = sizeKey,
                RoptOhms = ropt, SourceZ = Complex(SourceZ, "source Z"),
                Dc = Dc, SParams = SParams, PaModes = PaModes,
                // Without measurements the box is off but the setting is kept, so noise data added later is compared.
                Noise = !HasNoise || Noise,
                Modes = modes,
            };
        }
        catch (FormatException ex)
        {
            Problem = ex.Message;
            return null;
        }
    }

    private static double Num(string text, string what) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v)
            ? v : throw new FormatException($"'{text}' is not a number for the {what}.");

    private static double? Opt(string text, string what) => text.Trim().Length == 0 ? null : Num(text, what);

    private static Complex? Complex(string text, string what)
    {
        if (text.Trim().Length == 0) return null;
        var p = text.Split(',', StringSplitOptions.TrimEntries);
        return p.Length == 2 ? new Complex(Num(p[0], what), Num(p[1], what))
                             : throw new FormatException($"'{text}' is not re, im for the {what}.");
    }

    /// <summary>Writes the settings to <c>Steps.Compare</c> — one undo step. False when a field does not read or the document
    /// refuses them.</summary>
    public bool Apply() => Settings() is { } s && Owner.SetCompareSettings(s);

    [RelayCommand]
    private void ApplySettings() => Apply();

    [RelayCommand(CanExecute = nameof(HasModel))]
    private Task Compare() => CompareAsync();

    /// <summary>Applies the settings, then runs the comparison off the UI thread and writes its folder and its display.</summary>
    public async Task<bool> CompareAsync()
    {
        if (Settings() is not { } s) return false;
        if (!Owner.SetCompareSettings(s)) return false;
        bool ok = await Owner.CompareAsync();
        OnPropertyChanged(nameof(HasComparison));
        OpenComparisonCommand.NotifyCanExecuteChanged();
        ExportPdfCommand.NotifyCanExecuteChanged();
        return ok;
    }

    public bool HasComparison => Owner.ComparisonDocument is not null;

    [RelayCommand(CanExecute = nameof(HasComparison))]
    private void OpenComparison() => Owner.OpenComparisonCommand.Execute(null);

    [RelayCommand(CanExecute = nameof(HasComparison))]
    private Task ExportPdf() => Owner.ExportComparisonPdfAsync();
}
