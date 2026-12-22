using CircuitRF.Design.Modeling;
using CircuitRF.Ui.ModelComposer;
using Xunit;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// The window's Model Comparison: the dialog's choices round-trip through <c>Steps.Compare</c> and are the options
/// <c>model compare</c> takes from the document; with no large-signal measurement the conditions are asked for, not refused
/// by the run; a run compares the document's own fit, named after the document; and a process kit's models are listed.
/// </summary>
public sealed class ModelCompareDialogTests
{
    [Fact]
    public async Task TheChoices_RoundTripThroughStepsCompare_AndAreTheVerbsOptions()
    {
        string cmc = ExportFixture.Document();
        string b = Versus(cmc);
        var vm = await ComposerFixture.Open(cmc);
        vm.CompareKitsSource = () => [];
        var dialog = new ModelCompareViewModel(vm);
        await dialog.LoadTask;
        dialog.Choose(b);
        dialog.UseStated = true;
        dialog.FrequencyGHz = "2";
        dialog.Vds = "6";
        dialog.BiasKindIndex = 1;
        dialog.Bias = "10";
        dialog.ClassJ = false;
        Assert.True(dialog.Apply(), dialog.Problem + vm.StatusText);
        Assert.True(await vm.SaveAsync(saveAs: false));

        var doc = CmcFile.Read(cmc);
        var s = ModelComparison.Settings(doc);
        Assert.Equal("b.cmodel", s.Versus);
        Assert.Equal(CompareConditions.Stated, s.Conditions);
        var o = ModelComparison.Options(doc);
        Assert.Equal(2e9, o.FrequencyHz);
        Assert.Equal(0.01, o.Idq);
        Assert.Null(o.Vgs);
        Assert.DoesNotContain(CircuitRF.Harmonica.PaClass.J, o.Modes);

        var reopened = new ModelCompareViewModel(ModelComposerViewModel.OpenFile(cmc));
        Assert.Equal("b", reopened.SelectedModel?.Name);
        Assert.True(reopened.UseStated);
        Assert.Equal(1, reopened.BiasKindIndex);
        Assert.Equal("10", reopened.Bias);

        // Back to the measurement: the stated values are kept in the document's settings only as the dialog holds them, and
        // the options no longer state a frequency.
        var measured = s with { Conditions = CompareConditions.Measured };
        Assert.Null(measured.Apply(ModelValidationReport.Options(doc)).FrequencyHz);
    }

    /// <summary>
    /// A run does not grey the other rows' run buttons at once: a quick validation used to flash every ▶ disabled and back,
    /// which read as every row having run. They grey only once a run has lasted <see cref="ModelComposerViewModel.BusyShownAfter"/>.
    /// </summary>
    [Fact]
    public async Task ARun_GreysTheOtherRunButtons_OnlyOnceItIsSlow()
    {
        string cmc = ExportFixture.Document();
        var vm = await ComposerFixture.Open(cmc);
        var gate = new TaskCompletionSource();
        vm.RunOffThread = async (work, _) => { await gate.Task; return work(); };
        string set = vm.ValidationRows[0].Set;

        var run = vm.ValidateOneCommand.ExecuteAsync(set);
        Assert.True(vm.IsRunning);
        Assert.False(vm.IsBusyShown);
        Assert.True(vm.ValidateOneCommand.CanExecute(set));
        Assert.True(vm.ValidateAllCommand.CanExecute(null));

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!vm.IsBusyShown && DateTime.UtcNow < deadline) await Task.Delay(20);
        Assert.True(vm.IsBusyShown);

        gate.SetResult();
        await run;
        if (vm.CurrentTask is { } t) await t;
        Assert.False(vm.IsBusyShown);
    }

    /// <summary>With the PA classes section off, the class boxes (disabled on it in both dialogs) say why on their tooltip.</summary>
    [Fact]
    public async Task PaClassesOff_TheClassBoxesSayWhy()
    {
        var vm = await ComposerFixture.Open(ExportFixture.Document());
        vm.CompareKitsSource = () => [];
        var report = new ModelReportViewModel(vm);
        var compare = new ModelCompareViewModel(vm);
        await compare.LoadTask;
        report.PaModes = compare.PaModes = true;
        Assert.Null(report.PaClassesTip);
        Assert.Null(compare.PaClassesTip);
        report.PaModes = compare.PaModes = false;
        Assert.Equal(ModelReportViewModel.PaClassesOffTip, report.PaClassesTip);
        Assert.Equal(ModelReportViewModel.PaClassesOffTip, compare.PaClassesTip);
    }

    [Fact]
    public async Task WithNoMeasurement_TheConditionsAreAskedFor()
    {
        string cmc = ExportFixture.Document();
        var vm = await ComposerFixture.Open(cmc);
        vm.CompareKitsSource = () => [];
        var dialog = new ModelCompareViewModel(vm);
        await dialog.LoadTask;
        Assert.False(dialog.HasMeasured);
        Assert.True(dialog.UseStated);
        Assert.Null(dialog.Settings());
        Assert.StartsWith("State the frequency", dialog.Problem);
        Assert.Equal("required", dialog.FrequencyPlaceholder);
    }

    [Fact]
    public async Task ARun_ComparesTheDocumentsFit_NamedAfterTheDocument()
    {
        string cmc = ExportFixture.Document();
        string b = Versus(cmc);
        var vm = await ComposerFixture.Open(cmc);
        vm.CompareKitsSource = () => [];
        var dialog = new ModelCompareViewModel(vm);
        await dialog.LoadTask;
        dialog.Choose(b);
        dialog.UseStated = true;
        dialog.FrequencyGHz = "2";
        dialog.Vds = "6";
        dialog.Bias = "-0.6";
        dialog.Dc = false;
        dialog.PaModes = false;

        Assert.True(await dialog.CompareAsync(), vm.StatusText);
        string stem = Path.GetFileNameWithoutExtension(cmc);
        var report = vm.Comparison!;
        Assert.DoesNotContain(report.Sections, x => x.Name == "DC-IV");
        Assert.Contains(report.Sections, x => x.Name == "S");
        Assert.Contains(report.Sections[0].Lines, l => l == $"A: {stem} — the document's current fit");
        // The folder beside the document, and its display beside the folder, as `model compare` writes them.
        Assert.True(Directory.Exists(Path.Combine(Path.GetDirectoryName(cmc)!, $"{stem}-vs-b")));
        Assert.StartsWith($"{stem}-vs-b", Path.GetFileName(vm.ComparisonDocument));
        Assert.StartsWith("Agreement: ", vm.CompareResult);
    }

    [Fact]
    public void AProcessKit_ListsItsComposedModels_AndItsFetParts()
    {
        string kit = Path.Combine(CircuitRF.Ui.Tests.Em3d.PalaceBackendTests.RepoRoot(), "examples", "Process Kit", "ExampleGaAs");
        var models = ModelComparison.KitModels([("ExampleGaAs", kit)]);
        Assert.Contains(models, m => !m.IsPart && Path.GetFileName(m.Path) == "fet-a.cmodel");
        Assert.Contains(models, m => m.IsPart && m.Name == "FET-A");
        Assert.Equal(kit, ModelComparison.KitOf(Path.Combine(kit, "fits", "fet-a_4x50.cmc")));
    }

    /// <summary>The document's own exported model, copied beside it as <c>b.cmodel</c>: a B that agrees with A everywhere.</summary>
    private static string Versus(string cmc)
    {
        string b = Path.Combine(Path.GetDirectoryName(cmc)!, "b.cmodel");
        File.Copy(ModelValidation.RunFile(cmc).ModelPath, b, overwrite: true);
        return b;
    }
}
