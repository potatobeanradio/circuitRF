// File ▸ Import ▸ ABL…'s dialog (brief ABL-1 R-abl-71): which cells, and what each part would become. The answers are
// AblImport.Preview's, so what the dialog shows is what Import does.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CircuitRF.Design.Interchange.Abl;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CircuitRF.Ui.ViewModels;

public sealed partial class ImportAblCellRow(AblCell cell, Action changed) : ObservableObject
{
    public string Name => cell.Name;
    public bool HasSchematic => cell.Schematic is not null;
    public string Views => string.Join(", ", (HasSchematic ? ["schematic"] : Array.Empty<string>()).Concat(cell.OtherViews.Select(v => $"{v} (not read)")));

    [ObservableProperty] private bool _import = cell.Schematic is not null;

    partial void OnImportChanged(bool value) => changed();
}

/// <summary>One of the parts the cells place, and the choice of what it becomes. The first choice is the import's own.</summary>
public sealed partial class ImportAblPartRow : ObservableObject
{
    private readonly Action _changed;

    public ImportAblPartRow(AblPartType type, Action changed)
    {
        (Library, Cell, _changed) = (type.Library, type.Cell, changed);
        Values = type.Choices;
        Choices = [.. type.Choices.Select((c, k) => (c == AblImport.SymbolOnly ? "symbol only" : c) + (k == 0 ? " (suggested)" : ""))];
        Update(type);
    }

    public string Library { get; }
    public string Cell { get; }
    public string Key => $"{Library}/{Cell}";
    public IReadOnlyList<string> Values { get; }
    public IReadOnlyList<string> Choices { get; }

    /// <summary>What was chosen instead of the suggestion, or null.</summary>
    public string? Chosen => Choice > 0 ? Values[Choice] : null;

    [ObservableProperty] private int _choice;
    [ObservableProperty] private string _instances = "";
    [ObservableProperty] private string _differences = "";

    public void Update(AblPartType type)
    {
        Instances = string.Join(", ", type.Instances);
        Differences = string.Join("; ", type.Lost);
    }

    partial void OnChoiceChanged(int value) { if (value >= 0) _changed(); }
}

public sealed partial class ImportAblViewModel : ObservableObject
{
    private AblLibrary? _library;
    private int _generation;

    public ImportAblViewModel(string sourcePath, string targetFolder)
    {
        SourcePath = sourcePath;
        TargetFolder = targetFolder;
        Loaded = ReadAsync();
    }

    public string SourcePath { get; }
    public string TargetFolder { get; }

    /// <summary>Completes when the file is read and the preview built.</summary>
    public Task Loaded { get; private set; }

    public ObservableCollection<ImportAblCellRow> Cells { get; } = [];
    public ObservableCollection<ImportAblPartRow> Parts { get; } = [];

    [ObservableProperty] private string _formatText = "Reading…";
    [ObservableProperty] private string _reportText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanImport))] private string? _refusal;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanImport))] private bool _isBusy = true;

    public bool CanImport => !IsBusy && _library is not null && Refusal is null;

    private readonly Dictionary<string, ImportAblPartRow> _rows = new(StringComparer.Ordinal);

    private AblImportOptions Options => new()
    {
        Cells = [.. Cells.Where(c => c.Import).Select(c => c.Name)],
        Map = _rows.Values.Where(r => r.Chosen is not null).ToDictionary(r => r.Key, r => r.Chosen!),
    };

    private async Task ReadAsync()
    {
        var read = await Task.Run(() => AblReader.Read(SourcePath));
        if (read.Library is not { } library)
        {
            FormatText = "";
            Refusal = read.Refusal;
            IsBusy = false;
            return;
        }
        _library = library;
        FormatText = $"ABL{(library.Version.Length > 0 ? $" {library.Version}" : "")}, {library.Cells.Count} cell{(library.Cells.Count == 1 ? "" : "s")}";
        foreach (var cell in library.Cells) Cells.Add(new ImportAblCellRow(cell, () => Loaded = PreviewAsync()));
        await PreviewAsync();
    }

    private async Task PreviewAsync()
    {
        int gen = ++_generation;
        IsBusy = true;
        var (library, options) = (_library!, Options);
        var result = options.Cells!.Count == 0 ? null : await Task.Run(() => AblImport.Preview(library, SourcePath, TargetFolder, options));
        if (gen != _generation) return;
        // A row keeps its choice while its part is out of the cells ticked, and is not rebuilt under an open list.
        var rows = new List<ImportAblPartRow>();
        foreach (var t in result?.Types ?? [])
        {
            string key = $"{t.Library}/{t.Cell}";
            if (_rows.TryGetValue(key, out var row)) row.Update(t);
            else _rows[key] = row = new ImportAblPartRow(t, () => Loaded = PreviewAsync());
            rows.Add(row);
        }
        if (!rows.SequenceEqual(Parts))
        {
            Parts.Clear();
            foreach (var r in rows) Parts.Add(r);
        }
        ReportText = string.Join(Environment.NewLine, result?.Messages ?? []);
        Refusal = result is null ? "Choose a cell to import." : result.Refusal;
        IsBusy = false;
    }

    public AblImportResult Import() => AblImport.Import(_library!, SourcePath, TargetFolder, Options);
}
