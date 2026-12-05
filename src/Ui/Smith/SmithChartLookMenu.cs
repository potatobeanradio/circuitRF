// The Smith chart's "Chart" menu (docs/design/smith-chart.md §5.4a) — ONE builder for the two places
// it is offered: the Chart submenu of any Smith plot's context menu (PlotControl) and the Chart button
// on the Smith Chart tool's top strip. Same items, same words, same order, so the two cannot drift.

using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia.Controls;
using CircuitRF.Design.Smith;

namespace CircuitRF.Ui.Smith;

internal static class SmithChartLookMenu
{
    /// <summary>
    /// The menu's items for <paramref name="look"/>. Choosing one calls <paramref name="apply"/> with
    /// the whole new look — one setting changed, which the caller makes one undo step.
    /// </summary>
    public static List<object> Items(SmithChartLook look, Action<SmithChartLook> apply)
    {
        ArgumentNullException.ThrowIfNull(look);
        ArgumentNullException.ThrowIfNull(apply);

        MenuItem Item(string header, MenuItemToggleType toggle, bool on, SmithChartLook next, string tip)
        {
            var item = new MenuItem { Header = header, ToggleType = toggle, IsChecked = on };
            ToolTip.SetTip(item, tip);
            item.Click += (_, _) => apply(next);
            return item;
        }
        MenuItem Radio(string header, bool on, SmithChartLook next, string tip)
            => Item(header, MenuItemToggleType.Radio, on, next, tip);
        MenuItem Check(string header, bool on, SmithChartLook next, string tip)
            => Item(header, MenuItemToggleType.CheckBox, on, next, tip);
        static MenuItem Sub(string header, params MenuItem[] items)
        {
            var sub = new MenuItem { Header = header };
            foreach (var i in items) sub.Items.Add(i);
            return sub;
        }

        MenuItem Grid(string header, SmithGridFamily g, string tip)
            => Radio(header, look.Grid == g, look with { Grid = g }, tip);
        MenuItem Density(string header, SmithGridDensity d, string tip)
            => Radio(header, look.Density == d, look with { Density = d }, tip);
        MenuItem Outer(double g, string tip)
            => Radio(g == 1.0 ? "1 (standard chart)" : g.ToString("0.##", CultureInfo.InvariantCulture) + " (compressed)",
                     look.OuterGamma == g, look with { OuterGamma = g }, tip);

        return
        [
            Sub("Grid",
                Grid("Impedance (Z)",  SmithGridFamily.Z,  "Constant-resistance circles and constant-reactance arcs"),
                Grid("Admittance (Y)", SmithGridFamily.Y,  "Constant-conductance circles and constant-susceptance arcs only"),
                Grid("Both (ZY)",      SmithGridFamily.ZY, "Both grids, the admittance one in its own colour underneath")),
            Sub("Density",
                Density("Auto",   SmithGridDensity.Auto,   "Finer lines as you zoom in"),
                Density("Coarse", SmithGridDensity.Coarse, "Three circles and three arcs each way"),
                Density("Normal", SmithGridDensity.Normal, "The standard grid"),
                Density("Fine",   SmithGridDensity.Fine,   "More lines, closer together near the centre"),
                Density("Paper",  SmithGridDensity.Paper,  "Printed chart paper: the step changes from region to region, with heavier lines at 0.2, 0.5, 1, 2, 5, 10, 20 and 50")),
            Sub("Rings",
                Check("Wavelengths toward generator", look.RingTowardGenerator,
                      look with { RingTowardGenerator = !look.RingTowardGenerator },
                      "A rim scale in wavelengths, increasing clockwise — moving along a line toward the generator"),
                Check("Wavelengths toward load", look.RingTowardLoad,
                      look with { RingTowardLoad = !look.RingTowardLoad },
                      "A rim scale in wavelengths, increasing anticlockwise — moving along a line toward the load"),
                Check("Angle of reflection coefficient", look.RingAngle,
                      look with { RingAngle = !look.RingAngle },
                      "A rim scale of the angle of Γ in degrees")),
            Sub("Rulers",
                Check("VSWR", look.RulerVswr, look with { RulerVswr = !look.RulerVswr },
                      "A VSWR scale under the chart, at the chart's own radius"),
                Check("Return loss (dB)", look.RulerReturnLoss, look with { RulerReturnLoss = !look.RulerReturnLoss },
                      "A return-loss scale under the chart, at the chart's own radius"),
                Check("|Γ|", look.RulerGamma, look with { RulerGamma = !look.RulerGamma },
                      "A reflection-coefficient magnitude scale under the chart, at the chart's own radius"),
                Check("Mismatch loss (dB)", look.RulerMismatchLoss, look with { RulerMismatchLoss = !look.RulerMismatchLoss },
                      "A mismatch-loss scale under the chart, at the chart's own radius")),
            Sub("Outer |Γ|",
                Outer(1.0,  "The ordinary chart: its rim is |Γ| = 1"),
                Outer(2.0,  "A compressed chart reaching |Γ| = 2, showing negative resistance outside the unit circle"),
                Outer(3.16, "A compressed chart reaching |Γ| = 3.16 (10 dB of reflection gain at the rim)")),
        ];
    }
}
