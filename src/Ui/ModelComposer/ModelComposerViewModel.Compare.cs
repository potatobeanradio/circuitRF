// Model Comparison from the window: the document's current fit against another model — a .cmodel, or a model folder such as a
// process kit's compiled native part — through `model compare`'s own function (ModelComparison.Generate), off the UI thread.
// What it compares with, and under which conditions, is the document's (Steps.Compare, through ModelComparison.WithSettings —
// one undo step), so `model compare <doc.cmc>` runs the same comparison headlessly. The Validate step lists it as a card under
// the data sets; its dialog is ModelCompareViewModel.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Modeling;
using CircuitRF.Render.DataDisplay;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CircuitRF.Ui.ModelComposer;

public sealed partial class ModelComposerViewModel
{
    /// <summary>Shows the comparison dialog, modally — the window's one call to it.</summary>
    public Func<ModelCompareViewModel, Task>? ShowCompareDialog { get; set; }

    /// <summary>Asks for a folder, given the picker's title; null when cancelled.</summary>
    public Func<string, Task<string?>>? PickFolder { get; set; }

    /// <summary>The last comparison's Data Display document, or null.</summary>
    public string? ComparisonDocument { get; private set; }

    /// <summary>The last comparison, or null.</summary>
    public ModelReport? Comparison { get; private set; }

    /// <summary>The Validate step's comparison card: the model compared with, the conditions, and the last result.</summary>
    [ObservableProperty] private string _compareVersus = "";
    [ObservableProperty] private string _compareConditionsText = "";
    [ObservableProperty] private string _compareResult = "";

    /// <summary>Whether the document names a model to compare with: Compare runs only then.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCompareCommand))]
    private bool _hasCompareVersus;

    public bool HasComparison => ComparisonDocument is not null;

    /// <summary>The kits the comparison dialog lists models from: every process kit Settings names, and the kit the document
    /// sits in. Replaceable, so a test lists its own.</summary>
    public Func<IReadOnlyList<(string Name, string Dir)>>? CompareKitsSource { get; set; }

    internal IReadOnlyList<(string Name, string Dir)> CompareKits() => CompareKitsSource?.Invoke() ?? DefaultCompareKits();

