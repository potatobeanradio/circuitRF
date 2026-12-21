using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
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
    public double Width { get; set; }
    public double Height { get; set; }
    public Dictionary<string, double[]>? Splits { get; set; }
    public Dictionary<string, int>? Tabs { get; set; }
}

/// <summary>
/// A <c>panel</c> plugin's window (brief-plg-2 §2): a top-level tool window, like Match Designer's and railRF's, drawn
/// from the manifest's layout tree with circuitRF's own controls. Everything it shows comes from
/// <see cref="PluginPanelController.State"/>, applied whole each time it changes; everything the user does goes to the
/// controller, which never makes this window wait on the plugin.
///
/// <para><b>Nothing moves.</b> The busy bar along the top is always laid out, the messages area has a fixed height, a
/// control a reply disables is greyed in place, and a field whose text cannot be sent is marked by a border colour and
/// a tooltip — never by text that takes room.</para>
/// </summary>
public sealed class PluginWindow : Window
{
    public const double MinimumWidth = 480;
    public const double MinimumHeight = 360;
    public const double MessagesHeight = 96;
    public const double TextHeight = 68;
    public const double TableHeight = 140;
    public const string StopText = "Stop";
    public const string NoViewsYetText = "No views yet.";
    public const string NoViewsText = "This plugin shows no views.";

    private readonly PluginPanelController _controller;
    private readonly PluginPanelLayout _layout;
    private readonly string? _workspaceDir;
    private readonly Dictionary<string, PluginParamControl> _params = new(StringComparer.Ordinal);
    private readonly List<(PluginReadoutLeaf Leaf, ContentControl Host)> _readouts = [];
    private readonly List<(PluginButtonLeaf Leaf, Button Button)> _buttons = [];
    private readonly List<StackPanel> _messageLists = [];
    private readonly List<PluginViewFrame> _views = [];
    private readonly PluginViewContext _viewContext;
    private readonly Func<string, bool>? _openDocument;
    private readonly List<(PluginSplitNode Node, Grid Grid)> _splits = [];
    private readonly List<(PluginTabsNode Node, TabControl Tabs, TextBlock Empty)> _tabs = [];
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
        _layout = layout;
        _controller = controller;
        _workspaceDir = workspaceDir;
        _documents = documents;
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
        Width = Math.Max(w, MinimumWidth);
        Height = Math.Max(h, MinimumHeight);
        MinWidth = MinimumWidth;
        MinHeight = MinimumHeight;
        CanResize = true;

        // A field whose text cannot be sent: the box's own border turns the error colour. A window style beats the
        // theme's focus and hover styles, so the mark stays while the user types.
        var invalid = new SolidColorBrush(Color.FromRgb(0xE5, 0x39, 0x35));
        Styles.Add(new Style(x => x.OfType<TextBox>().Class(PluginParamControls.InvalidClass).Template().OfType<Border>().Name("PART_BorderElement"))
        {
            Setters = { new Setter(Border.BorderBrushProperty, invalid), new Setter(Border.BorderThicknessProperty, new Thickness(1.5)) },
        });
        Styles.Add(new Style(x => x.OfType<ComboBox>().Class(PluginParamControls.InvalidClass).Template().OfType<Border>().Name("Background"))
        {
            Setters = { new Setter(Border.BorderBrushProperty, invalid), new Setter(Border.BorderThicknessProperty, new Thickness(1.5)) },
        });

