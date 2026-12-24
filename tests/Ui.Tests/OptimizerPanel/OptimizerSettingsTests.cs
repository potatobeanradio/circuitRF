using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CircuitRF.Core.Design;
using CircuitRF.Ui.Optimization;
using Xunit;

namespace CircuitRF.Ui.Tests.OptimizerPanel;

/// <summary>The optimizer's settings, on the panel and behind ⚙: what is set is what the schematic holds.</summary>
public class OptimizerSettingsTests
{
    private static OptimizerPanelFixture Bench(string algorithm = "lm")
        => OptimizerPanelFixture.OneVariable("1", "20", algorithm, 50, OptimizerPanelFixture.Goal("G", "A", GoalType.Le, "5"));

    /// <summary>An edit of any one setting is an edit. Em and EmBudget were not compared, so setting only them was dropped
    /// (issue #141); a setting added later is covered here without being named.</summary>
    [Fact]
    public void ChangingAnyOneSetting_CountsAsAChange()
    {
        foreach (var p in typeof(OptimizerSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite))
        {
            var changed = new OptimizerSettings();
            var t = System.Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
            p.SetValue(changed, t == typeof(string) ? "x" : t == typeof(int) ? 7 : t == typeof(bool) ? false
                : t.IsEnum ? System.Enum.GetValues(t).GetValue(1)
                : new OrderedDictionary<string, string> { ["k"] = "v" });
            Assert.False(OptimizerPanelViewModel.SameSettings(null, changed), p.Name);
        }
        Assert.True(OptimizerPanelViewModel.SameSettings(null, new OptimizerSettings()));
    }

    [Fact]
    public void EmSettings_AreKept_AndSurviveTheFlyout()
    {
        var f = Bench("pattern");
        f.Panel.EmMode = f.Panel.EmModes.Single(m => m.Name == "Direct");
        f.Panel.EmBudgetText = "25";
        f.Panel.MaxIterationsText = "30";
        f.Panel.SettingsEditor.Reload();
        f.Panel.SettingsEditor.Seed = "3";
        f.Panel.SettingsEditor.Commit();

        var s = f.Top.EditModel.Tuning!.Optimizer!;
        Assert.Equal((OptimizerEmMode.Direct, 25, 30, 3, "pattern"), (s.Em!.Value, s.EmBudget!.Value, s.MaxIterations!.Value, s.Seed!.Value, s.Algorithm));

        f.Panel.EmBudgetText = "many";                       // not a number: what was set stays
        Assert.Equal("25", f.Panel.EmBudgetText);
        f.Panel.EmBudgetText = "";                           // empty: the default
        Assert.Null(f.Top.EditModel.Tuning!.Optimizer!.EmBudget);
    }

    /// <summary>Direct refuses an algorithm that needs many evaluations, so choosing it moves to Auto, in the same undo step.</summary>
    [Fact]
    public void ChoosingDirect_LeavesAnAlgorithmThatCanRun()
    {
        var f = Bench("lm");
        f.Panel.EmMode = f.Panel.EmModes.Single(m => m.Name == "Direct");
        Assert.Equal("auto", f.Panel.SelectedAlgorithm!.Id);
        Assert.False(f.Panel.Algorithms.Single(a => a.Id == "lm").IsAvailable);

        f.Top.UndoRedo.Undo();
        f.Panel.RefreshNow();
        Assert.Equal(("lm", "Auto"), (f.Panel.SelectedAlgorithm!.Id, f.Panel.EmMode!.Name));
    }

    /// <summary>Linear, Log, Step and a series are one choice on a variable's row: picking one clears the others.</summary>
    [Fact]
    public void LinearLogAndStep_AreOneChoice()
    {
        var f = Bench("pattern");
        string key = f.Panel.Variables[0].Key;
        OptimizerVariableRowViewModel Row() => f.Panel.Variables.Single(r => r.Key == key);
        TunableEntry Entry() => f.Top.EditModel.Tuning!.Variables.Single(v => v.Key == key);

        Row().SetSeriesCommand.Execute("E24");
        Row().CommitStep("0.5");
        Assert.True(Row().IsModeStep);
        Assert.Equal((TuneScale.Lin, TuneDiscrete.None, "0.5"), (Entry().Scale, Entry().Discrete, Row().StepBoxText));
        Row().CommitStep("-1");                              // no step: what was set stays
        Assert.Equal("0.5", Row().StepBoxText);

        Row().SetLogCommand.Execute(null);
        Assert.True(Row().IsModeLog);
        Assert.Null(Entry().Step);
        Row().SetLinearCommand.Execute(null);
        Assert.True(Row().IsModeLinear);
    }
}