    private IReadOnlyList<(string Name, string Dir)> DefaultCompareKits()
    {
        var kits = new List<(string, string)>();
        try
        {
            foreach (var e in TechnologyCatalog.All.Where(e => e.IsProcessKit && e.KitDir is not null))
                kits.Add((e.Name, e.KitDir!));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (DocumentPath is { } p && ModelComparison.KitOf(p) is { } own)
            kits.Add((Design.ProcessKits.ProcessKits.NameOf(own), own));
        return kits;
    }

    private void RefreshComparison()
    {
        var s = ModelComparison.Settings(Document);
        string? versus = DocumentPath is { } p ? s.VersusPath(p) : s.Versus;
        HasCompareVersus = versus is not null;
        CompareVersus = versus is null ? "No model chosen"
            : $"vs {ModelName(versus)} · {(Directory.Exists(versus) ? "model part" : File.Exists(versus) ? "composed model" : "not found")}";
        CompareConditionsText = s.Conditions == CompareConditions.Measured
            ? "Conditions: as measured"
            : "Conditions: " + string.Join(", ", new[]
              {
                  s.FrequencyHz is { } f ? $"{G(f / 1e9)} GHz" : null,
                  s.Vds is { } d ? $"Vds {G(d)} V" : null,
                  s.Vgs is { } g ? $"Vgs {G(g)} V" : null,
                  s.Idq is { } i ? $"Idq {G(i * 1e3)} mA" : null,
                  s.Size is { } z && DeviceSizes.Parse(z) is { } size ? size.ToString() : null,
              }.Where(x => x is not null));
    }

    /// <summary>A model's name as the dialog and the card show it: the file's stem or the folder's name.</summary>
    internal static string ModelName(string path) => Path.GetFileNameWithoutExtension(path.TrimEnd('/', '\\'));

    private static string G(double v) => v.ToString("G4", CultureInfo.InvariantCulture);

    [RelayCommand]
    private async Task OpenCompare()
    {
        if (!IsActive) return;
        var dialog = new ModelCompareViewModel(this);
        if (ShowCompareDialog is { } show) await show(dialog);
    }

    [RelayCommand(CanExecute = nameof(HasCompareVersus), AllowConcurrentExecutions = true)]
    private Task RunCompare() => CompareAsync();

    [RelayCommand]
    private void OpenComparison()
    {
        if (ComparisonDocument is not { } cdd) { Warn("Run the comparison first."); return; }
        OpenSchematic?.Invoke(cdd);
    }

    /// <summary>Writes <paramref name="settings"/> to <c>Steps.Compare</c> — one undo step; false when the document refuses
    /// them.</summary>
    public bool SetCompareSettings(CompareSettings settings) =>
        ModelComparison.Settings(Document).ToJson().ToJsonString() == settings.ToJson().ToJsonString()
        || EditPart("Compare settings", ModelComparison.Settings, ModelComparison.WithSettings, settings);

    /// <summary>
    /// Compares the document's current fit with the model its comparison names, off the UI thread, and writes the comparison's
    /// folder — <c>&lt;document&gt;-vs-&lt;model&gt;</c> beside the <c>.cmc</c> — with its Data Display document, as
    /// <c>model compare</c> does. A cancelled comparison writes nothing.
    /// </summary>
    public async Task<bool> CompareAsync()
    {
        if (!IsActive) return false;
        if (IsRunning && !_isRefresh) { Warn($"{TaskStage} is running; cancel it or wait for it to finish."); return false; }
        if (!await EnsureWritten()) return false;
        string path = DocumentPath!;
        var settings = ModelComparison.Settings(Document);
        if (settings.VersusPath(path) is not { } versus) { Warn("Compare: choose a model to compare with."); return false; }
        if (!File.Exists(versus) && !Directory.Exists(versus)) { Error($"Compare: '{versus}' does not exist."); return false; }
        var options = ModelComparison.Options(Document);
        var size = settings.PlacedSize;
        return await StartTask($"Comparing with {ModelName(versus)}", refresh: false, writesFile: false, rc =>
        {
            var report = ModelComparison.Generate(path, null, versus, options, size, rc);
            rc.ThrowIfCancellationRequested();
            string folder = ModelComparison.DefaultFolder(path, path, versus);
            ModelValidationReport.Write(report, folder);
            return (report, ModelReportDisplayPreset.WriteDocument(report, folder));
        }, r =>
        {
            var (report, cdd) = ((ModelReport, string))r!;
            Comparison = report;
            ComparisonDocument = cdd;
            OnPropertyChanged(nameof(HasComparison));
            var scores = report.Card.Scores;
            string counts = string.Join(", ", Enum.GetValues<Grade>().Select(g => (g, n: scores.Count(x => x.Grade == g)))
                                                  .Where(x => x.n > 0).Select(x => $"{x.n} {ReportCard.GradeName(x.g).ToLowerInvariant()}"));
            CompareResult = $"Agreement: {report.Card.Overall}" + (counts.Length > 0 ? $" ({counts})" : "");
            Info($"Compared with {ModelName(versus)}: {report.Card.Overall}" + (counts.Length > 0 ? $" ({counts})" : "") +
                 $" · {Path.GetFileName(cdd)}.");
        });
    }

    /// <summary>Export PDF: the comparison's display, one page per tab, to a file the user picks.</summary>
    public async Task<bool> ExportComparisonPdfAsync(string? pdfPath = null)
    {
        if (ComparisonDocument is not { } cdd) { Warn("Run the comparison first."); return false; }
        pdfPath ??= PickPdfPath is { } pick ? await pick(Path.GetFileNameWithoutExtension(cdd)) : null;
        if (pdfPath is null) return false;
        try
        {
            ModelReportDisplayPreset.WritePdf(cdd, pdfPath);
            Info($"Wrote {Path.GetFileName(pdfPath)}.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                         or System.Text.Json.JsonException)
        {
            Error(ex.Message);
            return false;
        }
    }
}
