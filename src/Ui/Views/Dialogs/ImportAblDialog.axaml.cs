// File ▸ Import ▸ ABL…'s dialog. The state is ImportAblViewModel's; this closes with the import's result, or null.

using Avalonia.Controls;
using Avalonia.Interactivity;
using CircuitRF.Ui.ViewModels;

namespace CircuitRF.Ui.Views.Dialogs;

public partial class ImportAblDialog : Window
{
    private readonly ImportAblViewModel? _vm;

    /// <summary>For the XAML previewer only.</summary>
    public ImportAblDialog() => InitializeComponent();

    public ImportAblDialog(ImportAblViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
    }

    private void OnImport(object? sender, RoutedEventArgs e)
    {
        if (_vm is { CanImport: true }) Close(_vm.Import());
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
