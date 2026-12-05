using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CircuitRF.Ui.DataDisplay;
using CircuitRF.Ui.DataDisplay.ViewModels;
using CircuitRF.Ui.Views.Dialogs;
using CircuitRF.Ui.Clipboard;

namespace CircuitRF.Ui.Views.DataDisplay;

public partial class DataDisplayView : UserControl
{
    public DataDisplayView()
    {
        InitializeComponent();
        Focusable             = true;   // so the Ctrl/Cmd+A (and other) key bindings fire after a tab-switch focus
        Loaded               += OnLoaded;
        AttachedToVisualTree += OnAttachedToVisualTree;
        DataContextChanged   += OnDataContextChangedFocus;
        // The workspace window binds Escape (DisarmPlacement) at Window level, and a Window KeyBinding marks the key
        // handled before it is routed — so no Escape handler in this view (a text box's cancel, a canvas gesture's
        // cancel, disarm and deselect below) ever ran in the application. See OnEscapeTunnel.
        AddHandler(KeyDownEvent, OnEscapeTunnel, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>
    /// Escape with focus in this display is routed as if the window had not claimed it: un-handled here, at the top of the
    /// tunnel, so the focused control answers first (a text box cancels its edit, a canvas gesture in flight is abandoned)
    /// and <see cref="OnKeyDown"/> then disarms every tool, or with none armed drops the selection. The window's own
    /// Escape (disarming a schematic placement) has already run and has nothing to do here.
    /// </summary>
    private void OnEscapeTunnel(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && e.Handled && IsKeyboardFocusWithin)
            e.Handled = false;
    }

    // ── Activation focus — claim keyboard focus when this document's tab is activated ──
    private DataDisplayDocument? _focusDoc;

    private void OnAddMarkerClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is DataDisplayDocument doc && sender is MenuItem { Tag: string tag }
            && Enum.TryParse<MarkerFunction>(tag, out var function))
            doc.ViewModel.Window.DataDisplay?.ArmMarkerTool(function);
    }

    private void OnDataContextChangedFocus(object? sender, System.EventArgs e)
    {
        if (_focusDoc is not null) _focusDoc.ActivationFocusRequested -= OnActivationFocusRequested;
        _focusDoc = DataContext as DataDisplayDocument;
        if (_focusDoc is not null)
        {
            _focusDoc.ActivationFocusRequested += OnActivationFocusRequested;
            // If the tab was activated before this view bound (first open), the request is pending.
            if (_focusDoc.ConsumeActivationFocus()) FocusDeferred();
        }
    }

    private void OnActivationFocusRequested()
    {
        _focusDoc?.ConsumeActivationFocus();
        FocusDeferred();
    }

    private void FocusDeferred() =>
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () => Focus(), Avalonia.Threading.DispatcherPriority.Background);

    // ── F — Fit All ───────────────────────────────────────────────────────────

    /// <summary>
    /// Bare <c>F</c> fits every plot to the canvas — the same keystroke the schematic, symbol and
    /// layout editors have always used, and the same command the toolbar's Fit All button runs.
    /// </summary>
    /// <remarks>
    /// Handled here rather than as a <c>UserControl.KeyBindings</c> entry, for the reason every
    /// bare-letter gesture has to answer: a <c>TextBox</c> does not mark <c>KeyDown</c> handled for
    /// an ordinary character — it consumes <c>TextInput</c> instead — so a document-level <c>F</c>
    /// binding would re-fit the plots every time someone typed an "f" into the tab-rename box, an
    /// axis label, a marker name or an axis limit.
    ///
    /// <para>Guarded the way <c>MatchDesignerWindow</c> and <c>WirePanelKeys</c> guard theirs, and
    /// widened to the same three control types <c>WirePanelKeys</c> uses, since the display's
    /// inspector carries combo boxes as well as text fields.</para>
    /// </remarks>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || IsTypingInAField(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement())) return;
        if (DataContext is not DataDisplayDocument doc) return;

        if (e.KeyModifiers == KeyModifiers.None && e.Key is (Key.Delete or Key.Back))
        {
            if (doc.ViewModel.Window.DeleteSelectedCommand.CanExecute(null))
            {
                doc.ViewModel.Window.DeleteSelectedCommand.Execute(null);
                e.Handled = true;
                // What had the keyboard (a plot, a control) may be what was deleted; the document takes it back, or the
                // Cmd/Ctrl+Z that follows a Delete would reach nothing.
                FocusDeferred();
            }
            return;
        }

        if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Escape)
        {
            if (doc.ViewModel.Window.DeselectAllCommand.CanExecute(null))
            {
                doc.ViewModel.Window.DeselectAllCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }

        if (HandleEditingShortcut(e, doc.ViewModel.Window)) return;
        if (e.KeyModifiers != KeyModifiers.None) return;
        // Z arms the magnifier — the same key the schematic editor has always used for its Zoom Box
        // (owner, 2026-09-11). Under the SAME typing guard as F below and for the same reason: a bare
        // letter must not arm a tool while someone is typing a "z" into a marker name.
        if (e.Key is not (Key.F or Key.Z)) return;
        var cmd = e.Key == Key.Z ? doc.ViewModel.Window.ZoomBoxCommand
                                 : doc.ViewModel.Window.FitAllCommand;
        if (!cmd.CanExecute(null)) return;
        cmd.Execute(null);
        e.Handled = true;
    }

    private static bool IsTypingInAField(IInputElement? focused) =>
        focused is TextBox or AutoCompleteBox or ComboBox { IsEditable: true };

    private static bool HandleEditingShortcut(KeyEventArgs e, DisplayWindowViewModel window)
    {
        System.Windows.Input.ICommand? command = (e.KeyModifiers, e.Key) switch
        {
            (KeyModifiers.Control or KeyModifiers.Meta, Key.A) => window.SelectAllCommand,
            (KeyModifiers.Control or KeyModifiers.Meta, Key.C) => window.CopyCommand,
            (KeyModifiers.Control or KeyModifiers.Meta, Key.X) => window.CutCommand,
            (KeyModifiers.Control or KeyModifiers.Meta, Key.V) => window.PasteCommand,
            (KeyModifiers.Control | KeyModifiers.Shift, Key.V) => window.PasteWithDisplaySourceCommand,
            (KeyModifiers.Meta | KeyModifiers.Shift, Key.V) => window.PasteWithDisplaySourceCommand,
            (KeyModifiers.Control or KeyModifiers.Meta, Key.Z) => window.UndoCommand,
            (KeyModifiers.Control, Key.Y) => window.RedoCommand,
            (KeyModifiers.Control | KeyModifiers.Shift, Key.Z) => window.RedoCommand,
            (KeyModifiers.Meta | KeyModifiers.Shift, Key.Z) => window.RedoCommand,
            (KeyModifiers.Control | KeyModifiers.Shift, Key.D) => window.RemovePlotCommand,
            (KeyModifiers.Meta | KeyModifiers.Shift, Key.D) => window.RemovePlotCommand,
            _ => null,
        };
        if (command is null) return false;
        if (command.CanExecute(null)) { command.Execute(null); e.Handled = true; }
        return true;
    }

    private void OnAttachedToVisualTree(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
    {
        if (DataContext is DataDisplayDocument doc)
        {
            doc.ViewModel.Window.RefreshAvailableDataSources();
        }
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DataDisplayDocument doc) return;
        var win = doc.ViewModel.Window;

        win.SetOpenFileAction(DoOpenFileAsync);
        win.SetGetCanvasSizeAction(() => win.ActiveTab?.GetCanvasSize() ?? (800.0, 600.0));
        win.SetSaveDataDisplayAsAction(DoSaveDisplayAsAsync);
        win.SetOpenDataDisplayAction(DoOpenDisplayAsync);
        win.SetLoadRunResultsAction(DoLoadRunResultsAsync);
        win.SetExportDataAction(DoExportDataAsync);
        // Geometry not persisted — embedded Dock document, not a floating OS window.
        win.SetGetWindowGeometryAction(() => (0, 0, 0, 0));

        // Wire DataSourceLibrary helpers so context-menu and broken-entry operations work.
        win.DataSourceLibrary.ImportCommand = win.OpenFileCommand;

        win.DataSourceLibrary.CopyToClipboardFunc = async text =>
        {
            var cb = TopLevel.GetTopLevel(this)?.Clipboard;
            if (cb is not null) await cb.SetTextAsync(text);
        };

        win.SetRichCopyAction((containers, theme) =>
            PlotExporter.CopyContainersToClipboardAsync(this, containers, theme));
        win.SetAnnotationCopyAction((containers, theme, annotations, partsOnly) =>
            PlotExporter.CopyContainersToClipboardAsync(this, containers, theme, annotations, partsOnly));
        win.SetGetClipboardTextAction(() => ClipboardRead.TextAsync(TopLevel.GetTopLevel(this)?.Clipboard));

        win.DataSourceLibrary.FindMissingFileAsync = path => FindMissingSnpFileAsync(path);
        win.DataSourceLibrary.AddSourceFileRequested = AddOneDataFileAsync;
    }

    private async Task DoOpenFileAsync()
    {
        if (DataContext is not DataDisplayDocument doc) return;
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp is null) return;

        // R-res-7 — the picker resolves through ResolveResultsRoot (via GetResultsRootAction) so it
        // opens on the same flat results/ folder for both a saved workspace and a scratch session,
        // where every .npy the current schematic (or any other schematic) has written now lives —
        // multi-select is already on, since §3 lets one .cdd hold several.
        IStorageFolder? suggestedStart = null;
        var resultsRoot = doc.ViewModel.Window.GetResultsRootAction?.Invoke();
        if (resultsRoot is not null)
            suggestedStart = await sp.TryGetReachableFolderAsync(resultsRoot);

        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title                  = "Load Data Files",
            AllowMultiple          = true,
            SuggestedStartLocation = suggestedStart,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Data Files")
                {
                    Patterns = [.. CircuitRF.Ui.Controls.TouchstonePatterns.SnpAndTs, "*.npy", .. RfCore.Loadpull.LoadpullFiles.Patterns, "*.ds"]
                },
                new FilePickerFileType("Touchstone Files")
                {
                    Patterns = CircuitRF.Ui.Controls.TouchstonePatterns.SnpAndTs
                },
                new FilePickerFileType("NumPy Files") { Patterns = new[] { "*.npy" } },
                new FilePickerFileType("Loadpull Files") { Patterns = [.. RfCore.Loadpull.LoadpullFiles.Patterns] },
                new FilePickerFileType("Binary dataset (*.ds)") { Patterns = new[] { "*.ds" } },
                new FilePickerFileType("All Files") { Patterns = new[] { "*.*" } }
            }
        });

        foreach (var f in files)
            await doc.ViewModel.Window.DataSourceLibrary.LoadFileAsync(f.Path.LocalPath);
    }

    private async Task DoSaveDisplayAsAsync()
    {
        if (DataContext is not DataDisplayDocument doc) return;
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp is null) return;

        var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title             = "Save Display",
            DefaultExtension  = "cdd",
            FileTypeChoices   = new[]
            {
                new FilePickerFileType("circuitRF Data Display") { Patterns = new[] { "*.cdd" } }
            }
        });
        if (file is null) return;

        try
        {
            await doc.ViewModel.Window.SaveAllAsync(file.Path.LocalPath, 0, 0, 0, 0);
        }
        catch (Exception ex)
        {
            await ShowErrorAsync($"Could not save display: {ex.Message}");
        }
    }

    private async Task DoOpenDisplayAsync()
    {
        if (DataContext is not DataDisplayDocument doc) return;
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp is null) return;

        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title          = "Open Display",
            AllowMultiple  = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("circuitRF Data Display") { Patterns = new[] { "*.cdd" } },
                new FilePickerFileType("All Files")              { Patterns = new[] { "*.*" } }
            }
        });
        if (files.Count != 1) return;

        var file = files[0];
        try
        {
            await using var stream = await file.OpenReadAsync();
            // WorkspaceViewModel injects OpenFileAsNewDisplayAction so the file opens
            // as a new document tab.  Falls back to loading into this document when
            // running outside a workspace context (standalone / tests).
            await doc.ViewModel.Window.OpenFileAsNewDisplayAsync(file.Path.LocalPath, stream);
        }
        catch (InvalidDataException ex)
        {
            await ShowErrorAsync($"Cannot open display: {ex.Message}");
        }
        catch (Exception ex)
        {
            await ShowErrorAsync($"Could not open display: {ex.Message}");
        }
    }

    private async Task DoLoadRunResultsAsync()
    {
        if (DataContext is not DataDisplayDocument doc) return;
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp is null) return;

        IStorageFolder? suggestedStart = null;
        var resultsRoot = doc.ViewModel.Window.GetResultsRootAction?.Invoke();
        if (resultsRoot is not null)
            suggestedStart = await sp.TryGetReachableFolderAsync(resultsRoot);

        var folders = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title                  = "Load Run Results",
            AllowMultiple          = false,
            SuggestedStartLocation = suggestedStart
        });
        if (folders.Count != 1) return;

        var folder = folders[0].Path.LocalPath;
        var npyFiles = Directory.GetFiles(folder, "*.npy");
        if (npyFiles.Length == 0)
        {
            await ShowErrorAsync($"No .npy results in {folder}");
            return;
        }

        foreach (var path in npyFiles)
            await doc.ViewModel.Window.DataSourceLibrary.LoadFileAsync(path);
    }

    private async void OnExportDocument(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DataDisplayDocument doc || doc.ViewModel.Window.DataDisplay is not { } display) return;
        try { await PlotExporter.ExportDocumentAsync(this, doc.ViewModel.Window, doc.ViewModel.Window.ActiveTab?.Name ?? "display"); }
        catch (Exception error) { await ShowErrorAsync(error.Message); }
    }

    private async Task DoExportDataAsync()
    {
        if (DataContext is not DataDisplayDocument doc) return;
        var win = doc.ViewModel.Window;

        string? resultsRoot = win.GetResultsRootAction?.Invoke();

        // R-res-7 — the flat results/<name>.npy layout means preselecting the exporter's own
        // schematic list is just "the selected source's file stem, when it lives under results/."
        // No special-cased file name anywhere.
        string? preselect = null;
        var srcAbs = win.DataSourceLibrary.SelectedDataSourceAbs;
        if (srcAbs is not null && resultsRoot is not null &&
            srcAbs.StartsWith(resultsRoot, StringComparison.OrdinalIgnoreCase))
        {
            preselect = Path.GetFileNameWithoutExtension(srcAbs);
        }

        var vm     = new DataExporterViewModel(resultsRoot, preselect);
        var owner  = TopLevel.GetTopLevel(this) as Window;
        await DataExporterDialog.ShowAsync(owner, vm);
    }

    private async Task ShowErrorAsync(string message)
    {
        var parent = TopLevel.GetTopLevel(this) as Window;
        if (parent is null) return;
        await new SaveChangesDialog(message, "OK", null, "", title: "Error")
            .ShowDialog(parent);
    }

    private async Task<string?> FindMissingSnpFileAsync(string missingFilePath)
    {
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp is null) return null;

        string missingFileName = Path.GetFileName(missingFilePath);
        string? startDir      = Path.GetDirectoryName(missingFilePath);

        IStorageFolder? suggestedDir = null;
        if (startDir is not null)
            suggestedDir = await sp.TryGetReachableFolderAsync(startDir);

        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title                  = $"Locate: {missingFileName}",
            AllowMultiple          = false,
            SuggestedStartLocation = suggestedDir,
            FileTypeFilter         = new[]
            {
                new FilePickerFileType("Data Files")
                {
                    Patterns = [.. CircuitRF.Ui.Controls.TouchstonePatterns.SnpAndTs, "*.npy", .. RfCore.Loadpull.LoadpullFiles.Patterns, "*.ds"]
                },
                new FilePickerFileType("Touchstone Files")
                {
                    Patterns = CircuitRF.Ui.Controls.TouchstonePatterns.SnpAndTs
                },
                new FilePickerFileType("NumPy Files") { Patterns = new[] { "*.npy" } },
                new FilePickerFileType("Loadpull Files") { Patterns = [.. RfCore.Loadpull.LoadpullFiles.Patterns] },
                new FilePickerFileType("Binary dataset (*.ds)") { Patterns = new[] { "*.ds" } },
                new FilePickerFileType("All Files") { Patterns = new[] { "*.*" } }
            }
        });

        return files.Count == 1 ? files[0].Path.LocalPath : null;
    }

    // R-dd-2 — the Add Trace picker's "Add from file…" source-selector entry. Single-select,
    // anchored at the same results/ folder DoOpenFileAsync uses, so the one-gesture "add a
    // dataset and pick a trace from it" flow starts in the same place the toolbar's own
    // "Load Data Files" picker does.
    private async Task<string?> AddOneDataFileAsync()
    {
        if (DataContext is not DataDisplayDocument doc) return null;
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp is null) return null;

        IStorageFolder? suggestedStart = null;
        var resultsRoot = doc.ViewModel.Window.GetResultsRootAction?.Invoke();
        if (resultsRoot is not null)
            suggestedStart = await sp.TryGetReachableFolderAsync(resultsRoot);

        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title                  = "Add Dataset",
            AllowMultiple          = false,
            SuggestedStartLocation = suggestedStart,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Data Files")
                {
                    Patterns = [.. CircuitRF.Ui.Controls.TouchstonePatterns.SnpAndTs, "*.npy", .. RfCore.Loadpull.LoadpullFiles.Patterns, "*.ds"]
                },
                new FilePickerFileType("All Files") { Patterns = new[] { "*.*" } }
            }
        });

        return files.Count == 1 ? files[0].Path.LocalPath : null;
    }
}
