using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using CircuitRF.Design.Plugins;
using CircuitRF.Ui.Converters;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Plugins.Views;
using Material.Icons;
using Material.Icons.Avalonia;

namespace CircuitRF.Ui.Plugins;

/// <summary>What a plugin document's window asks of the application (X1): New, Open and Save As need its dialogs, and
/// Save writes where the document lives. Each returns once done; Save and Save As say whether anything was written.</summary>
public sealed record PluginDocumentCommands(
    Func<System.Threading.Tasks.Task> New,
    Func<System.Threading.Tasks.Task> Open,
    Func<System.Threading.Tasks.Task<bool>> Save,
    Func<System.Threading.Tasks.Task<bool>> SaveAs);

/// <summary>A panel window as last left, per plugin <c>id</c>: its size, each split's proportions and each tab strip's
/// selection, keyed by the node's place in the layout tree.</summary>
public sealed class PluginWindowMemory
{
    /// <summary>2 since a size or a split is kept only once the user has changed it; an earlier record's sizes, kept whether changed or not, are not used.</summary>
    public int Format { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public Dictionary<string, double[]>? Splits { get; set; }
    public Dictionary<string, int>? Tabs { get; set; }
    /// <summary>Each further window's size, by its id.</summary>
    public Dictionary<string, double[]>? Windows { get; set; }
}

/// <summary>
/// A <c>panel</c> plugin's window (brief-plg-2 §2): a top-level tool window, like Match Designer's and railRF's, drawn
/// from the manifest's layout tree with circuitRF's own controls. Everything it shows comes from
/// <see cref="PluginPanelController.State"/>, applied whole each time it changes; everything the user does goes to the
/// controller, which never makes this window wait on the plugin.
///
/// <para><b>Nothing moves.</b> The busy bar in the toolbar is always laid out, a messages area keeps its height unless nothing
/// stands below it, a table never gets narrower columns or fewer lines as its numbers change, a control a reply disables is greyed in
/// place, and a field whose text cannot be sent is marked by a border colour and a tooltip — never by text that takes room.</para>
///
/// <para><b>Nothing scrolls sideways.</b> Every pane is a bordered card that scrolls down only: what is in it wraps, shares or shortens
/// to the pane's width.</para>
/// </summary>
public sealed class PluginWindow : Window, ICrfMenuWindow
{
    public const double MinimumWidth = 480;
    public const double MinimumHeight = 360;
    public const double MessagesHeight = 96;
    public const double TextHeight = 68;
    public const string StopText = "Stop";
    public const string NoViewsYetText = "No views yet.";
    public const string NoViewsText = "This plugin shows no views.";
    public const string OpenShownText = "Open in Data Display";
    public const double BusyWidth = 160;
    /// <summary>The busy bar's faint track while nothing runs, so the room it keeps is seen to be its.</summary>
    private const double IdleBusy = 0.4;
    private const double BarSliderWidth = 160, PaneGap = 8;
    /// <summary>The narrowest a pane is dragged or squeezed, and the narrowest a step list with its panel is.</summary>
    private const double PaneMinWidth = 120, StepsMinWidth = StepListWidth + PaneGap + 330;

    private readonly PluginPanelController _controller;
    private readonly PluginPanelLayout _layout;
    private readonly string? _workspaceDir;
    private readonly Dictionary<string, PluginParamControl> _params = new(StringComparer.Ordinal);
    private readonly List<ReadoutHost> _readouts = [];
    private readonly List<(PluginButtonLeaf Leaf, Button Button)> _buttons = [];
    /// <summary>Each messages area, and the frame to hide while it says nothing — null where something stands below it.</summary>
    private readonly List<(StackPanel List, Control? HideBlank)> _messageLists = [];
    private readonly List<PluginViewFrame> _views = [];
    private readonly PluginViewContext _viewContext;
    private readonly Func<string, bool>? _openDocument;
    private readonly List<(PluginSplitNode Node, Grid Grid)> _splits = [];
    private readonly List<(PluginTabsNode Node, TabControl Tabs, TextBlock Empty)> _tabs = [];
    /// <summary>Each tab's own frames, with how to grey it: a tab none of whose views has anything to show cannot be opened.</summary>
    private readonly List<(PluginViewFrame[] Frames, Action<bool> Enable)> _tabFrames = [];
    private ToolbarTabs? _bar;
    private readonly Dictionary<string, (PluginSubWindow Spec, Control Content)> _windowContents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Window> _windows = new(StringComparer.Ordinal);
    private readonly PluginWindowMemory? _memory;
    private bool _inBar, _inCard, _firstEnabled, _ending;
    private readonly List<(PluginStepsNode Node, ListBox List, List<MaterialIcon> Glyphs)> _steps = [];
    private readonly List<PluginTableEditor> _tables = [];
    private readonly PluginDocumentCommands? _documents;
    private readonly PluginDocumentHistory? _history;
    private readonly PluginReferenceWatcher _watcher;
    private IReadOnlyList<string> _watching = [];
    private bool _closeConfirmed;
    private Button? _undo, _redo, _save;
    private readonly ProgressBar _busy;
    private readonly TextBlock _status;
    private readonly Button _stop;
    private long _setSerial;
    private bool _replyTabsFilled;

    /// <summary>The Window menu's name for it: the document, where there is one, and the plugin.</summary>
    public string WindowMenuHeader => Title ?? _layout.Title;

    /// <summary>The workspace that opened it, whose Window menu lists it.</summary>
    public CircuitRF.Ui.ViewModels.WorkspaceViewModel? OwningWorkspace { get; set; }

    /// <summary>Hears what to remember when the window closes; null remembers nothing (a snapshot).</summary>
    public Action<PluginWindowMemory, IReadOnlyDictionary<string, string>>? Remember { get; set; }

    /// <summary>Every view frame, in tree order — what a snapshot or a test reaches.</summary>
    public IReadOnlyList<PluginViewFrame> Views => _views;

    /// <summary>Every parameter's control, by name — what a test measures.</summary>
    public IReadOnlyDictionary<string, PluginParamControl> ParamControls => _params;
    /// <summary>Every button, in tree order.</summary>
    public IReadOnlyList<Button> Buttons => _buttons.Select(b => b.Button).ToList();
    public Button StopButton => _stop;
    /// <summary>The document's undo history, or null when the plugin has no document type.</summary>
    public PluginDocumentHistory? History => _history;
    /// <summary>Every table parameter's editor — what a snapshot reaches.</summary>
    public IReadOnlyList<PluginTableEditor> Tables => _tables;
    /// <summary>The toolbar's tabs (<see cref="PluginTabsNode.InToolbar"/>), or null — what a snapshot reaches.</summary>
    public IReadOnlyList<Button>? ToolbarTabButtons => _bar?.Buttons;
    /// <summary>Which of them is shown.</summary>
    public int ToolbarTab { get => _bar?.Selected ?? -1; set => ShowToolbarTab(value); }
    /// <summary>Every step list, with its list box — what a snapshot reaches.</summary>
    public IReadOnlyList<ListBox> StepLists => _steps.Select(s => s.List).ToList();

