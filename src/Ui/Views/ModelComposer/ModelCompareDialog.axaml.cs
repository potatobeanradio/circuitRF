using Avalonia.Controls;
using CircuitRF.Ui.ModelComposer;

namespace CircuitRF.Ui.Views.ModelComposer;

/// <summary>The Model Comparison dialog. Its settings, runs and export are the view model's; this only closes it.</summary>
public partial class ModelCompareDialog : Window
{
    public ModelCompareDialog() => InitializeComponent();

    public ModelCompareDialog(ModelCompareViewModel vm) : this()
    {
        DataContext = vm;
        CloseButton.Click += (_, _) => Close();
    }
}
