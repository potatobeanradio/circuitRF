using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Ui.Layout;

namespace CircuitRF.Ui.Views.Dialogs;

/// <summary>Design ▸ Add Bumps…: the type, the metal it is built on, and the cell it is drawn in.</summary>
public static class AddBumpsDialog
{
    public sealed record Choice(BumpHome Home, TechBump Type, IReadOnlyList<BumpPlacer.Pad> Pads, StackupLayer? On = null);

    /// <summary>Asks; null when cancelled.</summary>
    public static async Task<Choice?> AskAsync(Window owner, AddBumpsPlan plan)
    {
        Choice? answer = null;
        await Build(plan, c => answer = c).ShowDialog(owner);
        return answer;
    }

    internal static Window Build(AddBumpsPlan plan, Action<Choice> chosen)
    {
        var dialog = new Window
        {
            Title = "Add Bumps", Width = 360, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false, ShowInTaskbar = false,
        };
        var type = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12 };
        var on = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12, ItemsSource = plan.Metals.Select(m => m.Name).ToList(), SelectedItem = plan.Metal?.Name };
        var home = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12, IsEnabled = plan.Homes.Count(h => h.Refusal is null) > 1 };
        foreach (var h in plan.Homes)
        {
            var item = new ComboBoxItem { Content = h.Name, IsEnabled = h.Refusal is null };
            if (h.Refusal is { } why) ToolTip.SetTip(item, why);
            home.Items.Add(item);
        }
        var says = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Height = 48 };
        var ok = new Button { Content = "OK", Width = 80, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => dialog.Close();

        Choice? now = null;
        var chosenMetal = plan.Metal;   // what On goes back to when a type leaves it open
        bool reading = false;
        void Read()
        {
            if (reading) return;
            now = null;
            if (home.SelectedIndex >= 0 && type.SelectedItem is string name && plan.Homes[home.SelectedIndex] is { Refusal: null } h
                && plan.Types(h).First(t => t.Name == name) is { } picked)
            {
                now = new Choice(h, picked, plan.Pads(h, picked, chosenMetal), chosenMetal);
                reading = true;
                on.IsEnabled = !plan.Settled(h, picked) && plan.Metals.Count > 1;
                on.SelectedItem = plan.MetalFor(h, picked, chosenMetal)?.Name;
                reading = false;
            }
            says.Text = now is null ? "" : plan.Says(now.Home, now.Type, chosenMetal, now.Pads);
            ok.IsEnabled = now?.Pads.Any(p => p.Fits) == true;
        }
        void List()
        {
            if (home.SelectedIndex < 0) return;
            var h = plan.Homes[home.SelectedIndex];
            string? had = type.SelectedItem as string;
            var names = plan.Types(h).Select(t => t.Name).ToList();
            type.ItemsSource = names;
            type.SelectedItem = had is not null && names.Contains(had) ? had : plan.FirstType(h);
        }
        home.SelectionChanged += (_, _) => { List(); Read(); };
        type.SelectionChanged += (_, _) => Read();
        on.SelectionChanged += (_, _) =>
        {
            if (reading) return;
            chosenMetal = plan.Metals.FirstOrDefault(m => m.Name == on.SelectedItem as string) ?? plan.Metal;
            Read();
        };
        ok.Click += (_, _) => { if (now is not null) chosen(now); dialog.Close(); };
        home.SelectedIndex = Math.Max(0, plan.Homes.ToList().FindIndex(h => h.Refusal is null));

        var rows = new Grid { ColumnDefinitions = new("70,*"), RowDefinitions = new("Auto,Auto,Auto"), RowSpacing = 8 };
        void Row(int r, string label, Control c)
        {
            var text = new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(text, r); Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            rows.Children.Add(text); rows.Children.Add(c);
        }
        Row(0, "Type", type);
        Row(1, "On", on);
        Row(2, "Draw in", home);
        dialog.Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(20, 16), Spacing = 10,
            Children = { rows, says, new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, ok } } },
        };
        return dialog;
    }
}
