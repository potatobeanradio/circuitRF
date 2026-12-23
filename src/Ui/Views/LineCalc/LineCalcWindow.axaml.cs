using Avalonia.Controls;
using CircuitRF.Ui.LineCalc;
using CircuitRF.Ui.Views.Match;

namespace CircuitRF.Ui.Views.LineCalc;

/// <summary>Tools ▸ Line Calc. Unowned, like the Match Designer, so it can sit behind the workspace.</summary>
public partial class LineCalcWindow : Window, ICrfMenuWindow
{
    public LineCalcWindow() => InitializeComponent();

    public string WindowMenuHeader => LineCalcViewModel.ToolName;

    public static LineCalcWindow ShowStandalone(Window? owner)
    {
        var window = new LineCalcWindow { DataContext = new LineCalcViewModel(), WindowStartupLocation = WindowStartupLocation.Manual };
        if (owner is not null)
            window.Position = MatchWindowPlacement.Cascade(owner.Position, owner.RenderScaling, owner.Screens?.ScreenFromWindow(owner)?.WorkingArea);
        window.Show();
        return window;
    }
}
