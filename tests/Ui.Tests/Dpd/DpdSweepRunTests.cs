using System.IO;
using System.Linq;
using CircuitRF.Core.Design;
using CircuitRF.Engine;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.Tests.Evaluation;
using CircuitRF.Ui.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Dpd;

/// <summary>Simulate on the DPD_Sweep example: the netlist it extracts, the plan and the run it makes (shortened to two powers).</summary>
[Trait("Category", "Benchmark")]   // the DPD runs together took about 17 min, far over the ~5 s routine budget
public class DpdSweepRunTests(ITestOutputHelper output)
{
    [Fact]
    public void Simulate_RunsTheDpdSweep_AndStacksItOverTheTargetPower()
    {
        string ws = ExampleCopy.Workspace("DPD"), cnl = Path.Combine(ws, "netlist.cnl");
        string text = SchematicCircuit.CnlTextOf(ExampleCopy.Csch(ws, "DPD_Sweep"));
        string Cut(string s, string a, string b) { Assert.Contains(a, s); return s.Replace(a, b); }
        text = Cut(text, "Npts=5", "Npts=2"); text = Cut(text, "Start=24 Stop=32", "Start=26 Stop=28");
        text = Cut(text, "Record=0.001", "Record=0.0001"); text = Cut(text, "Accuracy=standard MaxHarm=5", "Accuracy=draft MaxHarm=3");
        text = Cut(text, "Pout=Pset", "Pout=Pset K=5 M=2 Iterations=1");
        File.WriteAllText(cnl, text);

        var run = SchematicRunService.Execute(SchematicRunService.Prepare(cnl, ws), new RunControl());
        Assert.True(run.Status == RunStatus.Success, run.StatusMessage);
        var ds = run.GroupedResults!;
        var aclr = ds["DPD1.ACLR"];
        output.WriteLine(string.Join(" x ", aclr.Axes.Select(a => $"{a.Name}[{a.Length}]")) + ": " + string.Join(" ", aclr.RealValues.ToArray().Select(v => v.ToString("0.0"))));
        Assert.Equal("Pset", aclr.Axes[0].Name);
        Assert.Equal([26.0, 28.0], aclr.Axes[0].Values);
        var p = ds["DPD1.Pavg_dBm"];
        output.WriteLine("Pavg " + string.Join(" ", p.RealValues.ToArray().Select(v => v.ToString("0.00"))));
        Assert.InRange(p.RealValues[0], 25, 27);
        Assert.InRange(p.RealValues[p.RealValues.Length / 2], 27, 29);
        // the whole-signal results the shared data display reads: with one carrier they are that carrier's
        Assert.Equal(ds["DPD1.EVM_pct"].RealValues.ToArray(), ds["DPD1.EVM_all_pct"].RealValues.ToArray(), (x, y) => Math.Abs(x - y) < 1e-9);
        Assert.Equal(aclr.RealValues.ToArray(), ds["DPD1.ACLR_all"].RealValues.ToArray(), (x, y) => Math.Abs(x - y) < 1e-9);
        Assert.Equal(["Pset", "state", "symbol"], ds["DPD1.Const_all"].Axes.Select(q => q.Name));
    }

    [Theory]
    [InlineData("auto", "auto (64)", 3)] [InlineData("32", "32", 3)] [InlineData("16", "16", 3)] [InlineData("128", "128", 4)]
    public void RfPoints_TheDialogShowsAndKeepsIt(string value, string shown, int picks)
    {
        var a = new DpdAnalysis("DPD1").With([new("RfPoints", value)]);
        var vm = DpdBodyViewModel.FromAnalysis(a, new CircuitRF.Design.Schematic.SchematicEditModel());
        Assert.Equal(shown, vm.RfPoints); Assert.Equal(picks, vm.RfPointsOptions.Count);
        Assert.Equal(value, vm.BuildAnalysis("DPD1", true).Get("RfPoints"));
    }

    [Theory]
    [InlineData("", "64 time points per RF cycle")]
    [InlineData(" RfPoints=16", "16 time points per RF cycle")]
    [InlineData("", "CW sweep")]                         // the default: a power sweep finds the drive
    [InlineData(" KnownGain=15", "repeated")]            // a wrong gain (it is about 17 dB): the no-DPD run corrects it
    [InlineData(" DriveBy=signal", "envelope run 3")]    // one full run with the signal, as before
    public void TheDriveIsFound_AndTheTargetReached(string keys, string said)
    {
        string ws = ExampleCopy.Workspace("DPD"), cnl = Path.Combine(ws, "netlist.cnl");
        string text = SchematicCircuit.CnlTextOf(ExampleCopy.Csch(ws, "DPD_NR20"));
        string Cut(string s, string a, string b) { Assert.Contains(a, s); return s.Replace(a, b); }
        text = Cut(text, "Record=0.001", "Record=0.0001"); text = Cut(text, "Accuracy=standard MaxHarm=5", "Accuracy=draft MaxHarm=3");
        text = Cut(text, "type=dpd", "type=dpd Drive=pout Pout=27 K=5 M=2 Iterations=1" + keys);
        File.WriteAllText(cnl, text);

        var run = SchematicRunService.Execute(SchematicRunService.Prepare(cnl, ws), new RunControl());
        Assert.True(run.Status == RunStatus.Success, run.StatusMessage);
        string log = string.Join("\n", run.Notes.Concat(run.Warnings)); output.WriteLine(log);
        Assert.Contains(said, log);
        Assert.Equal(27, run.GroupedResults!["DPD1.Pavg_dBm"].RealValues[0], 0.15);
    }
}
