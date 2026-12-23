using Avalonia.Controls;
using CircuitRF.Design.Layout;
using CircuitRF.Ui.LineCalc;
using CircuitRF.Ui.Views.Match;

namespace CircuitRF.Ui.Views.LineCalc;

/// <summary>Tools ▸ Line Calculator. Unowned, like the Match Designer, so it can sit behind the workspace.</summary>
public partial class LineCalcWindow : Window, ICrfMenuWindow
{
    public LineCalcWindow() => InitializeComponent();

    public string WindowMenuHeader => LineCalcViewModel.ToolName;

    /// <param name="technology">The board and the length unit to open on, or null.</param>
    /// <param name="length">The unit lengths open in without one; null for the window's own.</param>
    /// <param name="frequency">The unit the frequency opens in; null for the window's own.</param>
    public static LineCalcWindow ShowStandalone(Window? owner, Technology? technology = null, LayoutUnit? length = null, string? frequency = null)
    {
        var window = new LineCalcWindow { DataContext = new LineCalcViewModel(technology, length, frequency), WindowStartupLocation = WindowStartupLocation.Manual };
        if (owner is not null)
            window.Position = MatchWindowPlacement.Cascade(owner.Position, owner.RenderScaling, owner.Screens?.ScreenFromWindow(owner)?.WorkingArea);
        window.Show();
        return window;
    }
}