    /// <param name="openDocument">Opens a document in the application — a plot view's <b>Open in Data Display</b>.
    /// Null greys that button (a snapshot has no application to open it in).</param>
    /// <param name="documents">A plugin with a document type (X1): the application's New, Open and Save. With it the
    /// window draws its document bar, keeps an undo history and asks before closing with unsaved changes.</param>
    public PluginWindow(PluginPanelLayout layout, PluginPanelController controller, string? workspaceDir, PluginWindowMemory? memory,
                        Func<string, bool>? openDocument = null, PluginDocumentCommands? documents = null)
    {
        _openDocument = openDocument;
        if (memory is { Format: < MemoryFormat }) memory = new PluginWindowMemory { Format = MemoryFormat, Tabs = memory.Tabs, Windows = memory.Windows };
        _memory = memory;
        _layout = layout;
        _controller = controller;
        _workspaceDir = workspaceDir;
        _documents = documents;
        AskType = to => CircuitRF.Ui.Views.Dialogs.TextConfirmDialog.AskAsync(this, "Change type", $"Change to {to}?", TypeQuestion, "Change");
        _viewContext = new PluginViewContext(controller.Manifest, workspaceDir)
        {
            ValueOf = controller.Value,
            SetLive = (name, text) => controller.SetValueLive(name, text, echo: true),
        };
        _watcher = new PluginReferenceWatcher(controller.ReferenceChanged);
        if (documents is not null && controller.Manifest.Document is not null)
        {
            _history = new PluginDocumentHistory(controller);
            _history.Changed += UpdateTitle;
        }

        Title = layout.Title;
        var (w, h) = memory is { Width: > 0, Height: > 0 } ? (memory.Width, memory.Height)
                   : layout.Size ?? (PluginPanelLayout.DefaultWidth, PluginPanelLayout.DefaultHeight);
        Width = Math.Max(w, Math.Max(MinimumWidth, LeastWidth(layout.Root) + 2 * PaneGap));
        Height = Math.Max(h, MinimumHeight);
        MinWidth = Math.Max(MinimumWidth, LeastWidth(layout.Root) + 2 * PaneGap);
        MinHeight = MinimumHeight;
        CanResize = true;

        AddStyles(this);

        // The toolbar, sized and dragged with every other (ToolbarSize): a document's commands, the plugin's own, then the busy bar and Stop
        // at its end, always laid out. A second row holds the tabs and the parameters the plugin puts there.
        _busy = new ProgressBar { Width = BusyWidth, MinWidth = 0, Height = 4, Minimum = 0, Maximum = 1, Opacity = IdleBusy, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
        _status = new TextBlock { FontSize = 11, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
        _stop = PluginUi.ToolButton(MaterialIconKind.StopCircleOutline, StopText, () => _controller.Stop());
        _stop.IsEnabled = false;
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        if (_history is not null) { tools.Children.AddRange(DocumentCommands()); tools.Children.Add(Divider()); }
        // Help is at the far right, whatever its place in the list
        var help = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var leaf in layout.Toolbar)
        {
            var button = CommandButton(leaf);
            (leaf.Icon == "help" ? help : tools).Children.Add(button);
            Typed(leaf, button);
        }
        // A plugin that supplies documentation has a Help button without asking for one.
        if (help.Children.Count == 0 && controller.Manifest.DocsFolder is not null) help.Children.Add(PluginUi.ToolButton("help", "Help", () => ShowHelp(null)));
        if (layout.Toolbar.Count(b => b.Icon != "help") > 0) tools.Children.Add(Divider());
        tools.Children.Add(_busy);
        tools.Children.Add(_stop);
        Grid.SetColumn(_status, 1);
        Grid.SetColumn(help, 2);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { tools, _status, help } };

        var body = Pane(layout.Root, Build(layout.Root, memory));
        Grid.SetIsSharedSizeScope(body, true);

        var rows = new StackPanel { Spacing = 2, Children = { row } };
        if (_bar is not null || layout.ToolbarParams.Count > 0) rows.Children.Add(SecondRow());
        var bar = new Border { Padding = new Thickness(6, 2, 6, 3), BorderThickness = new Thickness(0, 0, 0, 1), Child = new CircuitRF.Ui.Views.Shared.ToolbarScaleBox { Child = rows } };
        bar.Bind(Border.BorderBrushProperty, bar.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        DockPanel.SetDock(bar, Avalonia.Controls.Dock.Top);
        var root = new DockPanel();
        root.Children.Add(bar);
        root.Children.Add(new Border { Margin = new Thickness(8), Child = body });
        Content = root;

        // Built now, shown when a button asks: their controls hold the same parameters as the panel's.
        foreach (var w2 in layout.Windows)
        {
            var content = Pane(w2.Root, Build(w2.Root, memory));
            Grid.SetIsSharedSizeScope(content, true);
            _windowContents[w2.Id] = (w2, content);
        }

        _controller.StateChanged += Apply;
        Closing += async (_, e) =>
        {
            if (_history is { IsDirty: true } && !_closeConfirmed && _documents is not null)
            {
                e.Cancel = true;
                var ask = new CircuitRF.Ui.Views.Dialogs.SaveChangesDialog($"Save changes to {DocumentName}?", title: "Unsaved Changes");
                await ask.ShowDialog(this);
                if (ask.Result == CircuitRF.Ui.Views.Dialogs.SaveChangesResult.Cancel) return;
                if (ask.Result == CircuitRF.Ui.Views.Dialogs.SaveChangesResult.Save && !await _documents.Save()) return;
                _closeConfirmed = true;
                Close();
                return;
            }
            _ending = true;
            foreach (var w2 in _windows.Values) w2.Close();
            _controller.StateChanged -= Apply;
            _watcher.Dispose();
            _history?.Dispose();
            Remember?.Invoke(Memory(), _controller.Values);
            _ = _controller.CloseAsync();
        };
        Apply(_controller.State);
        UpdateTitle();
    }

    /// <summary>A field whose text cannot be sent: the box's own border turns the error colour. A window style beats the theme's focus and
    /// hover styles, so the mark stays while the user types.</summary>
    private static void AddStyles(Window w)
    {
        var invalid = new SolidColorBrush(Color.FromRgb(0xE5, 0x39, 0x35));
        w.Styles.Add(new Style(x => x.OfType<TextBox>().Class(PluginParamControls.InvalidClass).Template().OfType<Border>().Name("PART_BorderElement"))
        {
            Setters = { new Setter(Border.BorderBrushProperty, invalid), new Setter(Border.BorderThicknessProperty, new Thickness(1.5)) },
        });
        w.Styles.Add(new Style(x => x.OfType<ComboBox>().Class(PluginParamControls.InvalidClass).Template().OfType<Border>().Name("Background"))
        {
            Setters = { new Setter(Border.BorderBrushProperty, invalid), new Setter(Border.BorderThicknessProperty, new Thickness(1.5)) },
        });
        PluginUi.TightCombos(w);
    }

    // ── The toolbar's second row, and the further windows ───────────────────────

    private sealed record ToolbarTabs(PluginTabsNode Node, List<Button> Buttons, Panel Panes, List<PluginViewFrame[]> Frames)
    {
        public int Selected { get; set; } = -1;
        public Button? Open { get; set; }
    }

    /// <summary>The tabs as glyphs, one Open in Data Display for the tab shown, and the parameters the plugin puts beside them. It wraps in
    /// a narrow window.</summary>
    private Control SecondRow()
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 12, LineSpacing = 2 };
        if (_bar is { } bar)
        {
            var tabs = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 1 };
            tabs.Children.AddRange(bar.Buttons);
            tabs.Children.Add(Divider());
            bar.Open = PluginUi.ToolButton(MaterialIconKind.ChartLine, OpenShownText, () =>
            {
                foreach (var f in bar.Frames[bar.Selected]) if (f.ViewControl is PluginPlotViewControl { CanOpen: true } plot) plot.OpenInDataDisplay();
            });
            bar.Open.IsEnabled = false;
            tabs.Children.Add(bar.Open);
            row.Children.Add(tabs);
        }
        foreach (var leaf in _layout.ToolbarParams)
        {
            var control = ParamControl(leaf);
            if (control.Editor is Avalonia.Controls.Slider slider) (slider.Width, slider.Margin) = (BarSliderWidth, new Thickness(0, -7));      // Fluent reserves room for tick bands above and below
            else if (control.Editor is ComboBox combo) combo.Width = PluginUi.PickerWidth(combo);
            else if (control.Editor is TextBox box) box.Width = PluginUi.TypedWidth(box, control.Chars ?? 12);
            var one = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Tipped(new TextBlock { Text = leaf.DisplayLabel, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, leaf.Param), control.Editor } };
            if (control.Trailing is not null) one.Children.Add(control.Trailing);
            row.Children.Add(one);
            Typed(leaf, one);
        }
        return row;
    }

    private void ShowToolbarTab(int index)
    {
        if (_bar is not { } bar || index < 0 || index >= bar.Buttons.Count) return;
        bar.Selected = index;
        for (int i = 0; i < bar.Buttons.Count; i++)
        {
            bar.Panes.Children[i].IsVisible = i == index;
            PluginUi.SetLit(bar.Buttons[i], i == index);
        }
        CatchUp();
        EnableOpen();
    }

    private void EnableOpen()
    {
        if (_bar is { Open: { } open, Selected: >= 0 } bar)
            open.IsEnabled = bar.Frames[bar.Selected].Any(f => f.ViewControl is PluginPlotViewControl { CanOpen: true });
    }

    /// <summary>Shows a further window (<c>ui.windows</c>) over this one. Closing it hides it: its controls keep what they hold.</summary>
    public Window? ShowWindow(string id)
    {
        if (!_windowContents.TryGetValue(id, out var w)) return null;
        if (!_windows.TryGetValue(id, out var window))
        {
            var size = _memory?.Windows?.GetValueOrDefault(id) is [> 0, > 0] kept ? (Width: kept[0], Height: kept[1]) : w.Spec.Size ?? (Width: 640, Height: 480);
            window = new Window
            {
                Title = w.Spec.Title, Width = size.Width, Height = size.Height, MinWidth = 320, MinHeight = 240, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new Border { Margin = new Thickness(8), Child = w.Content },
            };
            AddStyles(window);
            foreach (var key in KeyBindings) window.KeyBindings.Add(new Avalonia.Input.KeyBinding { Gesture = key.Gesture, Command = key.Command });
            window.Closing += (s, e) => { if (_ending) return; e.Cancel = true; ((Window)s!).Hide(); };
            _windows[id] = window;
        }
        if (window.IsVisible) window.Activate(); else window.Show(this);
        return window;
    }

    /// <summary>The document's file name, or "Untitled".</summary>
    public string DocumentName => _controller.DocumentPath is { } p ? System.IO.Path.GetFileName(p) : "Untitled";

    /// <summary>The window's title: the document and its dirty mark, then the plugin's title.</summary>
    public void UpdateTitle()
    {
        if (_history is null) { Title = _layout.Title; return; }
        Title = $"{DocumentName}{(_history.IsDirty ? " •" : "")} — {_layout.Title}";
        if (_undo is not null) _undo.IsEnabled = _history.CanUndo;
        if (_redo is not null) _redo.IsEnabled = _history.CanRedo;
    }

    private static Control Divider()
    {
        var line = new Border { Width = 1, Margin = new Thickness(3, 4) };
        line.Bind(Border.BackgroundProperty, line.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        return line;
    }

    private void ShowHelp(string? page)
    {
        if (DocLauncher.OpenPlugin(_controller.Manifest, page) is { } why) _status.Text = why;
    }

    /// <summary>A button of the plugin's: its glyph, or its label where it names no icon.</summary>
    private Button CommandButton(PluginButtonLeaf b)
    {
        Button button;
        // Help asks the plugin nothing, so its button is never greyed by a reply or a running action.
        if (b.OpensHelp(_controller.Manifest))
        {
            if (b.Icon is { } glyph) return PluginUi.ToolButton(glyph, b.Label, () => ShowHelp(b.Page), _layout.Glyphs);
            button = new Button { Content = b.Label, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 4) };
            button.Click += (_, _) => ShowHelp(b.Page);
            ToolTip.SetTip(button, b.Tip);
            return button;
        }
        void Press() { if (b.Window is { } id) ShowWindow(id); else _controller.RunAction(b.Action); }
        if (b.Icon is { } icon) button = PluginUi.ToolButton(icon, b.Label, Press, _layout.Glyphs);
        else
        {
            button = new Button { Content = b.Label, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 4) };
            button.Click += (_, _) => Press();
            ToolTip.SetTip(button, b.Tip);
            ToolTip.SetShowOnDisabled(button, true);
        }
        _buttons.Add((b, button));
        return button;
    }

    /// <summary>New, Open, Save, Save As, Undo and Redo (X1), at the start of the toolbar, with their keys.</summary>
    private Control[] DocumentCommands()
    {
        Button B(MaterialIconKind icon, string tip, Action click) => PluginUi.ToolButton(icon, tip, click);
        _undo = B(MaterialIconKind.Undo, "Undo (⌘Z)", () => _history!.Undo());
        _redo = B(MaterialIconKind.Redo, "Redo (⇧⌘Z)", () => _history!.Redo());
        _save = B(MaterialIconKind.ContentSave, "Save (⌘S)", () => _ = _documents!.Save());
        var cmd = Avalonia.Input.KeyModifiers.Meta;
        if (!OperatingSystem.IsMacOS()) cmd = Avalonia.Input.KeyModifiers.Control;
        void Key(Avalonia.Input.Key k, Avalonia.Input.KeyModifiers m, Action a)
            => KeyBindings.Add(new Avalonia.Input.KeyBinding { Gesture = new Avalonia.Input.KeyGesture(k, m), Command = new CommunityToolkit.Mvvm.Input.RelayCommand(a) });
        Key(Avalonia.Input.Key.Z, cmd, () => _history!.Undo());
        Key(Avalonia.Input.Key.Z, cmd | Avalonia.Input.KeyModifiers.Shift, () => _history!.Redo());
        Key(Avalonia.Input.Key.Y, cmd, () => _history!.Redo());
        Key(Avalonia.Input.Key.S, cmd, () => _ = _documents!.Save());
        Key(Avalonia.Input.Key.S, cmd | Avalonia.Input.KeyModifiers.Shift, () => _ = _documents!.SaveAs());
        Key(Avalonia.Input.Key.O, cmd, () => _ = _documents!.Open());
        Key(Avalonia.Input.Key.N, cmd, () => _ = _documents!.New());
        return
        [
            B(MaterialIconKind.FilePlus, "New (⌘N)", () => _ = _documents!.New()),
            B(MaterialIconKind.FolderOpenOutline, "Open (⌘O)", () => _ = _documents!.Open()),
            _save, B(MaterialIconKind.ContentSaveEdit, "Save As (⇧⌘S)", () => _ = _documents!.SaveAs()),
            Divider(), _undo, _redo,
        ];
    }

    // ── Building the tree ───────────────────────────────────────────────────────

    /// <summary>What is shown for some document types only (<c>for</c>): how to show or hide each.</summary>
    private readonly List<(PluginLayoutNode Node, Action<bool> Show)> _typed = [];
    private string? _type;
    private bool _typeShown;

    /// <summary>Shows what belongs to the document's type and nothing else. Only a change of type does anything, so nothing moves while someone works.</summary>
    private void ShowType()
    {
        string? type = _controller.DocumentType;
        if (_typed.Count == 0 || _typeShown && type == _type) return;
        (_type, _typeShown) = (type, true);
        foreach (var (node, show) in _typed) show(node.Belongs(type));
        // a step or tab that went leaves the first that stayed
        foreach (var (_, list, _) in _steps)
            if (list.SelectedItem is ListBoxItem { IsVisible: false } && list.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.IsVisible) is { } step) list.SelectedItem = step;
        foreach (var (_, tabs, _) in _tabs)
            if (tabs.SelectedItem is TabItem { IsVisible: false } && tabs.Items.OfType<TabItem>().FirstOrDefault(i => i.IsVisible) is { } tab) tabs.SelectedItem = tab;
        if (_bar is { Selected: >= 0 } bar && !bar.Buttons[bar.Selected].IsVisible && bar.Buttons.FindIndex(b => b.IsVisible) is >= 0 and var first) ShowToolbarTab(first);
        CatchUp();
    }

    private void Typed(PluginLayoutNode node, params Control[] controls)
    {
        if (node.Depends) _typed.Add((node, on => { foreach (var c in controls) c.IsVisible = on; }));
    }

    /// <param name="last">Whether nothing stands below it, so it may be as tall as what it holds.</param>
    /// <param name="held">A step's or a tab's content, which its step or tab shows and hides.</param>
    private Control Build(PluginLayoutNode node, PluginWindowMemory? memory, bool last = false, bool held = false)
    {
        var control = BuildNode(node, memory, last);
        if (!held) Typed(node, control);
        return control;
    }

    private Control BuildNode(PluginLayoutNode node, PluginWindowMemory? memory, bool last)
    {
        switch (node)
        {
            case PluginStackNode { LabelsAbove: true } bar:
            {
                // A toolbar: it wraps to a second line in a narrow window rather than losing its last controls.
                var wrap = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 12, LineSpacing = 6 };
                foreach (var c in bar.Children)
                {
                    var item = c is PluginParamLeaf p ? ParamAbove(p) : Build(c, memory);
                    if (c is PluginParamLeaf) Typed(c, item);
                    item.VerticalAlignment = VerticalAlignment.Bottom;
                    wrap.Children.Add(item);
                }
                return wrap;
            }
            case PluginStackNode { Horizontal: false, Children: [.., PluginSplitNode or PluginTabsNode or PluginViewLeaf or PluginStepsNode] } s:
            {
                // What draws takes the height the controls above it leave; stacked, it would be as short as its minimum.
                var grid = new Grid { RowSpacing = 8 };
                for (int i = 0; i < s.Children.Count; i++)
                {
                    grid.RowDefinitions.Add(new RowDefinition(i == s.Children.Count - 1 ? GridLength.Star : GridLength.Auto));
                    var child = Build(s.Children[i], memory);
                    if (i == s.Children.Count - 1) child = Pane(s.Children[i], child);
                    Grid.SetRow(child, i);
                    grid.Children.Add(child);
                }
                return grid;
            }
            case PluginStackNode s:
            {
                if (s.Horizontal && s.Children.All(c => c is PluginGroupNode))
                {
                    var side = new PluginColumns();
                    foreach (var c in s.Children) side.Children.Add(Build(c, memory));
                    return side;
                }
                if (s.Horizontal)
                {
                    var wrap = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 12, LineSpacing = 6 };
                    foreach (var c in s.Children)
                    {
                        var item = Build(c, memory);
                        wrap.Children.Add(item);
                        // beside a button a parameter's label takes its own width, and a picker its widest choice's, not the one's it shows
                        if (c is not PluginParamLeaf leaf || item is not Grid own || !s.Children.Any(x => x is PluginButtonLeaf)) continue;
                        own.ColumnDefinitions[0] = new ColumnDefinition(GridLength.Auto);
                        if (_params[leaf.Param.Name].Editor is ComboBox { Width: double.NaN } pick) pick.Width = PluginUi.PickerWidth(pick);
                    }
                    return wrap;
                }
                var panel = new StackPanel { Spacing = 8 };
                foreach (var c in s.Children) panel.Children.Add(Build(c, memory, last: c == s.Children[^1]));
                return panel;
            }
            case PluginGroupNode g:
            {
                // As the analysis editor draws its groups: a rounded, bordered box with a quiet title.
                var inner = new StackPanel { Spacing = 6 };
                bool outer = _inCard;
                _inCard = true;
                var children = g.Children.Select(c => Build(c, memory)).ToList();
                _inCard = outer;
                // A table that is what the group is about has the group's title for its own, its row buttons beside it.
                if (g.Children.FirstOrDefault() is PluginParamLeaf { Param.Kind: PluginParamKind.Table } t && t.DisplayLabel == g.Title) { inner.Children.AddRange(children); return PluginUi.Card(inner); }
                inner.Children.Add(new TextBlock { Text = g.Title, FontSize = 12, Opacity = 0.75 });
                inner.Children.AddRange(children);
                return PluginUi.Card(inner);
            }
            case PluginSplitNode sp:
                return Split(sp, memory);
            case PluginTabsNode t:
                return Tabs(t, memory);
            case PluginStepsNode st:
                return Steps(st, memory);
            case PluginParamLeaf p:
                return p.Param.Kind == PluginParamKind.Table && !_inCard ? PluginUi.Card(ParamRow(p)) : ParamRow(p);
            case PluginReadoutLeaf r:
                return r.As == PluginReadoutStyle.Table && !_inCard ? PluginUi.Card(Readout(r, last)) : Readout(r, last);
            case PluginButtonLeaf b:
                return CommandButton(b);
            case PluginMessagesLeaf:
            {
                var list = new StackPanel { Spacing = 3 };
                var frame = new Border
                {
                    Height = last ? double.NaN : MessagesHeight, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 4),
                    Child = new ScrollViewer { Content = list, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled },
                };
                frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
                _messageLists.Add((list, last ? frame : null));
                return frame;
            }
            case PluginViewLeaf v when v.IsKnownKind:
            {
                var frame = new PluginViewFrame(v.Name, v.Kind, _viewContext,
                    (view, kind, fields, param, text) => _controller.SendEvent(view, kind, fields, param, text),
                    _openDocument, openButton: !_inBar);
                _views.Add(frame);
                return frame;
            }
            case PluginViewLeaf v:
                return EmptyFrame($"A {v.Kind} view {PluginUnknownNode.Reason}.");
            case PluginNoteLeaf n:
                return new TextBlock { Text = n.Text, FontSize = 12, Opacity = 0.8, TextWrapping = TextWrapping.Wrap, MaxLines = 2 };
            case PluginUnknownNode u:
                return EmptyFrame($"'{u.What}' {PluginUnknownNode.Reason}.", 48);
            default:
                return new Panel();
        }
    }

    /// <summary>A toolbar's parameter: its label above its control, a check box's beside it. Each is as wide as its widest
    /// value, so choosing another moves nothing.</summary>
    private Control ParamAbove(PluginParamLeaf leaf)
    {
        var control = ParamControl(leaf);
        if (control.Editor is PluginTableEditor table) { _tables.Add(table); return Titled(leaf, table); }
        if (control.Editor is CheckBox check)
        {
            check.Content = Tipped(new TextBlock { Text = leaf.DisplayLabel, FontSize = 12 }, leaf.Param);
            return check;
        }
        if (control.Editor is ComboBox combo) combo.Width = PluginUi.PickerWidth(combo);
        else if (control.Editor is TextBox box) box.Width = PluginUi.TypedWidth(box, control.Chars ?? 12);
        return Labelled(control.Trailing is null ? control.Editor
            : new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { control.Editor, control.Trailing } });

        Control Labelled(Control editor) => new StackPanel { Spacing = 2, Children = { Tipped(new TextBlock { Text = leaf.DisplayLabel, FontSize = 11, Opacity = 0.75 }, leaf.Param), editor } };
    }

    private static TextBlock Tipped(TextBlock label, PluginParam param)
    {
        ToolTip.SetTip(label, param.Tip);
        return label;
    }

    /// <summary>A table under its label, with its row buttons on the label's row.</summary>
    private static Control Titled(PluginParamLeaf leaf, PluginTableEditor table)
    {
        var label = Tipped(new TextBlock { Text = leaf.DisplayLabel, FontSize = 12, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, leaf.Param);
        DockPanel.SetDock(label, Avalonia.Controls.Dock.Left);
        return new StackPanel { Spacing = 4, Children = { new DockPanel { Children = { label, table.Bar } }, table } };
    }

    /// <summary>Another type of document is asked about first: what the types share is kept and the rest starts again.</summary>
    private async System.Threading.Tasks.Task ChangeTypeAsync(PluginParamControl c)
    {
        string now = _controller.Value(c.Param.Name), to = c.Read();
        if (to == now) return;      // undone, or put back below
        if (await AskType(to)) _controller.SetValue(c.Param.Name, to);
        else c.Write(now);
    }

    /// <summary>Asks before the type changes; a test answers in its place.</summary>
    internal Func<string, System.Threading.Tasks.Task<bool>> AskType { get; set; }

    internal static string TypeQuestion => "Shared settings are kept; the rest starts from its defaults. Undo brings them back.";

    private PluginParamControl ParamControl(PluginParamLeaf leaf)
    {
        var control = PluginParamControls.Build(leaf.Param, _workspaceDir, _controller.Value(leaf.Param.Name), leaf.ClampedChars, () => this,
                                                () => _controller.Context);
        control.Changed += c =>
        {
            if (c.Param.IsDocumentType) _ = ChangeTypeAsync(c);
            else if (c.Param.IsSlider) _controller.SetValueLive(c.Param.Name, c.Read());
            else _controller.SetValue(c.Param.Name, c.Read());
        };
        _params[leaf.Param.Name] = control;
        return control;
    }

    private Control ParamRow(PluginParamLeaf leaf)
    {
        var control = ParamControl(leaf);
        if (control.Editor is PluginTableEditor table)
        {
            // A table is as wide as its columns: its label stands above it rather than in the label column.
            _tables.Add(table);
            return Titled(leaf, table);
        }
        var grid = Row();
        grid.Children.Add(Tipped(RowLabel(leaf.DisplayLabel), leaf.Param));
        control.PlaceIn(grid, 0);
        return grid;
    }

    /// <summary>
    /// A step list (X3): the steps down the left, each with the glyph of the state the plugin last gave it, and the
    /// selected step's panel on the right. Every step's panel is built once and kept, so its controls hold their values
    /// while another step is shown. The selection is remembered as a tab strip's is.
    /// </summary>
    private Control Steps(PluginStepsNode st, PluginWindowMemory? memory)
    {
        // every step is laid out: a list that makes its rows as they scroll into view shows each again, one hidden for this type of document too
        var list = new ListBox { Width = StepListWidth, SelectionMode = SelectionMode.Single, ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel()) };
        var glyphs = new List<MaterialIcon>();
        var panes = new Panel();
        foreach (var step in st.Steps)
        {
            var glyph = new MaterialIcon { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
            glyphs.Add(glyph);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { glyph, new TextBlock { Text = step.Title, FontSize = 13, VerticalAlignment = VerticalAlignment.Center } } };
            ToolTip.SetTip(row, step.Title);
            var item = new ListBoxItem { Content = row, Padding = new Thickness(8, 6) };
            list.Items.Add(item);
            Typed(step.Content, item);
            var pane = Pane(step.Content, Build(step.Content, memory, last: true, held: true));
            Grid.SetIsSharedSizeScope(pane, true);
            pane.IsVisible = false;
            panes.Children.Add(pane);
        }
        list.SelectionChanged += (_, _) =>
        {
            for (int i = 0; i < panes.Children.Count; i++) panes.Children[i].IsVisible = i == list.SelectedIndex;
            if (list.SelectedIndex >= 0 && st.Steps[list.SelectedIndex].Shows is { } title && _bar is { } bar
                && Enumerable.Range(0, bar.Buttons.Count).FirstOrDefault(i => bar.Node.Tabs[i].Title == title && bar.Buttons[i] is { IsVisible: true, IsEnabled: true }, -1) is >= 0 and var tab) ShowToolbarTab(tab);
            CatchUp();
        };
        int sel = memory?.Tabs?.GetValueOrDefault(st.Path) is { } kept && kept >= 0 && kept < st.Steps.Count ? kept : 0;
        list.SelectedIndex = st.Steps.Count > 0 ? sel : -1;
        _steps.Add((st, list, glyphs));
        SetStepGlyphs(glyphs, st, new Dictionary<string, string>());

        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = list };
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions($"Auto,{PaneGap},*") };
        Grid.SetColumn(panes, 2);
        grid.Children.Add(frame);
        grid.Children.Add(panes);
        return grid;
    }

    public const double StepListWidth = 162;

    /// <summary>The glyph for each state: an empty circle, a clock, a tick, a warning — in the message colours — or how well the step's
    /// result meets what was asked, in green, yellow, orange or red.</summary>
    private static void SetStepGlyphs(List<MaterialIcon> glyphs, PluginStepsNode st, IReadOnlyDictionary<string, string> states)
    {
        for (int i = 0; i < glyphs.Count; i++)
        {
            string state = states.GetValueOrDefault(st.Steps[i].Id) ?? PluginStepStates.NotStarted;
            if (glyphs[i].Tag as string == state) continue;
            glyphs[i].Tag = state;
            (glyphs[i].Kind, glyphs[i].Foreground, glyphs[i].Opacity) = state switch
            {
                PluginStepStates.Done       => (MaterialIconKind.CheckCircle, (IBrush)new SolidColorBrush(Color.FromRgb(0x43, 0xA0, 0x47)), 1.0),
                PluginStepStates.InProgress => (MaterialIconKind.ProgressClock, new SolidColorBrush(Color.FromRgb(0x1E, 0x88, 0xE5)), 1.0),
                PluginStepStates.Attention  => (MaterialIconKind.AlertCircle, new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)), 1.0),
                _ when PluginStepStates.IsJudged(state) => (PluginUi.StateGlyph(state), new SolidColorBrush(PluginUi.StateColor(state)), 1.0),
                _                           => (MaterialIconKind.CircleOutline, Brushes.Gray, 0.8),
            };
            ToolTip.SetTip(glyphs[i], state switch
            {
                PluginStepStates.Done => "Done", PluginStepStates.InProgress => "In progress",
                PluginStepStates.Attention => "Needs attention",
                _ when PluginStepStates.IsJudged(state) => PluginUi.StateText(state), _ => "Not started",
            });
        }
    }

    /// <summary>A readout's place: its host, and what a table's columns have needed.</summary>
    private sealed record ReadoutHost(PluginReadoutLeaf Leaf, ContentControl Host)
    {
        public List<double> Widths { get; } = [];
        /// <summary>What it shows now; null before the first state.</summary>
        public PluginReadoutValue? Drawn { get; set; }
    }

    private Control Readout(PluginReadoutLeaf leaf, bool last)
    {
        var host = new ContentControl();
        _readouts.Add(new ReadoutHost(leaf, host));
        if (leaf.As == PluginReadoutStyle.Value)
        {
            var grid = Row();
            grid.Children.Add(Tipped(RowLabel(leaf.DisplayLabel), leaf.Param));
            Grid.SetColumn(host, 1); Grid.SetColumnSpan(host, 2);
            grid.Children.Add(host);
            return grid;
        }
        // A reply that says less must not move what is below it: a table keeps the most room it has needed at this width, and a text,
        // whose lines come and go with its numbers, has a fixed height and scrolls — unless nothing is below it.
        host.VerticalAlignment = VerticalAlignment.Top;
        host.VerticalContentAlignment = VerticalAlignment.Top;
        host.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Control frame = host;
        if (leaf.As == PluginReadoutStyle.Table && !last)
            host.SizeChanged += (_, e) =>
            {
                if (e.WidthChanged) host.MinHeight = 0;
                else host.MinHeight = Math.Max(host.MinHeight, e.NewSize.Height);
            };
        else if (leaf.As == PluginReadoutStyle.Text && !last)
            frame = new ScrollViewer
            {
                Content = host, Height = TextHeight, VerticalContentAlignment = VerticalAlignment.Top, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            };
        if (leaf.DisplayLabel.Length == 0) return frame;      // what stands above it names it
        return new StackPanel
        {
            Spacing = 4,
            Children = { Tipped(new TextBlock { Text = leaf.DisplayLabel, FontSize = 12, Opacity = 0.75 }, leaf.Param), frame },
        };
    }

    private readonly List<TextBlock> _rowLabels = [];

    private TextBlock RowLabel(string text)
    {
        var label = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        _rowLabels.Add(label);
        return label;
    }

    /// <summary>One labelled row: the label column is shared across the panel so labels line up.</summary>
    private static Grid Row()
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "PluginLabel" });
        grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        return grid;
    }

    /// <summary>
    /// What a split, a step or a window holds, on a card of its own: a border round it, scrolling down where it is taller than the room it
    /// has and never sideways. What draws a border itself is left as it is.
    /// </summary>
    private Control Pane(PluginLayoutNode node, Control child)
    {
        switch (node)
        {
            case PluginTabsNode or PluginSplitNode or PluginViewLeaf or PluginStepsNode or PluginUnknownNode:
                return child;
            // a toolbar strip over something that draws: only the drawing is a pane
            case PluginStackNode { Horizontal: false, Children: [.., PluginSplitNode or PluginTabsNode or PluginViewLeaf or PluginStepsNode] }:
                return child;
            case PluginMessagesLeaf:
                ((Border)child).Height = double.NaN;      // it fills its pane, blank or not
                child.IsVisible = true;
                _messageLists[^1] = (_messageLists[^1].List, null);
                return child;
        }
        if (child is Border own && own.Classes.Contains(PluginUi.CardClass)) (own.BorderThickness, own.Padding, own.Background) = (default, default, null);      // the pane is its card
        // A label takes less than half its pane, on two lines if it must, so a narrow pane still has room for the control and its unit.
        TextBlock[] labels = [.. _rowLabels];
        _rowLabels.Clear();
        child.SizeChanged += (_, e) => { if (e.WidthChanged) foreach (var label in labels) label.MaxWidth = Math.Max(60, 0.42 * e.NewSize.Width); };
        var card = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), ClipToBounds = true,
            Child = new ScrollViewer
            {
                Content = new Border { Padding = new Thickness(10, 8, 14, 8), Child = child },
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            },
        };
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        return card;
    }

    private static double LeastWidth(PluginLayoutNode n) => n switch
    {
        PluginStepsNode => StepsMinWidth,
        PluginSplitNode { Horizontal: true } s => s.Children.Sum(LeastWidth) + PaneGap * (s.Children.Count - 1),
        PluginSplitNode s => s.Children.Max(LeastWidth),
        _ => PaneMinWidth,
    };

    private Control Split(PluginSplitNode sp, PluginWindowMemory? memory)
    {
        var sizes = memory?.Splits?.GetValueOrDefault(sp.Path) is { } kept && kept.Length == sp.Children.Count && kept.All(x => x > 0)
            ? kept : sp.Sizes.ToArray();
        var grid = new Grid();
        for (int i = 0; i < sp.Children.Count; i++)
        {
            if (i > 0)
            {
                var splitter = new GridSplitter { Background = Brushes.Transparent, ResizeDirection = sp.Horizontal ? GridResizeDirection.Columns : GridResizeDirection.Rows };
                if (sp.Horizontal) { grid.ColumnDefinitions.Add(new ColumnDefinition(PaneGap, GridUnitType.Pixel)); Grid.SetColumn(splitter, 2 * i - 1); }
                else { grid.RowDefinitions.Add(new RowDefinition(PaneGap, GridUnitType.Pixel)); Grid.SetRow(splitter, 2 * i - 1); }
                splitter.DragCompleted += (_, _) => _dragged.Add(sp.Path);
                grid.Children.Add(splitter);
            }
            if (sp.Horizontal) grid.ColumnDefinitions.Add(new ColumnDefinition(sizes[i], GridUnitType.Star) { MinWidth = LeastWidth(sp.Children[i]) });
            else grid.RowDefinitions.Add(new RowDefinition(sizes[i], GridUnitType.Star) { MinHeight = 80 });

            var pane = Pane(sp.Children[i], Build(sp.Children[i], memory, last: true));
            Grid.SetIsSharedSizeScope(pane, true);
            if (sp.Horizontal) Grid.SetColumn(pane, 2 * i); else Grid.SetRow(pane, 2 * i);
            grid.Children.Add(pane);
        }
        _splits.Add((sp, grid));
        return grid;
    }

    private Control Tabs(PluginTabsNode t, PluginWindowMemory? memory)
    {
        if (t.InToolbar)
        {
            var panes = new Panel();
            var bar = new ToolbarTabs(t, [], panes, []);
            _inBar = true;
            foreach (var tab in t.Tabs)
            {
                int first = _views.Count, index = bar.Buttons.Count;
                var pane = Pane(tab.Content, Build(tab.Content, memory, last: true, held: true));
                Grid.SetIsSharedSizeScope(pane, true);
                panes.Children.Add(pane);
                PluginViewFrame[] frames = [.. _views.Skip(first)];
                var button = PluginUi.TabButton(tab.Icon, tab.Title, () => ShowToolbarTab(index), _layout.Glyphs);
                bar.Buttons.Add(button);
                Typed(tab.Content, button);
                bar.Frames.Add(frames);
                _tabFrames.Add((frames, on => button.IsEnabled = on));
            }
            _inBar = false;
            _bar = bar;
            ShowToolbarTab(memory?.Tabs?.GetValueOrDefault(t.Path) is { } kept && kept >= 0 && kept < t.Tabs.Count ? kept : 0);
            return panes;
        }
        var tabs = new TabControl { Padding = new Thickness(0, 4, 0, 0) };
        foreach (var tab in t.Tabs) tabs.Items.Add(TabItemFor(tab, memory));
        if (memory?.Tabs?.GetValueOrDefault(t.Path) is { } sel && sel >= 0 && sel < t.Tabs.Count) tabs.SelectedIndex = sel;
        var empty = new TextBlock
        {
            Text = t.FromFirstReply ? NoViewsYetText : "", FontSize = 12, Opacity = 0.6,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            IsVisible = t.Tabs.Count == 0,
        };
        _tabs.Add((t, tabs, empty));
        tabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.Source, tabs)) CatchUp(); };
        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = new Panel { Children = { tabs, empty } } };
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        return frame;
    }

    private TabItem TabItemFor(PluginTab tab, PluginWindowMemory? memory)
    {
        int first = _views.Count;
        var content = Build(tab.Content, memory, last: true, held: true);
        Grid.SetIsSharedSizeScope(content, true);
        var item = new TabItem { Header = new TextBlock { Text = tab.Title, FontSize = 13 }, Content = content };
        _tabFrames.Add(([.. _views.Skip(first)], on => item.IsEnabled = on));
        Typed(tab.Content, item);
        return item;
    }

    private static Control EmptyFrame(string text, double minHeight = 120)
    {
        var frame = new Border
        {
            MinHeight = minHeight, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
            Child = new TextBlock
            {
                Text = text, FontSize = 12, Opacity = 0.6, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8),
            },
        };
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        return frame;
    }

    // ── Applying a state ────────────────────────────────────────────────────────

    /// <summary>Draws <paramref name="s"/> whole: values a reply set, readouts, enabled, field marks, messages and the
    /// busy bar — always together, from one state.</summary>
    private void Apply(PluginPanelState s)
    {
        if (s.SetSerial != _setSerial)
        {
            _setSerial = s.SetSerial;
            foreach (var (name, text) in s.Set)
                if (_params.TryGetValue(name, out var c)) c.Write(text);
        }
        ShowType();

        foreach (var (name, control) in _params)
        {
            control.SetEnabled(s.IsEnabled(name));
            if (control.Editor is PluginSlider slider && s.Sliders.TryGetValue(name, out var marks)) slider.Mark(marks);
            if (s.Pickers.TryGetValue(name, out var lines)) control.FillLines(lines);
            control.SetError(s.FieldErrors.GetValueOrDefault(name));
        }
        foreach (var (leaf, button) in _buttons)
            button.IsEnabled = leaf.Window is not null || !s.Committing && s.IsEnabled(leaf.Action) && s.IsEnabled(leaf.Label);

        if (s.Reply is not null && !_replyTabsFilled)
        {
            _replyTabsFilled = true;
            foreach (var (node, tabs, empty) in _tabs.Where(t => t.Node.FromFirstReply))
            {
                foreach (var tab in PluginLayoutReader.TabsFor(s.Views, node.Path)) tabs.Items.Add(TabItemFor(tab, null));
                empty.Text = NoViewsText;
                empty.IsVisible = tabs.Items.Count == 0;
                if (tabs.Items.Count > 0) tabs.SelectedIndex = 0;
            }
        }

        DrawShown(s);

        if (s.Reply is not null) GreyBlankTabs();
        EnableOpen();

        FillMessages(s);
        foreach (var table in _tables) table.SetPluginMessages(s.Messages);
        foreach (var (node, _, glyphs) in _steps) SetStepGlyphs(glyphs, node, s.Steps);
        // A cursor follows its parameter in every plot shown, whoever moved it.
        foreach (var frame in _views) if (frame.ViewControl is PluginPlotViewControl plot && IsShown(frame)) plot.RefreshCursors();
        if (!s.References.SequenceEqual(_watching))
        {
            _watching = s.References;
            _watcher.Watch(s.References);
        }

        bool working = s.Busy || s.Committing;
        _busy.Opacity = working ? 1 : IdleBusy;
        if (!working) _busy.Value = 0;
        _busy.IsIndeterminate = working && s.Progress?.Fraction is null;
        if (s.Progress?.Fraction is { } f) _busy.Value = Math.Clamp(f, 0, 1);
        _status.Text = working ? s.Progress?.Text ?? (s.Committing ? "Placing…" : "Working…") : "";
        _stop.IsEnabled = working;
    }

    /// <summary>
    /// Draws the readouts and views of <paramref name="s"/> that changed and can be seen; the rest are drawn when their step or tab is opened
    /// (<see cref="CatchUp"/>). A slider's reply carries every view the plugin has, and drawing a dozen plots nobody sees is what made a drag
    /// lag behind the pointer. The first of each is always drawn, so what cannot be drawn says so at once, and a view given null is cleared at once.
    /// </summary>
    private void DrawShown(PluginPanelState s)
    {
        foreach (var r in _readouts)
        {
            var (leaf, host) = r;
            var value = s.Readouts.GetValueOrDefault(leaf.Param.Name) ?? PluginReadoutValue.Empty;
            if (r.Drawn is { } drawn && (value.SameAs(drawn) || !IsShown(host))) continue;
            r.Drawn = value;
            host.Content = leaf.As switch
            {
                PluginReadoutStyle.Table => PluginUi.Table(value, r.Widths, leaf.Param.Tips),
                PluginReadoutStyle.Text  => new SelectableTextBlock { Text = value.Text ?? "", FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Top },
                _ => new SelectableTextBlock
                {
                    Text = value.IsTable ? $"{value.Rows!.Count} rows" : value.Text, FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                },
            };
            // A value is one line: one longer than its row ends in … and reads whole as a tooltip.
            if (leaf.As == PluginReadoutStyle.Value) ToolTip.SetTip(host, value.Text);
        }
        foreach (var frame in _views)
        {
            var body = s.ViewBodies.GetValueOrDefault(frame.ViewName);
            if (body is null || frame.Current is null || frame.Error is not null || IsShown(frame)) frame.Update(body);
        }
    }

    /// <summary>A step or tab was opened: what changed in it while it was hidden is drawn.</summary>
    private void CatchUp()
    {
        if (_controller.State is not { Reply: not null } s) return;
        DrawShown(s);
        FillMessages(s);
        EnableOpen();
        foreach (var frame in _views) if (frame.ViewControl is PluginPlotViewControl plot && IsShown(frame)) plot.RefreshCursors();
    }

    /// <summary>Whether the step, tab and pane <paramref name="c"/> is in are the ones shown.</summary>
    private static bool IsShown(Control c)
    {
        for (StyledElement? e = c; e is not null and not TopLevel; e = e.Parent)
            if (e is Visual { IsVisible: false } or TabItem { IsSelected: false }) return false;
        return true;
    }

    /// <summary>A tab none of whose views has anything to show is greyed. At the first reply a greyed one gives way to the first that has
    /// something; after it, what is shown stays shown.</summary>
    private void GreyBlankTabs()
    {
        foreach (var (frames, enable) in _tabFrames) enable(frames.Length == 0 || frames.Any(f => f.Current is not null));
        if (_firstEnabled) return;
        _firstEnabled = true;
        if (_bar is { } bar && !bar.Buttons[bar.Selected].IsEnabled && bar.Buttons.FindIndex(b => b.IsEnabled) is >= 0 and var i) ShowToolbarTab(i);
        foreach (var (_, tabs, _) in _tabs)
        {
            var items = tabs.Items.OfType<TabItem>().ToList();
            if (tabs.SelectedIndex >= 0 && !items[tabs.SelectedIndex].IsEnabled && items.FindIndex(x => x.IsEnabled) is >= 0 and var j) tabs.SelectedIndex = j;
        }
    }

    /// <summary>The messages, drawn again only when they say something else.</summary>
    private void FillMessages(PluginPanelState s)
    {
        string said = string.Join("\n", s.FieldErrors.Select(e => $"{e.Key}: {e.Value}").Concat(s.Messages.Select(m => $"{m.Severity}: {m.Text}"))
            .Concat(_views.SelectMany(v => v.Notes.Prepend(v.Error ?? ""))).Append(s.Host is { } h ? $"{h.Kind} {h.Text} {string.Join("\n", h.Details)}" : ""));
        if (said == _said) return;
        _said = said;
        foreach (var (list, frame) in _messageLists)
        {
            FillMessages(list, s);
            if (frame is not null) frame.IsVisible = list.Children.Count > 0;
        }
    }

    private string? _said;

    private void FillMessages(StackPanel list, PluginPanelState s)
    {
        list.Children.Clear();
        foreach (var (name, error) in s.FieldErrors)
        {
            string label = LabelOf(name);
            list.Children.Add(MessageRow(MessageLevel.Error, $"{label}: {error}"));
        }
        foreach (var m in s.Messages)
            list.Children.Add(MessageRow(m.Severity switch { "error" => MessageLevel.Error, "warning" => MessageLevel.Warning, _ => MessageLevel.Info }, m.Text));
        // What the views say about themselves: why one cannot be drawn, a layer its technology lacks — each once.
        foreach (var frame in _views)
        {
            if (frame.Error is { } error) list.Children.Add(MessageRow(MessageLevel.Error, error));
            foreach (string note in frame.Notes) list.Children.Add(MessageRow(MessageLevel.Warning, note));
        }
        if (s.Host is { } host)
        {
            var level = host.Kind switch
            {
                PluginHostLineKind.Stopped or PluginHostLineKind.Failed => MessageLevel.Error,
                PluginHostLineKind.NoAnswer => MessageLevel.Warning,
                _ => MessageLevel.Info,
            };
            Button? stop = null;
            if (host.OffersStop)
            {
                stop = PluginUi.ToolButton(MaterialIconKind.StopCircleOutline, StopText, () => _controller.Stop(), 14);
                stop.VerticalAlignment = VerticalAlignment.Top;
            }
            list.Children.Add(MessageRow(level, host.Text, stop));
            foreach (string detail in host.Details)
                list.Children.Add(new SelectableTextBlock { Text = detail, FontSize = 11, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(22, 0, 0, 0) });
        }
    }

    private string LabelOf(string name)
        => _controller.Manifest.Params.FirstOrDefault(p => p.Name == name)?.DisplayLabel ?? name;

    private static Control MessageRow(MessageLevel level, string text, Control? trailing = null)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6 };
        var icon = new MaterialIcon
        {
            Kind = (MaterialIconKind)MessageLevelToIconConverter.Instance.Convert(level, typeof(MaterialIconKind), null, CultureInfo.InvariantCulture),
            Foreground = (IBrush)MessageLevelToColorConverter.Instance.Convert(level, typeof(IBrush), null, CultureInfo.InvariantCulture),
            Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0),
        };
        var body = new SelectableTextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(body, 1);
        row.Children.Add(icon);
        row.Children.Add(body);
        if (trailing is not null) { Grid.SetColumn(trailing, 2); row.Children.Add(trailing); }
        return row;
    }

    private const int MemoryFormat = 2;
    /// <summary>The splits the user has dragged, and the size the window was opened at: what was never changed is not remembered, so it
    /// follows the plugin's own sizes and the workspace window.</summary>
    private readonly HashSet<string> _dragged = new(StringComparer.Ordinal);
    private Size? _openedAt;

    /// <summary>The least useful room for a panel, where the workspace window is smaller than that.</summary>
    private const double ComfortWidth = 1080, ComfortHeight = 700;
    private const double FrameInset = 0.92;

    /// <summary>
    /// The size a panel opens at: what its plugin asks for, inside the workspace window that opened it — but never less than is comfortable to
    /// work in, however small that window is, nor more than its screen has.
    /// </summary>
    public static Size OpenSize(Size wanted, Size workspace, Size screen, double leastWidth)
    {
        double Fit(double want, double around, double room, double comfort) => Math.Min(Math.Min(want, Math.Max(around * FrameInset, comfort)), room * FrameInset);
        return new Size(Math.Max(Fit(wanted.Width, workspace.Width, screen.Width, Math.Max(ComfortWidth, leastWidth)), Math.Min(leastWidth, screen.Width)),
                        Fit(wanted.Height, workspace.Height, screen.Height, ComfortHeight));
    }

    /// <summary>Sizes and places it over <paramref name="workspace"/>, on that window's screen. A size the user gave it is kept, up to the screen's.</summary>
    public void FrameIn(Window workspace)
    {
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (workspace.Screens.ScreenFromWindow(workspace) is not { } screen) { _openedAt = new Size(Width, Height); return; }
        double scale = workspace.DesktopScaling;
        var room = new Size(screen.WorkingArea.Width / scale, screen.WorkingArea.Height / scale);
        var size = _memory is { Width: > 0, Height: > 0 } ? new Size(Math.Min(Width, room.Width), Math.Min(Height, room.Height))
                 : OpenSize(new Size(Width, Height), workspace.Bounds.Size, room, MinWidth);
        (Width, Height) = (size.Width, size.Height);
        _openedAt = size;
        WindowStartupLocation = WindowStartupLocation.Manual;
        int At(double from, double around, double mine, int low, int span)
            => Math.Clamp((int)(from + (around - mine) * scale / 2), low, Math.Max(low, low + span - (int)(mine * scale)));
        Position = new PixelPoint(At(workspace.Position.X, workspace.Bounds.Width, size.Width, screen.WorkingArea.X, screen.WorkingArea.Width),
                                  At(workspace.Position.Y, workspace.Bounds.Height, size.Height, screen.WorkingArea.Y, screen.WorkingArea.Height));
    }

    /// <summary>What to remember: the size and each split's proportions where the user changed them, each tab strip's selection.</summary>
    public PluginWindowMemory Memory()
    {
        var m = new PluginWindowMemory { Format = MemoryFormat };
        var now = Bounds.Width > 0 ? Bounds.Size : new Size(Width, Height);
        if (_memory is { Width: > 0 } || _openedAt is { } opened && (Math.Abs(now.Width - opened.Width) > 2 || Math.Abs(now.Height - opened.Height) > 2))
            (m.Width, m.Height) = (Math.Round(now.Width), Math.Round(now.Height));
        foreach (var (node, grid) in _splits)
        {
            if (!_dragged.Contains(node.Path) && _memory?.Splits?.ContainsKey(node.Path) != true) continue;
            var sizes = node.Horizontal
                ? grid.ColumnDefinitions.Where((_, i) => i % 2 == 0).Select(c => c.ActualWidth).ToArray()
                : grid.RowDefinitions.Where((_, i) => i % 2 == 0).Select(r => r.ActualHeight).ToArray();
            if (sizes.All(x => x > 0)) (m.Splits ??= [])[node.Path] = [.. sizes.Select(x => Math.Round(x))];
        }
        foreach (var (node, tabs, _) in _tabs)
            if (tabs.SelectedIndex >= 0) (m.Tabs ??= [])[node.Path] = tabs.SelectedIndex;
        if (_bar is { Selected: >= 0 } bar) (m.Tabs ??= [])[bar.Node.Path] = bar.Selected;
        m.Windows = _memory?.Windows is { } was ? new(was) : null;
        foreach (var (id, w) in _windows)
            if (w.Bounds.Width > 0) (m.Windows ??= [])[id] = [Math.Round(w.Bounds.Width), Math.Round(w.Bounds.Height)];
        foreach (var (node, list, _) in _steps)
            if (list.SelectedIndex >= 0) (m.Tabs ??= [])[node.Path] = list.SelectedIndex;
        return m;
    }
}