        // The toolbar, sized and dragged with every other (ToolbarSize): a document's commands, the plugin's own, Stop, and the busy bar,
        // always laid out.
        _busy = new ProgressBar { Height = 4, Minimum = 0, Maximum = 1, Opacity = 0, VerticalAlignment = VerticalAlignment.Center };
        _status = new TextBlock { FontSize = 11, Opacity = 0.7, MinHeight = 15, TextTrimming = TextTrimming.CharacterEllipsis };
        _stop = PluginUi.ToolButton(MaterialIconKind.StopCircleOutline, StopText, () => _controller.Stop());
        _stop.IsEnabled = false;
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        if (_history is not null) { tools.Children.AddRange(DocumentCommands()); tools.Children.Add(Divider()); }
        // Help is at the far right, whatever its place in the list
        var help = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var leaf in layout.Toolbar) (leaf.Icon == "help" ? help : tools).Children.Add(CommandButton(leaf));
        if (layout.Toolbar.Count > help.Children.Count) tools.Children.Add(Divider());
        tools.Children.Add(_stop);
        var doing = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0), Children = { _busy, _status } };
        Grid.SetColumn(doing, 1);
        Grid.SetColumn(help, 2);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { tools, doing, help } };
        var bar = new Border { Padding = new Thickness(6, 2), BorderThickness = new Thickness(0, 0, 0, 1), Child = new CircuitRF.Ui.Views.Shared.ToolbarScaleBox { Child = row } };
        bar.Bind(Border.BorderBrushProperty, bar.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        DockPanel.SetDock(bar, Avalonia.Controls.Dock.Top);

        var body = Build(layout.Root, memory);
        Grid.SetIsSharedSizeScope(body, true);
        var root = new DockPanel();
        root.Children.Add(bar);
        root.Children.Add(new Border { Margin = new Thickness(12, 8, 12, 12), Child = body });
        Content = root;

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
            _controller.StateChanged -= Apply;
            _watcher.Dispose();
            _history?.Dispose();
            Remember?.Invoke(Memory(), _controller.Values);
            _ = _controller.CloseAsync();
        };
        Apply(_controller.State);
        UpdateTitle();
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

    /// <summary>A button of the plugin's: its glyph, or its label where it names no icon.</summary>
    private Button CommandButton(PluginButtonLeaf b)
    {
        // A help button opens the plugin's own page. It asks the plugin nothing, so it is never greyed by a reply or a running action.
        if (b.Icon == "help" && _controller.Manifest.WebPage is { } page)
            return PluginUi.ToolButton("help", b.Label, async () => await Launcher.LaunchUriAsync(page));
        Button button;
        if (b.Icon is { } icon) button = PluginUi.ToolButton(icon, b.Label, () => _controller.RunAction(b.Action));
        else
        {
            button = new Button { Content = b.Label, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 4) };
            button.Click += (_, _) => _controller.RunAction(b.Action);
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

    private Control Build(PluginLayoutNode node, PluginWindowMemory? memory)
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
                    Grid.SetRow(child, i);
                    grid.Children.Add(child);
                }
                return grid;
            }
            case PluginStackNode s:
            {
                var panel = new StackPanel { Orientation = s.Horizontal ? Orientation.Horizontal : Orientation.Vertical, Spacing = s.Horizontal ? 12 : 8 };
                foreach (var c in s.Children) panel.Children.Add(Build(c, memory));
                return panel;
            }
            case PluginGroupNode g:
            {
                // As the analysis editor draws its groups: a rounded, bordered box with a quiet title.
                var inner = new StackPanel { Spacing = 6 };
                inner.Children.Add(new TextBlock { Text = g.Title, FontSize = 12, Opacity = 0.75 });
                foreach (var c in g.Children) inner.Children.Add(Build(c, memory));
                var box = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8), Child = inner };
                box.Bind(Border.BorderBrushProperty, box.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
                return box;
            }
            case PluginSplitNode sp:
                return Split(sp, memory);
            case PluginTabsNode t:
                return Tabs(t, memory);
            case PluginStepsNode st:
                return Steps(st, memory);
            case PluginParamLeaf p:
                return ParamRow(p);
            case PluginReadoutLeaf r:
                return Readout(r);
            case PluginButtonLeaf b:
                return CommandButton(b);
            case PluginMessagesLeaf:
            {
                var list = new StackPanel { Spacing = 3 };
                _messageLists.Add(list);
                var frame = new Border
                {
                    Height = MessagesHeight, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 4),
                    Child = new ScrollViewer { Content = list, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled },
                };
                frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
                return frame;
            }
            case PluginViewLeaf v when v.IsKnownKind:
            {
                var frame = new PluginViewFrame(v.Name, v.Kind, _viewContext,
                    (view, kind, fields, param, text) => _controller.SendEvent(view, kind, fields, param, text),
                    _openDocument);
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
        if (control.Editor is PluginTableEditor table) { _tables.Add(table); return Labelled(table); }
        if (control.Editor is CheckBox check)
        {
            check.Content = new TextBlock { Text = leaf.DisplayLabel, FontSize = 12 };
            return check;
        }
        if (control.Editor is ComboBox combo) combo.Width = PluginUi.PickerWidth(combo);
        else if (control.Editor is TextBox box) box.Width = PluginUi.TypedWidth(box, control.Chars ?? 12);
        return Labelled(control.Trailing is null ? control.Editor
            : new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { control.Editor, control.Trailing } });

        Control Labelled(Control editor) => new StackPanel { Spacing = 2, Children = { new TextBlock { Text = leaf.DisplayLabel, FontSize = 11, Opacity = 0.75 }, editor } };
    }

    private PluginParamControl ParamControl(PluginParamLeaf leaf)
    {
        var control = PluginParamControls.Build(leaf.Param, _workspaceDir, _controller.Value(leaf.Param.Name), leaf.ClampedChars, () => this,
                                                () => _controller.Context);
        control.Changed += c =>
        {
            if (c.Param.IsSlider) _controller.SetValueLive(c.Param.Name, c.Read());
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
            return new StackPanel { Spacing = 4, Children = { new TextBlock { Text = leaf.DisplayLabel, FontSize = 12, Opacity = 0.75 }, table } };
        }
        var grid = Row();
        grid.Children.Add(new TextBlock { Text = leaf.DisplayLabel, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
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
        var list = new ListBox { Width = StepListWidth, SelectionMode = SelectionMode.Single };
        var glyphs = new List<MaterialIcon>();
        var panes = new Panel();
        foreach (var step in st.Steps)
        {
            var glyph = new MaterialIcon { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
            glyphs.Add(glyph);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { glyph, new TextBlock { Text = step.Title, FontSize = 13, VerticalAlignment = VerticalAlignment.Center } } };
            ToolTip.SetTip(row, step.Title);
            list.Items.Add(new ListBoxItem { Content = row, Padding = new Thickness(8, 6) });
            var content = Build(step.Content, memory);
            Grid.SetIsSharedSizeScope(content, true);
            Control pane = step.Content is PluginTabsNode or PluginSplitNode or PluginViewLeaf or PluginStepsNode
                ? content
                : new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 6, 0) };
            pane.IsVisible = false;
            panes.Children.Add(pane);
        }
        list.SelectionChanged += (_, _) =>
        {
            for (int i = 0; i < panes.Children.Count; i++) panes.Children[i].IsVisible = i == list.SelectedIndex;
        };
        int sel = memory?.Tabs?.GetValueOrDefault(st.Path) is { } kept && kept >= 0 && kept < st.Steps.Count ? kept : 0;
        list.SelectedIndex = st.Steps.Count > 0 ? sel : -1;
        _steps.Add((st, list, glyphs));
        SetStepGlyphs(glyphs, st, new Dictionary<string, string>());

        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = list };
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,12,*") };
        Grid.SetColumn(panes, 2);
        grid.Children.Add(frame);
        grid.Children.Add(panes);
        return grid;
    }

    public const double StepListWidth = 190;

    /// <summary>The glyph for each state: an empty circle, a clock, a tick, a warning — in the message colours.</summary>
    private static void SetStepGlyphs(List<MaterialIcon> glyphs, PluginStepsNode st, IReadOnlyDictionary<string, string> states)
    {
        for (int i = 0; i < glyphs.Count; i++)
        {
            string state = states.GetValueOrDefault(st.Steps[i].Id) ?? PluginStepStates.NotStarted;
            (glyphs[i].Kind, glyphs[i].Foreground, glyphs[i].Opacity) = state switch
            {
                PluginStepStates.Done       => (MaterialIconKind.CheckCircle, (IBrush)new SolidColorBrush(Color.FromRgb(0x43, 0xA0, 0x47)), 1.0),
                PluginStepStates.InProgress => (MaterialIconKind.ProgressClock, new SolidColorBrush(Color.FromRgb(0x1E, 0x88, 0xE5)), 1.0),
                PluginStepStates.Attention  => (MaterialIconKind.AlertCircle, new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)), 1.0),
                _                           => (MaterialIconKind.CircleOutline, Brushes.Gray, 0.8),
            };
            ToolTip.SetTip(glyphs[i], state switch
            {
                PluginStepStates.Done => "Done", PluginStepStates.InProgress => "In progress",
                PluginStepStates.Attention => "Needs attention", _ => "Not started",
            });
        }
    }

    private Control Readout(PluginReadoutLeaf leaf)
    {
        var host = new ContentControl();
        _readouts.Add((leaf, host));
        if (leaf.As == PluginReadoutStyle.Value)
        {
            var grid = Row();
            grid.Children.Add(new TextBlock { Text = leaf.DisplayLabel, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(host, 1); Grid.SetColumnSpan(host, 2);
            grid.Children.Add(host);
            return grid;
        }
        // A text or a table is as long as the plugin makes it, so it has a fixed height and scrolls: a reply that says
        // less must not move what is below it.
        host.VerticalAlignment = VerticalAlignment.Top;
        host.VerticalContentAlignment = VerticalAlignment.Top;
        var frame = new ScrollViewer
        {
            Content = host, Height = leaf.As == PluginReadoutStyle.Table ? TableHeight : TextHeight,
            VerticalContentAlignment = VerticalAlignment.Top, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalScrollBarVisibility = leaf.As == PluginReadoutStyle.Table
                ? Avalonia.Controls.Primitives.ScrollBarVisibility.Auto : Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        return new StackPanel
        {
            Spacing = 4,
            Children = { new TextBlock { Text = leaf.DisplayLabel, FontSize = 12, Opacity = 0.75 }, frame },
        };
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
                if (sp.Horizontal) { grid.ColumnDefinitions.Add(new ColumnDefinition(8, GridUnitType.Pixel)); Grid.SetColumn(splitter, 2 * i - 1); }
                else { grid.RowDefinitions.Add(new RowDefinition(8, GridUnitType.Pixel)); Grid.SetRow(splitter, 2 * i - 1); }
                grid.Children.Add(splitter);
            }
            if (sp.Horizontal) grid.ColumnDefinitions.Add(new ColumnDefinition(sizes[i], GridUnitType.Star) { MinWidth = 120 });
            else grid.RowDefinitions.Add(new RowDefinition(sizes[i], GridUnitType.Star) { MinHeight = 80 });

            var child = Build(sp.Children[i], memory);
            // A pane scrolls rather than squeezing its controls, so a short window never moves one.
            Control pane = sp.Children[i] is PluginTabsNode or PluginSplitNode or PluginViewLeaf
                ? child
                : new ScrollViewer { Content = child, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 6, 0) };
            Grid.SetIsSharedSizeScope(pane, true);
            if (sp.Horizontal) Grid.SetColumn(pane, 2 * i); else Grid.SetRow(pane, 2 * i);
            grid.Children.Add(pane);
        }
        _splits.Add((sp, grid));
        return grid;
    }

    private Control Tabs(PluginTabsNode t, PluginWindowMemory? memory)
    {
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
        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = new Panel { Children = { tabs, empty } } };
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        return frame;
    }

    private TabItem TabItemFor(PluginTab tab, PluginWindowMemory? memory)
    {
        var content = Build(tab.Content, memory);
        Grid.SetIsSharedSizeScope(content, true);
        return new TabItem { Header = new TextBlock { Text = tab.Title, FontSize = 13 }, Content = content };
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

        foreach (var (leaf, host) in _readouts)
        {
            var value = s.Readouts.GetValueOrDefault(leaf.Param.Name) ?? PluginReadoutValue.Empty;
            host.Content = leaf.As switch
            {
                PluginReadoutStyle.Table => PluginUi.Table(value),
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

        foreach (var (name, control) in _params)
        {
            control.SetEnabled(s.IsEnabled(name));
            control.SetError(s.FieldErrors.GetValueOrDefault(name));
        }
        foreach (var (leaf, button) in _buttons)
            button.IsEnabled = !s.Committing && s.IsEnabled(leaf.Action) && s.IsEnabled(leaf.Label);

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

        // Each view redraws only when a reply carried it again; one set to null clears.
        foreach (var frame in _views) frame.Update(s.ViewBodies.GetValueOrDefault(frame.ViewName));

        foreach (var list in _messageLists) FillMessages(list, s);
        foreach (var table in _tables) table.SetPluginMessages(s.Messages);
        foreach (var (node, _, glyphs) in _steps) SetStepGlyphs(glyphs, node, s.Steps);
        // A cursor follows its parameter in every plot, whoever moved it.
        foreach (var frame in _views) if (frame.ViewControl is PluginPlotViewControl plot) plot.RefreshCursors();
        if (!s.References.SequenceEqual(_watching))
        {
            _watching = s.References;
            _watcher.Watch(s.References);
        }

        _busy.Opacity = s.Busy ? 1 : 0;
        _busy.IsIndeterminate = s.Busy && s.Progress?.Fraction is null;
        if (s.Progress?.Fraction is { } f) _busy.Value = Math.Clamp(f, 0, 1);
        _status.Text = s.Busy ? s.Progress?.Text ?? "Working…" : s.Committing ? "Placing…" : "";
        _stop.IsEnabled = s.InFlight || s.Committing;
    }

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

    /// <summary>What to remember: the size, each split's proportions, each tab strip's selection.</summary>
    public PluginWindowMemory Memory()
    {
        var m = new PluginWindowMemory { Width = Math.Round(Bounds.Width > 0 ? Bounds.Width : Width), Height = Math.Round(Bounds.Height > 0 ? Bounds.Height : Height) };
        foreach (var (node, grid) in _splits)
        {
            var sizes = node.Horizontal
                ? grid.ColumnDefinitions.Where((_, i) => i % 2 == 0).Select(c => c.ActualWidth).ToArray()
                : grid.RowDefinitions.Where((_, i) => i % 2 == 0).Select(r => r.ActualHeight).ToArray();
            if (sizes.All(x => x > 0)) (m.Splits ??= [])[node.Path] = [.. sizes.Select(x => Math.Round(x))];
        }
        foreach (var (node, tabs, _) in _tabs)
            if (tabs.SelectedIndex >= 0) (m.Tabs ??= [])[node.Path] = tabs.SelectedIndex;
        foreach (var (node, list, _) in _steps)
            if (list.SelectedIndex >= 0) (m.Tabs ??= [])[node.Path] = list.SelectedIndex;
        return m;
    }
}
