using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CircuitRF.Design.Cells;

namespace CircuitRF.Ui.Views.Dialogs;

/// <summary>What <see cref="CellExistsDialog"/> was answered with.</summary>
public enum CellExistsChoice { Cancel, Replace, NewName }

/// <summary>
/// brief-isc-1 — the question Create SnP schematic now asks when the cell it would make already exists: <b>Replace</b> writes the new
/// schematic over the cell's schematic (its other views stay), <b>Create</b> makes a cell of the name typed (a free name is offered),
/// Cancel makes nothing. Closing the window is Cancel. A run never asks: it leaves an existing cell alone. Placing a plugin's cell
/// (brief-plg-1) asks the same question in its own words.
/// </summary>
public static class CellExistsDialog
{
    /// <summary>What a placement of several cells in one folder asks when that folder is there already, or its name is taken.</summary>
    public static string FolderQuestion(int cells, bool canReplace) => canReplace
        ? $"Replace writes all {cells} cells again; your other files stay. A restore point is taken first where the workspace keeps a history. Or use another name:"
        : $"The {cells} cells go in a folder of their own, and a cell has that name. Use another name:";

    /// <summary>Asks about <paramref name="cellName"/> in <paramref name="workspaceDir"/>.</summary>
    /// <param name="title">The window's title — the command asking. Null is Create SnP Schematic's.</param>
    /// <param name="explanation">What Replace does, for that command. Null is Create SnP Schematic's.</param>
    /// <param name="heading">What exists, when it is not one cell.</param>
    /// <param name="canReplace">False where only another name will do; Replace is then greyed.</param>
    public static async Task<(CellExistsChoice Choice, string Name)> AskAsync(Window owner, string workspaceDir, string cellName,
                                                                             string? title = null, string? explanation = null,
                                                                             string? heading = null, bool canReplace = true)
    {
        var answer = (CellExistsChoice.Cancel, cellName);
        var dialog = Build(workspaceDir, cellName, a => answer = a, title, explanation, heading, canReplace);
        await dialog.ShowDialog(owner);
        return answer;
    }

    /// <summary>The first free name <c>&lt;cellName&gt;_2</c>, <c>_3</c>, … in <paramref name="workspaceDir"/>.</summary>
    public static string FreeName(string workspaceDir, string cellName)
    {
        for (int i = 2; ; i++)
        {
            string n = $"{cellName}_{i}";
            if (!Exists(workspaceDir, n)) return n;
        }
    }

    private static bool Exists(string workspaceDir, string name)
        => Directory.Exists(Path.Combine(workspaceDir, name)) || File.Exists(Path.Combine(workspaceDir, name));

    /// <summary>Why <paramref name="name"/> cannot be the new cell's, or null when it can.</summary>
    public static string? Problem(string workspaceDir, string name)
        => NameValidator.Validate(name) is { } bad ? bad
         : Exists(workspaceDir, name) ? $"A cell named {name} exists too."
         : null;

    /// <summary>The dialog, unshown; <paramref name="answered"/> hears the answer as the window closes. What a headless snapshot renders.</summary>
    public static Window Build(string workspaceDir, string cellName, Action<(CellExistsChoice, string)> answered,
                               string? title = null, string? explanation = null, string? heading = null, bool canReplace = true)
    {
        var result = (CellExistsChoice.Cancel, cellName);
        var dialog = new Window
        {
            Title                 = title ?? "Create SnP Schematic",
            Width                 = 520,
            SizeToContent         = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize             = false,
        };
        dialog.Closed += (_, _) => answered(result);

        var name    = new TextBox { Text = FreeName(workspaceDir, cellName), FontSize = 12 };
        // Always present, so the buttons below never move as the name is typed.
        var problem = new TextBlock { FontSize = 11, Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, MinHeight = 16 };
        var cancel  = new Button { Content = "Cancel", IsCancel = true };
        var replace = new Button { Content = "Replace", IsEnabled = canReplace };
        var create  = new Button { Content = "Create", IsDefault = true };
        void Check()
        {
            string? why = Problem(workspaceDir, name.Text?.Trim() ?? "");
            problem.Text = why ?? "";
            create.IsEnabled = why is null;
        }
        name.TextChanged += (_, _) => Check();
        Check();
        cancel.Click  += (_, _) => { result = (CellExistsChoice.Cancel, cellName); dialog.Close(); };
        replace.Click += (_, _) => { result = (CellExistsChoice.Replace, cellName); dialog.Close(); };
        create.Click  += (_, _) => { result = (CellExistsChoice.NewName, name.Text!.Trim()); dialog.Close(); };

        dialog.Content = new StackPanel
        {
            Margin  = new Avalonia.Thickness(20),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = heading ?? $"Cell {cellName} already exists", FontWeight = FontWeight.SemiBold, FontSize = 15, TextWrapping = TextWrapping.Wrap },
                new TextBlock
                {
                    Text = explanation ?? "Replace writes the new schematic over that cell's schematic; its other views and its Data Display stay as they are. " +
                           "Or make a new cell under another name:",
                    TextWrapping = TextWrapping.Wrap, FontSize = 12,
                },
                name,
                problem,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8,
                    Children = { cancel, replace, create },
                },
            },
        };
        return dialog;
    }
}
