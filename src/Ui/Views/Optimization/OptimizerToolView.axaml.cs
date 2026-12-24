using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CircuitRF.Ui.Controls;
using CircuitRF.Ui.Optimization;
using CircuitRF.Ui.Tuning;
using CircuitRF.Ui.ViewModels.Dock;
using CircuitRF.Ui.Views.Tuning;

namespace CircuitRF.Ui.Views.Optimization;

/// <summary>
/// The Optimizer panel (brief-tuneopt-10). Everything it DOES is on <see cref="OptimizerPanelViewModel"/>;
/// this file opens the goal editor the view model asks for, routes Enter/Esc in the range boxes and the
/// Add… list, edits a goal on double-click, and commits the ⚙ flyout when it closes.
/// </summary>
public partial class OptimizerToolView : UserControl
{
    private OptimizerPanelViewModel? _panel;

    private FlyoutBase AddFlyout => AddButton.Flyout!;

    public OptimizerToolView()
    {
        InitializeComponent();

        AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
        AddHandler(LostFocusEvent, OnLostFocus, RoutingStrategies.Bubble);
        EscapeCancelsEdit.Attach(this);   // after the tunnel above, so a box's own Esc meaning runs first
        GoalList.DoubleTapped += OnGoalDoubleTapped;

        AddFlyout.Opened += (_, _) => { if (_panel is { } p) p.Add.IsOpen = true; AddSearch.Focus(); };
        AddFlyout.Closed += (_, _) => { if (_panel is { } p) p.Add.IsOpen = false; };
        TuningAddPopup.Attach(AddSearch, AddList, () => _panel?.Add);
        SettingsButton.Flyout!.Opened += (_, _) => _panel?.SettingsEditor.Reload();
        SettingsButton.Flyout!.Closed += (_, _) => _panel?.SettingsEditor.Commit();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_panel is not null)
        {
            _panel.GoalEditorRequested -= OnGoalEditorRequested;
            _panel.Add.PropertyChanged -= OnAddChanged;
        }
        _panel = (DataContext as OptimizerTool)?.Panel;
        if (_panel is not null)
        {
            _panel.GoalEditorRequested += OnGoalEditorRequested;
            _panel.Add.PropertyChanged += OnAddChanged;
        }
    }

    private void OnAddChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TuningAddViewModel.IsOpen) && _panel is { Add.IsOpen: false }) AddFlyout.Hide();
    }

    private async void OnGoalEditorRequested(object? sender, GoalEditorViewModel editor)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        await new GoalEditorDialog(editor).ShowDialog(owner);
    }

    private void OnGoalDoubleTapped(object? sender, TappedEventArgs e)
    {
        for (var v = e.Source as Avalonia.Visual; v is not null; v = v.GetVisualParent())
        {
            if (v is CheckBox) return;
            if (v is Control { DataContext: OptimizerGoalRowViewModel row })
            {
                _panel?.EditGoalRow(row);
                e.Handled = true;
                return;
            }
        }
    }

    private void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        var source = e.Source as Control;
        if (source is TextBox { DataContext: OptimizerVariableRowViewModel row } box && box.Classes.Contains("optBound"))
        {
            if (e.Key == Key.Enter)  { CommitBound(row, box); e.Handled = true; }
            if (e.Key == Key.Escape) { box.Text = Shown(row, box); row.IsEditingStep = false; e.Handled = true; }
            return;
        }
        // A settings box commits as it is left, and on Enter.
        if (source is TextBox setting && setting.Classes.Contains("setting") && e.Key == Key.Enter)
        {
            BindingOperations.GetBindingExpressionBase(setting, TextBox.TextProperty)?.UpdateSource();
            e.Handled = true;
            return;
        }
        if (source is ListBox { Name: "GoalList" } && e.Key == Key.Enter)
        {
            _panel?.EditGoalCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnLostFocus(object? sender, RoutedEventArgs e)
    {
        if (e.Source is TextBox { DataContext: OptimizerVariableRowViewModel row } box && box.Classes.Contains("optBound"))
        {
            if (box.Text != Shown(row, box)) CommitBound(row, box);
            else if (box.Tag as string == "step") row.IsEditingStep = false;
        }
    }

    private static void CommitBound(OptimizerVariableRowViewModel row, TextBox box)
    {
        string text = box.Text ?? "";
        switch (box.Tag as string)
        {
            case "min":  row.CommitMin(text); break;
            case "max":  row.CommitMax(text); break;
            case "step": row.CommitStep(text); break;
        }
        box.Text = Shown(row, box);
    }

    private static string Shown(OptimizerVariableRowViewModel row, TextBox box) =>
        (box.Tag as string) switch { "min" => row.MinText, "max" => row.MaxText, _ => row.StepBoxText };

    /// <summary>Step…: opens the step's box under the row, with the keyboard in it.</summary>
    private void OnEditStep(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: OptimizerVariableRowViewModel row }) return;
        row.IsEditingStep = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>   // once the menu has closed and given the focus back
        {
            var box = this.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(b => b.Tag as string == "step" && ReferenceEquals(b.DataContext, row));
            box?.Focus();
            box?.SelectAll();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void OnHelp(object? sender, RoutedEventArgs e) => DocLauncher.Open("reference/optimization.html");
}
