using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Material.Icons;
using Material.Icons.Avalonia;

namespace CircuitRF.Ui.Views.Dialogs;

/// <summary>
/// The Settings dialog's topic list and its search (owner, 2026-12-13): a list of topics on the left chooses the page,
/// and a search box above it finds a setting on any page.
///
/// <para><b>The pages are still the TabControl's TabItems</b>, with its strip hidden, so a page is created and shown
/// exactly as before. <see cref="Topics"/> is in the same order as the TabItems and each title is its TabItem's header;
/// <c>SettingsTopicListTests</c> holds the two together.</para>
/// </summary>
public partial class SettingsView
{
    /// <summary>One row of the topic list: its title (its page's TabItem header), its icon — a Material icon, or a
    /// <see cref="Glyph"/> path drawn here when none fits — and words a search finds the topic by that its page does
    /// not show.</summary>
    internal sealed record Topic(string Title, MaterialIconKind? Icon, string? Glyph, string Keywords);

    /// <summary>A wirebond on a 16 × 16 grid: a ball on the left pad, the loop rising steeply from it and
    /// sloping down to the stitch on the right pad. The pads are <see cref="WirebondPadsGlyph"/>.</summary>
    internal const string WirebondGlyph = "M3.5,11.5 C3.5,4.5 5.5,2.5 8,3 C10.5,3.5 11.5,7.5 12.5,11.5";
    internal const string WirebondPadsGlyph = "M1,13.5 L6,13.5 M10,13.5 L15,13.5";

    /// <summary>The topics, in list order, which is the TabItems' order.</summary>
    // Adding a setting? Search finds it by its text and its tooltip, so an icon-only control needs a tooltip.
    // Put words people search for that are not on the page in the topic's Keywords. A new page needs a row here.
    internal static readonly Topic[] Topics =
    [
        new("General",                 MaterialIconKind.CogOutline,          null, "launch startup appearance theme dark light units messages 3D view"),
        new("Technology",              MaterialIconKind.LayersTripleOutline, null, "stackup ctech process kit pdk new workspace"),
        new("Vendor Libraries",        MaterialIconKind.Bookshelf,           null, "parts SPICE models library new workspace palette"),
        new("Solvers",                 MaterialIconKind.CubeOutline,         null, "EM 3D simulator mesh install"),
        new("Remote",                  MaterialIconKind.ServerNetwork,       null, "host ssh another computer workstation server Linux queue run on EM 3D"),
        new("Copy / Image Export",     MaterialIconKind.ContentCopy,         null, "clipboard picture image paste vector svg pdf emf bitmap export"),
        new("Layout",                  MaterialIconKind.VectorSquare,        null, "ruler update layout from schematic footprint Gerber import arc export artwork DRC LVS GDSII DXF"),
        new("Security & Permissions",  MaterialIconKind.ShieldLockOutline,   null, "trust allow scripts workers updates Verilog-A compiler"),
        new("Revision Control",        MaterialIconKind.SourceBranch,        null, "git history restore points commit versions"),
        new("Plugins",                 MaterialIconKind.PuzzleOutline,       null, "extensions add-ons install"),
        new("Color Theme",             MaterialIconKind.PaletteOutline,      null, "colours colors palette roles"),
        new("Wirebond Defaults",       null, WirebondGlyph,                        "wire bond wbond bonder diameter material"),
    ];

    private readonly List<TextBlock> _topicCounts = [];
    private readonly List<StyledElement> _searchHits = [];
    private bool[] _topicMatches = [];

