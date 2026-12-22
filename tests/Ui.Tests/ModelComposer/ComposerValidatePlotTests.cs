// Issue #120 follow-up — the Validate step's large-signal plots: a power sweep drawn although its result carries a complex
// Zin, and a loadpull's contours drawn on the plane chosen, the Smith chart (Γ) or R and X in ohms (Z).

using System.Numerics;
using CircuitRF.Design.Modeling;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.ModelComposer;
using RfCore.Data;
using Xunit;

namespace CircuitRF.Ui.Tests.ModelComposer;

public sealed class ComposerValidatePlotTests
{
    /// <summary>The shipped GaN example, its whole folder copied (its network is a sibling cell), opened on the Validate step
    /// with <paramref name="items"/> as the last validation's result.</summary>
    private static async Task<(ModelComposerViewModel Vm, string Root)> OnValidate(params ValidationItem[] items)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "circuitRF.slnx"))) dir = dir.Parent;
        string source = Path.Combine(dir!.FullName, "examples", "Model Composer");
        string root = Directory.CreateTempSubdirectory("crf-mc-validate-plot-").FullName;
        foreach (string f in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string to = Path.Combine(root, Path.GetRelativePath(source, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
        var vm = await ComposerFixture.Open(Path.Combine(root, "synthetic-gan", "gan_4x125.cmc"));
        vm.Validation = new ValidationResult(vm.DocumentPath!, items, []);
        vm.SelectedStep = vm.Steps.First(s => s.Name == "Validate");
        if (vm.PlotsTask is { } t) await t;
        return (vm, root);
    }

    /// <summary>Drawn although its result carries a complex Zin, with a legend of one entry a quantity although its
    /// fourteen looks (each measured and modelled) are more than a legend lists.</summary>
    [Fact]
    public async Task APowerSweep_IsDrawn_ThoughItsResultCarriesAComplexZin()
    {
        var pin = new Axis("Pin", [0, 5, 10], "dBm");
        string[] quantities = ["Pout", "Gain", "PAE", "DE", "Id", "Ig", "IRL"];
        var data = new DataSet();
        foreach (string q in quantities)
        {
            data.Add($"{q}.meas", new DataCube([pin], [10.0, 15, 19]));
            data.Add($"{q}.model", new DataCube([pin], [10.2, 15.1, 18.8]));
        }
        data.Add("Zin.model", new DataCube([pin], [new Complex(20, 5), new Complex(21, 5), new Complex(22, 6)]));
        var (vm, root) = await OnValidate(new ValidationItem("ps", ValidationKind.PowerSweep, true, "Power ps", data, ""));
        try
        {
            vm.SelectedPlotTab = ModelComposerViewModel.PowerTab;
            Assert.Equal(14, vm.RectPlot.Traces.Count);
            Assert.Equal(LegendPlacement.Below, vm.RectPlot.Legend);
            Assert.Equal(quantities.Order(), LegendRenderer.Listed(vm.RectPlot).Select(t => t.LegendLabel ?? t.CubeName).Order());
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>Before any run a Validate tab is titled by itself, not by the tab shown before it.</summary>
    [Fact]
    public async Task AValidateTab_BeforeAnyRun_IsNotTitledByThePreviousTab()
    {
        var (vm, root) = await OnValidate();
        try
        {
            vm.Validation = null;
            vm.SelectedStep = vm.Steps.First(s => s.Name == "Current");
            vm.SelectedPlotTab = ModelComposerViewModel.OutputTab;
            if (vm.PlotsTask is { } t) await t;
            vm.SelectedStep = vm.Steps.First(s => s.Name == "Validate");
            if (vm.PlotsTask is { } t2) await t2;
            Assert.StartsWith(vm.SelectedPlotTab + " · press Validate", vm.RectPlot.CustomTitle);
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>A comparison the document has no data for is a disabled tab saying why, never one Run then shows nothing on;
    /// a validation result of that kind enables it.</summary>
    [Fact]
    public async Task AValidateTab_WithNoDataBehindIt_IsBlockedWithAReason()
    {
        var (vm, root) = await OnValidate();
        try
        {
            vm.Validation = null;
            Assert.Null(vm.PlotTabBlocked(ModelComposerViewModel.STab));
            Assert.Equal("No loadpull data to validate", vm.PlotTabBlocked(ModelComposerViewModel.LoadpullTab));
            Assert.Null(vm.PlotTabBlocked(vm.SelectedPlotTab));
            vm.Validation = new ValidationResult(vm.DocumentPath!, [new ValidationItem("lp", ValidationKind.Loadpull, true, "", new DataSet(), "")], []);
            Assert.Null(vm.PlotTabBlocked(ModelComposerViewModel.LoadpullTab));
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>N0 and W0 are one setting: emptying either clears both, and one undo brings both back.</summary>
    [Fact]
    public async Task EmptyingN0_ClearsThePair()
    {
        var (vm, root) = await OnValidate();
        try
        {
            var before = vm.Document.BasePeriphery;
            Assert.NotNull(before);
            vm.PeripheryFingers = "";
            Assert.Null(vm.Document.BasePeriphery);
            Assert.Equal("", vm.PeripheryWidth);
            vm.UndoCommand.Execute(null);
            Assert.Equal(before, vm.Document.BasePeriphery);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ALoadpull_IsDrawnOnThePlaneChosen()
    {
        var (vm, root) = await OnValidate(new ValidationItem("lp", ValidationKind.Loadpull, true, "Loadpull lp", Loadpull(), ""));
        try
        {
            vm.SelectedPlotTab = ModelComposerViewModel.LoadpullTab;
            Assert.True(vm.ShowsSmithPlot);
            var g = Contours(vm.SmithPlot);
            Assert.All(g, cd => Assert.True(cd.GammaPlane));
            // Measured and model told apart by colour, on one set of levels so a level's two contours lie side by side.
            Assert.NotEqual(g[0].LineColor, g[1].LineColor);
            // (each side draws the levels its own surface reaches)
            var (few, many) = g[0].Levels.Levels.Length <= g[1].Levels.Levels.Length ? (g[0], g[1]) : (g[1], g[0]);
            Assert.Subset(many.Levels.Levels.ToHashSet(), few.Levels.Levels.ToHashSet());

            vm.LoadpullPlane = ModelComposerViewModel.ImpedancePlane;
            Assert.False(vm.ShowsSmithPlot);
            var z = Contours(vm.RectPlot);
            Assert.All(z, cd => Assert.False(cd.GammaPlane));
            // Framed on the ohms the contours lie in, not on whatever the rectangular plot showed before.
            var w = vm.RectPlot.Axes.Window;
            Assert.InRange(z[0].Grid!.XSpace[z[0].Grid!.XSpace.Length / 2], w.Left, w.Left + w.Width);
        }
        finally { Directory.Delete(root, true); }

        static List<ContourData> Contours(Plot plot)
        {
            var c = plot.Traces.Where(t => t.IsContourTrace).Select(t => t.ContourData!).ToList();
            Assert.Equal(2, c.Count);                               // measured and model
            Assert.All(c, cd => Assert.NotNull(cd.Grid));
            return c;
        }
    }

    /// <summary>A loadpull item as validation writes one: a 5×5 grid of loads, each driven 0 … 30 dBm into a soft limiter
    /// whose saturated power is smooth in Γ, the model 0.3 dB under the measurement.</summary>
    private static DataSet Loadpull()
    {
        const int n = 5, nPin = 31;
        var gammas = new Complex[n * n];
        for (int i = 0; i < n; i++) for (int k = 0; k < n; k++) gammas[i * n + k] = new Complex(-0.4 + 0.2 * i, -0.4 + 0.2 * k);
        var grid = new Axis("gridPoint", [.. Enumerable.Range(0, n * n).Select(i => (double)i)]);
        var pin = new Axis("pinStep", [.. Enumerable.Range(0, nPin).Select(p => (double)p)], "dBm");
        double[] Pout(double offset)
        {
            var v = new double[n * n * nPin];
            for (int g = 0; g < n * n; g++)
                for (int p = 0; p < nPin; p++)
                {
                    double sat = 30 - 10 * Complex.Abs(gammas[g] - 0.2) * Complex.Abs(gammas[g] - 0.2) - offset;
                    double lin = Math.Pow(10, (p + 12) / 10.0), s = Math.Pow(10, sat / 10);
                    v[g * nPin + p] = 10 * Math.Log10(lin / Math.Sqrt(1 + lin * lin / (s * s)));
                }
            return v;
        }
        double[] pavl = [.. Enumerable.Range(0, n * n * nPin).Select(k => (double)(k % nPin))];
        var ds = new DataSet();
        ds.Add("GammaLoad", new DataCube([grid], gammas));
        ds.Add("Compression", DataCube.Scalar(3));
        foreach (var (side, offset) in new[] { ("meas", 0.0), ("model", 0.3) })
        {
            ds.Add($"PavlDbm.{side}", new DataCube([grid, pin], pavl));
            ds.Add($"Pout.{side}", new DataCube([grid, pin], Pout(offset)));
        }
        return ds;
    }
}