    private void BuildTopicList()
    {
        // Read first: the list keeps a row selected, so adding the first row selects it and records topic 0.
        int start = LastTopic;
        foreach (var topic in Topics)
        {
            Control icon = topic.Icon is { } kind
                ? new MaterialIcon { Kind = kind, Width = 16, Height = 16 }
                : GlyphIcon();
            icon.VerticalAlignment = VerticalAlignment.Center;

            var count = new TextBlock
            {
                FontSize = 11, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            _topicCounts.Add(count);

            // The count's column is always 26 px wide, filled or not, so a row never changes as the search changes.
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("24,*,26") };
            row.Children.Add(icon);
            var title = new TextBlock { Text = topic.Title, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(title, 1);
            row.Children.Add(title);
            Grid.SetColumn(count, 2);
            row.Children.Add(count);

            TopicList.Items.Add(new ListBoxItem { Content = row, Tag = topic.Title });
        }
        _topicMatches = Enumerable.Repeat(true, Topics.Length).ToArray();
        TopicList.SelectedIndex = start;
    }

    /// <summary>The topic last shown, so the next Settings dialog opens on it. For this run of circuitRF only: never
    /// saved (owner, 2026-12-13).</summary>
    internal static int LastTopic { get; private set; }

    /// <summary>The <see cref="WirebondGlyph"/> drawn in the list's text colour, as the Material icons are.</summary>
    private static Control GlyphIcon()
    {
        Avalonia.Controls.Shapes.Path Stroke(string data, double width) => new()
        {
            Data = Geometry.Parse(data), StrokeThickness = width, StrokeLineCap = PenLineCap.Round,
            [!Shape.StrokeProperty] = new Binding("Foreground")
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor) { AncestorType = typeof(ListBoxItem) },
            },
        };
        var canvas = new Canvas { Width = 16, Height = 16 };
        canvas.Children.Add(Stroke(WirebondPadsGlyph, 2));
        canvas.Children.Add(Stroke(WirebondGlyph, 1.4));
        var ball = new Ellipse { Width = 3.2, Height = 3.2, [!Shape.FillProperty] = new Binding("Foreground")
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor) { AncestorType = typeof(ListBoxItem) },
        } };
        Canvas.SetLeft(ball, 1.9);
        Canvas.SetTop(ball, 10.4);
        canvas.Children.Add(ball);
        return canvas;
    }

    private void OnTopicSelected(object? sender, SelectionChangedEventArgs e)
    {
        // Raised while InitializeComponent is still assigning the named fields, before Tabs is set.
        if (Tabs is null || TopicList is null) return;
        if (TopicList.SelectedIndex >= 0 && TopicList.SelectedIndex < Tabs.ItemCount)
        {
            Tabs.SelectedIndex = TopicList.SelectedIndex;
            LastTopic = TopicList.SelectedIndex;
        }
    }

    /// <summary>brief-em3d-64 R-em3d64-5b — opens on the topic titled <paramref name="header"/> (the refusal on open's
    /// <i>Open Settings ▸ Solvers</i>); an unknown title leaves the selection as it is.</summary>
    public void SelectTab(string header)
    {
        int index = Array.FindIndex(Topics, t => t.Title == header);
        if (index >= 0) SelectTopic(index);
    }

    /// <summary>Shows the page at <paramref name="index"/> in <see cref="Topics"/>, with its row selected.</summary>
    internal void SelectTopic(int index)
    {
        TopicList.SelectedIndex = index;
        Tabs.SelectedIndex = index;
    }

    // ── Search ───────────────────────────────────────────────────────────────

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e) => ApplySearch(SearchBox.Text);

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down)
        {
            (TopicList.ContainerFromIndex(Math.Max(0, TopicList.SelectedIndex)) as Control)?.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && !string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Text = "";
            e.Handled = true;
        }
    }

    /// <summary>The number of controls the search highlights on each topic's page, in <see cref="Topics"/> order.</summary>
    internal IReadOnlyList<int> SearchHitCounts { get; private set; } = [];

    /// <summary>
    /// Highlights every control on every page whose own text, list entries or tooltip holds every word of
    /// <paramref name="query"/>, ignoring case; counts each topic's highlights in its row; dims a topic with none (unless
    /// its title or keywords match); and, when the page showing has nothing, shows the first topic that has.
    /// An empty query clears it all.
    /// </summary>
    internal void ApplySearch(string? query)
    {
        foreach (var hit in _searchHits)
        {
            hit.Classes.Remove("searchHit");
            if (hit is Visual v) AdornerLayer.SetAdorner(v, null);
        }
        _searchHits.Clear();
        var accent = this.TryFindResource("SystemAccentColor", ActualThemeVariant, out var a) && a is Color c ? c : Colors.DodgerBlue;

        string[] terms = (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var pages = Tabs.Items.OfType<TabItem>().ToList();
        var counts = new int[Topics.Length];
        int first = -1, total = 0;

        for (int i = 0; i < Topics.Length && i < pages.Count; i++)
        {
            bool match = terms.Length == 0;
            if (terms.Length > 0)
            {
                foreach (var control in SearchTargets(pages[i]))
                {
                    if (!HasAll(SearchText(control), terms)) continue;
                    control.Classes.Add("searchHit");
                    if (control is Visual visual) AdornerLayer.SetAdorner(visual, HitMark(accent));
                    _searchHits.Add(control);
                    counts[i]++;
                }
                match = counts[i] > 0 || HasAll(Topics[i].Title + " " + Topics[i].Keywords, terms);
                if (match && first < 0) first = i;
            }
            total += counts[i];
            _topicMatches[i] = match;
            _topicCounts[i].Text = counts[i] > 0 ? counts[i].ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
            if (TopicList.ContainerFromIndex(i) is ListBoxItem row) row.Classes.Set("searchMiss", !match);
            else if (i < TopicList.Items.Count && TopicList.Items[i] is ListBoxItem item) item.Classes.Set("searchMiss", !match);
        }
        SearchHitCounts = counts;

        if (terms.Length > 0 && first >= 0 && TopicList.SelectedIndex is int s && (s < 0 || !_topicMatches[s]))
            SelectTopic(first);

        SearchStatus.Text = terms.Length == 0 ? ""
            : first < 0 ? "No settings match."
            : total == 1 ? "1 setting found."
            : total > 1 ? $"{total} settings found."
            : "";
    }

    /// <summary>The mark drawn over a control the search found: a tint in the accent colour, on the adorner layer, so
    /// it covers a check box or a combo box as well as a label (whose templates paint their own backgrounds) and moves
    /// nothing.</summary>
    private static Control HitMark(Color accent) => new Border
    {
        Background = new SolidColorBrush(accent, 0.3),
        CornerRadius = new CornerRadius(3),
        IsHitTestVisible = false,
    };

    private static bool HasAll(string text, string[] terms)
        => text.Length > 0 && terms.All(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Every control on <paramref name="page"/> a search can highlight: shown (a control hidden on this platform is not
    /// a setting here), not inside a combo box's list, and not text a template made from a string content — its
    /// owner is the target, so a check box is found once and not twice.
    /// </summary>
    private static IEnumerable<StyledElement> SearchTargets(TabItem page)
    {
        if (page.Content is not ILogical root) yield break;
        foreach (var node in new[] { root }.Concat(root.GetLogicalDescendants()))
        {
            if (node is not Control control) continue;
            if (control is ComboBoxItem or ListBoxItem) continue;
            if (control is TextBlock { TemplatedParent: not null } or TextBlock { Parent: Avalonia.Controls.Presenters.ContentPresenter }) continue;
            if (!ShownOnPage(control, page)) continue;
            if (control.GetLogicalAncestors().Any(a => a is ComboBox)) continue;
            yield return control;
        }
    }

    private static bool ShownOnPage(Control control, TabItem page)
    {
        for (ILogical? node = control; node is not null && !ReferenceEquals(node, page); node = node.LogicalParent)
            if (node is Visual { IsVisible: false }) return false;
        return true;
    }

    /// <summary>What a search reads of one control: its own text — a text block's, a string content's, a combo box's
    /// entries — and its tooltip. A text box's text is the user's value, not the setting's name, and is not read.</summary>
    private static string SearchText(StyledElement element)
    {
        string own = element switch
        {
            TextBlock { Inlines.Count: > 0 } tb => string.Concat(tb.Inlines.OfType<Run>().Select(r => r.Text)),
            TextBlock tb => tb.Text ?? "",
            ComboBox combo => string.Join(" ", combo.Items.Select(i => i is ContentControl cc ? cc.Content as string : i as string)),
            ContentControl { Content: string s } => s,
            _ => "",
        };
        return element is Control c && ToolTip.GetTip(c) is string tip ? own + " " + tip : own;
    }
}
